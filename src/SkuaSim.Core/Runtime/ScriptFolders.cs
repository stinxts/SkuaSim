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

    /// <summary>What the run's script may not reach: the network, and the Skua folders for writing.</summary>
    public SkuaSim.Runtime.RunSandbox Sandbox { get; }

    public ScriptFolders(params string[] protectedDirectories)
    {
        AppData = Path.Combine(Path.GetTempPath(), "SkuaSim", "run-" + Path.GetRandomFileName().Replace(".", ""));
        Directory.CreateDirectory(Options);
        Sandbox = new SkuaSim.Runtime.RunSandbox(Path.Combine(AppData, "overlay"));
        Sandbox.Protect(protectedDirectories);
        SkuaSim.Runtime.SimHooks.Sandboxes[AppData] = Sandbox;
    }

    public void Dispose()
    {
        SkuaSim.Runtime.SimHooks.Sandboxes.TryRemove(AppData, out _);
        Sandbox.Dispose();
        try
        {
            // A copy of a read-only file is read-only too.
            foreach (var file in Directory.EnumerateFiles(AppData, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(AppData, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
