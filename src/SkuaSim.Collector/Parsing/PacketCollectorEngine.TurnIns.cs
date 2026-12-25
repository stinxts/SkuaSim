using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Protocol;
using SkuaSim.Collector.Storage;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Quest turn-ins and what each one offers (v8). A turn-in opens with the client's "tryQuestComplete" (quest, chosen item,
/// batch size), is confirmed by the server's "ccqr" and stays open a little longer, because rewards reach the client around
/// the "ccqr": in the real samples "addItems" comes 17–47 ms before it. Every reward item that arrives in between is one
/// offer, taken by the player or not. Times are packet arrival times. Called under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>A reward may arrive this long after the request or the "ccqr", whichever is later.</summary>
    private const double TurnInRewardWindowMs = QuestRewardWindowSeconds * 1000;

    /// <summary>A request without an answer is forgotten after this long (the server ignores requests sent too fast).</summary>
    private const double TurnInAnswerWindowMs = 10_000;

    /// <summary>
    /// A new request for the same quest closes the previous turn-in when its "ccqr" is at least this old: its rewards are in.
    /// Closer than that the two overlap and only their totals are used. <see cref="CapturedTurnInGroup.Arrival"/> measures
    /// whether the value holds.
    /// </summary>
    private const double TurnInSettledMs = 500;

    private const int MaxOpenTurnIns = 64;

    private sealed record TurnInOffer(int ItemId, string Name, int Quantity, bool FromDrop, DateTime At);

    private sealed class OpenTurnIn
    {
        public int QuestId { get; init; }
        public int ChosenItem { get; init; }
        public int RequestedBatch { get; init; }
        public DateTime RequestedUtc { get; init; }
        public DateTime? ConfirmedUtc { get; set; }
        public int Batch { get; set; }
        public bool BatchMismatch { get; set; }
        public HashSet<int>? Rewards { get; init; }
        public string RewardList { get; init; } = string.Empty;
        public bool Overlapping { get; set; }
        public bool PickupRequested { get; set; }
        public bool Blocked { get; set; }
        public bool BlockedUnclear { get; set; }
        public HashSet<int> Contested { get; } = new();
        public List<TurnInOffer> Offers { get; } = new();

        public bool AcceptsItemsAt(DateTime now) => (now - (ConfirmedUtc ?? RequestedUtc)).TotalMilliseconds <= TurnInRewardWindowMs;
    }

    private readonly List<OpenTurnIn> _openTurnIns = new();

    // What is known of each quest for the whole session (flushes reset the delta): its reward list and its own gold/XP.
    private readonly Dictionary<int, (HashSet<int> Items, string Hash)> _questRewardLists = new();
    private readonly Dictionary<int, (int Gold, int Exp)> _questBases = new();

    // Monster key → items it is known to drop, and the kills of the last seconds: which rewards a kill could also explain.
    private readonly Dictionary<string, HashSet<int>> _knownDrops = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(DateTime At, string MonsterKey)> _recentKills = new();

    public long SessionQuestOffersRecorded { get; private set; }

    /// <summary>
    /// Takes the reward lists, base rewards and known drops of the saved database, so a session that never receives them
    /// again (plugin loaded late, quest already in the client) still knows them. What this session learned wins.
    /// </summary>
    public void LearnFrom(GameDatabase db)
    {
        lock (_sync)
        {
            foreach (var monster in db.Monsters.Values)
                foreach (var drop in monster.Drops.Values)
                    if (drop.IsOfficialDrop || drop.CreditedDropEvents > 0)
                        NoteKnownDropLocked(monster.Key, drop.ItemID);
            foreach (var quest in db.Quests.Values)
            {
                if (quest.Gold > 0 || quest.XP > 0)
                    _questBases.TryAdd(quest.ID, (quest.Gold, quest.XP));
                if (quest.Rewards.Count > 0 && !_questRewardLists.ContainsKey(quest.ID))
                    NoteRewardListLocked(quest.ID, quest.Rewards.Concat(quest.RepeatedRewards ?? new()).ToList());
            }
        }
    }

    private void NoteKnownDropLocked(string monsterKey, int itemId)
    {
        if (!_knownDrops.TryGetValue(monsterKey, out var items))
            _knownDrops[monsterKey] = items = new HashSet<int>();
        items.Add(itemId);
    }

    private void NoteRewardListLocked(int questId, IReadOnlyCollection<CapturedItemRequirement> rows)
    {
        // Without type and rate (Skua's plain list) the items are known but not the list's version.
        var hash = rows.Count == 0 ? "none" : rows.All(r => r.RewardType.HasValue) ? RewardListHash(rows) : string.Empty;
        var items = rows.Select(r => r.ItemID).ToHashSet();
        if (hash.Length == 0 && _questRewardLists.TryGetValue(questId, out var known) && known.Hash.Length > 0)
            return;
        _questRewardLists[questId] = (items, hash);
    }

    /// <summary>Same list, same 8 hex digits, on every PC: FNV-1a over the sorted rows.</summary>
    internal static string RewardListHash(IEnumerable<CapturedItemRequirement> rows)
    {
        var text = string.Join(";", rows
            .Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.ItemID},{r.Quantity},{r.RewardType},{r.RatePercent}"))
            .OrderBy(s => s, StringComparer.Ordinal));
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(text))
            hash = unchecked((hash ^ b) * 16777619u);
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    /// <summary>%xt%zm%tryQuestComplete%room%quest%chosen item or -1%special%batch%wvz% (older scripts leave the batch out).</summary>
    private void OpenTurnInLocked(string[] parts, int questId)
    {
        var now = PacketTimeUtc;
        CloseTurnInsLocked(now);
        foreach (var settled in _openTurnIns.Where(t => t.QuestId == questId && t.ConfirmedUtc is { } c && (now - c).TotalMilliseconds >= TurnInSettledMs).ToList())
            CommitTurnInLocked(settled);
        if (_openTurnIns.Count >= MaxOpenTurnIns)
            _openTurnIns.RemoveAt(0);

        var known = _questRewardLists.TryGetValue(questId, out var list);
        var turnIn = new OpenTurnIn
        {
            QuestId = questId,
            ChosenItem = parts.Length > 5 && int.TryParse(parts[5], out var chosen) && chosen > 0 ? chosen : 0,
            RequestedBatch = parts.Length > 7 && int.TryParse(parts[7], out var batch) && batch > 0 ? batch : 0,
            RequestedUtc = now,
            Rewards = known ? list.Items : null,
            RewardList = known ? list.Hash : string.Empty
        };
        foreach (var other in _openTurnIns.Where(t => t.QuestId != questId && t.AcceptsItemsAt(now)))
            ContestSharedRewards(turnIn, other);
        foreach (var (at, monsterKey) in _recentKills)
            if ((now - at).TotalSeconds <= DropAttributionWindowSeconds)
                ContestDropsLocked(turnIn, monsterKey);
        _openTurnIns.Add(turnIn);
    }

    private static void ContestSharedRewards(OpenTurnIn a, OpenTurnIn b)
    {
        if (a.Rewards == null || b.Rewards == null)
            return;
        foreach (var item in a.Rewards)
        {
            if (b.Rewards.Contains(item))
            {
                a.Contested.Add(item);
                b.Contested.Add(item);
            }
        }
    }

    private void ContestDropsLocked(OpenTurnIn turnIn, string monsterKey)
    {
        if (turnIn.Rewards != null && _knownDrops.TryGetValue(monsterKey, out var drops))
            turnIn.Contested.UnionWith(turnIn.Rewards.Where(drops.Contains));
    }

    /// <summary>A kill credited to this client: rewards the monster also drops can no longer be told from its drops.</summary>
    private void NoteKillForTurnInsLocked(string monsterKey, DateTime now)
    {
        _recentKills.RemoveAll(k => (now - k.At).TotalSeconds > DropAttributionWindowSeconds);
        _recentKills.Add((now, monsterKey));
        foreach (var turnIn in _openTurnIns)
            if (turnIn.AcceptsItemsAt(now))
                ContestDropsLocked(turnIn, monsterKey);
    }

    private void NotePickupRequestLocked()
    {
        foreach (var turnIn in _openTurnIns)
            turnIn.PickupRequested = true;
    }

    internal static readonly string[] RefusedItemWarnings = { "Already have a full stack", "Item already in your" };

    /// <summary>The server refused an item without naming it ("full stack", "already in your Bank"…).</summary>
    private void NoteRefusedItemWarningLocked(string text)
    {
        if (_openTurnIns.Count == 0 || !RefusedItemWarnings.Any(w => text.StartsWith(w, StringComparison.OrdinalIgnoreCase)))
            return;
        var now = PacketTimeUtc;
        var open = _openTurnIns.Where(t => t.AcceptsItemsAt(now)).ToList();
        if (open.Count == 0)
            return;
        // Millions of these answer pickups; only that one came during a turn-in is archived, not its text.
        Archive?.Add(now, PacketDirection.Inbound, "str:warning", _currentMapName, new JObject(), NamesToHideLocked());
        foreach (var turnIn in open)
        {
            if (turnIn.PickupRequested)
                turnIn.BlockedUnclear = true;
            else
                turnIn.Blocked = true;
        }
    }

    /// <summary>
    /// Records an item that just arrived as an offer of an open turn-in. False when no open turn-in can have given it.
    /// <paramref name="fromPacket"/> is false for Skua's own event, which repeats a packet: the item is then only claimed.
    /// </summary>
    private bool TryClaimQuestOfferLocked(int itemId, string itemName, int quantity, bool fromDrop, bool fromPacket = true)
    {
        if (_openTurnIns.Count == 0)
            return false;
        var now = PacketTimeUtc;
        CloseTurnInsLocked(now);
        var open = _openTurnIns.Where(t => t.AcceptsItemsAt(now)).ToList();
        var candidates = open.Where(t => t.Rewards?.Contains(itemId) == true).ToList();
        if (candidates.Count == 0)
        {
            // No list for the quest: the item may be its reward or a drop, so it is kept apart from both.
            if (open.FirstOrDefault(t => t.Rewards == null) is not { } unlisted)
                return false;
            if (fromPacket)
            {
                var stats = GetOrCreateQuest(unlisted.QuestId).RewardStats ??= new();
                BoundedCounts.Add(stats.ItemsWithoutList, itemId, 1, CapturedQuestRewardStats.MaxItems);
            }
            SessionQuestRewardsExcluded++;
            CountDropAttribution("drops:quest_reward_unlisted");
            return true;
        }

        if (!fromPacket)
            return true;
        // A picked-up drop can come back as "addItems": the same item announced by the other packet moments ago is no new offer.
        if (candidates.SelectMany(t => t.Offers).Any(o => o.ItemId == itemId && o.FromDrop != fromDrop && (now - o.At).TotalMilliseconds < 1500))
        {
            CountDropAttribution("drops:quest_reward_echo");
            return true;
        }
        var target = candidates.FirstOrDefault(t => t.Offers.All(o => o.ItemId != itemId)) ?? candidates[0];
        target.Offers.Add(new TurnInOffer(itemId, itemName, Math.Max(1, quantity), fromDrop, now));
        SessionQuestRewardsExcluded++;
        SessionQuestOffersRecorded++;
        CountDropAttribution("drops:quest_reward");
        return true;
    }

    /// <summary>
    /// "ccqr" { QuestID, bSuccess, msg, rewardObj }: the only place that counts a turn-in (Skua's event repeats it).
    /// "rewardObj" (verified keys typ, intExp, intGold, iRep, FactionID, iCP, intCoins) is the base reward times the batch.
    /// </summary>
    private void HandleQuestCompleteResponse(JObject dataObj)
    {
        var questId = ParseInt(dataObj["QuestID"]);
        if (questId <= 0)
            return;

        var now = PacketTimeUtc;
        CloseTurnInsLocked(now);
        var turnIn = _openTurnIns.FirstOrDefault(t => t.QuestId == questId && t.ConfirmedUtc == null);
        var quest = GetOrCreateQuest(questId);
        quest.LastSeenUtc = now;

        if (ParseInt(dataObj["bSuccess"], 1) == 0 || !ParseBool(dataObj["bSuccess"], true))
        {
            var reason = AnonymizeServerMessage(dataObj["msg"]?.ToString() ?? string.Empty, _selfUsername, _knownPlayerNames);
            BoundedCounts.Add((quest.RewardStats ??= new()).Failures, reason.Length > 0 ? reason : "none", 1, CapturedQuestRewardStats.MaxFailures);
            if (turnIn == null)
                return;
            _openTurnIns.Remove(turnIn);
            // Its items came from another turn-in of the quest still open; alone, they stay unexplained.
            var sibling = _openTurnIns.FirstOrDefault(t => t.QuestId == questId);
            foreach (var offer in turnIn.Offers)
            {
                if (sibling != null)
                    sibling.Offers.Add(offer);
                else
                    RecordUnattributedLocked(offer.ItemId, offer.Name, offer.Quantity, offer.FromDrop ? "dropItem" : "addItems", "failed_turnin");
            }
            return;
        }

        MarkQuestTurnIn(questId);
        _activeQuestIds.Remove(questId); // a completed quest leaves the active list (re-accepts send acceptQuest again)
        quest.TurnIns++;
        if (!string.IsNullOrWhiteSpace(_currentMapName))
            quest.MapsTurnedInOn.Add(_currentMapName);

        var batch = turnIn?.RequestedBatch ?? 0;
        var mismatch = false;
        if (dataObj["rewardObj"] is JObject reward)
        {
            if (_questBases.TryGetValue(questId, out var b))
            {
                var multiple = GameDatabaseMigrations.RewardMultiple(b.Gold, b.Exp, ParseInt(reward["intGold"]), ParseInt(reward["intExp"]));
                if (multiple is { } m)
                {
                    mismatch = batch > 0 && m != batch;
                    batch = m; // what the server paid, also when it is 0 = not a whole multiple
                }
            }
            RecordBaseRewardLocked(quest, reward, batch, now);
        }
        BoundedCounts.Add(quest.BatchMultiples ??= new(), batch, 1, CapturedQuest.MaxBatchMultiples);

        if (turnIn == null)
        {
            CountDropAttribution("turnins:request_not_seen"); // its rewards may have passed unseen: no reward statistics
            return;
        }
        turnIn.ConfirmedUtc = now;
        turnIn.Batch = batch;
        turnIn.BatchMismatch = mismatch;
        foreach (var other in _openTurnIns.Where(t => t != turnIn && t.QuestId == questId && t.ConfirmedUtc != null))
            other.Overlapping = turnIn.Overlapping = true;
    }

    private static void RecordBaseRewardLocked(CapturedQuest quest, JObject reward, int batch, DateTime now)
    {
        var r = quest.ObservedReward ??= new CapturedQuestReward { BatchUnknown = true };
        r.Samples++;
        int[] values =
        {
            ParseInt(reward["intExp"]), ParseInt(reward["intGold"]), ParseInt(reward["iRep"]), ParseInt(reward["iCP"]), ParseInt(reward["intCoins"])
        };
        var unknown = batch <= 0 || values.Any(v => v % batch != 0);
        if (unknown && !r.BatchUnknown)
            return; // never replace the values of one turn-in by a total of unknown size
        var divisor = unknown ? 1 : batch;
        quest.ObservedReward = new CapturedQuestReward
        {
            Samples = r.Samples,
            Exp = values[0] / divisor,
            Gold = values[1] / divisor,
            Rep = values[2] / divisor,
            ClassPoints = values[3] / divisor,
            Coins = values[4] / divisor,
            FactionID = ParseInt(reward["FactionID"]),
            BatchUnknown = unknown,
            LastSeenUtc = now
        };
        quest.ObservedReward.KeepReputationOf(r);
    }

    /// <summary>Commits the confirmed turn-ins whose reward window has passed and drops the requests never answered.</summary>
    private void CloseTurnInsLocked(DateTime now)
    {
        for (var i = 0; i < _openTurnIns.Count;)
        {
            var t = _openTurnIns[i];
            if (t.ConfirmedUtc is { } confirmed ? (now - confirmed).TotalMilliseconds > TurnInRewardWindowMs
                    : (now - t.RequestedUtc).TotalMilliseconds > TurnInAnswerWindowMs)
                CommitTurnInLocked(t);
            else
                i++;
        }
    }

    /// <summary>Commits every open turn-in (the client closes: no more packets will come). Called before the last flush.</summary>
    public void CloseSession()
    {
        lock (_sync)
        {
            foreach (var turnIn in _openTurnIns.ToList())
                CommitTurnInLocked(turnIn);
            EndFightLocked("closed");
        }
    }

    private void CommitTurnInLocked(OpenTurnIn t)
    {
        _openTurnIns.Remove(t);
        if (t.ConfirmedUtc is not { } confirmed)
        {
            CountDropAttribution("turnins:no_answer");
            foreach (var offer in t.Offers)
                RecordUnattributedLocked(offer.ItemId, offer.Name, offer.Quantity, offer.FromDrop ? "dropItem" : "addItems", "unanswered_turnin");
            return;
        }
        if (t.Rewards is { Count: 0 })
            return; // the quest rewards no item: the turn-in count says it all

        var stats = GetOrCreateQuest(t.QuestId).RewardStats ??= new();
        if (stats.Group(t.Batch, t.ChosenItem, t.RewardList) is not { } group)
            return;
        group.TurnIns++;
        if (t.Overlapping) group.Overlapping++;
        if (t.Blocked) group.Blocked++;
        if (t.BlockedUnclear) group.BlockedUnclear++;
        if (t.BatchMismatch) group.BatchMismatch++;
        foreach (var itemId in t.Contested)
            if (group.Item(itemId, null) is { } contested)
                contested.ContestedTurnIns++;

        var distinct = 0;
        foreach (var offers in t.Offers.GroupBy(o => o.ItemId))
        {
            distinct++;
            if (group.Item(offers.Key, offers.First().Name) is not { } item)
                continue;
            if (t.Contested.Contains(offers.Key))
            {
                item.ContestedOffers += offers.Count();
                continue;
            }
            item.TurnIns++;
            foreach (var o in offers)
            {
                item.Offers++;
                item.Quantity += o.Quantity;
                BoundedCounts.Add(item.Quantities, o.Quantity, 1, CapturedOfferedItem.MaxQuantities);
                if (o.FromDrop) item.ByDropItem++;
                else item.ByAddItems++;
                var delay = (o.At - confirmed).TotalMilliseconds;
                BoundedCounts.Add(group.Arrival, $"{(o.FromDrop ? "dropItem" : "addItems")}:{(delay < 0 ? "before" : "after")}:{DelayBucket(Math.Abs(delay))}",
                    1, CapturedTurnInGroup.MaxArrivalKeys);
            }
        }

        // An unlisted quest's items are not offers here, so its turn-ins say nothing about the number of items.
        if (t.Overlapping || t.Contested.Count > 0 || t.Rewards == null)
            return;
        distinct = Math.Min(distinct, CapturedTurnInGroup.MaxDistinctBin);
        if (t.Blocked || t.BlockedUnclear)
        {
            BoundedCounts.Add(group.DistinctItemsWithWarnings, distinct, 1, CapturedTurnInGroup.MaxDistinctBin + 1);
            return;
        }
        group.Isolated++;
        BoundedCounts.Add(group.DistinctItems, distinct, 1, CapturedTurnInGroup.MaxDistinctBin + 1);
    }
}
