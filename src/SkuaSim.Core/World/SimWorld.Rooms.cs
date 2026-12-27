using Newtonsoft.Json.Linq;
using Skua.Core.Models.Players;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>
/// The character in a room he may share with other accounts of the run (<see cref="SimRoom"/>; facts in docs/ROOM_RULES.md): who gets hit, who
/// gets the kill, who is there. An account changes the room while it has the turn, and tells the others by events in their own queues.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The room the character is in; null before the first join and after a logout that left others behind.</summary>
    internal SimRoom? Room { get; private set; }

    internal int Account => _ctx.Account;
    internal long NowMs => Now;

    /// <summary>The other players' clients show the character in this room.</summary>
    internal bool Listed { get; private set; }

    /// <summary>The account's script has ended: the character stands where he was and does nothing.</summary>
    internal bool Ended { get; private set; }

    internal void ScheduleOwn(long dueMs, string name, Action run, long key) => _ctx.Clock.Scheduler.Schedule(Math.Max(Now, dueMs), name, run, key);

    /// <summary>
    /// Something another account did, for this one to take in now. It runs on this account's own turn: its lock may be held by a script's event
    /// handler that sleeps, so nobody else may ever wait for it.
    /// </summary>
    internal void Post(string name, Action run, long key = 0)
    {
        if (!Ended)
            ScheduleOwn(Now, name, run, key);
    }

    // ---------------------------------------------------------------- coming and going

    /// <summary>
    /// The most players a room of the map holds: the limit Army Farmer Joe learned, but never less than the most players seen in one
    /// (three learned limits are too low). Without a learned limit nobody is refused.
    /// </summary>
    internal int RoomLimit(string map)
    {
        var peak = _ctx.Catalog.Captured.Maps.TryGetValue(map, out var data) ? data.PeakPlayersObserved : 0;
        if (_ctx.Catalog.Captured.RoomCaps.TryGetValue(map, out var cap) && cap.Cap > 0)
            return Math.Max(cap.Cap, peak);
        _ctx.Rooms.Assume("limit:" + map.ToLowerInvariant(), $"How many players a room of /{map} holds is unknown{(peak > 0 ? $" (up to {peak} were seen)" : "")}: nobody was refused.");
        return int.MaxValue;
    }

    /// <summary>Why the server does not let the character into the room itself; null = it does.</summary>
    private string? RoomRefusal(string map, int? number)
    {
        if (!_ctx.Rooms.Several)
            return null;
        if (Room is { Shared: true } here && Eq(here.Map.Name, map) && (number == here.Number || number == null && here.Open) && here.Listed.Any(p => p != this))
            return ServerMessageTexts.JoinSameRoom;
        return _ctx.Rooms.Full(this, map, number) ? ServerMessageTexts.JoinRoomFull : null;
    }

    private void MoveToRoom(string map, int? number)
    {
        var drawn = number ?? _ctx.RoomRng.Next(1, 30_000);
        AnnounceLeaving();
        var built = false;
        Room = _ctx.Rooms.Move(this, map, number, drawn, () =>
        {
            built = true;
            return BuildMap(map);
        });
        Map = Room.Map;
        RoomNumber = Room.Number;
        if (!built && Map.Synthesized)
            NoteSynthesizedMap(map);
    }

    /// <summary>The character stands in his cell: the others see him.</summary>
    private void AnnounceEntering()
    {
        Listed = true;
        if (Room is not { } room)
            return;
        _ctx.Rooms.Count(room);
        if (!room.Shared)
            return;
        // As the server tells it: the keys of the newcomer's "uotls" in packet_schemas.json.
        var packet = new JObject
        {
            ["cmd"] = "uotls", ["unm"] = Username, ["o"] = new JObject
            {
                ["strUsername"] = Username, ["uoName"] = Username.ToLowerInvariant(), ["entType"] = "p", ["entID"] = Account, ["strFrame"] = Cell, ["strPad"] = Pad,
                ["intLevel"] = Level, ["intState"] = State, ["intHP"] = Health, ["intHPMax"] = MaxHealth, ["intMP"] = CurrentManaShown, ["intMPMax"] = 100
            }
        };
        foreach (var other in room.Others(this))
            other.Post("room:enter", () => other.SendServerJson((JObject)packet.DeepClone(), messageForReport: null));
    }

    private int CurrentManaShown => ManaModelled ? (int)CurrentMana() : 100;

    private void AnnounceLeaving()
    {
        if (!Listed)
            return;
        _ctx.Rooms.Book(Now);
        Listed = false;
        if (Room is not { Shared: true } room)
            return;
        var (id, name) = (Account, Username);
        foreach (var other in room.Others(this))
            other.Post("room:exit", () => other._ctx.RaiseEvent("ExtensionPacketReceived",
                new JObject { ["params"] = new JObject { ["type"] = "str", ["dataObj"] = new JArray("exitArea", "-1", id, name) } }));
    }

    /// <summary>A logout: his room goes on without him when others are in it.</summary>
    private void LeaveRoomOffline()
    {
        AnnounceLeaving();
        if (Room == null || !Room.Others(this).Any())
            return;
        _ctx.Rooms.Leave(this);
        Room = null;
    }

    /// <summary>The account's run is over and its report is made. Its character stays in the list, but no longer fights or holds the room's events.</summary>
    internal void EndInRoom()
    {
        _ctx.Rooms.Book(Now);
        Ended = true;
        if (Room is not { } room)
            return;
        if (room.Others(this).Any())
            _ctx.Rooms.Assume("ended", "A character whose script has ended stays in his room, out of combat.");
        foreach (var monster in room.Map.Monsters.Where(m => m.Fighters.Contains(this)))
            if (monster.DropFighter(this))
                monster.StartOver();
            else
                monster.ClearEffectsOf(Account);
        room.HandOver(this);
    }

    /// <summary>The players the client lists in the map, himself included, as Skua's Map gives them.</summary>
    public List<PlayerInfo> PlayersHere()
    {
        if (!LoggedIn)
            return [];
        return Room is { Shared: true } room ? [.. room.Listed.Select(p => p.SelfInfo(p == this))] : [SelfInfo()];
    }

    // ---------------------------------------------------------------- whom a monster hits

    /// <summary>The aura that makes a monster attack only its caster (King's Echo, Scroll of Enrage).</summary>
    private const string TauntAura = "Focus";

    /// <summary>
    /// The targets of a monster's next attack: the caster of a taunt on it, else every fighter for an area attack, the lowest HP first, else one of
    /// them at random, each time anew. With one fighter nothing is rolled.
    /// </summary>
    internal List<SimWorld> ChooseTargets(SimMonster monster)
    {
        var fighters = monster.Fighters;
        if (fighters.Count < 2 || Room is not { } room)
            return [.. fighters];
        if (monster.Auras.Active(Now).Where(a => Eq(a.Name, TauntAura)).OrderByDescending(a => a.AppliedMs).FirstOrDefault() is { } taunt &&
            fighters.Find(f => f.Account == taunt.Caster) is { } taunter)
            return [taunter];

        var rng = room.MonsterRng(_ctx);
        var area = AreaAttackShare(monster);
        if (area >= 1 || area > 0 && rng.NextDouble() < area)
        {
            if (fighters.Count > 3)
                _ctx.Rooms.Assume("area-limit", "An area attack of a monster hits every fighter: seen with up to 3, a limit for more is unknown.");
            return [.. fighters.OrderBy(f => f.Health).ThenBy(f => f.Account)];
        }
        if (area == 0)
            _ctx.Rooms.Assume("single-target", "The collected data does not tell which monsters have area attacks: every attack hits one fighter, unless the scenario names the monster in world.areaAttackMonsters.");
        if (fighters.Count > 3)
            _ctx.Rooms.Assume("random-target", "A monster picks one of its fighters at random for each attack: proven for 2 and 3 fighters, likely for more.");
        return [fighters[Math.Min(fighters.Count - 1, (int)(rng.NextDouble() * fighters.Count))]];
    }

    /// <summary>How many of the monster's attacks hit everybody: by the scenario, else the share of its captured attacks that hit several players.</summary>
    private double AreaAttackShare(SimMonster monster)
    {
        if (Rules.AreaAttackMonsters.Any(n => Eq(n, monster.Name)))
            return 1;
        if (monster.Data?.Key is not { } key || _ctx.Catalog.Captured.CombatWorld?.Monsters.GetValueOrDefault(key)?.TargetsPerSwing.Counts is not { Count: > 0 } swings)
            return 0;
        var several = swings.Where(s => int.TryParse(s.Key, out var targets) && targets > 1).Sum(s => s.Value);
        return several == 0 ? 0 : (double)several / swings.Values.Sum();
    }

    /// <summary>A monster's attack that the room chose this character for.</summary>
    private void TakeMonsterAttack(SimMonster monster, int avgDamage)
    {
        if (_ctx.Scenario.Player.Invulnerable)
            return;
        var debuffs = OthersDebuffs(monster);
        ApplyMonsterRetaliationDamage(monster, debuffs is { } d ? (int)Math.Round(avgDamage * d.OutFactor) : avgDamage,
            debuffs is { Hit: < 0 and var hit } ? Math.Min(1, MonsterMissChance(monster) - hit / 100) : MonsterMissChance(monster));
        if (Health <= 0)
            OnPlayerDeath(monster);
    }

    private void TakePostedAttack(SimMonster monster)
    {
        lock (Sync)
            if (Alive && monster.Alive && monster.Fighters.Contains(this))
                TakeMonsterAttack(monster, MonsterAttackProfile(monster).AvgDamage);
    }

    // ---------------------------------------------------------------- kills and respawns

    /// <summary>
    /// The monster is dead: everybody who fought it gets the kill, whatever his damage. The others take it in on their own turn, at the same
    /// moment. Returns the rolls they share.
    /// </summary>
    private KillLuck ShareKill(SimMonster monster)
    {
        var room = Room;
        if (room is not { Shared: true })
            return new KillLuck(_ctx.DropRng, shared: false, KillStats());
        var others = monster.Fighters.Where(f => f != this).ToList();
        var luck = new KillLuck(room.DropRng(_ctx), others.Count > 0, KillStats());
        foreach (var other in others)
        {
            monster.DropFighter(other);
            other.Post("room:kill", () => other.TakeKill(monster, luck));
        }
        if (room.Listed.Any(p => p != this && !p.Ended && !others.Contains(p) && Eq(p.Cell, monster.Cell)))
            _ctx.Rooms.Assume("bystander", "A character who is in the cell of a fight but did not hit the monster is not attacked and gets nothing for the kill.");
        if (Eq(MapName, "lightguardwar"))
            _ctx.Rooms.Assume("lightguardwar", "In /lightguardwar the server rolls the drops for each player. The simulator rolls them once per kill for the room, as everywhere else.");
        return luck;

        RoomStats? KillStats()
        {
            if (room == null || _ctx.Rooms.StatsOf(room) is not { } stats)
                return null;
            stats.Kills++;
            return stats;
        }
    }

    private void TakeKill(SimMonster monster, KillLuck luck)
    {
        lock (Sync)
        {
            EndAttackOn(monster);
            CreditKill(monster, luck);
        }
    }

    private void ScheduleRespawn(SimMonster monster, long respawnMs) => Room?.Schedule(Now + respawnMs, "respawn:" + monster.Name, host => host.Respawn(monster));

    /// <summary>On the room's host.</summary>
    private void Respawn(SimMonster monster)
    {
        lock (Sync)
        {
            monster.HP = monster.MaxHP;
            NoteRespawn(monster);
            if (Room is { Shared: true } room)
                foreach (var other in room.Others(this))
                    other.Post("room:respawn", () =>
                    {
                        lock (other.Sync)
                            other.NoteRespawn(monster);
                    });
        }
    }

    private void NoteRespawn(SimMonster monster)
    {
        LifeChanged();
        Record.Add(new RunEvent(RunEventKind.Respawn) { Target = monster.Name, TargetId = monster.MapID, Cell = monster.Cell });
    }

    /// <summary>A part of a skill for allies that is not an aura or a captured heal was used with others in the room.</summary>
    private void NotePartyEffect()
    {
        if (Room is { Shared: true } room && room.Others(this).Any())
            _ctx.Rooms.Assume("party-effects", "Heals over time for other players, and what takes an aura off them, act on their owner only: no source gives their size.");
    }
}
