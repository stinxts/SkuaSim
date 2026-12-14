/// <summary>The tests' own database lock: with the real one they fail while game clients with the Collector are open.</summary>
internal static class TestMutex
{
    public static readonly string Name = $@"Local\SkuaSim_CollectorTests_{Environment.ProcessId}";
}
