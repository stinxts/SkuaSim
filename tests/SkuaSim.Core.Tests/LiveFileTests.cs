using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 123. gamedata.json while a Collector replaces it: missing or held for a moment, the run waits for it; missing or empty for good, the run fails
/// instead of going on without data. <c>SKUASIM_CORE_ONLY=livefile</c> runs it.
/// </summary>
internal static class LiveFileTests
{
    private const string Data = """{ "SchemaVersion": 12, "Monsters": { "id:992301": { "MonsterId": 992301, "Name": "Live Slime", "KillCount": 7 } } }""";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("123. Testing gamedata.json while a Collector replaces it...");
        var dir = Path.Combine(tempDir, "livefile");
        Directory.CreateDirectory(dir);
        TestAwayForAMoment(dir);
        TestContributionsReadAgain(dir);
        TestMissingForGood(runner, dir);
        TestNoDataIsSaid(runner, dir);
        TestDefaultPath(runner, dir);
    }

    private static string NewFile(string dir, string name, string text = Data)
    {
        var folder = Path.Combine(dir, name);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "gamedata.json");
        File.WriteAllText(path, text);
        return path;
    }

    private static long Kills(GameDataCatalog catalog) => catalog.Captured.Monsters.TryGetValue("id:992301", out var m) ? m.KillCount : 0;

    /// <summary>File.Replace first renames the old file to .bak: a reader in between finds no gamedata.json.</summary>
    private static void TestAwayForAMoment(string dir)
    {
        var path = NewFile(dir, "away");
        File.Move(path, path + ".bak");
        var back = Task.Run(() =>
        {
            Thread.Sleep(400);
            File.WriteAllText(path + ".tmp", Data);
            File.Move(path + ".tmp", path);
        });
        var catalog = GameDataCatalog.Load(path, null);
        back.Wait();
        Assert(Kills(catalog) == 7 && catalog.CapturedPath == Path.GetFullPath(path), $"a file that is away for 0.4 s is waited for, got {Kills(catalog)} kills");

        // Held by another program that shares nothing.
        var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(() =>
        {
            Thread.Sleep(400);
            held.Dispose();
        });
        catalog = GameDataCatalog.Load(path, null);
        release.Wait();
        Assert(Kills(catalog) == 7, "a held file is waited for");
    }

    /// <summary>With shared data beside it the file is read twice; a real File.Replace loop runs meanwhile, and no load may come out empty.</summary>
    private static void TestContributionsReadAgain(string dir)
    {
        var path = NewFile(dir, "contrib");
        var contrib = Path.Combine(Path.GetDirectoryName(path)!, "contrib");
        Directory.CreateDirectory(contrib);
        File.WriteAllText(Path.Combine(contrib, "other.json"), Data.Replace("992301", "992302").Replace("Live Slime", "Other Slime"));
        using var stop = new CancellationTokenSource();
        var swaps = 0;
        var writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                File.WriteAllText(path + ".tmp", Data);
                try
                {
                    File.Replace(path + ".tmp", path, path + ".bak", ignoreMetadataErrors: true);
                    swaps++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (!File.Exists(path)) // stopped half way, as the Collector repairs it
                        File.Move(path + ".tmp", path);
                }
            }
        });
        try
        {
            for (var i = 0; i < 100; i++)
            {
                var catalog = GameDataCatalog.Load(path, null);
                Assert(Kills(catalog) == 7 && catalog.Contributions.Count == 1, $"load {i} during the swaps has its data, got {Kills(catalog)} kills");
            }
        }
        finally
        {
            stop.Cancel();
            writer.Wait();
        }
        Assert(swaps > 0, "the file was replaced while it was read");
    }

    private static SimulationReport Go(SimulationRunner runner, string dir, string gameData, SharedRunData? shared = null)
    {
        var script = Path.Combine(dir, "LiveFile.cs");
        File.WriteAllText(script, """
            using Skua.Core.Interfaces;
            public class LiveFile
            {
                public void ScriptMain(IScriptInterface bot) => bot.Log("ran");
            }
            """);
        var quests = Path.Combine(dir, "QuestData.json");
        File.WriteAllText(quests, "[]");
        return runner.Run(new SimulationRunOptions
        {
            ScriptPath = script, Scenario = new Scenario { Name = "Live file" }, SeedOverride = 7, GameDataPath = gameData, QuestDataPath = quests, Shared = shared
        });
    }

    private static void TestMissingForGood(SimulationRunner runner, string dir)
    {
        var missing = NewFile(dir, "missing");
        File.Move(missing, missing + ".bak");
        foreach (var (path, why) in new[] { (missing, "could not be read"), (NewFile(dir, "empty", ""), "is empty"), (NewFile(dir, "null", "null"), "is empty") })
            foreach (var shared in new[] { null, new SharedRunData() })
            {
                var run = Go(runner, dir, path, shared);
                Assert(run.Outcome == SimulationOutcome.ScriptException && run.StopReason == "game data not readable" && run.ExceptionText!.Contains(why)
                       && run.ExceptionText.Contains(path) && run.DataInfo!.Contains("not readable") && !run.ScriptLogs.Any(l => l.Text.Contains("ran")),
                    $"a run without its data fails and names the file, got {run.Outcome} {run.StopReason} {run.ExceptionText}");
            }

        var fine = Go(runner, dir, NewFile(dir, "fine"));
        Assert(fine.Outcome == SimulationOutcome.Completed && fine.ScriptLogs.Any(l => l.Text.Contains("ran")) && !fine.Warnings.Any(w => w.Text.Contains("No gamedata.json")),
            $"with its data the run is a normal one, got {fine.Outcome} {fine.ExceptionText}");
    }

    /// <summary>Nothing collected yet is allowed (a new user), but the report says so.</summary>
    private static void TestNoDataIsSaid(SimulationRunner runner, string dir)
    {
        var run = Go(runner, dir, "");
        Assert(run.Outcome == SimulationOutcome.Completed && run.Warnings.Count(w => w.Text.Contains("No gamedata.json was found")) == 1,
            $"a run with no gamedata.json at all warns once, got {run.Outcome} {run.ExceptionText}");
    }

    /// <summary>The search for the default file does not pass over one that is being replaced.</summary>
    private static void TestDefaultPath(SimulationRunner runner, string dir)
    {
        var path = NewFile(dir, Path.Combine("cwd", "data"));
        var before = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(Path.Combine(dir, "cwd"));
            Assert(string.Equals(runner.FindDefaultGameDataPath(), path, StringComparison.OrdinalIgnoreCase), "the file in the current folder comes first");
            File.Move(path, path + ".bak");
            Assert(string.Equals(runner.FindDefaultGameDataPath(), path, StringComparison.OrdinalIgnoreCase), "also while only its .bak is there");
        }
        finally
        {
            Directory.SetCurrentDirectory(before);
        }
    }
}
