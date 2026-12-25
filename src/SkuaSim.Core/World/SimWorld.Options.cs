using Skua.Core.Models.Skills;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.Core.World;

/// <summary>Skua's aggro options, and the checks of the scenario's CoreBots settings.</summary>
public sealed partial class SimWorld
{
    /// <summary>Skua.Core ScriptInterface.CheckOptions runs from its script timer every 250 ms.</summary>
    private const int CheckOptionsMs = 250;

    private bool _aggroTickerActive;
    private bool _allMapAggroNoted;

    /// <summary>
    /// Bot.Options.AggroMonsters / AggroAllMonsters were turned on: every 250 ms the living monsters of the player's cell get
    /// aggro (Skua calls the client's <c>world.aggroAllMon</c>, which sends <c>aggroMon</c> for the monsters of the own frame).
    /// AggroAllMonsters sends every monster of the map, but what the server does with monsters in other cells is not
    /// confirmed, so only the own cell is simulated.
    /// </summary>
    public void StartAggroOptions()
    {
        lock (Sync)
        {
            if (_aggroTickerActive)
                return;
            _aggroTickerActive = true;
            _ctx.Clock.Scheduler.ScheduleRecurring(Now + CheckOptionsMs, CheckOptionsMs, "aggro-options", AggroOptionsTick);
        }
    }

    private bool AggroOptionsTick()
    {
        lock (Sync)
        {
            var all = _ctx.GetBotOption("AggroAllMonsters", false);
            if (!all && !_ctx.GetBotOption("AggroMonsters", false))
            {
                _aggroTickerActive = false;
                return false;
            }
            if (!LoggedIn || !MapLoaded || !Alive)
                return true;
            if (all && !_allMapAggroNoted)
            {
                _allMapAggroNoted = true;
                Trace.Warn("Bot.Options.AggroAllMonsters: only the monsters of the player's cell are simulated as aggroed; what the server does with monsters in other cells is not confirmed.");
            }
            foreach (var monster in MonstersInCell())
                AddAggro(monster);
            return true;
        }
    }

    /// <summary>
    /// Checks the CBO classes and gear against the starting character. Nothing is added: a missing class or item is listed as
    /// a scenario problem, and the script then behaves as in the game (CoreBots keeps the class it wears).
    /// </summary>
    public void CheckCboSetup()
    {
        if (_ctx.CboLines is not { } lines)
            return;
        lock (Sync)
        {
            var owned = Inventory.Concat(Bank).ToList();
            var gearOwned = owned.Concat(House).ToList();
            foreach (var slot in CboSettings.Slots)
            {
                if (CboSettings.Read(lines, slot.ModeKey) is { } mode && !Enum.TryParse<ClassUseMode>(mode, out _))
                    AddScenarioProblem($"CBO {slot.ModeKey} '{mode}' is not a Skua class mode ({string.Join(", ", Enum.GetNames<ClassUseMode>())}, case-sensitive): CoreBots fails to read it, as in the game.");

                if (CboSettings.Read(lines, slot.ClassKey) is { } className && !Eq(className, "Generic"))
                {
                    var item = owned.FirstOrDefault(i => Eq(i.Name, className));
                    if (item == null)
                        AddScenarioProblem($"CBO {slot.ClassKey} '{className}' is not in the scenario's inventory or bank: CoreBots keeps the class already worn (unless the script gets it during the run). Add it to the scenario to test with it.");
                    else if (item.CategoryString != "Class")
                        AddScenarioProblem($"CBO {slot.ClassKey} '{className}' is a {item.CategoryString} item, not a class: CoreBots does not equip it as one.");
                }

                if (CboSettings.Read(lines, slot.GearOnKey) != "True")
                    continue;
                foreach (var key in slot.GearKeys)
                {
                    if (CboSettings.Read(lines, key) is { } gear && !gearOwned.Any(i => Eq(i.Name, gear)))
                        AddScenarioProblem($"CBO {key} '{gear}' is not in the scenario's inventory, bank or house: it cannot be equipped. Add it to the scenario to test with it.");
                }
            }
        }
    }

    public void AddScenarioProblem(string problem)
    {
        if (_ctx.ScenarioProblems.Contains(problem))
            return;
        _ctx.ScenarioProblems.Add(problem);
        Trace.Warn("Scenario problem: " + problem);
    }

    /// <summary>The class and mode per slot, for the report; null without CBO settings.</summary>
    public string? CboSummary()
    {
        if (_ctx.CboLines is not { } lines)
            return null;
        return string.Join(", ", CboSettings.Slots.Select(s =>
            $"{s.Name} {CboSettings.Read(lines, s.ClassKey) ?? "Generic"}" +
            (CboSettings.Read(lines, s.ModeKey) is { } mode ? $" ({mode})" : "")));
    }
}
