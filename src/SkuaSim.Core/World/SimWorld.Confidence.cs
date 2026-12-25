using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>
/// What the parts of a run rest on (<see cref="ConfidenceLedger"/>): counted where a kill, a hit, a drop, a purchase or a turn-in happens,
/// and for the time by its owner (<see cref="TimeOwnerNow"/>). Nothing here changes the world, rolls or schedules.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>What the parts of the run rest on so far.</summary>
    public ConfidenceLedger RestsOn { get; } = new();

    /// <summary>The monsters the player hit and the shops the script opened, for the coverage of a run (Coverage/ScriptCoverage.cs).</summary>
    public HashSet<MonsterPlace> Fought { get; } = [];
    public HashSet<int> ShopsOpened { get; } = [];

    /// <summary>What a monster's place and HP, its attacks and its respawn rest on; worked out once per monster.</summary>
    internal sealed record MonsterBasis(Basis Place, Basis Attacks, Basis Respawn);

    private Basis _classBasis = Basis.Measured;
    private SimMonster? _killer;
    private List<SimMonster> _missingMonsters = new();

    private MonsterBasis BasisOf(SimMonster monster) => monster.Basis ??= new(
        monster.Synthesized ? new(Knowledge.Missing, $"map {Record.Clean(Map?.Name)}: never captured, so its cells and monsters are invented")
            : monster.Setup?.MaxHP != null || (monster.Spawn is { MaxHP: > 0 } || monster.Data is { MaxHP: > 0 }) ? Basis.Measured
            : new(Knowledge.Missing, $"{monster.Name}: its HP was never seen"),
        Basis.Of(monster.Name, DataEvidence.Attacks(_ctx.Catalog, monster.Data)),
        Rules.MonsterRespawnSeconds != null ? Basis.Measured : Basis.Of(monster.Name, DataEvidence.Respawn(monster.Spawn, monster.Data)));

    /// <summary>The class or its gear changed. Its damage comes from the class sampler, from group fights, or from nothing.</summary>
    private void NoteClassBasis(string className) => _classBasis =
        _ctx.Scenario.Player.DamagePerSecond != null || MeasuredDamage != null && CombatProfile.ClassData is { FromSampler: true } ? Basis.Measured
        : MeasuredDamage != null ? new(Knowledge.Weak, $"class {className.Trim()}: only seen in group fights, never by the class sampler")
        : new(Knowledge.Missing, $"class {className.Trim()}: nobody captured its damage");

    private static readonly Basis[] NoBasis = [];

    /// <summary>
    /// What the time that is about to pass rests on, besides the drop rate of the item being farmed. Joins, Skua's own waits and the script's
    /// sleeps are measured or exact. Asked without <see cref="Sync"/>, like <see cref="TimeOwnerNow"/>.
    /// </summary>
    internal Basis[] BasesOf(in TimeOwner owner)
    {
        switch (owner.Use)
        {
            case TimeUse.Fighting when Target is { } target:
                return Unmeasured(BasisOf(target).Place, _classBasis);
            case TimeUse.Dead when _killer is { } killer:
                return Unmeasured(BasisOf(killer).Attacks, Basis.Measured);
            case TimeUse.Respawn:
                var missing = _missingMonsters;
                return [.. missing.SelectMany(m => Unmeasured(BasisOf(m).Place, BasisOf(m).Respawn)).Distinct()];
            default:
                return NoBasis;
        }
    }

    private static Basis[] Unmeasured(Basis a, Basis b) =>
        (a.State, b.State) switch
        {
            (Knowledge.Known, Knowledge.Known) => NoBasis,
            (Knowledge.Known, _) => [b],
            (_, Knowledge.Known) => [a],
            _ => [a, b]
        };

    private readonly Dictionary<Collector.Models.CapturedDropStat, (string Item, Basis Rate)> _dropRates = new(ReferenceEqualityComparer.Instance);

    /// <summary>A monster died that is known to drop this: what its chance rests on.</summary>
    private Basis NoteDropRate(SimMonster monster, Collector.Models.CapturedDropStat drop)
    {
        if (!_dropRates.TryGetValue(drop, out var known))
        {
            var item = _ctx.Catalog.FindItem(drop.ItemID)?.Name ?? drop.ItemName;
            known = _dropRates[drop] = (item, NoteDropRate(monster, item, DataEvidence.DropRate(_ctx.Catalog, drop)));
        }
        return known.Rate;
    }

    /// <summary>A monster died that could drop this item: what its chance rests on.</summary>
    private Basis NoteDropRate(SimMonster monster, string item, Evidence rate)
    {
        var basis = Basis.Of($"{item} from {monster.Name}", rate);
        RestsOn.Rate(item, basis, new(Record.Clean(MapName) ?? "", monster.Name));
        return basis;
    }
}
