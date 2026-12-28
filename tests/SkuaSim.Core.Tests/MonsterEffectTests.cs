using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 127. The effects monsters put on players (Data/GameDataCatalog.MonsterEffects.cs, World/SimWorld.MonsterEffects.cs). The auras, their intervals, texts and stat
/// changes are rows of the collected data of 2026-12-24 (some with fewer classes); the fighting class is a fixture with round numbers.
/// <c>SKUASIM_CORE_ONLY=monstereffects</c> runs it.
/// </summary>
internal static class MonsterEffectTests
{
    public const string ChildArg = "--monster-effects-fingerprint";

    private const string Class = "Effect Bencher", Plain = "Zz Effect Class";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("127. Testing the effects of monsters on the player...");
        var dir = Path.Combine(tempDir, "monstereffects");
        Directory.CreateDirectory(dir);
        TestRule();
        var runner = new SimulationRunner(installation);
        TestTimeAndCrits(runner, dir);
        TestStacksAndDamageTaken(runner, dir);
        TestNoAction(runner, dir);
        TestAttributes(runner, dir);
        TestUnknown(runner, dir);
        TestDeaths(runner, dir);
        TestNothingWithout(runner, dir);
        TestRoom(runner, dir);
        TestCrossProcess(dir);
        Console.WriteLine("   OK: read by one rule, on at its time and gone after it, crits heal, no mana, no action, stacks, max HP, unknown ones reported, one per cast in a room, the same in two processes");
    }

    // ---------------------------------------------------------------- the rule

    private static string Text(MonsterEffect e)
    {
        string Stats(int stacks) => string.Join(",", e.StatsAt(stacks).Select(m => FormattableString.Invariant($"{m.Stat}{m.Amount.Value:+0.##;-0.##}")));
        return FormattableString.Invariant($"{e.Name} {e.DurationMs}/{e.IntervalMs} hp {e.MinHpPercent}-{e.MaxHpPercent} x{e.FirstStacks}-{e.MaxStacks} [{Stats(e.FirstStacks)}]") +
               (e.MaxStacks > 1 ? $" [{Stats(e.MaxStacks)}]" : "") + (e.StopsActions ? " stops" : "") + (e.Cast ? "" : " never") + (e.Known ? "" : " unknown") + (e.Unknown.Count > 0 ? "?" : "");
    }

    private static void TestRule()
    {
        var file = Path.Combine(Path.GetTempPath(), $"skuasim-effects-{Environment.ProcessId}.json");
        File.WriteAllText(file, JsonConvert.SerializeObject(Database()));
        try
        {
            var catalog = GameDataCatalog.Load(file, null, includeContributions: false);
            var read = catalog.Captured.Monsters.Values.OrderBy(m => m.ID).SelectMany(m => catalog.EffectsOf(m).Select(e => $"{m.ID} {Text(e)}")).ToList();
            string[] expected =
            [
                "187 Inverted 4000/22232 hp - x1-1 [crit+25,critDamage-300]",
                "570 Petrified 3000/25937 hp -59.7 x1-1 [] stops",
                "1287 Sucker 30000/27103 hp - x1-1 [haste-60]",
                "1310 Chaos Roar 8000/54343 hp -55.5 x1-1 [endurance-50]",
                // Seen 21 times: too few for a limit of 77.6 % HP. Its size was never measured.
                "1770 Ataxia 5000/25646 hp - x1-1 [] unknown?",
                "1770 Delusion 10000/32576 hp - x1-1 [hit-20]",
                // The attributes explain every other change that came with them ($ap, $tcr, $cmi ...).
                "4938 Crippled 60000/3440 hp -48.1 x1-1 [intellect-60,luck-60,strength-60]",
                "5295 Melting 25000/6817 hp - x1-28 [damageIn+25,dodge-25] [damageIn+700,dodge-700]",
                "5549 Armor Cleave 5000/16308 hp - x1-1 [damageIn+100]",
                "5549 Poisoned 60000/32213 hp - x1-1 [] unknown?",
                // 14,314 attacks on the collectors' characters at one per 2.1 s for 1,480 casts (here without its rare long intervals): the average of 35.8 s holds the pauses between the fights.
                "5838 Silenced 3000/19901 hp - x1-1 [manaCost+5000]",
                // 100 stacks at once give 25; one more is a hundredth of it.
                "5950 Grace Shattered 20000/9860 hp - x100-101 [damageIn+25] [damageIn+25.25]?",
                "6030 Cleave 6000/7325 hp - x1-1 [damageIn+30]"
            ];
            Assert(read.SequenceEqual(expected), "The effects read from the data:\n  " + string.Join("\n  ", read));

            // Changes that do not agree are unknown, never an average; an aura on the monster itself is not one on the player.
            var db = Database();
            var change = db.CombatWorld!.Classes["Void Highlord"].StatChanges["Cleave@monster|apply|1"].Stats["$cai"];
            change.Add("0.3>0.4", 40);
            db.Monsters["id:6030"].Auras["Cleave"].IntervalSamples = 2;
            db.Monsters["id:5549"].Auras["Poisoned"].TargetType = "monster";
            // Prismata's Vulnerable as captured: a new one with 2 stacks adds another 0.5.
            db.Monsters["id:5295"].Auras["Vulnerable"] = new() { Name = "Vulnerable", CasterType = "monster", TargetType = "player", IsStacking = true, MaxStacksObserved = 2, DurationSeconds = 10, TimesSeen = 2800, IntervalSamples = 422, TotalIntervalMs = 422 * 73_300L };
            foreach (var stacks in new[] { 1, 2 })
            {
                var seen = new AuraStatChange { Observed = 8 };
                (seen.Stats["$cai"] = new()).Add("1>1.5", 8);
                db.CombatWorld!.Classes["Void Highlord"].StatChanges[$"Vulnerable@monster|apply|{stacks}"] = seen;
            }
            File.WriteAllText(file, JsonConvert.SerializeObject(db));
            catalog = GameDataCatalog.Load(file, null, includeContributions: false);
            var cleave = catalog.EffectsOf(catalog.Captured.Monsters["id:6030"]).Single();
            Assert(cleave is { Known: false, Cast: false } && cleave.Unknown.Single().Contains("$cai"), $"Changes that do not agree: {Text(cleave)} {string.Join(";", cleave.Unknown)}");
            Assert(catalog.EffectsOf(catalog.Captured.Monsters["id:5549"]).Single().Name == "Armor Cleave", "Only the auras on players count");
            var vulnerable = Text(catalog.EffectsOf(catalog.Captured.Monsters["id:5295"]).Single(e => e.Name == "Vulnerable"));
            Assert(vulnerable == "Vulnerable 10000/73300 hp - x1-2 [damageIn+50] [damageIn+100]", $"A new aura with 2 stacks: {vulnerable}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ---------------------------------------------------------------- fights

    internal sealed record Seen(long T, string Kind, int Actor, string Source, string Target, int Skill, string Name, long Amount, long Left, bool Crit, long Quantity, string Reason);

    internal static SimulationReport Fight(SimulationRunner runner, string dir, string name, string monster, string body, out List<Seen> events, string? className = null, int hp = 500_000_000,
        Action<Scenario>? change = null, string data = "gamedata.json", Func<GameDatabase>? database = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using System;
            using System.Linq;
            using Newtonsoft.Json.Linq;
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                private IScriptInterface Bot;
                private void Hit(int id, int seconds, params int[] skills)
                {
                    for (var i = 0; i < seconds * 10; i++)
                    {
                        if (Bot.Player.Alive && !Bot.Player.HasTarget) Bot.Combat.Attack(id);
                        foreach (var s in skills) Bot.Skills.UseSkill(s);
                        Bot.Sleep(100);
                    }
                }

                public void ScriptMain(IScriptInterface bot)
                {
                    Bot = bot;
                    {{body}}
                }
            }
            """);
        var file = Path.Combine(dir, data);
        if (!File.Exists(file))
            File.WriteAllText(file, JsonConvert.SerializeObject((database ?? Database)()));
        ItemSetup Worn(string item, string category, int? id = null) => new() { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
        var scenario = new Scenario
        {
            Name = "Monster effects",
            Player = new PlayerSetup { Level = 100, Class = className ?? Class, ClassRank = 10 },
            Location = new LocationSetup { Map = "zzeffects-1", Cell = "r1", Pad = "Left" },
            Inventory = [Worn(className ?? Class, "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["zzeffects"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = monster, Cell = "r1", MaxHP = hp, Level = 1 }] }
            },
            World = new WorldSetup { SynthesizeDrops = false, MonsterRespawnSeconds = 2 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
        };
        change?.Invoke(scenario);
        var timeline = Path.Combine(dir, name + ".jsonl");
        var report = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script, GameDataPath = file, SeedOverride = 5, ClassSpecsPath = Path.Combine(dir, "none.json"), TimelineOutputPath = timeline, Scenario = scenario
        });
        Assert(report.Outcome == SimulationOutcome.Completed, $"{name} must complete: {report.ExceptionText ?? report.StopReason} {string.Join("\n", report.CompileErrors)} {string.Join("\n", report.ScriptLogs.Select(l => l.Text))}");
        events = File.ReadAllLines(timeline).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")).Select(l => JsonNode.Parse(l)!).Select(n => new Seen((long)n["t"]!, (string)n["kind"]!, (int?)n["actor"] ?? 1,
            (string?)n["source"] ?? "", (string?)n["target"] ?? "", (int?)n["skill"] ?? -9, (string?)n["skillName"] ?? "", (long?)n["amount"] ?? 0, (long?)n["hpLeft"] ?? 0, (bool?)n["crit"] ?? false,
            (long?)n["quantity"] ?? 0, (string?)n["reason"] ?? "")).ToList();
        return report;
    }

    internal static List<long> On(List<Seen> events, string aura) => events.Where(e => e.Kind == "auraOn" && e.Name == aura).Select(e => e.T).ToList();
    internal static List<long> Off(List<Seen> events, string aura) => events.Where(e => e.Kind == "auraOff" && e.Name == aura).Select(e => e.T).ToList();
    private static string Log(SimulationReport r, string tag) => r.ScriptLogs.Select(l => l.Text).First(t => t.Contains(tag, StringComparison.Ordinal)) is var l ? l[(l.IndexOf(tag, StringComparison.Ordinal) + tag.Length)..].Trim() : "";

    /// <summary>The aura comes one interval after the fight starts and again every interval, stays for its time, and while it is on every crit heals; for a captured and for an uncaptured class.</summary>
    private static void TestTimeAndCrits(SimulationRunner runner, string dir)
    {
        foreach (var name in new[] { Class, Plain })
        {
            var r = Fight(runner, dir, name == Class ? "Crits" : "PlainCrits", "Escherion", "Hit(1, 100, 1); bot.Log($\"left={bot.Self.Auras.Count}\");", out var events, name);
            var fight = events.First(e => e.Kind == "skill").T;
            Assert(On(events, "Inverted").Select(t => t - fight).SequenceEqual([22_232, 44_464, 66_696, 88_928]), $"{name}: Inverted at {string.Join(" ", On(events, "Inverted").Select(t => t - fight))}");
            Assert(Off(events, "Inverted").SequenceEqual(On(events, "Inverted").Select(t => t + 4000)), $"{name}: Inverted ends after 4 s: {string.Join(" ", Off(events, "Inverted"))}");
            bool Under(Seen e) => On(events, "Inverted").Any(t => e.T > t && e.T < t + 4000);
            var heals = events.Where(e => e is { Kind: "heal", Target: "Escherion" }).ToList();
            var hits = events.Where(e => e is { Kind: "hit", Target: "Escherion" }).ToList();
            if (name == Class) // crits twice a hit: 3 hits less is one hit of healing
                Assert(heals.Count > 0 && heals.All(Under) && !hits.Any(h => h.Crit && Under(h)) && hits.Any(h => h.Crit) && hits.All(h => h.Amount > 0),
                    $"Only crits under the effect heal: {heals.Count} heals, {hits.Count(h => h.Crit && Under(h))} crits that hit");
            else // its crit multiplier is a little above 3, so a little is left, as for the StoneCrusher in the data (3.0111 > 0.0111)
            {
                double Crit(bool under) => hits.Where(h => h.Crit && Under(h) == under).Average(h => (double)h.Amount);
                Assert(heals.Count == 0 && Crit(true) < 0.4 * Crit(false), $"Its crits lose three hits: {Crit(true):0} against {Crit(false):0}");
            }
            Assert(heals.All(h => h.Left <= 500_000_000), "Never more than full HP");
            Assert(Log(r, "left=") == "0", "Nothing stays on the player");
            Assert(r.FinalState.MonsterEffects.Single() is { Monster: "Escherion", Effect: "Inverted", Casts: 4, Unknown: "" } && r.ToMarkdown().Contains("| Escherion | Inverted | 4 | crit +25 %, critDamage -300 % | - |"), "The report's table");
        }

        // At full HP there is nothing to heal, and a class that cannot crit goes on as before.
        Fight(runner, dir, "NoCrits", "Escherion", "Hit(1, 60, 1);", out var none, "Dot Bencher");
        Assert(On(none, "Inverted").Count == 2 && !none.Any(e => e.Kind == "heal" && e.Target == "Escherion"), "A class that never crits never heals the monster");
        Fight(runner, dir, "FullHp", "Escherion", "Hit(1, 60, 1);", out var full, hp: 100_000, change: s => s.World.MonsterRespawnSeconds = 1);
        Assert(full.Where(e => e.Kind == "heal" && e.Target == "Escherion").All(e => e.Left <= 100_000), "Healed at most to its maximum");
    }

    /// <summary>Each cast adds a stack with its measured step, and the hits the player takes grow by it. A hit chance lowered by an effect misses more, for the uncaptured class too.</summary>
    private static void TestStacksAndDamageTaken(SimulationRunner runner, string dir)
    {
        Fight(runner, dir, "Stacks", "Prismata", "Hit(1, 60, 1);", out var events, change: s => s.Player.MaxHealth = 100_000_000);
        var stacks = events.Where(e => e is { Kind: "auraOn", Name: "Melting" }).ToList();
        Assert(stacks.Select(s => s.Quantity).SequenceEqual(Enumerable.Range(1, stacks.Count).Select(i => (long)i)) && stacks.Count == 8, $"Melting stacks up: {string.Join(" ", stacks.Select(s => s.Quantity))}");
        double Taken(long from, long to) => events.Where(e => e is { Kind: "hit", Target: "player" } && e.T > from && e.T <= to).Average(e => e.Amount);
        var (before, late) = (Taken(0, stacks[0].T), Taken(stacks[5].T, stacks[7].T));
        Assert(late / before is > 2.1 and < 3.4, $"Six and seven stacks: +150 % to +175 % damage taken, got x{late / before:0.00}");

        foreach (var name in new[] { Class, Plain })
        {
            var r = Fight(runner, dir, name == Class ? "Misses" : "PlainMisses", "Chaos Lord You", "Hit(1, 300, 1);", out var hits, name);
            bool Under(Seen e) => On(hits, "Delusion").Any(t => e.T > t && e.T <= t + 10_000);
            double Share(bool under) => hits.Count(e => e.Kind == "miss" && e.Source == "player" && Under(e) == under) / (double)hits.Count(e => e.Kind is "miss" or "hit" && e.Source == "player" && Under(e) == under);
            Assert(Share(true) > Share(false) + 0.04, $"{name}: Delusion takes 20 % hit: {Share(true):P0} misses against {Share(false):P0}");
        }
    }

    /// <summary>"Cannot act while stoned": no skill, no auto attack, and both go on afterwards. A mana cost of 51 times its size stops every skill that has one, not the auto attack.</summary>
    private static void TestNoAction(SimulationRunner runner, string dir)
    {
        // Petrified is seen below 59.7 % HP only: the monster is brought there first.
        foreach (var ping in new int?[] { null, 200 })
        {
            Fight(runner, dir, "Stone" + (ping ?? 0), "Tibicenas", "Hit(1, 200, 1, 2);", out var events, hp: 6_000_000, change: s => s.World.PingMs = ping);
            var on = On(events, "Petrified");
            Assert(on.Count >= 2, $"Petrified {on.Count} times");
            foreach (var t in on)
            {
                var last = events.Last(e => e.T <= t && e is { Kind: "hit", Target: "Tibicenas" });
                Assert(last.Left <= 0.597 * 6_000_000 + 200_000, $"Petrified at {last.Left} HP");
                Assert(!events.Any(e => e is { Kind: "skill" } && e.T > t + (ping ?? 0) && e.T < t + 3000), $"No action while petrified (ping {ping})");
                if (events.Any(e => e.T > t + 6000 && e.Kind == "hit"))
                    Assert(events.Any(e => e is { Kind: "skill", Skill: 0 } && e.T >= t + 3000 && e.T < t + 6000), $"The auto attack goes on after it (ping {ping})");
            }
        }

        foreach (var enforced in new[] { false, true })
        {
            var r = Fight(runner, dir, enforced ? "SilencedMana" : "Silenced", "Vindicator Priest", "Hit(1, 90, 1, 2);", out var events, change: s => s.Player.EnforceMana = enforced);
            var on = On(events, "Silenced");
            Assert(on.Count >= 3, $"Silenced {on.Count} times");
            bool Under(Seen e) => on.Any(t => e.T > t && e.T < t + 3000);
            var uses = events.Where(e => e.Kind == "skill").ToList();
            Assert(!uses.Any(u => u.Skill == 1 && Under(u)) && uses.Any(u => u.Skill == 1 && !Under(u)), "A skill with a mana cost is refused while silenced, and only then");
            Assert(uses.Any(u => u.Skill == 0 && Under(u)) && uses.Any(u => u.Skill == 2 && Under(u)) && r.FinalState.SkillsRefusedForMana > 0, "The auto attack and a free skill go on");
        }
    }

    /// <summary>Half the Endurance for 8 s: less max HP, which comes back. Less haste: a longer attack interval, which comes back.</summary>
    private static void TestAttributes(SimulationRunner runner, string dir)
    {
        var r = Fight(runner, dir, "Endurance", "Ultra Chaos Dragon", """
            var full = bot.Player.MaxHealth; var least = full; var back = 0;
            for (var i = 0; i < 1000; i++) { Hit(1, 0); if (!bot.Player.HasTarget) bot.Combat.Attack(1); bot.Skills.UseSkill(1); bot.Sleep(100); if (bot.Player.MaxHealth < least) least = bot.Player.MaxHealth; back = bot.Player.MaxHealth; }
            bot.Log($"hp={full} {least} {back}");
            """, out var events, hp: 4_000_000);
        var hp = Log(r, "hp=").Split(' ').Select(int.Parse).ToArray();
        Assert(On(events, "Chaos Roar").Count == 1 && hp[1] < hp[0] && hp[2] == hp[0], $"Chaos Roar takes max HP for its time: {string.Join(" ", hp)}");

        Fight(runner, dir, "Haste", "Chaos Kraken", "Hit(1, 200);", out events);
        var on = On(events, "Sucker")[0];
        var autos = events.Where(e => e is { Kind: "skill", Skill: 0 }).Select(e => e.T).ToList();
        double Pace(long from, long to) => autos.Zip(autos.Skip(1)).Where(p => p.First >= from && p.Second <= to).Average(p => (double)(p.Second - p.First));
        Assert(Pace(on, on + 26_000) > 1.2 * Pace(0, on), $"Sucker slows the auto attack: {Pace(0, on):0} ms before, {Pace(on, on + 26_000):0} ms with it");
    }

    /// <summary>An effect nobody measured is on the player, comes with the server's packet and its text, changes nothing and is reported once.</summary>
    private static void TestUnknown(SimulationRunner runner, string dir)
    {
        var r = Fight(runner, dir, "Unknown", "Chaos Lord You", """
            var texts = new System.Collections.Generic.List<string>();
            bot.Events.ExtensionPacketReceived += p =>
            {
                var d = p["params"].dataObj;
                if ((string)d["cmd"] == "ct" && d["a"] != null)
                    foreach (var a in d["a"])
                        if ((string)a["cmd"] == "aura+" && a["auras"] != null)
                            foreach (var aura in a["auras"])
                                texts.Add($"{a["cInf"]}>{a["tInf"]} {aura["nam"]} {aura["dur"]} {aura["casterType"]} {aura["isNew"]} {aura["msgOn"]}");
            };
            var seen = false;
            for (var i = 0; i < 600; i++) { if (!bot.Player.HasTarget) bot.Combat.Attack(1); bot.Skills.UseSkill(1); bot.Sleep(100); seen |= bot.Self.HasActiveAura("Ataxia"); }
            bot.Log($"seen={seen}");
            bot.Log("packets=" + string.Join("|", texts));
            """, out _, hp: 3_000_000);
        Assert(Log(r, "seen=") == "True" && Log(r, "packets=").Contains("m:1>p:1 Ataxia 5 m True @Delusion mutates and reduces your Crit Chance!"), $"The script sees the aura and the packet: {Log(r, "packets=")}");
        var report = r.SynthesizedData.Where(s => s.Key == "monster-effect:ataxia").ToList();
        Assert(report.Single().Description is var text && text.Contains("Effect unknown") && text.Contains("reduces your Crit Chance"), "Reported once, with its text");
        Assert(!r.SynthesizedData.Any(s => s.Key == "monster-effect:delusion"), "A measured effect is not reported as unknown");
        Assert(r.FinalState.MonsterEffects.Single(e => e.Effect == "Ataxia") is { Does: "", Unknown.Length: > 0 }, "Its row in the report's table");

        // The same monster and luck with and without the unknown aura: the fight is the same.
        string Fingerprint(string data, Func<GameDatabase>? database)
        {
            var run = Fight(runner, dir, "Poison", "Slugbutter", "Hit(1, 100, 1);", out var events, data: data, database: database);
            return $"{run.FinalState.TotalDamageDealt} {string.Join(",", events.Where(e => e.Kind is "hit" or "miss" or "skill" && e.Target.Length > 0).Select(e => e.T + ":" + e.Amount))}";
        }
        Assert(Fingerprint("poison.json", () => Only("Poisoned")) == Fingerprint("nopoison.json", () => Only()), "An unknown effect changes nothing");
    }

    /// <summary>The clock starts with the fight: a monster that dies sooner never casts, no cast comes from a dead one, and the player's death takes the effects off.</summary>
    private static void TestDeaths(SimulationRunner runner, string dir)
    {
        var r = Fight(runner, dir, "Short", "Escherion", "Hit(1, 200, 1);", out var events, hp: 120_000);
        Assert(r.Kills > 20 && On(events, "Inverted").Count == 0, $"{r.Kills} short fights, {On(events, "Inverted").Count} casts");

        r = Fight(runner, dir, "Long", "Thronekeeper", "Hit(1, 300, 1);", out events, hp: 600_000);
        var deaths = events.Where(e => e is { Kind: "monsterDeath" }).Select(e => e.T).ToList();
        var casts = On(events, "Cleave");
        Assert(deaths.Count > 5 && casts.Count >= deaths.Count - 1, $"{deaths.Count} deaths, {casts.Count} casts");
        foreach (var t in casts)
        {
            var start = events.First(e => e.Kind == "skill" && e.T > deaths.Where(d => d <= t).DefaultIfEmpty(-1).Max()).T;
            Assert((t - start) % 7325 == 0 && t > start, $"A cast at {t}, {t - start} ms into its fight");
        }

        r = Fight(runner, dir, "Dying", "Prismata", "Hit(1, 120, 1); bot.Log($\"left={bot.Self.Auras.Count}\");", out events, change: s => { s.Player.MaxHealth = 900; s.World.PlayerRespawnSeconds = 10; });
        var died = events.First(e => e.Kind == "playerDeath").T;
        var melting = events.Where(e => e is { Kind: "auraOn", Name: "Melting" }).ToList();
        Assert(melting.Any(m => m.T < died) && Off(events, "Melting").Contains(died), "The player's death takes the effect off");
        Assert(melting.First(m => m.T > died).Quantity == 1, "The next fight starts with one stack");
    }

    /// <summary>A monster without effects: the run is the one of data without any effect, to the last byte of its timeline.</summary>
    private static void TestNothingWithout(SimulationRunner runner, string dir)
    {
        string Run(string data, Func<GameDatabase>? database)
        {
            var r = Fight(runner, dir, "Without", "Quiet Slime", "Hit(1, 60, 1, 2);", out _, hp: 400_000, data: data, database: database);
            Assert(r.FinalState.MonsterEffects.Count == 0 && !r.ToMarkdown().Contains("Effects of Monsters") && !r.SynthesizedData.Any(s => s.Key.StartsWith("monster-effect", StringComparison.Ordinal)), "Nothing about effects in the report");
            return string.Join("\n", File.ReadAllLines(Path.Combine(dir, "Without.jsonl")).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")));
        }
        Assert(Run("gamedata.json", null) == Run("noeffects.json", () => Only()), "A monster without effects must fight as before");
    }

    /// <summary>Two characters in one room: one clock, and each cast lands on one of them.</summary>
    private static void TestRoom(SimulationRunner runner, string dir)
    {
        var r = Fight(runner, dir, "Pair", "Thronekeeper", "bot.Sleep(2000); Hit(1, 200, 1);", out var events, change: s =>
        {
            s.Player.Username = "Aaone";
            s.Accounts = [new() { Name = "Bbtwo" }];
        });
        var casts = events.Where(e => e is { Kind: "auraOn", Name: "Cleave" }).ToList();
        var renewed = 0L;
        foreach (var all in new[] { r }.Concat(r.Accounts!.Select(a => a.Report)))
            renewed += all.FinalState.MonsterEffects.Sum(e => e.Casts);
        Assert(casts.Select(c => c.Actor).Distinct().Count() == 2 && casts.Select(c => c.T).Distinct().Count() == casts.Count, "Both get casts, never both at once");
        Assert(renewed is >= 26 and <= 27, $"One cast every 7.3 s for the room, not for each: {renewed} in 200 s");
    }

    private static void TestCrossProcess(string dir)
    {
        string Child()
        {
            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
            var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(typeof(MonsterEffectTests).Assembly.Location);
            psi.ArgumentList.Add(ChildArg);
            psi.ArgumentList.Add(dir);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(120_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new Exception("Monster effects child process timed out.");
            }
            var line = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
            Assert(process.ExitCode == 0 && line != null, $"Monster effects child failed (exit {process.ExitCode}): {stdout}\n{stderr.Result}");
            return line!;
        }
        var (first, second) = (Child(), Child());
        Assert(first == second, $"Cross-process results differ:\n  {first}\n  {second}");
        Console.WriteLine($"   OK: identical in 2 processes ({first})");
    }

    public static int RunChild(SkuaInstallation installation, string dir)
    {
        var r = Fight(new SimulationRunner(installation), dir, "Twin", "Prismata", """
            foreach (var id in new[] { 1, 2, 3 }) { bot.Combat.Attack(id); Hit(id, 40, 1, 2); }
            """, out _, change: s =>
        {
            s.World.PingMs = 200;
            s.Maps["zzeffects"].Monsters.AddRange([new() { Name = "Escherion", Cell = "r1", MaxHP = 500_000_000, Level = 1 }, new() { Name = "Chaos Lord You", Cell = "r1", MaxHP = 500_000_000, Level = 1 }]);
        });
        var text = string.Join("\n", File.ReadAllLines(Path.Combine(dir, "Twin.jsonl")).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")));
        Console.WriteLine($"FINGERPRINT {r.FinalState.TotalDamageDealt} {string.Join("/", r.FinalState.MonsterEffects.Select(e => e.Effect + e.Casts))} {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16]}");
        return 0;
    }

    // ---------------------------------------------------------------- data

    /// <summary>The database with only these effects of monsters.</summary>
    private static GameDatabase Only(params string[] effects)
    {
        var db = Database();
        foreach (var monster in db.Monsters.Values)
            foreach (var name in monster.Auras.Keys.Except(effects).ToList())
                monster.Auras.Remove(name);
        return db;
    }

    private static GameDatabase Database()
    {
        var db = JsonConvert.DeserializeObject<GameDatabase>(Captured)!;
        db.SchemaVersion = GameDatabase.CurrentSchemaVersion;
        CapturedSkillUseStats Uses(long uses, long crits, long damage) =>
            new() { Uses = uses, Results = uses, Hits = uses - crits, HitDamageSum = (uses - crits) * damage, Crits = crits, CritDamageSum = crits * damage * 2 };
        const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";
        foreach (var (name, crits) in new[] { (Class, 50), ("Dot Bencher", 0) })
        {
            var cls = new CapturedClassProfile
            {
                Name = name, ClassCategory = "M1",
                Skills =
                [
                    new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" },
                    new() { Slot = 1, SkillID = 2, Name = "Quick", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, MpCost = 5, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" },
                    new() { Slot = 2, SkillID = 3, Name = "Free", Type = "p", Ref = "a2", Damage = 1, CooldownMs = 2500, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" }
                ],
                Pairing = new()
            };
            cls.StatsByProfile[Gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
            cls.SkillCombatByProfile[Gear + "|I991"] = new()
            {
                ByActRef = { ["aa"] = Uses(100, crits, 10_000), ["a1"] = Uses(100, crits, 50_000), ["a2"] = Uses(100, crits, 20_000) },
                Weapon = new() { ItemID = 991, Range = 1 },
                Fights = new() { Windows = 18, WindowDamageSum = 6_600_000 }
            };
            db.Classes[cls.Name] = cls;
        }
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };
        return db;
    }

    /// <summary>Rows of gamedata.json (2026-12-24): the monsters' auras with their counts, and the stat changes some classes saw.</summary>
    private const string Captured = """
        {
          "Monsters": {
            "id:187": { "Key": "id:187", "ID": 187, "Name": "Escherion", "Level": 20, "MaxHP": 6000, "Auras": { "Inverted": { "Name": "Inverted", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 4, "TimesSeen": 1027, "IntervalSamples": 977, "TotalIntervalMs": 21720568, "MinBossHpPercent": 4.0, "MaxBossHpPercent": 100.0 } } },
            "id:570": { "Key": "id:570", "ID": 570, "Name": "Tibicenas", "Level": 40, "MaxHP": 45000, "Auras": { "Petrified": { "Name": "Petrified", "CasterType": "monster", "TargetType": "player", "Category": "stone", "DurationSeconds": 3, "TimesSeen": 107, "IntervalSamples": 80, "TotalIntervalMs": 2074976, "MinBossHpPercent": 1.9, "MaxBossHpPercent": 59.7 } } },
            "id:1287": { "Key": "id:1287", "ID": 1287, "Name": "Chaos Kraken", "Level": 50, "MaxHP": 365770, "Auras": { "Sucker": { "Name": "Sucker", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 30, "TimesSeen": 213, "IntervalSamples": 186, "TotalIntervalMs": 5041250, "MinBossHpPercent": 0.4, "MaxBossHpPercent": 97.0 } } },
            "id:1310": { "Key": "id:1310", "ID": 1310, "Name": "Ultra Chaos Dragon", "Level": 60, "MaxHP": 580000, "Auras": { "Chaos Roar": { "Name": "Chaos Roar", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 8, "TimesSeen": 255, "IntervalSamples": 63, "TotalIntervalMs": 3423624, "MinBossHpPercent": 0.0, "MaxBossHpPercent": 55.5 } } },
            "id:1770": { "Key": "id:1770", "ID": 1770, "Name": "Chaos Lord You", "Level": 60, "MaxHP": 100000, "Auras": {
              "Delusion": { "Name": "Delusion", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 10, "TimesSeen": 50, "IntervalSamples": 26, "TotalIntervalMs": 846985, "MinBossHpPercent": 0.6, "MaxBossHpPercent": 86.5 },
              "Ataxia": { "Name": "Ataxia", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 5, "TimesSeen": 21, "IntervalSamples": 5, "TotalIntervalMs": 128232, "MinBossHpPercent": 6.2, "MaxBossHpPercent": 77.6 } } },
            "id:4938": { "Key": "id:4938", "ID": 4938, "Name": "Champion Drakath", "Level": 100, "MaxHP": 20000000, "Auras": { "Crippled": { "Name": "Crippled", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 60, "TimesSeen": 5084, "IntervalSamples": 1272, "TotalIntervalMs": 4375252, "MinBossHpPercent": 10.0, "MaxBossHpPercent": 48.1 } } },
            "id:5295": { "Key": "id:5295", "ID": 5295, "Name": "Prismata", "Level": 80, "MaxHP": 500000, "Auras": { "Melting": { "Name": "Melting", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 25, "TimesSeen": 87487, "IsStacking": true, "MaxStacksObserved": 28, "IntervalSamples": 22555, "TotalIntervalMs": 153752495, "MinBossHpPercent": 0.0, "MaxBossHpPercent": 100.0 } } },
            "id:5549": { "Key": "id:5549", "ID": 5549, "Name": "Slugbutter", "Level": 80, "MaxHP": 600000, "Auras": {
              "Poisoned": { "Name": "Poisoned", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 60, "TimesSeen": 2223, "IntervalSamples": 853, "TotalIntervalMs": 27477767, "MinBossHpPercent": 1.1, "MaxBossHpPercent": 100.0 },
              "Armor Cleave": { "Name": "Armor Cleave", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 5, "TimesSeen": 7867, "IntervalSamples": 1625, "TotalIntervalMs": 26499938, "MinBossHpPercent": 0.1, "MaxBossHpPercent": 91.8 } } },
            "id:5838": { "Key": "id:5838", "ID": 5838, "Name": "Vindicator Priest", "Level": 80, "MaxHP": 150000, "Auras": { "Silenced": { "Name": "Silenced", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 3, "TimesSeen": 5512, "IntervalSamples": 3656, "TotalIntervalMs": 130760997, "MinBossHpPercent": 0.2, "MaxBossHpPercent": 100.0 } } },
            "id:5950": { "Key": "id:5950", "ID": 5950, "Name": "Grace Crystal", "Level": 80, "MaxHP": 400, "Auras": { "Grace Shattered": { "Name": "Grace Shattered", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 20, "TimesSeen": 472, "IsStacking": true, "MaxStacksObserved": 101, "IntervalSamples": 279, "TotalIntervalMs": 2750915, "MinBossHpPercent": 0.5, "MaxBossHpPercent": 83.8 } } },
            "id:6030": { "Key": "id:6030", "ID": 6030, "Name": "Thronekeeper", "Level": 80, "MaxHP": 300000, "Auras": { "Cleave": { "Name": "Cleave", "CasterType": "monster", "TargetType": "player", "DurationSeconds": 6, "TimesSeen": 2274, "IntervalSamples": 2269, "TotalIntervalMs": 16621518, "MinBossHpPercent": 0.3, "MaxBossHpPercent": 100.0 } } }
          },
          "CombatWorld": {
            "Monsters": {
              "id:5838": {
                "Intervals": { "1500": 109, "1600": 154, "1700": 234, "1800": 456, "1900": 753, "2000": 756, "2100": 442, "2200": 244, "2300": 156, "2400": 120, "2500": 80, "3900": 37, "4000": 41, "6000": 24 },
                "AggroAtDeath": { "1": 83, "2": 87, "3": 68, "4": 55 },
                "Hits": { "L91-100|Attack1": { "Hits": 7273, "Crits": 1112, "Misses": 1308, "Dodges": 3137 }, "L91-100|Attack2": { "Hits": 1484 } }
              }
            },
            "Auras": {
              "Ataxia@monster": { "Applied": { "aura+|new|self": 4 }, "Seconds": { "5": 4 }, "Texts": { "@Delusion mutates and reduces your Crit Chance!": 4 } },
              "Armor Cleave@monster": { "Applied": { "aura+|new|self": 1049 }, "Seconds": { "5": 1049 } },
              "Cleave@monster": { "Applied": { "aura+|new|self": 281, "aura+|renew|self": 286 }, "Seconds": { "6": 567 } },
              "Grace Shattered@monster": { "Applied": { "aura+|new|self": 12 }, "Seconds": { "20": 12 }, "Stacks": { "100": 12 }, "Texts": { "@The Grace Crystal shatters your defenses!": 12 } },
              "Inverted@monster": { "Applied": { "aura+|new|self": 26 }, "Seconds": { "4": 26 }, "Texts": { "@Escherion inverts your critical strikes... causing them to... heal???": 26 } },
              "Poisoned@monster": { "Applied": { "aura+|new|self": 243 }, "Seconds": { "60": 243 } },
              "Silenced@monster": { "Applied": { "aura+|new|self": 1480 }, "Seconds": { "3": 1480 }, "Texts": { "@You've been silenced. Mana is unusable!": 1480 } }
            },
            "Classes": {
              "ArchPaladin": { "StatChanges": {
                "Armor Cleave@monster|apply|1": { "Observed": 272, "Stats": { "$cai": { "0.1>1.1": 18, "0.3>1.3": 116 } } },
                "Chaos Roar@monster|apply|1": { "Observed": 13, "Stats": { "$END": { "434>218": 2 } } },
                "Delusion@monster|apply|1": { "Observed": 4 },
                "Grace Shattered@monster|apply|100": { "Observed": 3, "Stats": { "$cai": { "-0.15>0.1": 3 }, "$cpi": { "1>1.25": 3 } } },
                "Melting@monster|apply|1": { "Observed": 91, "Stats": { "$tdo": { "0.2623>0.0123": 15, "0.2726>0.0226": 10, "0.6067>0.3567": 14 }, "$cai": { "0.1>0.35": 36, "0.6>0.85": 47 } } },
                "Melting@monster|stack|2": { "Observed": 37, "Stats": { "$tdo": { "0.3123>0.0623": 3, "0.3567>0.1067": 13, "0.3691>0.1191": 20 }, "$cai": { "0.35>0.6": 29, "0.85>1.1": 8 } } },
                "Melting@monster|stack|20": { "Observed": 33, "Stats": { "$tdo": { "-4.1309>-4.3809": 14, "-4.1433>-4.3933": 17 }, "$cai": { "4.85>5.1": 32, "5.35>5.6": 1 } } },
                "Poisoned@monster|apply|1": { "Observed": 40 },
                "Sucker@monster|apply|1": { "Observed": 7, "Stats": { "$tha": { "0.9924>0.3924": 3 } } } } },
              "Kathool Adept": { "StatChanges": { "Silenced@monster|apply|1": { "Observed": 1175, "Stats": { "$cmc": { "0.67>50.67": 65, "1>51": 1080 } } } } },
              "Lord of Order": { "StatChanges": {
                "Chaos Roar@monster|apply|1": { "Observed": 2, "Stats": { "$END": { "274>137": 2 } } },
                "Crippled@monster|apply|1": { "Observed": 4, "Stats": { "$thi": { "10.5116>10.4649": 4 }, "$scm": { "6.2921>3.9556": 4 }, "$tha": { "0.9305>0.7321": 4 }, "$INT": { "398>159": 4 }, "$tdo": { "0.5192>0.4724": 4 }, "$LCK": { "613>245": 4 }, "$STR": { "197>79": 4 }, "$cmo": { "1.5054>1.2019": 4 }, "$ap": { "394>158": 4 }, "$cmi": { "0.1646>0.4681": 4 }, "$sp": { "1225>490": 4 }, "$tcr": { "0.3232>0.2298": 4 } } } } },
              "Martial Artist": { "StatChanges": {
                "Crippled@monster|apply|1": { "Observed": 1, "Stats": { "$tdo": { "0.9906>0.9267": 1 }, "$thi": { "0.5876>0.5237": 1 }, "$INT": { "205>82": 1 }, "$tcr": { "0.9368>0.7049": 1 }, "$STR": { "342>137": 1 }, "$ap": { "1271>509": 1 }, "$cmi": { "0.4097>0.5659": 1 }, "$scm": { "7.827>4.6333": 1 }, "$sp": { "410>164": 1 }, "$LCK": { "839>336": 1 }, "$tha": { "0.8091>0.7452": 1 } } } } },
              "Shaman": { "StatChanges": { "Inverted@monster|apply|1": { "Observed": 23, "Stats": { "$tcr": { "0.3637>0.6137": 9, "0.3852>0.6352": 14 }, "$scm": { "2.173>-0.827": 9, "2.6851>-0.3149": 14 } } } } },
              "StoneCrusher": { "StatChanges": { "Inverted@monster|apply|1": { "Observed": 2, "Stats": { "$tcr": { "0.212>0.462": 1 }, "$scm": { "3.0111>0.0111": 1 } } }, "Sucker@monster|apply|1": { "Observed": 11, "Stats": { "$tha": { "1.2101>0.6101": 4 } } } } },
              "Void Highlord": { "StatChanges": {
                "Cleave@monster|apply|1": { "Observed": 68, "Stats": { "$cai": { "-0.2>0.1": 44, "0.3>0.6": 17, "0.8>1.1": 2 } } },
                "Delusion@monster|apply|1": { "Observed": 2, "Stats": { "$thi": { "0.3128>0.1128": 1 } } } } }
            }
          }
        }
        """;
}
