using SkuaSim.Core.Compilation;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.Core.Experiments;

/// <summary>How the runs of an experiment are made; none of it changes a result, except the data.</summary>
public sealed class ExperimentRunOptions
{
    /// <summary>Runs beside each other; 0 = <see cref="ExperimentRunner.DefaultJobs"/>.</summary>
    public int Jobs { get; init; }
    public string? GameDataPath { get; init; }
    public string? QuestDataPath { get; init; }
    public string? DataSnapshot { get; init; }
    /// <summary>Keeps the scenario's own limit of real time (<c>whatif</c>, one run at a time).</summary>
    public bool KeepRealTimeLimit { get; init; }
    /// <summary>Told about each finished run, in the order they end; not two at a time.</summary>
    public Action<ExperimentRun>? Finished { get; init; }
}

/// <summary>
/// Makes runs in parallel in one process. They share the loaded data (<see cref="SharedRunData"/>) and the compiled scripts; everything else is a
/// run's own. A run in which real time had a part (<see cref="SimulationReport.CutByRealTime"/>) while others ran beside it is made again alone, so
/// the load of the PC decides no result.
/// </summary>
public sealed class ExperimentRunner(SimulationRunner runner, ExperimentRunOptions options)
{
    /// <summary>Real-time limits are stretched by this for every run, alone or not.</summary>
    private const double Patience = 8;

    // Measured 2026-12-25 on a 288 MB gamedata.json, 60 runs of about 30 virtual minutes: 850 MB at most with 1 run at a time, 880 MB with 4,
    // 935 MB with 12. The room for a run is much larger than that, for scripts that do more.
    private const long DataBytes = 900L << 20;
    private const long RunBytes = 100L << 20;
    /// <summary>Left free for the rest of the PC.</summary>
    private const long ReserveBytes = 1_024L << 20;

    private readonly SharedRunData _shared = new();
    private readonly Dictionary<string, ScriptCompileResult> _compiled = new(StringComparer.OrdinalIgnoreCase);

    public int Jobs { get; } = options.Jobs > 0 ? options.Jobs : DefaultJobs();

    /// <summary>The data the runs shared, for the check that none of them changed it.</summary>
    public SharedRunData Shared => _shared;

    /// <summary>Runs made again alone because real time had a part in them.</summary>
    public int Repeated { get; private set; }

    /// <summary>Half of the processors, as far as the free memory reaches.</summary>
    public static int DefaultJobs() => DefaultJobs(FreeBytes(), Environment.ProcessorCount);

    public static int DefaultJobs(long freeBytes, int processors) =>
        (int)Math.Clamp(Math.Min(processors / 2, (freeBytes - ReserveBytes - DataBytes) / RunBytes), 1, 64);

    private static long FreeBytes()
    {
        GC.Collect(0); // the numbers are those of the last collection
        var memory = GC.GetGCMemoryInfo();
        return Math.Max(0, memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes);
    }

    /// <summary>One run to make.</summary>
    public sealed record Request(ExperimentCombination Combination, int Seed, string? ScenarioPath);

    /// <summary>Makes the runs; the results come in the order of the requests, whatever order they end in.</summary>
    public IReadOnlyList<(ExperimentRun Run, SimulationReport? Report)> Run(IReadOnlyList<Request> requests, IReadOnlyList<ExperimentGoal> goals, bool keepReports = false)
    {
        foreach (var script in requests.Select(r => r.Combination.ScriptPath).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!_compiled.ContainsKey(script))
                _compiled[script] = runner.Compile(script);

        var results = new (ExperimentRun Run, SimulationReport? Report)[requests.Count];
        var gate = new object();
        var next = 0;
        var running = 0;
        Exception? failure = null;

        void Make(int index)
        {
            var report = RunOne(requests[index]);
            var run = ExperimentRun.Of(requests[index].Combination.Number, report, goals);
            lock (gate)
            {
                results[index] = (run, keepReports ? report : null);
                options.Finished?.Invoke(run);
            }
        }

        void Work()
        {
            while (true)
            {
                int index;
                lock (gate)
                {
                    // A run more only while there is room for it; one always goes.
                    while (running > 0 && failure == null && next < requests.Count && FreeBytes() < RunBytes + ReserveBytes / 2)
                        Monitor.Wait(gate, 500);
                    if (failure != null || next >= requests.Count)
                        return;
                    index = next++;
                    running++;
                }
                try
                {
                    Make(index);
                }
                catch (Exception ex)
                {
                    lock (gate)
                        failure ??= ex;
                }
                finally
                {
                    lock (gate)
                    {
                        running--;
                        Monitor.PulseAll(gate);
                    }
                }
            }
        }

        var workers = Enumerable.Range(0, Math.Min(Jobs, requests.Count)).Select(i => new Thread(Work) { IsBackground = true, Name = $"SkuaSim Experiment {i + 1}" }).ToList();
        workers.ForEach(w => w.Start());
        workers.ForEach(w => w.Join());
        if (failure != null)
            throw new InvalidOperationException("A run of the experiment could not be made: " + failure.Message, failure);

        if (workers.Count > 1)
            for (var i = 0; i < results.Length; i++)
                if (results[i].Run.CutByRealTime != null)
                {
                    Repeated++;
                    Make(i);
                }
        return results;
    }

    /// <summary>One run alone, with its full report and, if wanted, its timeline.</summary>
    public SimulationReport RunOne(Request request, string? timelinePath = null)
    {
        var scenario = Scenario.FromJson(request.Combination.ScenarioJson, request.ScenarioPath);
        if (!options.KeepRealTimeLimit)
            scenario.Limits.MaxRealSeconds = 0;
        return runner.Run(new SimulationRunOptions
        {
            ScriptPath = request.Combination.ScriptPath, Scenario = scenario, SeedOverride = request.Seed, GameDataPath = options.GameDataPath, QuestDataPath = options.QuestDataPath,
            DataSnapshot = options.DataSnapshot, Shared = _shared, Compiled = _compiled.GetValueOrDefault(request.Combination.ScriptPath), RealTimePatience = Patience,
            TimelineOutputPath = timelinePath
        });
    }
}
