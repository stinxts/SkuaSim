using System.Reflection;
using Newtonsoft.Json.Linq;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 73. The skill range tester (tools/skua/SkuaSim_SkillRange.cs, PLAN stage 18h). The simulator has no Flash paths for the
/// avatar, the monsters or the action slots, so the script is checked two ways: (1) the whole script compiles against the real
/// Skua DLLs and runs up to the first unreadable path, where it must stop with its message and put its options back;
/// (2) its pure block (the client's range rule, the verdict, the merge) is compiled alone and called with the real ranges
/// 301, 401, 404, 505, 808 and 3000. The measuring in the room itself can only be checked in the real game.
/// <c>SKUASIM_CORE_ONLY=range</c> runs only this.
/// </summary>
internal static class SkillRangeScriptTests
{
    private const string User = "SecretRangeTester";
    private static string Script => CoreTests.RepoFile("tools", "skua", "SkuaSim_SkillRange.cs");

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("73. Testing the skill range script: real compile, stop on unreadable paths, client range rule, verdicts, merge, no names...");
        var dir = Path.Combine(tempDir, "skill_range");
        Directory.CreateDirectory(dir);
        TestWholeScript(runner, dir);
        TestLogic(installation, dir);
    }

    // ------------------------------------------------------------------ the whole script in the simulator

    private static void TestWholeScript(SimulationRunner runner, string dir)
    {
        var result = Path.Combine(dir, "skill_range.json");
        var scenario = new Scenario
        {
            Name = "Skill range script test",
            Player = new PlayerSetup { Username = User, Level = 100, IsMember = false, Class = "Mage", ClassRank = 10, InventorySlots = 40, BankSlots = 30, Invulnerable = true },
            Location = new LocationSetup { Map = "battleon", Cell = "Enter", Pad = "Spawn" },
            Inventory = new()
            {
                new ItemSetup { Name = "Mage", Category = "Class", Quantity = 302_500, Equipped = true },
                new ItemSetup { Name = "Rogue", Category = "Class", Quantity = 302_500 }
            },
            Bank = new(),
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["classhall"] = new MapSetup { Cells = new() { "Enter", "r4" }, Monsters = new() },
                ["mqlesson"] = new MapSetup
                {
                    Cells = new() { "Enter", "p1" },
                    Monsters = new() { new() { Name = "Asteroid", Cell = "p1", Id = 13, Count = 1, MaxHP = 6000, Level = 1 } }
                },
            },
            Options = new(StringComparer.OrdinalIgnoreCase),
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, StallRealSeconds = 30 }
        };
        scenario.Options["ResultPath"] = System.Text.Json.JsonSerializer.SerializeToElement(result);
        var report = runner.Run(new SimulationRunOptions { ScriptPath = Script, Scenario = scenario });
        var logs = string.Join("\n", report.ScriptLogs.Select(l => l.Text));
        Assert(report.Outcome == SimulationOutcome.Completed, $"The script must compile and complete ({report.Outcome}: {report.StopReason} {report.ExceptionText})\n{logs}");
        Assert(logs.Contains("[SkillRange] Version 3: 2 classes, 2 to measure"), $"The class list must be built:\n{logs}");
        Assert(logs.Contains("STOPPED: world.actions.active cannot be read"), $"An unreadable Flash path must stop the script with a message:\n{logs}");
        Assert(logs.Split("STOPPED:").Length == 2, $"The stop message is logged once:\n{logs}");
        Assert(logs.Contains("[SkillRange] Options back: Infinite range"), $"The options must be put back:\n{logs}");
        Assert(!File.Exists(result), "Nothing measured, so no results file");
        // CoreBots itself logs "Loading mailbox for <name>" in SetOptions; only the script's own lines count here.
        Assert(!logs.Split('\n').Any(l => l.Contains("[SkillRange]") && l.Contains(User, StringComparison.OrdinalIgnoreCase)), "The script's log must never contain the character name");
    }

    // ------------------------------------------------------------------ the pure block

    private static Type LoadLogic(SkuaInstallation installation, string dir)
    {
        var source = File.ReadAllText(Script);
        var start = source.IndexOf("// BEGIN LOGIC", StringComparison.Ordinal);
        var end = source.IndexOf("// END LOGIC", StringComparison.Ordinal);
        Assert(start > 0 && end > start, "The script must mark its pure block");
        var path = Path.Combine(dir, "SkillRangeLogic.cs");
        File.WriteAllText(path, source[start..end]);
        var compiled = new ScriptCompiler(installation).Compile(path);
        Assert(compiled.Success, "The pure block must compile alone: " + string.Join("; ", compiled.Errors.Select(e => e.ToString())));
        return Assembly.Load(compiled.Main!.Image).GetType("SkillRangeLogic", throwOnError: true)!;
    }

    private static void TestLogic(SkuaInstallation installation, string dir)
    {
        var logic = LoadLogic(installation, dir);
        var tryType = logic.GetNestedType("Try")!;
        var listType = typeof(List<>).MakeGenericType(tryType);

        T Call<T>(string name, params object?[] args) => (T)logic.GetMethod(name)!.Invoke(null, args)!;
        object Tr((double Dx, double Dy, bool Accepted) t) => Activator.CreateInstance(tryType, t.Dx, t.Dy, t.Accepted)!;
        object TryList(IEnumerable<(double Dx, double Dy, bool Accepted)> tries)
        {
            var list = Activator.CreateInstance(listType)!;
            foreach (var t in tries)
                listType.GetMethod("Add")!.Invoke(list, new[] { Tr(t) });
            return list;
        }
        bool Expected(int range, double dx, double dy) => Call<bool>("Expected", range, dx, dy);
        string Judge(int range, IEnumerable<(double, double, bool)> tries, bool self = false, string? notTested = null, int[]? leftOut = null, string selfLabel = "self")
        {
            var verdict = logic.GetMethod("Judge")!.Invoke(null, new object?[] { range, self, TryList(tries), notTested, leftOut, selfLabel })!;
            return (string)verdict.GetType().GetProperty("Result")!.GetValue(verdict)!;
        }
        var marks = (int[])logic.GetField("Marks")!.GetValue(null)!;
        var verticalMarks = (int[])logic.GetField("VerticalMarks")!.GetValue(null)!;
        var verticalDx = (double)logic.GetField("VerticalDx")!.GetValue(null)!;

        // The client rule (World.actionRangeCheck): a box up to 301, a circle above it.
        Assert(Expected(301, 301, 0) && !Expected(301, 301.5, 0), "Range 301: reach exactly 301 on the row");
        Assert(Expected(301, 150, 30) && !Expected(301, 150, 31), "Range 301 is a box: dy up to 30");
        Assert(Expected(401, 400, 0) && !Expected(401, 402, 0) && Expected(404, 404, 0) && !Expected(404, 405, 0), "Ranges 401 and 404 on the row");
        Assert(Expected(505, 505, 0) && !Expected(505, 506, 0) && Expected(808, 808, 0) && !Expected(808, 809, 0), "Ranges 505 and 808 on the row");
        Assert(!Expected(301, 150, 200) && Expected(302, 150, 200), "Above 301 the rule is a circle: dy 200 at dx 150 is 250 away");
        Assert(!Expected(401, 300, 300) && Expected(505, 300, 300), "A circle of 401 does not reach (300, 300) (424); 505 does");
        Assert(Expected(3000, 990, 0), "Range 3000 reaches every mark");
        Assert(Call<bool>("IsSelf", "s", 1) && Call<bool>("IsSelf", "f", 1) && Call<bool>("IsSelf", "h", 0) && !Call<bool>("IsSelf", "h", 1), "Self: tgt s or f, or tgtMin 0");

        // Every known range has a mark just outside and just inside it.
        foreach (var range in new[] { 301, 401, 404, 505, 808 })
            Assert(marks.Any(m => m < range && m >= range - 30) && marks.Any(m => m > range && m <= range + 30), $"Marks around {range}");
        Assert(marks.SequenceEqual(marks.OrderByDescending(m => m)) && verticalMarks.SequenceEqual(verticalMarks.OrderByDescending(m => m)), "Marks go far to near");

        // A perfect game: every real range gives the verdict the script would write.
        List<(double, double, bool)> Perfect(int range)
        {
            var tries = new List<(double, double, bool)>();
            foreach (var m in marks)
            {
                var ok = Expected(range, m, 0);
                tries.Add((m, 0, ok));
                if (ok)
                    break;
            }
            if (range <= 301 && tries.Any(t => t.Item3))
                foreach (var dy in verticalMarks)
                {
                    var ok = Expected(range, verticalDx, dy);
                    tries.Add((verticalDx, dy, ok));
                    if (ok)
                        break;
                }
            return tries;
        }
        foreach (var range in new[] { 301, 401, 404, 505, 808 })
            Assert(Judge(range, Perfect(range)) == "agrees", $"Range {range} as the rule says must agree, got {Judge(range, Perfect(range))}");
        Assert(Judge(3000, Perfect(3000)).StartsWith("at least 990"), $"Range 3000 is only 'at least 990', got {Judge(3000, Perfect(3000))}");
        Assert(Perfect(301).Count(t => t.Item2 > 0) == 3 && Perfect(301).Where(t => t.Item2 > 0).Select(t => t.Item3).SequenceEqual(new[] { false, false, true }),
            "A box skill is tried at dy 60 and 36 (refused) and 24 (accepted)");
        Assert(Perfect(505).All(t => t.Item2 == 0) && Perfect(505).Count == 5, "A circle skill has no vertical marks and stops at its first accept (990, 830, 790, 520 refused; 490 accepted)");

        // The game differs from the captured value.
        Assert(Judge(808, Perfect(505)).StartsWith("differs"), "Captured 808 but the game stops at 505");
        Assert(Judge(301, Perfect(505)).StartsWith("differs"), "Captured 301 but the game reaches 505");
        Assert(Judge(3000, Perfect(808)).StartsWith("differs"), "Captured 3000 but refused at 990");
        Assert(Judge(301, Perfect(301).Take(Perfect(301).Count - 3).Append((verticalDx, 60, true))).StartsWith("differs"), "Captured 301 (a box) but accepted at dy 60");
        Assert(Judge(401, new[] { (990.0, 0.0, false), (402.0, 0.0, true) }) == "agrees", "The measuring error (1.5 units) does not turn a hit at the edge into a difference");
        Assert(Judge(401, new[] { (415.0, 0.0, true) }).StartsWith("differs"), "A hit 14 units past the edge is a difference");

        // Self skills, skills that could not be tried, skills the game always refused: never a guess.
        Assert(Judge(0, Array.Empty<(double, double, bool)>(), self: true) == "self", "Self skill");
        Assert(Judge(505, Array.Empty<(double, double, bool)>(), notTested: "not enough mana after 20 s (60 needed)") == "not tested: not enough mana after 20 s (60 needed)", "Not tested keeps its reason");
        Assert(Judge(505, marks.Select(m => ((double)m, 0.0, false))).StartsWith("not tested: refused at every mark"), "Refused everywhere is not a result");

        // The potion action (ref i1) keeps Skua's 20000 and is not a skill; a real skill at 20000 means Infinite range is still applied.
        List<string> Infinite(params (int, string, string, int)[] slots) => Call<List<string>>("InfiniteSkills", slots.AsEnumerable());
        Assert(Call<bool>("IsPotion", "i1") && !Call<bool>("IsPotion", "a1") && !Call<bool>("IsPotion", (string?)null), "The potion is matched by ref");
        Assert(Infinite((0, "aa", "Attack", 301), (1, "a1", "Skill", 505), (5, "i1", "Potion", 20000)).Count == 0, "A list whose only 20000 is the potion is accepted");
        var bad = Infinite((0, "aa", "Attack", 301), (3, "a3", "Dash", 20000), (5, "i1", "Potion", 20000));
        Assert(bad.Count == 1 && bad[0].Contains("slot 3 Dash (a3)") && bad[0].Contains("20000") && !bad[0].Contains("Potion"), "A real skill at 20000 is named, the potion is not");
        Assert(!Call<bool>("ShouldStop", 1) && Call<bool>("ShouldStop", 2), "Two classes in a row rejected stop the run");
        Assert(File.ReadAllText(Script).Contains("public const string Version = \"3\""), "Script version 3");

        // Marks that were not reached: "at least" uses the farthest mark really tried, never 990 by default.
        var without990 = new[] { 990 };
        Assert(Judge(3000, new[] { (990.0, 0.0, false) }.Take(0).Concat(new[] { (830.0, 0.0, true) }), leftOut: without990) == "at least 830 (captured range 3000 is beyond the farthest mark tried); marks not tried: 990",
            "990 unreachable: range 3000 is 'at least 830'");
        Assert(Judge(3000, new[] { (790.0, 0.0, true) }, leftOut: new[] { 990, 830 }).StartsWith("at least 790"), "A skill never tried at 990 is not called 'at least 990'");
        Assert(Judge(808, new[] { (830.0, 0.0, false), (790.0, 0.0, true) }, leftOut: without990) == "agrees; marks not tried: 990", "808 with 990 left out still agrees and says which mark was missing");
        Assert(Judge(3000, new[] { (990.0, 0.0, true) }) .StartsWith("at least 990"), "With every mark reachable 3000 is 'at least 990'");

        // A part that could not be tested keeps the measured values and names the missing part.
        var halfDone = Judge(301, Perfect(301).Where(t => t.Item2 == 0), notTested: "not enough mana after 20 s (50 needed)");
        Assert(halfDone == "horizontal agrees; vertical not tested: not enough mana after 20 s (50 needed)", "Horizontal result kept: " + halfDone);
        var verdict2 = logic.GetMethod("Judge")!.Invoke(null, new object?[] { 301, false, TryList(Perfect(301).Where(t => t.Item2 == 0)), "x", null, "self" })!;
        Assert((double?)verdict2.GetType().GetProperty("MaxAccepted")!.GetValue(verdict2) == 290 && (double?)verdict2.GetType().GetProperty("MinRefused")!.GetValue(verdict2) == 315,
            "maxAccepted and minRefused survive a later 'not tested'");
        Assert(Judge(301, Array.Empty<(double, double, bool)>()) == "not tested: no mark gave a result", "No mark gave a result is not a result");
        Assert(Judge(505, new[] { (990.0, 0.0, false), (490.0, 0.0, true) }, leftOut: new[] { 830 }).StartsWith("agrees"), "A slot with a mark left out still gets a verdict from the other marks");

        // Labels: tgt s/f is 'self'; a hostile skill with tgtMin 0 is 'no range check'.
        Assert(Call<string>("SelfLabel", "s", 1) == "self" && Call<string>("SelfLabel", "f", 1) == "self" && Call<string>("SelfLabel", "h", 0) == "no range check", "Self labels");
        Assert(Judge(0, Array.Empty<(double, double, bool)>(), self: true, selfLabel: "no range check") == "no range check", "Judge keeps the label");

        // SkipKnown: a class whose testable slots all ended 'not tested' is not known.
        Assert(!Call<bool>("Complete", new[] { "not tested: never ready", "not tested: refused at every mark" }.AsEnumerable()) && Call<bool>("Complete", new[] { "not tested: x", "agrees" }.AsEnumerable())
            && Call<bool>("Complete", Array.Empty<string>().AsEnumerable()), "Complete: at least one result, or nothing to test");
        var knownJson = new JObject { ["entries"] = new JObject
        {
            ["Mage"] = new JObject { ["complete"] = true }, ["Rogue"] = new JObject { ["complete"] = false }, ["Old"] = new JObject { ["slots"] = new JArray() }
        } }.ToString();
        var known = Call<HashSet<string>>("KnownClasses", knownJson);
        Assert(known.Contains("Mage") && known.Contains("Old") && !known.Contains("Rogue") && known.Count == 2, "KnownClasses skips incomplete entries and keeps older ones");

        // Version 2 gave marks up at the first walk the client cut short: those entries are measured again, version 3's are not.
        JObject Walked(string version, params string[] unreachable) => new() { ["complete"] = true, ["scriptVersion"] = version, ["unreachableMarks"] = new JArray(unreachable) };
        var walked = Call<HashSet<string>>("KnownClasses", new JObject { ["entries"] = new JObject
        {
            ["Mage"] = Walked("2", "990/0"), ["Rogue"] = Walked("2"), ["Healer"] = Walked("3", "990/0")
        } }.ToString());
        Assert(!walked.Contains("Mage") && walked.Contains("Rogue") && walked.Contains("Healer"), "Only version 2 entries with unreachable marks are measured again");
        Assert(!Call<bool>("GiveUpWalking", 12, 0) && !Call<bool>("GiveUpWalking", 4, 4) && Call<bool>("GiveUpWalking", 5, 5) && Call<bool>("GiveUpWalking", 40, 0),
            "A walk cut short goes on while the character gets closer; five stops in place are a wall");

        // The results file: merge by class, the others stay, a damaged file starts again.
        JObject Entry(string skill) => new() { ["dateUtc"] = "2026-12-17T10:00:00Z", ["scriptVersion"] = "1", ["map"] = "mqlesson", ["scale"] = 0.6,
            ["slots"] = new JArray(new JObject { ["slot"] = 0, ["skill"] = skill, ["range"] = 505, ["result"] = "agrees", ["tries"] = new JArray(new JObject { ["dx"] = 490.0, ["dy"] = 0.2, ["accepted"] = true }) }) };
        var first = Call<string>("Merge", null, "Mage", Entry("Fireball"), "1");
        var second = Call<string>("Merge", first, "Rogue", Entry("Dagger Throw"), "1");
        var third = Call<string>("Merge", second, "Mage", Entry("Ice Storm"), "2");
        var entries = (JObject)JObject.Parse(third)["entries"]!;
        Assert(entries.Count == 2 && (string?)entries["Mage"]!["slots"]![0]!["skill"] == "Ice Storm" && (string?)entries["Rogue"]!["slots"]![0]!["skill"] == "Dagger Throw",
            "Merging a class replaces it and keeps the others");
        Assert((string?)JObject.Parse(third)["scriptVersion"] == "2", "The file carries the script version of the last writer");
        Assert(((JObject)JObject.Parse(Call<string>("Merge", "{ not json", "Mage", Entry("Fireball"), "1"))["entries"]!).Count == 1, "A damaged file starts again");
        var forbidden = new[] { "unm", "uid", "username", "account", "character", "room", "roomnumber", "strusername", "name" };
        Assert(!JObject.Parse(third).DescendantsAndSelf().OfType<JProperty>().Any(p => forbidden.Contains(p.Name.ToLowerInvariant())), "The results file has no name, account or room field");
        var source = File.ReadAllText(Script);
        Assert(!source.Contains("Username", StringComparison.Ordinal) && !source.Contains("myUserName", StringComparison.Ordinal) && !source.Contains("UserName", StringComparison.Ordinal),
            "The script must never read the character name or the room number ");
    }
}
