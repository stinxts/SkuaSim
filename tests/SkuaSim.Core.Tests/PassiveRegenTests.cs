using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// Passive HP/mana regeneration and resting (World/SimWorld.Rest.cs; docs/research/2026-12-12_regen.md §6): idle, rest,
/// rest packets, combat mana, the scenario's fixed rates, death, the no-progress watchdog and repeatability. The script
/// polls every 20 ms and logs each gain as "ms:amount".
/// </summary>
internal static class PassiveRegenTests
{
    private const int Tick = SimWorld.RegenTickMs;
    private const int Poll = 25; // the script's 20 ms poll, plus a little

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private const string BotTemplate = """
        using System;
        using System.Collections.Generic;
        using Skua.Core.Interfaces;

        public class RegenBot
        {
            private IScriptInterface Bot = null!;
            private DateTime _start;
            private int Ms => (int)(DateTime.Now - _start).TotalMilliseconds;

            private void Hurt(int below)
            {
                Bot.Map.Jump("r1", "Left");
                Bot.Combat.Attack("Zz Regen Dummy");
                int last = Bot.Player.Health;
                int gain = 0; // the biggest one: the weapon's lifesteal gives a few HP per hit
                while (Bot.Player.Health >= below)
                {
                    Bot.Sleep(20);
                    gain = Math.Max(gain, Bot.Player.Health - last);
                    last = Bot.Player.Health;
                }
                Bot.Log($"HURT gain={gain}");
            }

            private void Leave()
            {
                Bot.Combat.CancelAutoAttack();
                Bot.Combat.CancelTarget();
                Bot.Map.Jump("Enter", "Spawn");
                while (Bot.Player.InCombat) Bot.Sleep(20);
            }

            private void Watch(string name, int ms, bool mana = false)
            {
                int from = Ms, last = mana ? Bot.Player.Mana : Bot.Player.Health;
                var steps = new List<string>();
                while (Ms - from < ms)
                {
                    Bot.Sleep(20);
                    int now = mana ? Bot.Player.Mana : Bot.Player.Health;
                    if (now > last) steps.Add($"{Ms - from}:{now - last}");
                    last = now;
                }
                Bot.Log($"{name} [{string.Join(",", steps)}] hp={Bot.Player.Health}");
            }

            public void ScriptMain(IScriptInterface bot)
            {
                Bot = bot;
                _start = DateTime.Now;
                bot.Options.ActionDelay = 0; // the watches start with the jump out of the fight, not after Skua's 800 ms
                bot.Map.Join("zzregen", "Enter", "Spawn");
        //BODY
            }
        }
        """;

