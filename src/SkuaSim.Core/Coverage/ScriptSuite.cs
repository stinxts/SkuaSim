using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.Data;
using SkuaSim.Core.Experiments;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Coverage;

/// <summary>How a script ended in the suite. The last two were not run.</summary>
public enum ScriptClass { Finished, StillWorking, Stuck, ScriptError, CompileError, MissingData, SeveralAccounts, NoScript }

/// <summary>What the suite keeps of one script.</summary>
public sealed record SuiteEntry(string Script, int Source, ScriptClass Class, string? Cause)
{
    public double Minutes { get; init; }
    public string Confidence { get; init; } = ConfidenceReport.None;
    public IReadOnlyList<string> NotKnown { get; init; } = [];
    /// <summary>What to capture in the game for what this run met.</summary>
    public IReadOnlyList<CaptureNeed> Needs { get; init; } = [];
    public int Kills { get; init; }
    public string? CutByRealTime { get; init; }
    /// <summary>Equal for two runs that ended the same in every respect.</summary>
    public int Fingerprint { get; init; }
    /// <summary>Not part of the report: it depends on the PC.</summary>
    [JsonIgnore] public double RealSeconds { get; init; }
}

public sealed class ScriptSuiteOptions
{
    /// <summary>The scripts to run; the names in the report are relative to <see cref="Root"/>.</summary>
    public required IReadOnlyList<string> Scripts { get; init; }
    public required string Root { get; init; }
    public required string ScenarioPath { get; init; }
    /// <summary>What is done so far, so that a stopped suite can go on; its text is never part of the report.</summary>
    public required string JournalPath { get; init; }
    public bool Resume { get; init; }
    public int Jobs { get; init; }
    public string? GameDataPath { get; init; }
    public string? DataSnapshot { get; init; }
    public Action<SuiteEntry, int, int>? Finished { get; init; }
    public Action<string>? Note { get; init; }
}

