using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// The per-skill and per-DoT split of the bench rooms (<see cref="CapturedBenchRoom.ByActRef"/>,
/// <see cref="CapturedBenchRoom.DotByAura"/>), from the same own results as the room's totals. RAM only, under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>One life of a monster, from its first own result after a spawn to its death.</summary>
    private sealed class BenchLife
    {
        public DateTime First;
        public long Landed;      // own landed skill hits, procs not counted
        public long Ticks;       // own DoT ticks
        public long OwnDamage;
        public int? Hp;          // last ct.m.<id>.intHP
        public bool NotOnlyOwn;
    }

    private sealed record BenchResult(CapturedBenchRoom Room, int MonMapId, string Source, string? Type, long Damage);

    /// <summary>The last use of a skill: class and room, its first monster and when that one died.</summary>
    private sealed record BenchUse(string Key, int MonMapId, long HasteUpdates, DateTime At)
    {
        public DateTime? TargetDiedAt { get; set; }
    }

    private readonly Dictionary<int, BenchLife> _benchLives = new();
    private readonly Dictionary<string, BenchUse> _benchLastUse = new(StringComparer.Ordinal);
    private readonly List<BenchResult> _benchTick = new(); // results of the packet being handled

    /// <summary>
    /// HP a monster may have lost beyond the own damage before its life stops counting as own only, as a share of its maximum:
    /// the HP and the results of one moment can arrive in different packets.
    /// </summary>
    private const double BenchForeignDamageShare = 0.05;

    /// <summary>
    /// Files the packet's results once all are known: the HP in <c>m</c> is the one after them. The server was never seen
    /// sending another player's results on a monster (none in packet_schemas.json), so another player's hits show only as HP
    /// the own damage does not explain; the own share of a kill in <see cref="CapturedFightStats"/> rests on the same two values.
    /// </summary>
    private void FileBenchTickLocked(JObject dataObj)
    {
        if (_benchTick.Count == 0)
            return;
        var now = CombatClockUtc();
        foreach (var group in _benchTick.GroupBy(r => r.MonMapId))
        {
            if (!_benchLives.TryGetValue(group.Key, out var life))
                _benchLives[group.Key] = life = new BenchLife { First = now };
            life.OwnDamage += group.Sum(r => Math.Max(0, r.Damage));
            if (dataObj["m"]?[group.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)] is JObject state && state["intHP"] != null)
                life.Hp = ParseInt(state["intHP"]);
            var maxHp = _mapMonsters.TryGetValue(group.Key, out var mon) ? mon.MaxHP : 0;
            if (maxHp <= 0 || life.Hp is { } hp && maxHp - hp - life.OwnDamage > maxHp * BenchForeignDamageShare)
                life.NotOnlyOwn = true;
        }

        foreach (var (room, monMapId, source, type, damage) in _benchTick)
        {
            var life = _benchLives[monMapId];
            if (type == null)
            {
                // The attribution of NoteBenchResultLocked's caller: a name is the only own aura on the monster.
                life.Ticks++;
                var order = life.Ticks;
                if (_monsterOwnAuras.TryGetValue(monMapId, out var auras) && auras.Count == 1 && auras[0].Name == source)
                    order = ++auras[0].Ticks;
                room.DotFor(source, 1)?.Record(life.NotOnlyOwn ? BenchOrder.Unknown : BenchOrder.Cell(order), 1, damage);
                continue;
            }
            var proc = source.StartsWith('p');
            var hit = proc ? Math.Max(1, life.Landed) : life.Landed + 1;
            if (!proc && damage > 0)
                life.Landed++;
            if (room.SkillFor(source, 1) is { } skill)
                BenchOrder.At(skill.ByOrder, life.NotOnlyOwn ? BenchOrder.Unknown : BenchOrder.Cell(hit)).Record(type, damage);
        }
        _benchTick.Clear();
    }

    /// <summary>One own use of a skill with results on monsters: counted in the room of the first one.</summary>
    private void NoteBenchUseLocked(CapturedClassProfile cls, string actRef, List<(int MonMapId, string Type, int Hp)> results, DateTime now)
    {
        var target = results[0].MonMapId;
        if (BenchRoomFor(cls, target, out var key) is not { } room || room.SkillFor(actRef, 1) is not { } skill)
            return;
        skill.Uses++;
        RecordTargetCount(skill.TargetCountCell, results);
        if (actRef.StartsWith('p'))
            return;
        key = cls.Name + "|" + key;
        if (_benchLastUse.TryGetValue(actRef, out var last) && last.Key == key)
        {
            var split = CapturedSkillUseStats.IntervalSplits.For(last.MonMapId != target || last.TargetDiedAt != null, last.HasteUpdates != _hasteUpdates);
            skill.RecordInterval(split, (long)(now - last.At).TotalMilliseconds);
            if (last.TargetDiedAt is { } died)
                skill.RecordKillToNextUse((long)(now - died).TotalMilliseconds);
        }
        _benchLastUse[actRef] = new BenchUse(key, target, _hasteUpdates, now);
    }

    /// <summary>The monster is gone, or back although its death was not seen: the next own hit on it is the first again.</summary>
    private void EndBenchLifeLocked(int monMapId, DateTime at)
    {
        if (_benchLives.TryGetValue(monMapId, out var life) && life.First <= at)
            _benchLives.Remove(monMapId);
    }

    private void NoteBenchDeathLocked(int monMapId, DateTime at)
    {
        EndBenchLifeLocked(monMapId, at);
        foreach (var use in _benchLastUse.Values)
        {
            if (use.MonMapId == monMapId && use.At <= at)
                use.TargetDiedAt ??= at;
        }
    }
}
