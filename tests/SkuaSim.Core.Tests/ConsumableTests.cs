using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 115. Potions, elixirs, tonics and scrolls (World/SimWorld.Consumables.cs, Data/UsableItems.cs). Items, texts, actions and aura
/// counts are real ones from the collected data; the class is a fixture with round numbers. <c>SKUASIM_CORE_ONLY=consumables</c> runs it.
/// </summary>
internal static class ConsumableTests
{
    public const string ChildArg = "--consumables-fingerprint";

    private const string Class = "Item Bencher";
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";
    private const string Elixir = "Potent Battle Elixir", Honor = "Potent Honor Potion", Fate = "Fate Tonic", Body = "Basic Brave Tonic", Enrage = "Scroll of Enrage", Strange = "Zz Strange Potion";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("115. Testing consumables: potions, elixirs, tonics and scrolls...");
        var dir = Path.Combine(tempDir, "consumables");
        Directory.CreateDirectory(dir);
        TestTexts();
        TestCatalog();
        var runner = new SimulationRunner(installation);
        TestStackAndCooldown(runner, dir);
        TestEffects(runner, dir);
        TestAttributesAndDeath(runner, dir);
        TestUnknownAndTargets(runner, dir);
        TestUnchangedWithout(runner, dir);
        TestCoreBots(runner, dir);
        TestCrossProcess(dir);
    }

    // ---------------------------------------------------------------- texts and data

    private static string Mods(IEnumerable<StatMod> mods) => string.Join(",", mods.Select(m => $"{m.Stat}{m.Amount.Value:+0;-0}"));

    private static void TestTexts()
    {
        void Reads(string text, string mods, int? seconds, bool unknown = false, bool mana = false, bool health = false, string target = "")
        {
            var read = ConsumableText.Read(text);
            Assert(Mods(read.StatMods) == mods && Mods(read.TargetMods) == target && read.DurationMs == seconds * 1000L && read.Unknown.Count > 0 == unknown &&
                   read.RestoresAllMana == mana && read.RestoresAllHealth == health,
                $"'{text}' reads {Mods(read.StatMods)} / {Mods(read.TargetMods)} / {read.DurationMs} ms / unknown: {string.Join("; ", read.Unknown)}");
        }
        Reads("Use to increase your hit and critical strike chance by 5% for 5 minutes.", "hit+5,crit+5", 300);
        Reads("Use to increase your hit by 10% and critical strike chance by 5% for 10 minutes.", "hit+10,crit+5", 600);
        Reads("Use to increase your critical strike chance by 20%, but reduces your evasion by 5% for 15 minutes.", "crit+20,dodge-5", 900);
        Reads("Use to increase all damage by 75% but also increase all mana costs by 25% for 35 seconds.", "damageOut+75,manaCost+25", 35);
        Reads("Use to increase your physical damage by 28% but lower your critical strike damage by 10% for 15 minutes.", "physicalDamageOut+28,critDamage-10", 900);
        Reads("This potion grants an additional 15% Haste and 50% Evasion for 15 seconds when consumed.\r\n(potions must be equipped in order to be used from your Action Bar!).", "haste+15,dodge+50", 15);
        Reads("Restores all mana and reduces all mana costs by 50% for 15 seconds. (60 second cooldown)", "manaCost-50", 15, mana: true);
        Reads("Use to increase your healing potential by 55% but slightly increase all mana costs for 15 minutes.", "healOut+55", 900, unknown: true);
        Reads("\"This potion totally restores your health.\" -Grimskull", "", null, health: true);
        Reads("This potion boosts your Luck by 50%.", "luck+50", null);
        Reads("Restores a significant amount of health.", "", null, unknown: true);
        Reads("Use to increase your sparkle by 9% for 5 minutes.", "", 300, unknown: true);
        Reads("Your target is stunned for the duration but also takes 90% less damage from all attacks while ethereal.", "", null, unknown: true, target: "damageIn-90");
        Assert(ConsumableText.Read("  ").Unknown.Count == 0 && !ConsumableText.Read(null).HasEffect, "No text reads as nothing");
        Console.WriteLine("   OK: texts read by rule; amounts without a number stay unknown");
    }

    private static void TestCatalog()
    {
        var usables = new UsableItemCatalog(Database());
        UsableItem Get(string name) => usables.All.First(u => u.Name == name);
        string Auras(UsableItem u) => string.Join("; ", u.Auras.Select(a => $"{a.Name}@{(a.OnTarget ? "target" : "self")} {a.DurationMs / 1000} [{Mods(a.StatMods)}]"));

        Assert(Auras(Get(Fate)) == "Fate@self 900 [luck+20]", "Aura linked by equal counts: " + Auras(Get(Fate)));
        Assert(Auras(Get(Honor)) == "Potent Honor Malice@self 35 [damageOut+75,manaCost+25]" && Get(Honor).CooldownMs == 60000, "Honor: " + Auras(Get(Honor)));
        Assert(Auras(Get(Enrage)) == "Focus@target 6 []; Reckless@target 10 []" && Get(Enrage).NeedsTarget && !Get(Enrage).HasKnownEffect, "Enrage: " + Auras(Get(Enrage)));
        Assert(Get(Body) is { CooldownMs: 1000, CooldownNote: not null, NeedsTarget: false } && Auras(Get(Body)) == "Basic Brave@self 300 [endurance+8]",
            $"An uncaptured tonic follows the captured ones: {Auras(Get(Body))}, {Get(Body).CooldownMs} ({Get(Body).CooldownNote})");
        var copy = usables.Find(27206, "Potent Malice Potion", "Item")!;
        Assert(copy.HasKnownEffect && Auras(copy) == Auras(Get(Honor)), "A copy without a text uses the text of its action: " + Auras(copy));
        Assert(Get("Potion of Speed") is { HasKnownEffect: false, Unknown.Count: > 0 }, "A size without a duration changes nothing");
        Assert(usables.Find(30618, "(Necro) Scroll of Dark Arts", "Item") == null && usables.Find(12, "Fate Tonic", "Resource") == null, "Not usable: no action, or another category");
        Assert(usables.Find(999_001, Strange, "Item") is { HasKnownEffect: false, Kind: "potion" }, "An item the data does not know is usable by its name, effect unknown");

        // The same counts for two actions prove nothing.
        var twins = Database();
        twins.Classes[Class].Pairing!.ConsumableUses["413"] = twins.Classes[Class].Pairing!.ConsumableUses["351"];
        Assert(new UsableItemCatalog(twins).All.First(u => u.Name == Fate).Auras.Single() is { Name: "Fate" or Fate }, "An ambiguous link is not used");
        Console.WriteLine("   OK: auras from packets, sizes from texts, copies share their action, ambiguous links refused");
    }

    // ---------------------------------------------------------------- fights

    private static SimulationReport Fight(SimulationRunner runner, string dir, string name, string body, (string Name, int Count)[] items, int? ping = null, int? health = null, string? include = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            {{include}}
            using System.Linq;
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class {{name}}
            {
                private IScriptInterface Bot;
                private void Equip(string item) { Bot.Inventory.EquipUsableItem(Bot.Inventory.Items.First(i => i.Name == item)); Bot.Sleep(400); }
                private int Left(string item) => Bot.Inventory.GetQuantity(item);
                private string Own() => string.Join(",", Bot.Self.Auras.Select(a => a.Name + ":" + a.Duration));

                public void ScriptMain(IScriptInterface bot)
                {
                    Bot = bot;
                    {{body}}
                }
            }
            """);
        var data = Path.Combine(dir, "gamedata.json");
        if (!File.Exists(data))
            File.WriteAllText(data, Newtonsoft.Json.JsonConvert.SerializeObject(Database()));
        ItemSetup Worn(string item, string category, int? id = null) => new() { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
        var report = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script, GameDataPath = data, SeedOverride = 5, ClassSpecsPath = Path.Combine(dir, "none.json"),
            Scenario = new Scenario
            {
                Name = "Consumables",
                Player = new PlayerSetup { Level = 100, Class = Class, ClassRank = 10, Invulnerable = health == null },
                Location = new LocationSetup { Map = "zzbench", Cell = "r1", Pad = "Left" },
                Inventory = [Worn(Class, "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape"),
                    .. items.Select(i => new ItemSetup { Name = i.Name, Category = "Item", Quantity = i.Count })],
                Maps = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["zzbench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 1, MaxHP = 500_000_000, Level = health ?? 1 }] }
                },
                World = new WorldSetup { SynthesizeDrops = false, PingMs = ping },
                Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
            }
        });
        Assert(report.Outcome == SimulationOutcome.Completed, $"{name} must complete: {report.ExceptionText ?? report.StopReason ?? string.Join("\n", report.ScriptLogs.Select(l => l.Text))}");
        return report;
    }

    private static string Log(SimulationReport report, string tag) =>
        report.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.Contains(tag, StringComparison.Ordinal)) is { } line ? line[(line.IndexOf(tag, StringComparison.Ordinal) + tag.Length)..].Trim() : "?";

    private static void TestStackAndCooldown(SimulationRunner runner, string dir)
    {
        // Honor: 60 s cooldown (the class has a little haste), three in the stack.
        const string Body = """
            bot.Combat.Attack("Dummy");
            bot.Skills.UseSkill(5);
            bot.Sleep(700);
            bot.Log("empty=" + bot.Skills.CanUseSkill(1));
            Equip("Potent Honor Potion");
            bot.Log("worn=" + bot.Inventory.IsEquipped("Potent Honor Potion") + " cd=" + bot.Player.Skills[5].Cooldown);
            bot.Log("first=" + bot.Skills.UseSkill(5) + " gcd=" + bot.Skills.CanUseSkill(1));
            bot.Sleep(700);
            bot.Log("left=" + Left("Potent Honor Potion") + " auras=" + Own() + " has=" + bot.Self.HasActiveAura("potent honor malice"));
            bot.Sleep(10000);
            bot.Log("early=" + bot.Skills.CanUseSkill(5) + "/" + bot.Skills.UseSkill(5) + "/" + Left("Potent Honor Potion"));
            Equip("Potent Battle Elixir");
            bot.Log("carried=" + bot.Skills.CanUseSkill(5));
            Equip("Potent Honor Potion");
            for (int i = 0; i < 1400; i++) { bot.Skills.UseSkill(5); bot.Sleep(100); }
            bot.Log("end=" + Left("Potent Honor Potion") + "/" + bot.Inventory.Contains("Potent Honor Potion") + "/" + Left("Potent Battle Elixir") + "/" + bot.Skills.UseSkill(5));
            """;
        foreach (var ping in new int?[] { null, 300 })
        {
            var report = Fight(runner, dir, "Stack" + (ping ?? 0), Body, [(Honor, 3), (Elixir, 2)], ping);
            Assert(Log(report, "empty=") == "True", "An empty slot starts no global cooldown");
            Assert(Log(report, "worn=") == "True cd=60000", "Equipped with its own cooldown: " + Log(report, "worn="));
            Assert(Log(report, "first=") == "True gcd=False", "A use starts the global cooldown: " + Log(report, "first="));
            Assert(Log(report, "left=") == "2 auras=Potent Honor Malice:35 has=True", "One used, aura on: " + Log(report, "left="));
            Assert(Log(report, "early=") == "False/False/2", "On cooldown nothing is used: " + Log(report, "early="));
            Assert(Log(report, "carried=") == "False", "The running cooldown goes on over an item change");
            Assert(Log(report, "end=") == "0/False/2/False", "The stack ends, the slot is empty, the last cooldown still runs: " + Log(report, "end="));
            var used = report.FinalState.ConsumablesUsed;
            Assert(used.Count == 1 && used[0].Uses == 3 && used[0].Unknown == "" && report.FinalState.SkillUses[5] == 3, $"Three uses in the report: {used.Count}, {report.FinalState.SkillUses[5]}");
            var text = report.ToMarkdown();
            Assert(text.Contains("## Consumables") && text.Contains("| Potent Honor Potion (#11736) | 3 | 'Potent Honor Malice' for 35 s: damageOut +75 %, manaCost +25 % | - |"), "The report lists them");
        }
        Console.WriteLine("   OK: equip, use, stack, own cooldown, carried cooldown, empty slot; also with 300 ms ping");
    }

    private static long Damage(SimulationReport report) => report.FinalState.TotalDamageDealt;

    private static void TestEffects(SimulationRunner runner, string dir)
    {
        // The same rolls with and without the effect: the item is used before the fight, long after its global cooldown.
        SimulationReport With(string name, string? item, int seconds, int wait = 3000) => Fight(runner, dir, name,
            (item == null ? "bot.Sleep(400);" : $"Equip(\"{item}\"); bot.Skills.UseSkill(5);") +
            $" bot.Sleep({wait}); bot.Combat.Attack(\"Dummy\"); for (int i = 0; i < {seconds * 10}; i++) {{ bot.Skills.UseSkill(1); bot.Sleep(100); }}", item == null ? [] : [(item, 1)]);
        double Gain(string name, string item, int seconds) => Damage(With(name, item, seconds)) / (double)Damage(With("Plain" + seconds, null, seconds));

        var battle = Gain("Battle", Elixir, 60);
        Assert(battle is > 1.245 and < 1.255, $"25 % physical damage on a physical class: {battle:0.0000}");
        var magic = Gain("Magic", "Potent Malevolence Elixir", 60);
        Assert(magic == 1, $"Magic damage changes nothing for a physical class: {magic:0.0000}");
        var honor = Gain("Honor", Honor, 90); // 35 s from the use, 3.4 s of them before the fight
        Assert(honor is > 1.22 and < 1.31, $"75 % for about 32 of 90 s: {honor:0.000}");
        var crit = Gain("Crit", "Unstable Keen Elixir", 300);
        Assert(crit is > 1.14 and < 1.27, $"20 points of crit chance on hits that crit for twice the damage: {crit:0.000}");
        var haste = With("Haste", "Velocity Elixir", 120).FinalState.SkillUses;
        var slow = With("Plain120", null, 120).FinalState.SkillUses;
        Assert(haste[0] > slow[0] * 1.05 && haste[1] > slow[1] * 1.04, $"10 points of haste give more uses: {string.Join("/", haste)} against {string.Join("/", slow)}");
        var luck = Gain("Luck", Fate, 300);
        Assert(luck is > 1.005 and < 1.2, $"20 % luck raises the damage through the stat model: {luck:0.000}");
        Console.WriteLine($"   OK: battle x{battle:0.000}, honor x{honor:0.000}, crit x{crit:0.000}, luck x{luck:0.000}, haste {slow[0]}/{slow[1]} -> {haste[0]}/{haste[1]} uses");
    }

    private static void TestAttributesAndDeath(SimulationRunner runner, string dir)
    {
        var tonic = Fight(runner, dir, "Body", """
            int before = bot.Player.MaxHealth;
            Equip("Basic Brave Tonic");
            bot.Skills.UseSkill(5);
            bot.Sleep(1000);
            int during = bot.Player.MaxHealth;
            bot.Sleep(297000);
            int late = bot.Player.MaxHealth;
            bot.Sleep(4000);
            bot.Log("hp=" + (during > before) + "/" + (late == during) + "/" + (bot.Player.MaxHealth == before) + "/" + Own());
            """, [(Body, 1)]);
        Assert(Log(tonic, "hp=") == "True/True/True/", "Endurance raises the max HP for 300 s: " + Log(tonic, "hp="));

        // Death: the elixir carries the server's persist flag, the potion does not.
        var death = Fight(runner, dir, "Death", """
            Equip("Potent Battle Elixir");
            bot.Skills.UseSkill(5);
            bot.Sleep(2000);
            Equip("Potent Honor Potion");
            bot.Skills.UseSkill(5);
            bot.Sleep(500);
            bot.Log("alive=" + Own());
            bot.Combat.Attack("Dummy");
            for (int i = 0; i < 3000 && bot.Player.Alive; i++) bot.Sleep(10);
            bot.Log("dead=" + bot.Player.Alive + " " + Own());
            """, [(Elixir, 1), (Honor, 1)], health: 100_000);
        Assert(Log(death, "alive=") == "Potent Battle Elixir:900,Potent Honor Malice:35", "An elixir and a potion side by side: " + Log(death, "alive="));
        Assert(Log(death, "dead=") == "False Potent Battle Elixir:900", "Only the persistent aura outlives the death: " + Log(death, "dead="));
        Assert(death.SynthesizedData.Any(s => s.Key == "consumable-persist") && death.SynthesizedData.All(s => s.Key != "consumable-stacking"), "Persistence reported, no stacking question between kinds");

        var two = Fight(runner, dir, "Two", """
            Equip("Potent Battle Elixir"); bot.Skills.UseSkill(5); bot.Sleep(2500);
            Equip("Velocity Elixir"); bot.Skills.UseSkill(5); bot.Sleep(500);
            bot.Log("two=" + Own());
            """, [(Elixir, 1), ("Velocity Elixir", 1)]);
        Assert(Log(two, "two=").Split(',').Length == 2 && two.SynthesizedData.Count(s => s.Key == "consumable-stacking") == 1, "Two elixirs add up, reported once: " + Log(two, "two="));
        Console.WriteLine("   OK: attributes on and off again, persist over death, two of a kind reported");
    }

    private static void TestUnknownAndTargets(SimulationRunner runner, string dir)
    {
        var strange = Fight(runner, dir, "Strange", """
            Equip("Zz Strange Potion"); bot.Skills.UseSkill(5); bot.Sleep(500);
            bot.Log("after=" + Left("Zz Strange Potion") + "/" + Own());
            """, [(Strange, 2)]);
        Assert(Log(strange, "after=") == "1/", "Used up, no aura: " + Log(strange, "after="));
        Assert(strange.SynthesizedData.Any(s => s.Key == "consumable-effect:zz strange potion") && strange.FinalState.ConsumablesUsed.Single() is { Effect: "", Unknown: not "" }, "Unknown effect reported");

        var enrage = Fight(runner, dir, "Enrage", """
            Equip("Scroll of Enrage");
            bot.Log("alone=" + bot.Skills.UseSkill(5) + "/" + Left("Scroll of Enrage"));
            bot.Combat.Attack("Dummy");
            bot.Sleep(100);
            bot.Skills.UseSkill(5);
            bot.Sleep(500);
            bot.Log("target=" + Left("Scroll of Enrage") + "/" + string.Join(",", bot.Target.Auras.Select(a => a.Name + ":" + a.Duration)));
            bot.Sleep(7000);
            bot.Log("later=" + bot.Target.HasActiveAura("Focus") + "/" + bot.Target.HasActiveAura("Reckless"));
            """, [(Enrage, 2)]);
        Assert(Log(enrage, "alone=") == "True/2", "Without a target the scroll is kept: " + Log(enrage, "alone="));
        Assert(Log(enrage, "target=") == "1/Focus:6,Reckless:10" && Log(enrage, "later=") == "False/True", $"Auras on the monster: {Log(enrage, "target=")}, {Log(enrage, "later=")}");
        Assert(enrage.SynthesizedData.Any(s => s.Key == "consumable-effect:scroll of enrage"), "The scroll's weaker monster attacks have no size: reported");

        var packet = Fight(runner, dir, "Packet", """
            Equip("Fate Tonic");
            bot.Send.Packet("%xt%zm%unequipItem%1%11683%");
            bot.Log("packet=" + bot.Inventory.IsEquipped("Fate Tonic"));
            """, [(Fate, 1)]);
        Assert(Log(packet, "packet=") == "False", "unequipItem empties the slot");
        Console.WriteLine("   OK: unknown effects reported, scroll on the target, unequip packet");
    }

    private static void TestUnchangedWithout(SimulationRunner runner, string dir)
    {
        string Body(string more) => "bot.Combat.Attack(\"Dummy\"); for (int i = 0; i < 1200; i++) { bot.Skills.UseSkill(1); " + more + " bot.Sleep(50); }";
        string Result(SimulationReport r) => $"{Damage(r)}/{r.FinalState.PlayerCrits}/{r.FinalState.TotalHealingDone}/{string.Join("-", r.FinalState.SkillUses)}/{string.Join(",", r.SynthesizedData.Select(s => s.Key))}";
        var plain = Fight(runner, dir, "Without", Body(""), []);
        var owned = Fight(runner, dir, "Owned", "Equip(\"Potent Honor Potion\"); " + Body(""), [(Honor, 5)]);
        var empty = Fight(runner, dir, "Empty", Body("bot.Skills.UseSkill(5);"), []);
        Assert(Result(empty) == Result(plain), $"An empty slot 5 changes nothing: {Result(empty)} against {Result(plain)}");
        Assert(Damage(owned) == Damage(plain) && owned.FinalState.ConsumablesUsed.Count == 0, "An equipped, unused potion changes nothing");
        Assert(!plain.ToMarkdown().Contains("## Consumables", StringComparison.Ordinal), "No section without consumables");
        Console.WriteLine("   OK: identical without a used consumable");
    }

    // ---------------------------------------------------------------- the real CoreBots.UsePotion

    private static void TestCoreBots(SimulationRunner runner, string dir)
    {
        var report = Fight(runner, dir, "CorePotion", """
            var core = CoreBots.Instance;
            core.UsePotion();
            bot.Log("none=" + bot.Self.Auras.Count());
            Equip("Felicitous Philtre");
            core.UsePotion();
            bot.Sleep(500);
            bot.Log("used=" + Left("Felicitous Philtre") + "/" + Own());
            core.UsePotion();
            bot.Sleep(46000);
            bot.Log("two=" + Left("Felicitous Philtre") + "/" + Own());
            """, [("Felicitous Philtre", 3)], include: "//cs_include Scripts/CoreBots.cs");
        Assert(Log(report, "none=") == "0" && Log(report, "used=") == "2/Felicitous Philtre:45" && Log(report, "two=") == "2/",
            $"CoreBots.UsePotion: {Log(report, "none=")}, {Log(report, "used=")}, {Log(report, "two=")}");
        Console.WriteLine("   OK: the real CoreBots.UsePotion uses the item in the slot");
    }

    // ---------------------------------------------------------------- determinism across processes

    private static void TestCrossProcess(string dir)
    {
        string Child()
        {
            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
            var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(typeof(ConsumableTests).Assembly.Location);
            psi.ArgumentList.Add(ChildArg);
            psi.ArgumentList.Add(dir);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(120_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new Exception("Consumables child process timed out.");
            }
            var line = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
            Assert(process.ExitCode == 0 && line != null, $"Consumables child failed (exit {process.ExitCode}): {stdout}\n{stderr.Result}");
            return line!;
        }
        var (first, second) = (Child(), Child());
        Assert(first == second, $"Cross-process results differ:\n  {first}\n  {second}");
        Console.WriteLine($"   OK: identical in 2 processes ({first})");
    }

    public static int RunChild(SkuaInstallation installation, string dir)
    {
        var report = Fight(new SimulationRunner(installation), dir, "Twin", """
            foreach (var item in new[] { "Fate Tonic", "Potent Battle Elixir", "Potent Honor Potion" }) { Equip(item); bot.Skills.UseSkill(5); bot.Sleep(2000); }
            bot.Combat.Attack("Dummy");
            for (int i = 0; i < 1500; i++) { bot.Skills.UseSkill(1); bot.Skills.UseSkill(5); bot.Sleep(100); }
            """, [(Fate, 2), (Elixir, 2), (Honor, 9)], ping: 200);
        var text = $"{Damage(report)}|{report.FinalState.PlayerCrits}|{string.Join("/", report.FinalState.SkillUses)}|{report.EndScenario!.ToJson()}|{string.Join("|", report.SynthesizedData.Select(s => s.Key + s.Count + s.Description))}";
        Console.WriteLine($"FINGERPRINT {report.VirtualDuration.TotalMilliseconds} {Damage(report)} {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16]}");
        return 0;
    }

    // ---------------------------------------------------------------- data

    private static GameDatabase Database()
    {
        CapturedSkillUseStats Uses(long uses, long hits, long damage) =>
            new() { Uses = uses, Results = uses, Hits = hits, HitDamageSum = hits * damage, Crits = uses - hits, CritDamageSum = (uses - hits) * damage * 2 };
        var cls = new CapturedClassProfile
        {
            Name = Class, ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" },
                new() { Slot = 1, SkillID = 2, Name = "Quick", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" }
            ],
            Pairing = new()
        };
        cls.StatsByProfile[Gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
        cls.SkillCombatByProfile[Gear + "|I991"] = new()
        {
            ByActRef = { ["aa"] = Uses(100, 90, 10_000), ["a1"] = Uses(100, 90, 50_000) },
            Weapon = new() { ItemID = 991, Range = 1 },
            Fights = new() { Windows = 18, WindowDamageSum = 6_600_000 }
        };
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        db.Classes[cls.Name] = cls;
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };

        void Item(int id, string name, string link, string file, string meta, string text) =>
            db.Items[id] = new() { ID = id, Name = name, Category = "Item", FileLink = link, FileName = file, Meta = meta, Description = text, MaxStack = 99 };
        Item(11683, Fate, "tonic", "ict", "351", "Use to increase your luck by 20% for 15 minutes.");
        Item(11623, "Might Tonic", "tonic", "ict", "291", "Use to increase your strength by 20% for 15 minutes.");
        Item(11637, Body, "tonic", "ict", "305", "Use to increase your endurance by 8% for 5 minutes.");
        Item(11741, Elixir, "elixir", "ice", "413", "Use to increase your physical damage by 25% for 15 minutes.");
        Item(11745, "Potent Malevolence Elixir", "elixir", "ice", "418", "Use to increase your magic damage by 25% for 15 minutes.");
        Item(11689, "Velocity Elixir", "elixir", "ice", "357", "Use to increase your haste by 10% for 15 minutes.");
        Item(11706, "Unstable Keen Elixir", "elixir", "ice", "374", "Use to increase your critical strike chance by 20%, but reduces your evasion by 5% for 15 minutes.");
        Item(11736, Honor, "potion", "icb1", "400", "Use to increase all damage by 75% but also increase all mana costs by 25% for 35 seconds.");
        Item(27206, "Potent Malice Potion", "potion", "icb1", "400", "");
        Item(7539, "Felicitous Philtre", "potion", "icb3", "214", "This potion boosts your Luck by 50%.");
        Item(5575, "Potion of Speed", "potion", "icb1", "205", "This potion grants 20% additional haste when consumed.\n(potions must be equipped in order to be used from your Action Bar!)");
        Item(12917, Enrage, "scroll", "iwd1", "517", "This spell forces your target to focus their attacks on you and causes them to attack recklessly lowering their damage for 10 seconds. (Taunt effects do not work on players.)");
        Item(30618, "(Necro) Scroll of Dark Arts", "", "", "AutoAdd", "Required to create the Necrotic Sword of Doom.");

        // The captured actions (seia "o") and, per class, the uses of each and the auras applied from slot 5.
        void Action(int id, int cooldown, string target, long uses, params (string Aura, string On, int Seconds)[] auras)
        {
            db.CombatWorld.Consumables[id.ToString()] = new() { Fields = { ["cd"] = cooldown, ["tgt"] = target, ["id"] = id, ["mp"] = 0 } };
            cls.Pairing.ConsumableUses[id.ToString()] = uses;
            foreach (var (aura, on, seconds) in auras)
            {
                cls.Pairing.SkillAuras[$"i1>{aura}@{on}"] = new() { Applied = uses };
                cls.Auras[aura] = new() { Name = aura, TargetScope = on, DurationSeconds = seconds, TimesSeen = uses };
            }
        }
        Action(351, 1000, "s", 98, ("Fate", "self", 900));
        Action(291, 1000, "s", 31, ("Might", "self", 900));
        Action(413, 1000, "s", 111, (Elixir, "self", 900));
        Action(418, 1000, "s", 59, ("Potent Malevolence Elixir", "self", 900));
        Action(400, 60000, "s", 300, ("Potent Honor Malice", "self", 35));
        Action(214, 60000, "s", 217, ("Felicitous Philtre", "self", 45));
        Action(517, 20000, "h", 214, ("Focus", "monster", 6), ("Reckless", "monster", 10));
        return db;
    }
}
