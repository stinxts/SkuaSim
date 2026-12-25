using System.Globalization;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Map slots that several kinds of monster share (chaoswar: <c>monmap</c> lists slots 23-27 with the MonIDs 1193 and 1194).
/// At each respawn the server says which one comes with ["spcs", room, MonMapID, MonID], the same kind included (sample
/// "proto_str_spcs": slot 23, 2.5 s after its kill; the next kill there paid the gold of the MonID it named). The client puts
/// the new monster there dead (Game.as:1539-1583), so a slot that waits for its "respawnMon" keeps the monster that died until
/// then: its respawn time is that one's. A slot that is not waiting changes at once, so either order of the two packets is right.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private sealed record RoomMonster(string Name, int Level, int MaxHP, int WeaponDps, string Race, string Element, string FileName);

    /// <summary>The monsters of the room by MonID, from its moveToArea ("mondef"; HP and weapon DPS from "monBranch").</summary>
    private readonly Dictionary<int, RoomMonster> _roomMonsters = new();

    /// <summary>Slot → the MonID that takes it over with its next life.</summary>
    private readonly Dictionary<int, int> _nextMonster = new();

    /// <summary>How many monsters took over a slot this session.</summary>
    public long SessionMonsterSwaps { get; private set; }

    private void HandleMonsterSwapLocked(JArray parts)
    {
        static int? Number(JToken? token) =>
            int.TryParse(token?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
        if (parts.Count < 4 || Number(parts[2]) is not { } slot || Number(parts[3]) is not { } monsterId ||
            !_mapMonsters.TryGetValue(slot, out var active))
            return;
        if (active.MonsterID == monsterId)
        {
            _nextMonster.Remove(slot);
            return;
        }
        _nextMonster[slot] = monsterId;
        if (active.PendingRespawnSinceUtc == DateTime.MinValue)
            ApplyMonsterSwapLocked(slot);
    }

    /// <summary>From here on the slot's monster is the announced one, if any.</summary>
    private void ApplyMonsterSwapLocked(int slot)
    {
        if (!_nextMonster.Remove(slot, out var monsterId) || !_mapMonsters.TryGetValue(slot, out var active))
            return;
        SessionMonsterSwaps++;
        if (_roomMonsters.TryGetValue(monsterId, out var kind))
        {
            RegisterMonsterSpawn(_currentMapName, slot, monsterId, kind.Name, active.Cell, kind.Level, kind.MaxHP,
                kind.Race, kind.Element, kind.FileName, kind.MaxHP, kind.WeaponDps);
            return;
        }
        // Not described by the room's moveToArea: only the ID is known, and nothing of the old monster may stay on it.
        active.MonsterID = monsterId;
        active.Name = string.Empty;
        active.Level = active.MaxHP = active.CurrentHP = 0;
    }

    /// <summary>The client's own monster list already shows the announced monster, dead: the slot still belongs to the one that died.</summary>
    private bool IsAnnouncedMonsterLocked(int slot, int monsterId, int hp) =>
        hp <= 0 && _nextMonster.TryGetValue(slot, out var next) && next == monsterId;
}
