using SkuaSim.Collector.Updating;

namespace SkuaSim.Collector;

/// <summary>The plugin's side of the updater: the daily check, the question to the user and the result.</summary>
public sealed partial class SkuaSimCollectorPlugin
{
    private const string UpdateTitle = "SkuaSim Collector — Update";
    private const string RestartHint = "Restart ALL open clients to use it: different versions side by side can stop the older ones from saving.";

    private CollectorUpdater? _updater;

    private void StartUpdater(CancellationToken token)
    {
        try
        {
            var assembly = typeof(SkuaSimCollectorPlugin).Assembly;
            if (string.IsNullOrEmpty(assembly.Location) || assembly.GetName().Version is not { } version)
                return;
            _updater = new CollectorUpdater(assembly.Location, version, GetPrimaryDataDirectory());
            _ = Task.Run(() => UpdateLoopAsync(_updater, token));
        }
        catch (Exception ex)
        {
            Log($"[SkuaSim Collector] Updater not started: {ex.GetType().Name}");
        }
    }

    private async Task UpdateLoopAsync(CollectorUpdater updater, CancellationToken token)
    {
        updater.RemoveOldFiles();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), token).ConfigureAwait(false); // the client starts first
            while (true)
            {
                if (GetBoolOption(OptCheckUpdates, true) && updater.TakeDailyCheck(DateTime.UtcNow))
                    await CheckForUpdateAsync(updater, token).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromHours(1), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task CheckForUpdateAsync(CollectorUpdater updater, CancellationToken token)
    {
        try
        {
            if (await updater.FindAsync(token).ConfigureAwait(false) is not { } release || updater.Installed >= release.Version)
                return;
            Log($"[SkuaSim Collector] Version {release.Version} is available (this is {updater.Current}). Use the {MenuButtonName} button to install it.");
            if (GetBoolOption(OptAutoUpdate, false))
            {
                await updater.InstallAsync(release, token).ConfigureAwait(false);
                Log($"[SkuaSim Collector] Version {release.Version} installed. {RestartHint}");
                return;
            }
            // Asked once per version, by one client; afterwards the menu button still offers it.
            if (_bot == null || !updater.TakeAnnouncement(release.Version))
                return;
            var answer = _bot.ShowMessageBox(
                $"SkuaSim Collector {release.Version} is available. You have {updater.Current}.\n\nInstall it now? The client keeps running; the new version is used after a restart.",
                UpdateTitle, "Update", "Later");
            if (answer.Text == "Update")
                await UpdateNowAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log($"[SkuaSim Collector] Update check failed, trying again tomorrow: {ex.Message}");
        }
    }

    /// <summary>The update lines of the status window, and the label of the button that installs the update (null = none).</summary>
    private string UpdateStatus(out string? button)
    {
        button = null;
        if (_updater is not { } updater)
            return "";
        if (updater.Installed is { } installed && installed > updater.Current && !(updater.KnownUpdate > installed))
            return $"Version {installed} is installed. {RestartHint}\n\n";
        if (updater.KnownUpdate is not { } known)
            return "";
        button = $"Update to {known}";
        return $"UPDATE: version {known} is available.\n\n";
    }

    private async Task UpdateNowAsync(CancellationToken token)
    {
        if (_updater is not { } updater)
            return;
        string text;
        try
        {
            var release = await updater.FindAsync(token).ConfigureAwait(false);
            if (release == null)
                text = "No newer version is available.";
            else
            {
                await updater.InstallAsync(release, token).ConfigureAwait(false);
                text = $"Version {release.Version} is installed.\n\n{RestartHint}";
            }
        }
        catch (Exception ex)
        {
            text = $"The update was not installed; the Collector goes on as it is.\n\n{ex.Message}";
        }
        Log($"[SkuaSim Collector] {text.Replace("\n\n", " ")}");
        _bot?.ShowMessageBox(text, UpdateTitle);
    }
}