    private static SimulationReport RunBody(SimulationRunner runner, string tempDir, string name, string body, Action<PlayerSetup>? player = null, Action<Scenario>? more = null)
    {
        var script = Path.Combine(tempDir, $"Regen_{name}.cs");
        File.WriteAllText(script, BotTemplate.Replace("//BODY", body));
        var scenario = new Scenario
        {
            Name = "Regen " + name,
            Seed = 4747,
            // 3,605: a real max HP of the collected data (Arachnomancer), whose steps are +541.
            Player = new PlayerSetup { Level = 30, Class = "Zz Rest Tester", ClassRank = 10, MaxHealth = 3605, DamagePerSecond = 10 },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["zzregen"] = new() { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Zz Regen Dummy", Cell = "r1", MaxHP = 50_000_000, Level = 40 }] }
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
        };
        player?.Invoke(scenario.Player);
        more?.Invoke(scenario);
        return runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario });
    }

    private static string Line(SimulationReport rep, string name)
    {
        Check(rep.Outcome == SimulationOutcome.Completed, $"{name}: the run must complete: {rep.Outcome} {rep.ExceptionText ?? rep.StopReason}");
        return rep.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith(name + " ", StringComparison.Ordinal)) ?? throw new Exception($"no '{name}' line");
    }

    private static List<(int Ms, int Gain)> Steps(SimulationReport rep, string name)
    {
        var line = Line(rep, name);
        var list = line[(line.IndexOf('[') + 1)..line.IndexOf(']')];
        return list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => (int.Parse(s.Split(':')[0]), int.Parse(s.Split(':')[1]))).ToList();
    }

    private static void CheckGaps(List<(int Ms, int Gain)> steps, int ticks, string what)
    {
        for (var i = 1; i < steps.Count; i++)
            Check(Math.Abs(steps[i].Ms - steps[i - 1].Ms - ticks * Tick) <= Poll, $"{what}: one step every {ticks} tick(s) of {Tick} ms: {string.Join(" ", steps)}");
    }

    public static void Run(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("47. Testing passive HP/mana regeneration: idle, rest, rest packets, combat, fixed rates, death, stall...");

        // The collected (max HP, step) pairs of the data, 143 unclipped steps; 3235 tells rounding up from to-nearest.
        foreach (var (max, step) in new[] { (2545, 382), (2700, 405), (2725, 409), (3090, 464), (3190, 479), (3235, 486), (3605, 541) })
            Check(SimWorld.RegenHealthStep(max) == step, $"15 % of {max} max HP is {step}, got {SimWorld.RegenHealthStep(max)}");

        // --- Idle, then one rest request, then a rest that a fight breaks, then packets and the RestPackets option.
        const string main = """
                Hurt(1000); Leave(); Watch("IDLE", 20000);
                Hurt(1000); Leave(); Bot.Sleep(2500); Bot.Player.Rest(); Watch("REST", 8000);
                Hurt(1000); Bot.Send.Packet("%xt%zm%restRequest%1%%"); Leave(); Bot.Sleep(2500); Watch("IGNORED", 8000);
                Hurt(1000); Leave(); Bot.Sleep(1500); Bot.Player.Rest(); Watch("BEFOREFIGHT", 1100);
                Bot.Map.Jump("r1", "Left"); Bot.Combat.Attack("Zz Regen Dummy"); Bot.Sleep(300); Leave(); Watch("AFTERFIGHT", 8000);
                Hurt(1000); Leave(); Bot.Sleep(2500); Bot.Send.Packet("%xt%zm%restRequest%1%%"); Watch("PACKET", 8000);
                Hurt(1000); Bot.Options.RestPackets = true; Watch("OPTIONCOMBAT", 1500); Leave(); Watch("OPTION", 8000);
                Bot.Options.RestPackets = false;
                Hurt(1000); Leave(); Bot.Sleep(2500); Bot.Player.Rest(); Bot.Map.Jump("r1", "Left"); Watch("MOVED", 3000);
            """;
        var a = RunBody(runner, tempDir, "Main", main);
        var idle = Steps(a, "IDLE");
        Check(idle.Count is 3 or 4 && idle[0].Ms <= Tick + Poll && idle.All(s => s.Gain == 541),
            $"Idle: the overdue first gain comes on the next tick after the fight, each is 15 % of max HP: {string.Join(" ", idle)}");
        CheckGaps(idle, SimWorld.IdleRegenTicks, "idle");
        foreach (var name in new[] { "REST", "PACKET", "OPTION" })
        {
            var steps = Steps(a, name);
            Check(steps.Count >= 4 && steps[0].Ms <= Tick + Poll && steps.SkipLast(1).All(s => s.Gain == 541) && steps[^1].Gain <= 541 && Line(a, name).EndsWith("hp=3605", StringComparison.Ordinal),
                $"{name}: from the next tick, until full, the last step cut at the maximum: {string.Join(" ", steps)}");
            CheckGaps(steps, 1, name);
        }
        Check(a.ScriptLogs.Where(l => l.Text.StartsWith("HURT ")).All(l => int.Parse(l.Text.Split('=')[1]) < 50) && Steps(a, "OPTIONCOMBAT").All(s => s.Gain < 50),
            $"No regeneration step in combat (only lifesteal), the RestPackets option included: {string.Join(" / ", a.ScriptLogs.Select(l => l.Text))}");
        CheckGaps(Steps(a, "IGNORED"), SimWorld.IdleRegenTicks, "a rest packet sent in combat does nothing");
        Check(Steps(a, "BEFOREFIGHT").Count == 1 && Steps(a, "AFTERFIGHT") is [{ } one, ..] after && after.Count <= 2 && one.Ms > 3000,
            $"A fight ends the resting: the next gain waits for the idle period again: {Line(a, "AFTERFIGHT")}");
        Check(a.FinalState.RestRequests == 4 && a.FinalState.RestCallsIgnored == 1,
            $"4 requests (3 calls, 1 packet) and 1 ignored (in combat), the option's packets not counted: {a.FinalState.RestRequests}/{a.FinalState.RestCallsIgnored}");
        Check(a.SynthesizedData.Select(s => s.Key).Where(k => k.StartsWith("rest")).SequenceEqual(new[] { "rest-after-moving" }) && Steps(a, "MOVED").Count >= 2,
            "Only the unmeasured part (resting on after a cell change) is reported as synthesized");
        var b = RunBody(runner, tempDir, "Main", main);
        Check(a.ScriptLogs.Select(l => (l.VirtualMs, l.Text)).SequenceEqual(b.ScriptLogs.Select(l => (l.VirtualMs, l.Text))), "The same run must repeat exactly");

        // --- Mana, with costs enforced: +3 per 9 ticks in combat, +15 per 6 ticks out of it, every tick when resting.
        const string mana = """
                Bot.Map.Jump("r1", "Left"); Bot.Combat.Attack("Zz Regen Dummy");
                for (int i = 0; i < 400 && Bot.Player.Mana > 20; i++) { Bot.Skills.UseSkill(4); Bot.Sleep(250); }
                Watch("MCOMBAT", 40000, mana: true);
                Leave(); Watch("MIDLE", 14000, mana: true);
                Bot.Player.Rest(); Watch("MREST", 8000, mana: true);
                Bot.Log($"MEND mana={Bot.Player.Mana}");
            """;
        void Bench(PlayerSetup p) => (p.Level, p.Class, p.MaxHealth, p.Invulnerable) = (100, "Zz Bench Class", 1_000_000, true);
        var m = RunBody(runner, tempDir, "Mana", mana, p => { Bench(p); p.EnforceMana = true; });
        var mc = Steps(m, "MCOMBAT");
        Check(mc.Count is 4 or 5 && mc.All(s => s.Gain == SimWorld.CombatRegenMana), $"+3 mana in combat: {string.Join(" ", mc)}");
        CheckGaps(mc, SimWorld.CombatManaTicks, "combat mana");
        var mi = Steps(m, "MIDLE");
        Check(mi.Count is 2 or 3 && mi.All(s => s.Gain == SimWorld.RegenMana), $"+15 mana out of combat: {string.Join(" ", mi)}");
        CheckGaps(mi, SimWorld.IdleRegenTicks, "idle mana");
        CheckGaps(Steps(m, "MREST"), 1, "rest mana");
        Check(Line(m, "MEND") == "MEND mana=100" && m.SynthesizedData.All(s => s.Key != "mana-regen"), "Resting fills the pool; enforced mana is measured, not synthesized");

        // --- The scenario's fixed rates win over the measured rule, resting included.
        var fixedMana = Steps(RunBody(runner, tempDir, "FixedMana", mana, p => { Bench(p); p.ManaRegenPerSecond = 0.5; p.EnforceMana = true; }), "MCOMBAT");
        Check(fixedMana.Count is >= 19 and <= 21 && fixedMana.All(s => s.Gain == 1), $"manaRegenPerSecond 0.5 gives 20 mana in 40 s and no +3: {string.Join(" ", fixedMana)}");
        // The combat upkeep stops within 1 s after the fight; a tick in that second goes to neither of the two.
        const string fixedBody = """Hurt(2000); Leave(); Bot.Player.Rest(); Bot.Sleep(1100); Watch("FIXED", 10000);""";
        var rate = Steps(RunBody(runner, tempDir, "FixedHp", fixedBody, p => p.RegenPercentPerSecond = 1), "FIXED");
        Check(rate.Count is 9 or 10 && rate.All(s => s.Gain == 36), $"regenPercentPerSecond 1 gives 1 % per second, not 15 %: {string.Join(" ", rate)}");
        Check(Steps(RunBody(runner, tempDir, "ZeroHp", fixedBody, p => p.RegenPercentPerSecond = 0), "FIXED").Count == 0, "regenPercentPerSecond 0: HP never comes back");

        // --- A dead player does not regenerate.
        var dead = RunBody(runner, tempDir, "Dead", """
                Bot.Options.RestPackets = true;
                Bot.Map.Jump("r1", "Left"); Bot.Combat.Attack("Zz Regen Dummy");
                while (Bot.Player.Alive) Bot.Sleep(20);
                int max = 0, polls = 0;
                while (!Bot.Player.Alive) { max = Math.Max(max, Bot.Player.Health); polls++; Bot.Sleep(20); }
                Bot.Log($"DEAD max={max} long={polls > 100}");
            """, p => p.MaxHealth = 500);
        Check(Line(dead, "DEAD") == "DEAD max=0 long=True", $"Dead players do not regenerate: {Line(dead, "DEAD")}");

        // --- Waiting is not progress: the watchdog stops an idle player, first hurt, then full.
        var stall = RunBody(runner, tempDir, "Stall", "Hurt(1000); Leave(); while (!Bot.ShouldExit) Bot.Sleep(1000);",
            more: s => s.Limits.MaxNoProgressMinutes = 5);
        Check(stall.Outcome == SimulationOutcome.Stalled && stall.FinalState.Health == 3605, $"Idle and healed must still stall: {stall.Outcome}, HP {stall.FinalState.Health}");

        Console.WriteLine($"   OK: idle {string.Join(" ", idle)}; rest {string.Join(" ", Steps(a, "REST"))}; combat mana {string.Join(" ", mc)}");
    }
}
