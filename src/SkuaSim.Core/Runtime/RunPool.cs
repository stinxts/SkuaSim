namespace SkuaSim.Core.Runtime;

/// <summary>Work beside each other in one process, as far as the processors and the free memory reach.</summary>
public static class RunPool
{
    /// <summary>Real-time limits are stretched by this for runs beside others (<see cref="SimulationRunOptions.RealTimePatience"/>).</summary>
    public const double Patience = 8;

    // Measured 2026-12-25 on a 288 MB gamedata.json, 60 runs of about 30 virtual minutes: 850 MB at most with 1 run at a time, 880 MB with 4,
    // 935 MB with 12. The room for a run is much larger than that, for scripts that do more.
    private const long DataBytes = 900L << 20;
    private const long RunBytes = 100L << 20;
    /// <summary>Left free for the rest of the PC.</summary>
    private const long ReserveBytes = 1_024L << 20;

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

    /// <summary>Calls <paramref name="make"/> once for each number below <paramref name="count"/>, in that order of starting. The first exception ends the work and is thrown.</summary>
    public static void Run(int count, int jobs, Action<int> make)
    {
        var gate = new object();
        var next = 0;
        var running = 0;
        Exception? failure = null;

        void Work()
        {
            while (true)
            {
                int index;
                lock (gate)
                {
                    // A run more only while there is room for it; one always goes.
                    while (running > 0 && failure == null && next < count && FreeBytes() < RunBytes + ReserveBytes / 2)
                        Monitor.Wait(gate, 500);
                    if (failure != null || next >= count)
                        return;
                    index = next++;
                    running++;
                }
                try
                {
                    make(index);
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

        var workers = Enumerable.Range(0, Math.Min(jobs, count)).Select(i => new Thread(Work) { IsBackground = true, Name = $"SkuaSim Run {i + 1}" }).ToList();
        workers.ForEach(w => w.Start());
        workers.ForEach(w => w.Join());
        if (failure != null)
            throw new InvalidOperationException(failure.Message, failure);
    }
}