/// <summary>
/// Runs every script the way a user starts it, with one ordinary scenario and one seed, and sorts them by how they ended. Runs beside each other
/// share the data and the compiled libraries; what real time cut is run again alone, so the table does not depend on the PC, on the number of
/// jobs or on having been stopped in between.
/// </summary>
public sealed partial class ScriptSuite(SimulationRunner runner, ScriptSuiteOptions options)
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } };

    /// <summary>One line of the journal.</summary>
    private sealed record Line
    {
        public string? Settings { get; init; }
        public string? Data { get; init; }
        /// <summary>A script that began; without an entry after it, the program ended while it ran.</summary>
        public string? Started { get; init; }
        public SuiteEntry? Entry { get; init; }
        /// <summary>The user stopped the suite: the scripts that were running did nothing wrong.</summary>
        public bool Stopped { get; init; }
    }

    private readonly ScriptUseReader _reader = new(runner.Installation);
    private readonly SharedRunData _shared = new();
    private readonly object _gate = new();
    private StreamWriter? _journal;
    private GameRecords? _records;
    private int _done;

    public int Jobs { get; } = options.Jobs > 0 ? options.Jobs : RunPool.DefaultJobs();
    public int Repeated { get; private set; }

    /// <summary>The scripts below a folder, in the order of their names; build output left out.</summary>
    public static List<string> Find(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(folder, f).Split('\\', '/').Any(part => part is "obj" or "bin" or "SkuaScriptsGenerator"))
            .Order(StringComparer.Ordinal)];

    public static string NameOf(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>A sample that is the same everywhere: the scripts with the smallest hash of their name.</summary>
    public static List<string> Sample(IReadOnlyList<string> scripts, string root, int count)
    {
        var taken = scripts.OrderBy(s => (uint)StableHash.Of("suite|" + NameOf(root, s))).ThenBy(s => s, StringComparer.Ordinal).Take(count).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. scripts.Where(taken.Contains)];
    }

    public IReadOnlyList<SuiteEntry> Run()
    {
        var scenario = Scenario.Load(options.ScenarioPath);
        var settings = $"{StableHash.Of(scenario.ToJson()):x8} {typeof(ScriptSuite).Module.ModuleVersionId:N} {options.DataSnapshot}";
        var data = DataStamp();
        var known = new Dictionary<string, SuiteEntry>(StringComparer.OrdinalIgnoreCase);
        var broken = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // the program ended while they ran, and how often; from the second time on they ran alone
        if (options.Resume && File.Exists(options.JournalPath))
            ReadJournal(settings, data, known, broken);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.JournalPath))!);
        using (_journal = new StreamWriter(options.JournalPath, append: known.Count + broken.Count > 0) { AutoFlush = true })
        {
            Write(new Line { Settings = settings, Data = data });

            var results = new SuiteEntry?[options.Scripts.Count];
            var uses = new ScriptUses[options.Scripts.Count];
            Parallel.For(0, uses.Length, new ParallelOptions { MaxDegreeOfParallelism = Jobs }, i => uses[i] = _reader.Read(options.Scripts[i]));
            var open = new List<int>();
            for (var i = 0; i < uses.Length; i++)
            {
                var name = NameOf(options.Root, options.Scripts[i]);
                if (LeftOut(name, uses[i]) is { } left)
                    results[i] = left;
                else if (known.TryGetValue(name, out var entry) && entry.Source == uses[i].SourceHash)
                    results[i] = entry;
                else
                    open.Add(i);
            }
            _done = options.Scripts.Count - open.Count;
            if (_done > 0)
                options.Note?.Invoke($"{results.Count(r => r?.Class is ScriptClass.SeveralAccounts or ScriptClass.NoScript)} scripts left out, {results.Count(r => r is { Class: not (ScriptClass.SeveralAccounts or ScriptClass.NoScript) })} taken from the run before, {open.Count} to run.");

            // Alone and first: whatever ended the program would take the others with it again.
            foreach (var i in open.Where(i => broken.ContainsKey(NameOf(options.Root, options.Scripts[i]))).ToList())
            {
                open.Remove(i);
                results[i] = broken[NameOf(options.Root, options.Scripts[i])] >= 2
                    ? Done(new SuiteEntry(NameOf(options.Root, options.Scripts[i]), uses[i].SourceHash, ScriptClass.ScriptError, "ends the whole program (endless recursion or no memory left)"))
                    : Make(i, uses[i]);
            }

            RunPool.Run(open.Count, Jobs, n => results[open[n]] = Make(open[n], uses[open[n]]));
            if (Jobs > 1)
                foreach (var i in Enumerable.Range(0, results.Length).Where(i => results[i]!.CutByRealTime != null).ToList())
                {
                    Repeated++;
                    results[i] = Make(i, uses[i]);
                }
            return results!;
        }
    }

    /// <summary>Notes in the journal that the user ends the program now.</summary>
    public void Stop() => Write(new Line { Stopped = true });

    private static SuiteEntry? LeftOut(string name, ScriptUses uses) =>
        !uses.HasScriptMain ? new(name, uses.SourceHash, ScriptClass.NoScript, "no ScriptMain: a library for other scripts")
        : uses.WaitsForOthers is { } method ? new(name, uses.SourceHash, ScriptClass.SeveralAccounts, $"waits for other accounts in {method}")
        : null;

    private SuiteEntry Make(int index, ScriptUses uses)
    {
        var path = options.Scripts[index];
        var name = NameOf(options.Root, path);
        Write(new Line { Started = name });
        SuiteEntry entry;
        try
        {
            var scenario = Scenario.Load(options.ScenarioPath);
            scenario.Limits.MaxRealSeconds = 0;
            var report = runner.Run(new SimulationRunOptions
            {
                ScriptPath = path, Scenario = scenario, GameDataPath = options.GameDataPath, DataSnapshot = options.DataSnapshot, Shared = _shared, RealTimePatience = RunPool.Patience
            });
            entry = Of(name, uses.SourceHash, report);
            if (report.Outcome != SimulationOutcome.CompileError && Records() is { } records)
                entry = entry with { Needs = ScriptCoverage.Of(new ScriptUses { ScriptPath = path }, records, null, report).Needs };
        }
        catch (Exception ex) // a script whose class cannot even be made
        {
            var inner = ex is System.Reflection.TargetInvocationException { InnerException: { } cause } ? cause : ex;
            entry = new SuiteEntry(name, uses.SourceHash, ScriptClass.ScriptError, $"does not start: {inner.GetType().Name}: {ExperimentRun.FirstLine(inner.Message)}");
        }
        return Done(entry);
    }

    /// <summary>The records of the data the runs share; null before the first run loaded it.</summary>
    private GameRecords? Records()
    {
        lock (_gate)
            return _records ??= _shared.Catalogs.FirstOrDefault() is { } catalog ? new GameRecords(catalog) : null;
    }

    private SuiteEntry Done(SuiteEntry entry)
    {
        lock (_gate)
        {
            Write(new Line { Entry = entry });
            options.Finished?.Invoke(entry, ++_done, options.Scripts.Count);
        }
        return entry;
    }

    public static SuiteEntry Of(string name, int source, SimulationReport r)
    {
        var (kind, cause) = Sort(r);
        return new SuiteEntry(name, source, kind, cause)
        {
            Minutes = Math.Round(r.VirtualDuration.TotalMinutes, 2), Confidence = r.RestsOn.Word, Kills = r.Kills, CutByRealTime = r.CutByRealTime, Fingerprint = ExperimentRun.FingerprintOf(r),
            NotKnown = [.. r.RestsOn.Causes.Take(5).Select(c => $"{c.Cause} ({ConfidenceReport.Label(c.State)})")], RealSeconds = (r.CompileDuration + r.RealDuration).TotalSeconds
        };
    }

    private static (ScriptClass, string?) Sort(SimulationReport r)
    {
        var cause = ExperimentRun.CauseOf(r);
        return r.Outcome switch
        {
            SimulationOutcome.Completed => (ScriptClass.Finished, null),
            SimulationOutcome.StoppedByScript => (ScriptClass.Finished, r.SaidBeforeStop is { } said ? "stopped itself after: " + LogTime().Replace(ExperimentRun.FirstLine(said), "") : "stopped itself"),
            SimulationOutcome.CompileError => (ScriptClass.CompileError, cause),
            SimulationOutcome.LimitReached => (ScriptClass.StillWorking, null),
            _ when MissingFor(r) is { } missing => (ScriptClass.MissingData, missing),
            SimulationOutcome.Stalled => (ScriptClass.Stuck, cause),
            _ => (ScriptClass.ScriptError, cause)
        };
    }

    [GeneratedRegex(@"^\[\d\d:\d\d:\d\d\] ")]
    private static partial Regex LogTime();

    [GeneratedRegex("^(.+): it was never seen hitting$")]
    private static partial Regex NeverHit();

    /// <summary>The missing data that explains a run that got stuck or failed: a monster with invented hits kills the character, or it ended on a map nobody captured.</summary>
    private static string? MissingFor(SimulationReport r) =>
        r.StuckOn != null && r.RestsOn.Causes.Select(c => NeverHit().Match(c.Cause)).FirstOrDefault(m => m.Success && r.StuckOn.Contains($"(killed by {m.Groups[1].Value} in ", StringComparison.Ordinal)) is { } killer
            ? $"the character dies again and again to a monster that was never seen hitting, so its damage is invented: '{killer.Groups[1].Value}'" :
        r.SynthesizedMaps.FirstOrDefault(m => string.Equals(m, r.FinalState.Map, StringComparison.OrdinalIgnoreCase)) is { } map ? $"map '{map}' was never captured" : null;

    // ---------------------------------------------------------------- the journal

    private void Write(Line line)
    {
        lock (_gate)
            _journal?.WriteLine(JsonSerializer.Serialize(line, Json));
    }

    private string DataStamp()
    {
        var file = new FileInfo(options.GameDataPath ?? runner.FindDefaultGameDataPath() ?? "none");
        return options.DataSnapshot ?? (file.Exists ? $"{file.Length} bytes of {file.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss}" : "none");
    }

    private void ReadJournal(string settings, string data, Dictionary<string, SuiteEntry> known, Dictionary<string, int> broken)
    {
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Ended()
        {
            foreach (var name in running)
                broken[name] = broken.GetValueOrDefault(name) + 1;
            running.Clear();
        }

        foreach (var text in File.ReadLines(options.JournalPath))
        {
            Line? line;
            try { line = JsonSerializer.Deserialize<Line>(text, Json); }
            catch (JsonException) { continue; } // the program ended while it wrote this line
            if (line?.Settings is { } used)
            {
                Ended();
                if (used != settings)
                    throw new InvalidDataException("the run to go on with used another scenario, snapshot or version of SkuaSim; start it again without --resume");
                if (line.Data != data)
                    options.Note?.Invoke("The game data changed since the earlier part of this run (use --data <snapshot> for data that stands still).");
            }
            else if (line?.Started is { } started)
                running.Add(started);
            else if (line?.Entry is { } entry)
            {
                running.Remove(entry.Script);
                broken.Remove(entry.Script);
                known[entry.Script] = entry;
            }
            else if (line?.Stopped == true)
                running.Clear();
        }
        Ended();
        foreach (var name in known.Where(k => k.Value.CutByRealTime != null).Select(k => k.Key).ToList())
            known.Remove(name); // to be made again alone
    }
}
