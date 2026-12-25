using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// When the player is in combat (World/SimWorld.Aggro.cs; docs/research/2026-12-12_combat_exit.md): killing the last
/// monster with aggro, a second one, cancelling the target, fleeing to a cell or map, death, and the parts of the
/// simulator that read the state (rest, regeneration, Wait.ForCombatExit).
/// </summary>
internal static class CombatExitTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private const string Bot = """
        using System;
        using System.Linq;
        using Skua.Core.Interfaces;

        public class CombatExitBot
        {
            private IScriptInterface Bot = null!;
            private bool Full(string name) { var m = Bot.Monsters.CurrentMonsters.First(m => m.Name == name); return m.HP == m.MaxHP; }
            private int State(string name) => Bot.Monsters.CurrentMonsters.First(m => m.Name == name).State;

            private void KillWeak()
            {
                Bot.Combat.Attack("Zz Weak");
                while (Bot.Player.HasTarget) Bot.Sleep(10);
            }

            public void ScriptMain(IScriptInterface bot)
            {
                Bot = bot;
                bot.Map.Join("zzexit", "r1", "Left");

                // 1. One monster: in combat from the first action until the instant it dies; resting works right away.
                bool before = bot.Player.InCombat;
                bot.Combat.Attack("Zz Weak");
                bool during = bot.Player.InCombat;
                while (bot.Player.HasTarget) bot.Sleep(10);
                bot.Log($"KILL before={before} during={during} after={bot.Player.InCombat} state={bot.Player.State}");
                bot.Player.Rest();

                // 2. The target is cancelled: the monster does not know, keeps hitting and keeps the player in combat.
                bot.Combat.Attack("Zz Strong A");
                bot.Sleep(2500); // longer than the auto attack's cooldown, which still runs from the kill above
                bot.Combat.CancelAutoAttack();
                bot.Combat.CancelTarget();
                int hp = bot.Player.Health;
                bot.Sleep(30000);
                bool waited = bot.Wait.ForCombatExit(3);
                bot.Player.Rest();
                bot.Log($"CANCEL target={bot.Player.HasTarget} inCombat={bot.Player.InCombat} waited={waited} monster={State("Zz Strong A")} lost={hp - bot.Player.Health > 0}");

                // 3. A second monster dies while the first still fights.
                bot.Sleep(6000);
                KillWeak();
                bot.Log($"SECOND inCombat={bot.Player.InCombat} strong={State("Zz Strong A")}");

                // 4. Fleeing to another cell: out of combat, no more hits, the monster is idle, HP comes back.
                bool wounded = !Full("Zz Strong A");
                bot.Map.Jump("Enter", "Spawn");
                bool fled = bot.Player.InCombat;
                hp = bot.Player.Health;
                int lowest = hp;
                for (int i = 0; i < 300; i++) { bot.Sleep(50); lowest = Math.Min(lowest, bot.Player.Health); }
                bool healed = bot.Player.Health > hp;
                bot.Map.Jump("r1", "Left");
                bot.Log($"FLEE inCombat={fled} exit={bot.Wait.ForCombatExit(1)} hit={lowest < hp} healed={healed} monster={State("Zz Strong A")} back={bot.Player.InCombat} wounded={wounded} full={Full("Zz Strong A")}");

                // 5. Jumping to the own cell (Skua's Combat.Exit, CoreBots.JumpWait) also leaves the fight and the target.
                bot.Combat.Attack("Zz Strong A");
                bot.Sleep(3000);
                wounded = !Full("Zz Strong A");
                bot.Map.Jump("r1", "Left");
                bot.Log($"OWNCELL inCombat={bot.Player.InCombat} target={bot.Player.HasTarget} wounded={wounded} full={Full("Zz Strong A")}");
                bot.Sleep(3000);
                bot.Log($"OWNCELL2 inCombat={bot.Player.InCombat}");

                // 6. Another map.
                bot.Combat.Attack("Zz Strong A");
                bot.Sleep(3000);
                bot.Map.Join("zzother", "Enter", "Spawn");
                bot.Log($"MAP inCombat={bot.Player.InCombat}");
                bot.Map.Join("zzexit", "r1", "Left");

                // 7. Two monsters on the player hit him more than one does; the death ends both fights.
                bot.Player.SetSpawnPoint();
                bot.Combat.Attack("Zz Strong A");
                bot.Sleep(20);
                bot.Combat.Attack("Zz Strong B");
                bot.Combat.CancelAutoAttack();
                bot.Combat.CancelTarget();
                bot.Sleep(20);
                bot.Log($"TWO a={State("Zz Strong A")} b={State("Zz Strong B")}");
                while (bot.Player.Alive) bot.Sleep(20);
                bool dead = bot.Player.InCombat;
                bot.Log($"RESET a={Full("Zz Strong A")} b={Full("Zz Strong B")}");
                while (!bot.Player.Alive) bot.Sleep(20);
                hp = bot.Player.Health;
                bot.Sleep(20000);
                bot.Log($"DEATH inCombat={dead} after={bot.Player.InCombat} cell={bot.Player.Cell} a={State("Zz Strong A")} b={State("Zz Strong B")} hit={bot.Player.Health < hp}");
            }
        }
        """;

    private const string Chain = """
        using System;
        using Skua.Core.Interfaces;

        public class ChainBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzexit", "r1", "Left");
                bot.Combat.Attack("Zz Strong A");
                while (bot.Player.Health > bot.Player.MaxHealth / 2) bot.Sleep(50);
                bot.Map.Jump("r1", "Left");
                int last = bot.Player.Health, gains = 0, kills = 0;
                for (int i = 0; i < 12; i++)
                {
                    while (!bot.Monsters.CurrentMonsters.Any(m => m.Name == "Zz Weak" && m.HP > 0)) /* Monsters.Exists is also true for the corpse */ { bot.Sleep(50); if (bot.Player.Health > last + 400) gains++; last = bot.Player.Health; }
                    bot.Combat.Attack("Zz Weak");
                    while (bot.Player.HasTarget) { bot.Sleep(50); if (bot.Player.Health > last + 400) gains++; last = bot.Player.Health; }
                    kills++;
                }
                bot.Log($"CHAIN kills={kills} gains={gains}");
            }
        }
        """;

    private static Scenario MakeScenario(int maxHealth, bool invulnerable = false) => new()
    {
        Name = "Combat exit",
        Seed = 4848,
        Player = new PlayerSetup { Level = 30, Class = "Zz Rest Tester", ClassRank = 10, MaxHealth = maxHealth, DamagePerSecond = 400, Invulnerable = invulnerable },
        Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
        {
            ["zzexit"] = new()
            {
                Cells = ["Enter", "r1"],
                Monsters =
                [
                    new() { Name = "Zz Weak", Cell = "r1", MaxHP = 1500, Level = 10 },
                    new() { Name = "Zz Strong A", Cell = "r1", MaxHP = 500_000_000, Level = 40 },
                    new() { Name = "Zz Strong B", Cell = "r1", MaxHP = 500_000_000, Level = 40 }
                ]
            },
            ["zzother"] = new() { Cells = ["Enter"] }
        },
        Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
    };

    public static void Run(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("49. Testing when the player leaves combat: last kill, second monster, cancelled target, fleeing, death...");
        string Write(string name, string source)
        {
            var path = Path.Combine(tempDir, name + ".cs");
            File.WriteAllText(path, source);
            return path;
        }
        SimulationReport RunScript(string path, Scenario scenario)
        {
            var rep = runner.Run(new SimulationRunOptions { ScriptPath = path, Scenario = scenario });
            Check(rep.Outcome == SimulationOutcome.Completed, $"The run must complete: {rep.Outcome} {rep.ExceptionText ?? rep.StopReason}\n{string.Join("\n", rep.ScriptLogs.Select(l => l.Text))}");
            return rep;
        }

        var script = Write("CombatExitBot", Bot);
        var a = RunScript(script, MakeScenario(6000));
        void Line(string expected, string why)
        {
            var key = expected.Split(' ')[0] + " ";
            var line = a.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith(key, StringComparison.Ordinal)) ?? "(no line)";
            Check(line == expected, $"{why}: expected '{expected}', got '{line}'");
        }
        Line("KILL before=False during=True after=False state=1", "The last monster's death ends the combat at once");
        Line("CANCEL target=False inCombat=True waited=False monster=2 lost=True", "A cancelled target keeps fighting");
        Line("SECOND inCombat=True strong=2", "Another monster with aggro keeps the player in combat after a kill");
        Line("FLEE inCombat=False exit=True hit=False healed=True monster=1 back=False wounded=True full=True", "Another cell ends the combat");
        Line("OWNCELL inCombat=False target=False wounded=True full=True", "A jump to the own cell ends the combat and drops the target");
        Line("OWNCELL2 inCombat=False", "Nothing restarts the fight after it");
        Line("MAP inCombat=False", "Another map ends the combat");
        Line("TWO a=2 b=2", "Both attacked monsters fight");
        Line("DEATH inCombat=False after=False cell=r1 a=1 b=1 hit=False", "Death drops the aggro of every monster");
        Line("RESET a=True b=True", "The player's death puts every monster of the fight back at full HP");
        Check(a.FinalState.Deaths == 1 && a.FinalState.RestRequests == 1 && a.FinalState.RestCallsIgnored == 1,
            $"Resting reads the same state: accepted right after the kill, ignored while the cancelled monster fights: {a.FinalState.RestRequests}/{a.FinalState.RestCallsIgnored}, deaths {a.FinalState.Deaths}");
        Check(a.SynthesizedData.Any(s => s.Key == "combat-exit-delay"), "The unmeasured delay after a move is reported");
        var b = RunScript(script, MakeScenario(6000));
        Check(a.ScriptLogs.Select(l => (l.VirtualMs, l.Text)).SequenceEqual(b.ScriptLogs.Select(l => (l.VirtualMs, l.Text))) &&
              a.FinalState.TotalDamageDealt == b.FinalState.TotalDamageDealt, "The same run must repeat exactly");

        var lost = new[] { false, true }.Select(two =>
            RunScript(Write(two ? "TwoBot" : "OneBot", $$"""
                using Skua.Core.Interfaces;
                public class HitsBot
                {
                    public void ScriptMain(IScriptInterface bot)
                    {
                        bot.Map.Join("zzexit", "r1", "Left");
                        bot.Combat.Attack("Zz Strong A");
                        bot.Sleep(20);
                        {{(two ? "bot.Combat.Attack(\"Zz Strong B\");" : "")}}
                        bot.Sleep(60000);
                    }
                }
                """), MakeScenario(1_000_000))).Select(r => r.FinalState.MaxHealth - r.FinalState.Health).ToArray();
        Check(lost[0] > 0 && lost[1] > 1.5 * lost[0] && lost[1] < 2.5 * lost[0], $"Every monster with aggro attacks, targeted or not: {lost[0]} HP lost to one, {lost[1]} to two");

        // Between two kills the player is out of combat, so a farm that chains kills gets its passive gains.
        var chain = RunScript(Write("ChainBot", Chain), MakeScenario(6000));
        var line = chain.ScriptLogs.Select(l => l.Text).First(t => t.StartsWith("CHAIN "));
        Check(line.StartsWith("CHAIN kills=12 ") && int.Parse(line.Split("gains=")[1]) >= 3, $"Passive gains arrive between kills: {line}");
        Check(chain.SynthesizedData.Count(s => s.Key == "combat-exit-delay") == 1, "Reported once, for the one flight");

        Console.WriteLine($"   OK: {lost[0]} HP lost to one monster, {lost[1]} to two; {line}; {a.ScriptLogs.Count} states checked");
    }
}
