using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Storage;

/// <summary>
/// Offline quest knowledge used by the v1 → v2 migration (from Skua's QuestData.json and the captured quests):
/// which items are quest rewards and which quests require each item.
/// </summary>
public sealed class QuestCatalogHints
{
    public HashSet<int> RewardItemIds { get; } = new();

    /// <summary>Item ID -> quests that require it (same information as the item's server-side "sReqQuests").</summary>
    public Dictionary<int, HashSet<int>> RequiredByQuests { get; } = new();

    public void AddRequirement(int itemId, int questId)
    {
        if (itemId <= 0 || questId <= 0)
            return;
        if (!RequiredByQuests.TryGetValue(itemId, out var set))
            RequiredByQuests[itemId] = set = new HashSet<int>();
        set.Add(questId);
    }

    /// <summary>Reads Rewards/SimpleRewards/Requirements item IDs from Skua's QuestData.json (missing file = empty hints).</summary>
    public static QuestCatalogHints FromQuestDataFile(string? path)
    {
        var hints = new QuestCatalogHints();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return hints;

        try
        {
            using var reader = new JsonTextReader(new StreamReader(path));
            if (JToken.ReadFrom(reader) is not JArray quests)
                return hints;

            foreach (var quest in quests.OfType<JObject>())
            {
                var questId = quest.Value<int?>("ID") ?? 0;
                foreach (var key in new[] { "Rewards", "SimpleRewards" })
                    if (quest[key] is JArray rewards)
                        foreach (var r in rewards.OfType<JObject>())
                            if ((r.Value<int?>("ItemID") ?? r.Value<int?>("ID") ?? 0) is > 0 and var id)
                                hints.RewardItemIds.Add(id);

                if (quest["Requirements"] is JArray reqs)
                    foreach (var r in reqs.OfType<JObject>())
                        hints.AddRequirement(r.Value<int?>("ItemID") ?? r.Value<int?>("ID") ?? 0, questId);
            }
        }
        catch
        {
            // A corrupt/unreadable QuestData.json only means less precise migration hints.
        }
        return hints;
    }
}

public static class GameDatabaseMigrations
{
    /// <summary>Runs every pending migration in order (v1 → v2 → … → current). Returns the log lines added.</summary>
    public static List<string> MigrateToCurrent(GameDatabase db, QuestCatalogHints? externalHints)
    {
        var lines = new List<string>();
        if (db.SchemaVersion < 2)
            lines.Add(MigrateToV2(db, externalHints));
        if (db.SchemaVersion < 3)
            lines.Add(MigrateToV3(db));
        if (db.SchemaVersion < 4)
            lines.Add(MigrateToV4(db));
        if (db.SchemaVersion < 5)
            lines.Add(MigrateToV5(db));
        if (db.SchemaVersion < 6)
            lines.Add(MigrateToV6(db));
        if (db.SchemaVersion < 7)
            lines.Add(MigrateToV7(db));
        if (db.SchemaVersion < 8)
            lines.Add(MigrateToV8(db));
        if (db.SchemaVersion < 9)
            lines.Add(MigrateToV9(db));
        if (db.SchemaVersion < 10)
            lines.Add(MigrateToV10(db));
        if (db.SchemaVersion < 11)
            lines.Add(MigrateToV11(db));
        if (db.SchemaVersion < 12)
            lines.Add(MigrateToV12(db));
        return lines;
    }

