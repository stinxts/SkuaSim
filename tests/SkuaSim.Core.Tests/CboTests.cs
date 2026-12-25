using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>114. CoreBots settings (CBO), private user folders, live class swaps and the Skua options with an effect.</summary>
internal static class CboTests
{
    public const string ChildArg = "--cbo-fingerprint";

    private const string Solo = "Void Highlord";
    private const string Farm = "Legion Revenant";
    private const string Start = "ArchPaladin";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("114. Testing CoreBots settings (CBO), private folders, class swaps and Skua options...");
        var runner = new SimulationRunner(installation);
        var dir = Path.Combine(tempDir, "cbo");
        Directory.CreateDirectory(dir);

        TestFileAndMap(dir);
        TestRunsWithCbo(runner, dir);
        TestSwapRestores(installation, runner, dir);
        TestOptions(runner, dir);
        TestCrossProcess(dir);
    }

    // ---------------------------------------------------------------- the settings file

    private static Dictionary<string, JsonElement> Map(params (string Key, object Value)[] values) =>
        values.ToDictionary(v => v.Key, v => JsonSerializer.SerializeToElement(v.Value), StringComparer.OrdinalIgnoreCase);

    private static void TestFileAndMap(string dir)
    {
        var file = Path.Combine(dir, "CBO_Storage(SecretAccount42).txt");
        File.WriteAllText(file, "SoloClassSelect: File Solo\r\nHelm1Select: \r\nActionDelayNr: 700\r\nMy_Script_Key: a: b\r\nodd line\r\n");
        var before = File.ReadAllBytes(file);
        var problems = new List<string>();
        var scenario = new Scenario { CboFile = file, Cbo = Map(("soloclassselect", "Map Solo"), ("RestCheck", true), ("ZKey", 5), ("Bad:Key", "x"), ("Multi", "a\nb")) };
        var lines = CboSettings.Resolve(scenario, problems);
        Assert(lines.SequenceEqual(new[] { "SoloClassSelect: Map Solo", "Helm1Select: ", "ActionDelayNr: 700", "My_Script_Key: a: b", "odd line", "RestCheck: True", "ZKey: 5" }),
            "Merged lines: " + string.Join(" | ", lines));
        Assert(problems.Count == 2, "A key with ':' and a value with a line break are refused: " + string.Join(" | ", problems));
        Assert(CboSettings.Read(lines, "SoloClassSelect") == "Map Solo" && CboSettings.Read(lines, "ActionDelay") == "700" && CboSettings.Read(lines, "Helm1Select") == null,
            "Read like CoreBots (StartsWith, empty = unset)");
        Assert(File.ReadAllBytes(file).SequenceEqual(before), "The CBO file is only read");

        // A relative cboFile is looked for beside the scenario file; a missing one is reported without its name.
        var relative = new Scenario { CboFile = Path.GetFileName(file), SourcePath = Path.Combine(dir, "s.json") };
        Assert(CboSettings.Resolve(relative, problems = new()).Count == 5 && problems.Count == 0, "Relative cboFile beside the scenario");
        CboSettings.Resolve(new Scenario { CboFile = Path.Combine(dir, "CBO_Storage(Missing99).txt") }, problems = new());
        Assert(problems.Count == 1 && !problems[0].Contains("Missing99", StringComparison.Ordinal), "A missing file is reported without its name: " + string.Join(" | ", problems));
        Assert(CboSettings.ParseFile(file, problems)["My_Script_Key"].GetString() == "a: b", "Unknown keys are kept whole");
        Assert(!CboSettings.IsGiven(new Scenario()) && CboSettings.IsGiven(new Scenario { Cbo = new() }), "Given only with cbo or cboFile");
        Console.WriteLine("   OK: merge order, unknown keys kept, read-only, no file name in errors");
    }

    // ---------------------------------------------------------------- runs with the real CoreBots.cs

    private static string WriteScript(string dir, string marker)
    {
        var script = Path.Combine(dir, "CboBot.cs");
        File.WriteAllText(script, """
        //cs_include Scripts/CoreBots.cs
        using System.IO;
        using System.Linq;
        using Skua.Core.Interfaces;
        using Skua.Core.Models;

        public class CboBot
        {
            public IScriptInterface Bot => IScriptInterface.Instance;
            public CoreBots Core => CoreBots.Instance;

            public void ScriptMain(IScriptInterface bot)
            {
                Core.SetOptions();
                Bot.Log($"cbo active={Core.CBO_Active()} solo={Core.SoloClass}/{Core.SoloUseMode} farm={Core.FarmClass}/{Core.FarmUseMode} dodge={Core.DodgeClass}");
                Bot.Log($"cbo path={Core.CBO_Path()}");
                File.WriteAllText(Path.Combine(ClientFileSources.SkuaOptionsDIR, "MARKER-a.txt"), "x");
                var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skua", "options");
                Directory.CreateDirectory(legacy);
                File.WriteAllText(Path.Combine(legacy, "MARKER-b.txt"), "x");
                Core.EquipClass(ClassType.Solo);
                Snap("solo");
                Core.EquipClass(ClassType.Farm);
                Snap("farm");
                Core.EquipClass(ClassType.Solo);
                Snap("solo2");
                Core.SetOptions(false);
            }

            private void Snap(string tag) =>
                Bot.Log($"{tag}: class={Bot.Player.CurrentClass?.Name} maxHp={Bot.Player.MaxHealth} mp={Bot.Player.Mana} timer={Bot.Skills.TimerRunning} skills={string.Join("/", Bot.Player.Skills.Select(s => s.Name))}");
        }
        """.Replace("MARKER", marker));
        return script;
    }

    private static Scenario CoreScenario(string username) => new()
    {
        Name = "CBO test",
        Player = new PlayerSetup { Username = username, Level = 100, Class = Start, IsMember = false },
        Inventory =
        [
            new() { Name = Solo, Category = "Class" },
            new() { Name = "Plain Helm", Category = "Helm" }
        ],
        Bank = [new() { Name = Farm, Category = "Class" }],
        Limits = new LimitsSetup { MaxVirtualMinutes = 20 }
    };

    private static void TestRunsWithCbo(SimulationRunner runner, string dir)
    {
        var id = Guid.NewGuid().ToString("N")[..10]; // names the user's real folders cannot hold; not used by any roll
        var user = "CboTester" + id;
        var marker = "skuasim-test-" + id;
        var script = WriteScript(dir, marker);
        var options = SkuaSim.Runtime.SimHooks.SkuaOptionsDIR; // outside a run: the real folder
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        bool RealTouched() =>
            (Directory.Exists(options) && Directory.EnumerateFiles(options, $"*{id}*").Any()) ||
            File.Exists(Path.Combine(appData, "Skua", "options", marker + "-b.txt"));

        // Without cbo: CoreBots' defaults, as before.
        var plain = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = CoreScenario(user), SeedOverride = 7 });
        var plainLog = string.Join("\n", plain.ScriptLogs.Select(l => l.Text));
        Assert(plain.Outcome == SimulationOutcome.Completed, $"Plain run: {plain.Outcome} {plain.ExceptionText ?? plain.StopReason}\n{plainLog}");
        Assert(plainLog.Contains("cbo active=False solo=/Base farm=/Base dodge="), "Defaults without cbo:\n" + plainLog);
        Assert(plain.CboInfo == null && plain.ScenarioProblems.Count == 0, "No CBO section without cbo");
        Assert(!RealTouched(), "A run without cbo wrote into the user's folders");

        // With a file (named like an account) and overrides: the scenario's values win; a missing class and item are reported.
        var file = Path.Combine(dir, "CBO_Storage(SecretAccount42).txt");
        var text = $"SoloClassSelect: {Solo}\r\nSoloModeSelect: Base\r\nFarmClassSelect: Wrong Class\r\nFarmModeSelect: Farm\r\nDisableAutoEnhance: True\r\n" +
                   "HelmDodgeSelect: Old Key Helm\r\nBossClassSelect: \r\n";
        File.WriteAllText(file, text);
        var scenario = CoreScenario(user);
        scenario.CboFile = file;
        scenario.Cbo = Map(("FarmClassSelect", Farm), ("DodgeClassSelect", "Missing Class"), ("SoloEquipCheck", true), ("Weapon1Select", "Missing Sword"), ("Helm1Select", "Plain Helm"));
        var trace = Path.Combine(dir, "trace.jsonl");
        var report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 7, TraceOutputPath = trace });
        var log = string.Join("\n", report.ScriptLogs.Select(l => l.Text));
        Assert(report.Outcome == SimulationOutcome.Completed, $"CBO run: {report.Outcome} {report.ExceptionText ?? report.StopReason}\n{log}");
        Assert(log.Contains($"cbo active=True solo={Solo}/Base farm={Farm}/Farm dodge=Missing Class"), "Settings read, map wins over file:\n" + log);
        Assert(log.Contains(@"cbo path=<run-folder>\VibeSkua\options\CBO_Storage(" + user + ").txt"), "The private path is shown as <run-folder>:\n" + log);
        Assert(File.ReadAllText(file) == text, "The CBO file must not change (CoreBots migrates its private copy only)");
        Assert(!RealTouched(), "A run with cbo wrote into the user's folders");

        Assert(report.ScenarioProblems.Any(p => p.Contains("DodgeClassSelect") && p.Contains("Missing Class")), "Missing class reported: " + string.Join(" | ", report.ScenarioProblems));
        Assert(report.ScenarioProblems.Any(p => p.Contains("Weapon1Select") && p.Contains("Missing Sword")), "Missing gear reported");
        Assert(!report.ScenarioProblems.Any(p => p.Contains("Plain Helm") || p.Contains(Farm) || p.Contains("Solo")), "Owned items are not problems: " + string.Join(" | ", report.ScenarioProblems));
        Assert(!report.FinalState.Inventory.Any(i => i.Name is "Missing Class" or "Missing Sword"), "Nothing is added silently");
        var markdown = report.ToMarkdown();
        Assert(markdown.Contains("## Scenario Problems") && markdown.Contains($"Solo {Solo} (Base), Farm {Farm} (Farm), Dodge Missing Class"), "Report section and summary:\n" + markdown[..Math.Min(1500, markdown.Length)]);

        // The swaps CoreBots made.
        string Line(string tag) => report.ScriptLogs.Select(l => l.Text).First(t => t.Contains(tag + ": class="));
        Assert(Line("solo").Contains($"class={Solo} ") && Line("farm").Contains($"class={Farm} ") && Line("solo2").Contains($"class={Solo} "), "Swaps:\n" + log);
        var soloState = Line("solo")[(Line("solo").IndexOf("maxHp", StringComparison.Ordinal))..];
        Assert(Line("solo2").EndsWith(soloState, StringComparison.Ordinal), "Swapping back restores HP, mana, timer and skills:\n" + log);
        Assert(Line("solo")[(Line("solo").IndexOf("skills=", StringComparison.Ordinal))..] != Line("farm")[(Line("farm").IndexOf("skills=", StringComparison.Ordinal))..], "Other class, other skills:\n" + log);
        var events = File.ReadAllText(trace);
        // The trace is JSON, so the quotes of the message are escaped.
        Assert(events.Contains($"{Solo}/Base"), "Rotation of the solo class loaded with its CBO mode");
        Assert(events.Contains($"{Farm}/Base (no \\u0027Farm\\u0027 mode"), "Rotation of the farm class asked for its CBO mode");
        Assert(report.FinalState.Inventory.Any(i => i.Name == Farm), "CoreBots took the farm class from the bank");

        var exported = report.EndScenario!.ToJson();
        foreach (var (name, content) in new[] { ("markdown", markdown), ("json", report.ToJson()), ("trace", events), ("export", exported) })
        {
            Assert(!content.Contains("SecretAccount42", StringComparison.OrdinalIgnoreCase), $"The account name of the CBO file must not reach the {name}");
            Assert(!content.Contains("SkuaSim\\\\run-", StringComparison.Ordinal) && !content.Contains(@"SkuaSim\run-", StringComparison.Ordinal), $"The private path must not reach the {name}");
        }
        var back = JsonSerializer.Deserialize<Scenario>(exported, Scenario.JsonOptions)!;
        Assert(back.CboFile == null && back.Cbo!["SoloClassSelect"].GetString() == Solo && back.Cbo["FarmClassSelect"].GetString() == Farm, "Export stores the values, not the path");
        Console.WriteLine("   OK: defaults unchanged, file and map, real folders untouched, missing class and gear reported, swaps there and back, no account name");
    }

    // ---------------------------------------------------------------- the stats of a swap

    private static (SimContext Context, SimClock Clock, SimulationTrace Trace) NewWorld(SkuaInstallation installation, SimulationRunner runner, Scenario scenario)
    {
        var clock = new SimClock(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        var trace = new SimulationTrace(null, () => clock.NowMs, ms => clock.Format(ms));
        var catalog = GameDataCatalog.Load(runner.FindDefaultGameDataPath(), installation.QuestDataFile);
        var ctx = new SimContext(scenario, catalog, clock, trace, 7, installation.Flavor);
        ctx.World.InitializeFromScenario();
        return (ctx, clock, trace);
    }

    private static void TestSwapRestores(SkuaInstallation installation, SimulationRunner runner, string dir)
    {
        var (ctx, _, trace) = NewWorld(installation, runner, CoreScenario("SimPlayer"));
        using var _trace = trace;
        var world = ctx.World;
        var solo = world.Inventory.First(i => i.Name == Solo);
        var start = world.Inventory.First(i => i.Name == Start);
        string State()
        {
            var p = world.CombatProfile;
            return $"{world.CurrentClass!.Name} hp={world.MaxHealth} dps={p.EffectiveDps:0.###} measured={p.MeasuredDamage != null} mana={p.MeasuredMana != null} " +
                   $"rank={world.ClassRank} skills={string.Join("/", world.Skills.Select(s => s.Name))}";
        }
        var first = State();
        Assert(world.Equip(solo.ID), "Equip the other class");
        var other = State();
        Assert(world.Equip(start.ID), "Equip the first class again");
        Assert(State() == first, $"Swapping back restores the class state:\n  {first}\n  {State()}");
        Assert(other != first, "Another class has another state: " + other);

        // An enhancement replaces the old one, proc included (a weapon with an Awe proc loses it with a plain enhancement).
        var captured = ctx.Catalog.Captured.Shops.SelectMany(s => s.Value.Items.Select(i => (Shop: s.Key, Item: i)))
            .FirstOrDefault(x => x.Item.EnhancementPatternID > 0 && x.Item.ProcID == 0 && x.Item.Level is > 0 and <= 100 && !x.Item.Upgrade && x.Item.Cost <= 100_000);
        if (captured.Item != null && world.Inventory.FirstOrDefault(i => i.Equipped && i.ItemGroup == "Weapon") is { } weapon)
        {
            weapon.ProcID = 4;
            Assert(world.EnhanceItem(weapon.ID, captured.Item.ID, captured.Shop), "Enhance with a captured plain enhancement");
            Assert(weapon.ProcID == 0, "A plain enhancement removes the old proc");
        }
        else
            Console.WriteLine("   (skipped: no captured plain enhancement or no weapon in this data)");
        Console.WriteLine($"   OK: swap there and back restores ({first[..first.IndexOf(" skills", StringComparison.Ordinal)]})");
    }

    // ---------------------------------------------------------------- options

    private static void TestOptions(SimulationRunner runner, string dir)
    {
        var script = Path.Combine(dir, "OptionsBot.cs");
        File.WriteAllText(script, """
        using System.Linq;
        using Skua.Core.Interfaces;

        public class OptionsBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Options.PrivateRooms = true;
                bot.Options.PrivateNumber = 777777;
                bot.Map.Join("optmap");
                bot.Log($"room={bot.Map.RoomNumber}");
                bot.Options.PrivateRooms = false;
                bot.Map.Join("optmap2");
                bot.Log($"public={bot.Map.RoomNumber != 777777}");
                bot.Map.Join("optmap");

                bot.Sleep(2000);
                bot.Log($"combatBefore={bot.Player.InCombat}");
                bot.Options.AggroMonsters = true;
                bot.Sleep(2000);
                bot.Log($"combatAggro={bot.Player.InCombat} hurt={bot.Player.Health < bot.Player.MaxHealth}");
                bot.Options.AggroMonsters = false;
                bot.Map.Jump("Far", "Left", false);
                bot.Sleep(1000);
                bot.Log($"combatAfter={bot.Player.InCombat}");

                bot.Drops.Start();
                bot.Map.Jump("Enter", "Spawn", false);
                bot.Kill.Monster("Opt Slime");
                bot.Sleep(3000);
                bot.Log($"token={bot.Inventory.GetQuantity("Shiny Token")} rock={bot.Inventory.GetQuantity("Plain Rock")} waiting={string.Join(",", bot.Drops.CurrentDrops.OrderBy(d => d))}");

                bot.Quests.EnsureAccept(990701);
                bot.Quests.Complete(990701);
                bot.Log($"reaccepted={bot.Quests.IsInProgress(990701)}");
                bot.Lite.ReacceptQuest = true;
                bot.Quests.EnsureAccept(990701);
                bot.Quests.Complete(990701);
                bot.Log($"reacceptedLite={bot.Quests.IsInProgress(990701)}");

                bot.Options.LagKiller = false;
                bot.Options.WalkSpeed = 20;
                bot.Lite.UntargetDead = true;
                bot.Lite.HidePlayers = false;

                bot.Options.JoinMapTries = 4;
                bot.Map.Join("vipmap");
                bot.Log($"refused={bot.Map.Name}");

                bot.Hunt.Monster("Opt Bat");
                bot.Options.HuntDelay = 30000;
                var before = System.Environment.TickCount64;
                bot.Hunt.Monster("Opt Slime");
                bot.Log($"huntMs={System.Environment.TickCount64 - before}");
            }
        }
        """);
        var quests = Path.Combine(dir, "QuestData.json");
        File.WriteAllText(quests, """[ { "ID": 990701, "Name": "Zz Cbo Errand", "Requirements": [], "Rewards": [], "AcceptRequirements": [] } ]""");

        SimulationReport Go(params (string, object)[] botOptions)
        {
            var scenario = new Scenario
            {
                Name = "options",
                Player = new PlayerSetup { Level = 100, Class = Start, IsMember = false, MaxHealth = 50_000, DamagePerSecond = 4_000 },
                // The house item carries the AC flag to the drop of the same name.
                House = [new() { Name = "Shiny Token", Coins = true }],
                Maps = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["optmap"] = new MapSetup
                    {
                        Cells = ["Enter", "Far"],
                        Monsters =
                        [
                            new() { Name = "Opt Slime", MaxHP = 3_000, Level = 20, Drops = new() { ["Shiny Token"] = 1.0, ["Plain Rock"] = 1.0 } },
                            new() { Name = "Opt Bat", Cell = "Far", MaxHP = 1_000, Level = 20 }
                        ]
                    },
                    ["optmap2"] = new MapSetup { Cells = ["Enter"] },
                    ["vipmap"] = new MapSetup { Cells = ["Enter"] }
                },
                World = new WorldSetup { MemberOnlyMaps = ["vipmap"], MonsterRespawnSeconds = 2 },
                Limits = new LimitsSetup { MaxVirtualMinutes = 20 }
            };
            foreach (var (name, value) in botOptions)
                scenario.BotOptions[name] = JsonSerializer.SerializeToElement(value);
            var report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 7, QuestDataPath = quests });
            var errors = report.ExceptionText ?? report.StopReason;
            Assert(report.Outcome == SimulationOutcome.Completed, $"Options run: {report.Outcome} {errors}\n{string.Join("\n", report.ScriptLogs.Select(l => l.Text))}");
            return report;
        }

        static string Value(SimulationReport r, string prefix) => r.ScriptLogs.Select(l => l.Text).Select(t => t[(t.IndexOf(prefix, StringComparison.Ordinal) is var at && at >= 0 ? at : t.Length)..]).First(t => t.Length > 0);

        var normal = Go();
        var log = string.Join("\n", normal.ScriptLogs.Select(l => l.Text));
        Assert(Value(normal, "room=") == "room=777777" && Value(normal, "public=") == "public=True", "PrivateRooms and PrivateNumber:\n" + log);
        Assert(Value(normal, "combatBefore=") == "combatBefore=False" && Value(normal, "combatAggro=") == "combatAggro=True hurt=True" && Value(normal, "combatAfter=") == "combatAfter=False", "AggroMonsters:\n" + log);
        Assert(Value(normal, "token=") == "token=1 rock=0 waiting=Plain Rock", "AcceptACDrops (on by default) takes the AC drop only:\n" + log);
        Assert(Value(normal, "reaccepted=") == "reaccepted=False" && Value(normal, "reacceptedLite=") == "reacceptedLite=True", "Bot.Lite.ReacceptQuest:\n" + log);
        // Three, not four: ScriptMap._Join counts "++i < JoinMapTries", so the last try is never made.
        Assert(Value(normal, "refused=") != "refused=vipmap" && normal.ServerMessages.Values.Sum() == 3, $"JoinMapTries 4: three refused attempts ({normal.ServerMessages.Values.Sum()})");
        var hunt = long.Parse(Value(normal, "huntMs=")["huntMs=".Length..]);
        Assert(hunt >= 25_000, $"HuntDelay 30 s holds the second jump ({hunt} ms)");
        Assert(normal.OptionsWithoutEffect.SequenceEqual(new[] { "Bot.Lite.UntargetDead", "Bot.Options.LagKiller", "Bot.Options.WalkSpeed" }),
            "Options without effect: " + string.Join(", ", normal.OptionsWithoutEffect));
        Assert(normal.ToMarkdown().Contains("## Options Without Effect in SkuaSim"), "Listed in the report");

        var noAc = Go(("acceptACDrops", false));
        Assert(Value(noAc, "token=") == "token=0 rock=0 waiting=Plain Rock,Shiny Token", "AcceptACDrops off: " + Value(noAc, "token="));
        var rejectAll = Go(("RejectAllDrops", true));
        Assert(Value(rejectAll, "token=") == "token=1 rock=0 waiting=", "RejectAllDrops keeps the AC drop: " + Value(rejectAll, "token="));
        var rejectAllNoAc = Go(("RejectAllDrops", true), ("AcceptACDrops", false));
        Assert(Value(rejectAllNoAc, "token=") == "token=0 rock=0 waiting=", "RejectAllDrops without AC: " + Value(rejectAllNoAc, "token="));
        Console.WriteLine("   OK: private rooms, aggro, AC and reject drops, reaccept, join tries, hunt delay; unused options listed");
    }

    // ---------------------------------------------------------------- determinism across processes

    private static void TestCrossProcess(string dir)
    {
        var work = Path.Combine(dir, "fp");
        Directory.CreateDirectory(work);
        var first = RunChildProcess(work);
        var second = RunChildProcess(work);
        Assert(first == second, $"Cross-process CBO results differ:\n  {first}\n  {second}");
        Console.WriteLine($"   OK: identical in 2 processes ({first})");
    }

    private static string RunChildProcess(string work)
    {
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
        var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(CboTests).Assembly.Location);
        psi.ArgumentList.Add(ChildArg);
        psi.ArgumentList.Add(work);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(180_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new Exception("CBO child process timed out.");
        }
        var line = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
        Assert(process.ExitCode == 0 && line != null, $"CBO child failed (exit {process.ExitCode}): {stdout}\n{stderr.Result}");
        return line!;
    }

    public static int RunChild(SkuaInstallation installation, string work)
    {
        var scenario = CoreScenario("CboTwin");
        scenario.Cbo = Map(("SoloClassSelect", Solo), ("FarmClassSelect", Farm), ("FarmModeSelect", "Farm"), ("DisableAutoEnhance", true));
        var trace = Path.Combine(work, "trace.jsonl");
        var report = new SimulationRunner(installation).Run(new SimulationRunOptions { ScriptPath = WriteScript(work, "skuasim-test-twin"), Scenario = scenario, TraceOutputPath = trace });
        // The thread label is the managed thread ID, which the OS hands out: not part of the result.
        var text = string.Join("\n", File.ReadAllLines(trace).Select(l => System.Text.RegularExpressions.Regex.Replace(l, "\"thread\":\"[^\"]*\",", ""))) + report.EndScenario!.ToJson();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
        Console.WriteLine($"FINGERPRINT {report.Outcome} {report.VirtualDuration.TotalMilliseconds} {hash}");
        return report.Outcome == SimulationOutcome.Completed ? 0 : 1;
    }
}
