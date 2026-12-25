namespace SkuaSim.Core.Runtime;

/// <summary>
/// A run's private stand-in for the user's AppData: scripts read <c>ClientFileSources.SkuaOptionsDIR</c> and
/// <c>Environment.GetFolderPath(ApplicationData)</c> from here (compile-time rewrite, SimHooks), so a run never reads or
/// writes the user's Skua/VibeSkua options folder. Deleted when disposed. Its path carries no meaning: traces replace it.
/// </summary>
public sealed class ScriptFolders : IDisposable
{
    public string AppData { get; }
    public string Options => Path.Combine(AppData, "VibeSkua", "options");

    public ScriptFolders()
    {
        AppData = Path.Combine(Path.GetTempPath(), "SkuaSim", "run-" + Path.GetRandomFileName().Replace(".", ""));
        Directory.CreateDirectory(Options);
    }

    public void Dispose()
    {
        try { Directory.Delete(AppData, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