    /// <summary>
    /// v11 → v12. Deletes nothing, changes no value and infers nothing: the solo members
    /// (<see cref="CapturedMonster.SoloRespawn"/>, <see cref="CapturedMonster.SoloCombat"/>…) start empty, because older totals
    /// mix solo and group play and cannot be split.
    /// </summary>
    public static string MigrateToV12(GameDatabase db)
    {
        if (db.SchemaVersion >= 12)
            return "already v12";
        db.SchemaVersion = 12;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v11->v12: no records changed; solo respawn and solo monster combat start empty (older data mixes solo and group play).";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// v10 → v11. Deletes nothing, changes no value and infers nothing: the class sampler profiles
    /// (<see cref="CapturedClassProfile.SamplerByPhase"/>) and the third-party monster auras are new members that start empty.
    /// Data kept in v10 is "unknown": it is never taken as sampler data, not even the test-map rooms of the sampler's maps
    /// (normal play in the same cells with the same weapon shares their keys).
    /// </summary>
    public static string MigrateToV11(GameDatabase db)
    {
        if (db.SchemaVersion >= 11)
            return "already v11";
        db.SchemaVersion = 11;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v10->v11: no records changed; class sampler profiles and third-party monster auras start empty (older data is not sampler data).";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// v9 → v10. Deletes nothing and changes no value: the censored mana / HP counters, the implicit-unchanged counter and the
    /// new per-skill, per-aura and window records are new members that start empty (a missing member loads as its default,
    /// so there is nothing to initialize beyond the version). Data kept in v9 never held the intervals that ended at the pool
    /// maximum, so they cannot be rebuilt; they accumulate from the first v10 collector on.
    /// </summary>
    public static string MigrateToV10(GameDatabase db)
    {
        if (db.SchemaVersion >= 10)
            return "already v10";
        db.SchemaVersion = 10;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v9->v10: no records changed; censored (at-maximum) intervals, implicit zero-mana casts and the new pairing records start empty.";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>v8 → v9. Changes no game data: <see cref="GameDatabase.MergedDeltas"/> is new and starts empty.</summary>
    public static string MigrateToV9(GameDatabase db)
    {
        if (db.SchemaVersion >= 9)
            return "already v9";
        db.SchemaVersion = 9;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v8->v9: no records changed; the file now lists the client save files it holds.";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// v7 → v8. Deletes nothing. Four things change:
    /// <list type="bullet">
    /// <item>turn-ins: <see cref="CapturedQuest.TurnIns"/> starts at the reward samples (one per successful "ccqr"); the old
    /// AcceptedCount and TurnInCount, which counted most events twice, stay frozen as they are.</item>
    /// <item>batch values: a base reward whose gold and XP are the same whole multiple (2 or more) of the quest's own gold and
    /// XP is divided by it, and the multiple goes to <see cref="CapturedQuest.BatchMultiples"/> (so the old value can be
    /// rebuilt). With one of the two at 0 on both sides, the other one decides.</item>
    /// <item>level 100: an injected "levelUp" (CoreBots, army scripts) made older collectors believe the character was level
    /// 100. Data filed under that level is marked <c>LevelUnverified</c>, except stat rows whose innate stats are exactly
    /// those of level 100.</item>
    /// <item>everything else is new and starts empty.</item>
    /// </list>
    /// </summary>
    public static string MigrateToV8(GameDatabase db)
    {
        if (db.SchemaVersion >= 8)
            return "already v8";

        int turnInQuests = 0, batchFixed = 0;
        foreach (var quest in db.Quests.Values)
        {
            if (quest.ObservedReward is not { Samples: > 0 } reward)
                continue;
            quest.TurnIns = quest.TurnInsBeforeV8 = reward.Samples;
            turnInQuests++;
            if (RewardMultiple(quest.Gold, quest.XP, reward.Gold, reward.Exp) is not (>= 2 and var multiple))
                continue;
            reward.Exp /= multiple;
            reward.Gold /= multiple;
            if (reward.Rep % multiple == 0 && reward.ClassPoints % multiple == 0 && reward.Coins % multiple == 0)
            {
                reward.Rep /= multiple;
                reward.ClassPoints /= multiple;
                reward.Coins /= multiple;
            }
            else
            {
                reward.BatchUnknown = true;
            }
            (quest.BatchMultiples ??= new())[multiple] = 1;
            batchFixed++;
        }

        int confirmed = 0, flagged = 0;
        foreach (var cls in db.Classes.Values)
        {
            foreach (var row in (cls.StatsByProfile ?? new()).Where(p => p.Key.StartsWith("100|", StringComparison.Ordinal)).Select(p => p.Value)
                         .Concat((cls.StatsByLevel ?? new()).Where(p => p.Key == 100).Select(p => p.Value)))
            {
                if (row == null)
                    continue;
                if (ClassCategories.Matching(row.BaseStats, 100).Count > 0)
                {
                    confirmed++;
                    continue;
                }
                row.LevelUnverified = true;
                flagged++;
            }
            foreach (var (key, stats) in cls.CombatByProfile ?? new())
                if (stats != null && key.StartsWith("L91-100|", StringComparison.Ordinal))
                    (stats.LevelUnverified, flagged) = (true, flagged + 1);
            foreach (var (key, stats) in cls.SkillCombatByProfile ?? new())
                if (stats != null && key.StartsWith("100|", StringComparison.Ordinal))
                    (stats.LevelUnverified, flagged) = (true, flagged + 1);
            foreach (var (key, stats) in cls.ManaByProfile ?? new())
                if (stats != null && key.StartsWith("L91-100|", StringComparison.Ordinal))
                    (stats.LevelUnverified, flagged) = (true, flagged + 1);
        }
        foreach (var monster in db.Monsters.Values)
        {
            if (monster.KillRewards is not { } rewards)
                continue;
            if (rewards.CpByPlayerLevel?.GetValueOrDefault(100) is { } atCap)
                (atCap.LevelUnverified, flagged) = (true, flagged + 1);
            // Key "rank|gap" with gap = player level - monster level: at the false level 100 the gap is 100 - monster level.
            var falseGap = "|" + (100 - monster.Level).ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var (key, stat) in rewards.CpByRankAndLevelGap ?? new())
                if (stat != null && monster.Level > 0 && key.EndsWith(falseGap, StringComparison.Ordinal))
                    (stat.LevelUnverified, flagged) = (true, flagged + 1);
        }

        db.SchemaVersion = 8;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v7->v8: no records removed. Turn-ins of {turnInQuests} quest(s) restarted " +
                      "from their reward samples (the old accepted/turn-in counters counted most events twice and stay frozen); " +
                      $"{batchFixed} base reward(s) that held a batch total divided into one turn-in; {flagged} bucket(s) at level 100 marked " +
                      $"LevelUnverified (an injected levelUp could fake that level), {confirmed} stat row(s) confirmed by their innate stats. " +
                      "ItemStats of older rows may hold rounded values. New: what each turn-in offered (drops and AutoAdd items, taken or not), " +
                      "batch multiples, ambiguous kills and unexplained items with their context (outside the rates), the remaining " +
                      "quest/item/drop fields, enhancement and proc definitions, purchases, pickups, wheel, alchemy and boost results.";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// How many times the quest's own gold and XP a "ccqr" reward holds: null when the quest has neither (nothing to compare),
    /// 0 when the reward is no whole multiple or gold and XP disagree.
    /// </summary>
    public static int? RewardMultiple(int baseGold, int baseExp, int gold, int exp)
    {
        static int? One(int value, int baseValue)
        {
            if (baseValue <= 0)
                return value == 0 ? null : 0; // something came out of nothing: the base is not this quest's
            return value > 0 && value % baseValue == 0 ? value / baseValue : 0;
        }
        var byGold = One(gold, baseGold);
        var byExp = One(exp, baseExp);
        return byGold is { } g && byExp is { } x ? (g == x ? g : 0) : byGold ?? byExp;
    }

    /// <summary>Least single-category rows a class needs before its majority category may judge the other rows.</summary>
    public const int MinRowsForCategoryMajority = 5;

    /// <summary>Share of the single-category rows the majority category needs (the rest are the class-sync rows).</summary>
    public const double CategoryMajorityShare = 0.8;

    /// <summary>
    /// v6 → v7 (collector 1.9). New fields start empty (class category, gate counters, own-aura timeline and splits, crit by
    /// chance, interval histograms, fights and 10-s windows, DoT attribution, HP-relative tuples, unfloored respawn
    /// histogram, drops by group size and per-kill receipt). Two kinds of provably wrong values go:
    /// <list type="bullet">
    /// <item>skill ranges of 20000: Skua's <c>infiniteRange()</c>, never a game value (no sAct sample has it); set to 0 =
    /// unknown (a later sAct packet fills them).</item>
    /// <item>stat snapshots written under the wrong class: innate stats depend only on class category and level, so
    /// within one class every row must fit one category. When at least <see cref="MinRowsForCategoryMajority"/> rows fit
    /// exactly one category and one category holds <see cref="CategoryMajorityShare"/> of them, the rows that fit exactly
    /// one other category are removed (research 2026-12-11: 124 such rows in 27 classes). Rows fitting no or several
    /// categories are kept.</item>
    /// </list>
    /// </summary>
    public static string MigrateToV7(GameDatabase db)
    {
        if (db.SchemaVersion >= 7)
            return "already v7";

        int rangesCleared = 0, rowsRemoved = 0, classesChecked = 0;
        foreach (var cls in db.Classes.Values)
        {
            foreach (var skill in cls.Skills ?? new List<CapturedClassSkill>())
            {
                if (skill != null && skill.Range == CapturedClassSkill.SkuaInfiniteRange)
                {
                    skill.Range = 0;
                    rangesCleared++;
                }
            }

            static string? Single(CapturedLevelStatSnapshot s)
            {
                var fits = ClassCategories.Matching(s.BaseStats, s.Level);
                return fits.Count == 1 ? fits[0] : null;
            }
            var rows = (cls.StatsByProfile?.Values ?? Enumerable.Empty<CapturedLevelStatSnapshot>())
                .Concat(cls.StatsByLevel?.Values ?? Enumerable.Empty<CapturedLevelStatSnapshot>())
                .Where(s => s != null)
                .Select(Single)
                .Where(c => c != null)
                .ToList();
            if (rows.Count < MinRowsForCategoryMajority)
                continue;
            var top = rows.GroupBy(c => c!).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First();
            if (top.Count() < rows.Count * CategoryMajorityShare)
                continue;
            classesChecked++;
            var majority = top.Key;
            bool Wrong(CapturedLevelStatSnapshot s) => s != null && Single(s) is { } c && c != majority;
            foreach (var key in cls.StatsByProfile?.Where(p => Wrong(p.Value)).Select(p => p.Key).ToList() ?? new())
            {
                cls.StatsByProfile!.Remove(key);
                rowsRemoved++;
            }
            foreach (var level in cls.StatsByLevel?.Where(p => Wrong(p.Value)).Select(p => p.Key).ToList() ?? new())
            {
                cls.StatsByLevel!.Remove(level);
                rowsRemoved++;
            }
        }

        db.SchemaVersion = 7;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v6->v7: cleared {rangesCleared} skill range(s) of 20000 (Skua's infiniteRange, " +
                      $"now 0 = unknown); removed {rowsRemoved} stat snapshot(s) whose innate stats fit another class category than " +
                      $"the class's majority ({classesChecked} class(es) with a clear majority). New: class category (updateClass), " +
                      "stat snapshot gate (full stu after a gear change) and class-sync guard, own-aura timeline and per-aura mana/crit splits, " +
                      "crit by crit chance, interval histograms by target/haste change, fights and damage per 10 s, DoT ticks by aura, " +
                      "raw HP-relative mana tuples, unfloored respawn histogram, credited kills/drops by group size and per-kill receipt.";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// v5 → v6. Deletes nothing and changes no counter: the per-actRef skill buckets, DoT/HoT tick buckets and the sAct
    /// keys (ref, dsrc, tgt, fx, forceResult) start empty. The v5 class combat counters stay as they are; they count the
    /// player's DoT ticks on monsters as hits, which cannot be separated afterwards.
    /// </summary>
    public static string MigrateToV6(GameDatabase db)
    {
        if (db.SchemaVersion >= 6)
            return "already v6";

        foreach (var cls in db.Classes.Values)
        {
            cls.SkillCombat ??= new CapturedSkillCombat();
            cls.SkillCombatByProfile ??= new Dictionary<string, CapturedSkillCombat>(StringComparer.Ordinal);
        }

        db.SchemaVersion = 6;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v5->v6: no records removed. New: per-skill (actRef) combat " +
                      "buckets per class and per exact level/rank/gear (uses, hits, crits, misses, dodges, damage/heal sums and max, " +
                      "time between uses, per-hit samples; profile buckets also keyed by the equipped weapon ItemID with its iRng/iDPS/iLvl/iRty/sType), item iRng/iDPS/iLvl/iRty in the item catalog, DoT/HoT tick buckets, and the sAct keys ref/dsrc/tgt/fx/forceResult on skills. " +
                      "The v5 class combat counters are kept; they include DoT ticks as hits.";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// v4 → v5. Stat snapshots gain the rest of the "stu" packet (hit chance, the damage/heal/mana modifiers, base stats,
    /// per-piece stats, weapon DPS), empty in old snapshots. The only records deleted are provably wrong snapshots: a
    /// partial stu packet (the server sends only the keys that changed) that carried AP or SP was recorded as if every
    /// stat it lacked were 0, so those snapshots have three or more of the six primary stats at exactly 0, which no real
    /// character has.
    /// </summary>
    public static string MigrateToV5(GameDatabase db)
    {
        if (db.SchemaVersion >= 5)
            return "already v5";

        static bool PartialPacket(CapturedLevelStatSnapshot s) =>
            new[] { s.Strength, s.Intellect, s.Endurance, s.Dexterity, s.Wisdom, s.Luck }.Count(v => v == 0) >= 3;

        int removed = 0;
        foreach (var cls in db.Classes.Values)
        {
            foreach (var level in cls.StatsByLevel?.Where(p => PartialPacket(p.Value)).Select(p => p.Key).ToList() ?? new())
            {
                cls.StatsByLevel!.Remove(level);
                removed++;
            }
            foreach (var key in cls.StatsByProfile?.Where(p => PartialPacket(p.Value)).Select(p => p.Key).ToList() ?? new())
            {
                cls.StatsByProfile!.Remove(key);
                removed++;
            }
        }

        db.SchemaVersion = 5;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v4->v5: removed {removed} stat snapshot(s) recorded from partial stu " +
                      "packets (3+ primary stats at 0). New: hit chance, stu modifiers, base stats, per-piece stats and weapon DPS in stat snapshots; room caps per map (RoomCaps, from Army Farmer Joe's ArmyMapCaps.txt).";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// v3 → v4. Deletes nothing and changes no counter. The v1–v3 kill/drop counters become frozen legacy data (they
    /// count deaths caused by other players and may credit a drop to the other monster of the cell, which cannot be
    /// separated afterwards); credited-kill counters start empty and replace them per drop as they grow. Each drop's
    /// <see cref="CapturedDropStat.RateSource"/> is computed ("legacy" for every measured rate at this point).
    /// </summary>
    public static string MigrateToV4(GameDatabase db)
    {
        if (db.SchemaVersion >= 4)
            return "already v4";

        foreach (var monster in db.Monsters.Values)
            DropRates.Recompute(monster);

        db.SchemaVersion = 4;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v3->v4: no records removed; existing kill/drop counts kept " +
                      "as legacy (they include other players' kills and drops credited to the last monster that died in the room). " +
                      "New: credited kills (addGoldExp) and unambiguous drop attribution; each drop's rate source is chosen per drop.";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// v2 → v3. Deletes nothing. New fields (kill rewards, respawn, quest-set kills, peak players) start empty. The
    /// per-quest legacy kill counts are frozen and quest-gated rates are recomputed with the maximum of them instead of
    /// the sum (the sum counted a kill once per active required quest). The never-populated room cap fields
    /// (MaxPlayers*) are dropped by the new model.
    /// </summary>
    public static string MigrateToV3(GameDatabase db)
    {
        if (db.SchemaVersion >= 3)
            return "already v3";

        int recomputed = 0;
        foreach (var monster in db.Monsters.Values)
        {
            if (monster.KillsWhileQuestActive.Count == 0)
                continue;
            DropRates.Recompute(monster);
            recomputed++;
        }

        db.SchemaVersion = 3;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v2->v3: no records removed; recomputed quest-gated rates of " +
                      $"{recomputed} monster(s) with legacy per-quest kill counts (max instead of sum, which double-counted " +
                      "kills made with several required quests active). New: kill rewards, respawn times, quest-set kills, peak players.";
        db.MigrationLog.Add(summary);
        return summary;
    }

    /// <summary>
    /// Migrates a v1 database to v2 in place. The only records deleted are provably wrong ones: drops with more drop
    /// events than the monster has kills (impossible; caused by the old "first monster in the cell" fallback).
    /// <para>
    /// Quest-reward contamination in other v1 drops cannot be separated reliably — many quest rewards are also real
    /// drops (e.g. Shurpu Blaze Token from Xan, ~78 %) — so those records are kept; new captures no longer credit
    /// turn-in rewards to monsters.
    /// </para>
    /// <para>
    /// Temporary items required by a quest become quest-gated with an "unverified" rate until measured with the quest
    /// active (the old all-kills rate was diluted, e.g. 0.04 %). This mirrors the server: live samples showed that
    /// "sReqQuests" is set for temporary quest-required items and empty for permanent ones (Treasure Chest, Chaos War
    /// Medal), so permanent items keep their all-kills rate. Returns a one-line summary that is also logged.
    /// </para>
    /// </summary>
    public static string MigrateToV2(GameDatabase db, QuestCatalogHints? externalHints)
    {
        if (db.SchemaVersion >= 2)
            return "already v2";

        var hints = externalHints ?? new QuestCatalogHints();
        foreach (var quest in db.Quests.Values)
            foreach (var req in quest.Requirements)
                hints.AddRequirement(req.ItemID, quest.ID);

        bool IsTemp(int itemId, CapturedDropStat drop) =>
            drop.Temp || (db.Items.TryGetValue(itemId, out var item) && item.Temp);

        int impossibleRemoved = 0, gatedMarked = 0;
        foreach (var monster in db.Monsters.Values)
        {
            foreach (var (itemId, drop) in monster.Drops.ToList())
            {
                if (drop.DropEvents > monster.KillCount)
                {
                    monster.Drops.Remove(itemId);
                    impossibleRemoved++;
                    continue;
                }

                if (hints.RequiredByQuests.TryGetValue(itemId, out var requiredBy) && IsTemp(itemId, drop))
                {
                    drop.QuestGated = true;
                    drop.RequiredQuestIds.UnionWith(requiredBy);
                    gatedMarked++;
                }
            }
            DropRates.Recompute(monster);
        }

        foreach (var (itemId, requiredBy) in hints.RequiredByQuests)
            if (db.Items.TryGetValue(itemId, out var item) && item.Temp)
                item.RequiredByQuestIds.UnionWith(requiredBy);

        db.SchemaVersion = 2;
        var summary = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z v1->v2: removed {impossibleRemoved} impossible drop record(s) " +
                      $"(more drops than kills); marked {gatedMarked} temporary quest-required drop(s) as quest-gated " +
                      "(rate unverified until measured with the quest active). Other quest-reward contamination was kept (not separable).";
        db.MigrationLog.Add(summary);
        return summary;
    }
}
