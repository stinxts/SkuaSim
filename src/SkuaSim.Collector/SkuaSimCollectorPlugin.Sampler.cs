using SkuaSim.Collector.Models;

namespace SkuaSim.Collector;

/// <summary>
/// Collector 1.16 (schema 11): reads the class sampler's mark once a second (<see cref="SamplerMark"/>). The sampler runs
/// as a script in this same Skua process, so the process environment variable is private to this game client. Reading it
/// and Skua's script manager state sends nothing; the engine validates the text and keeps a phase, a step and a time only.
/// </summary>
public sealed partial class SkuaSimCollectorPlugin
{
    private static readonly TimeSpan SamplerReadInterval = TimeSpan.FromSeconds(1);

    private void StartSamplerMarkReader(CancellationToken token) =>
        _ = Task.Run(() => SamplerMarkLoopAsync(token), token);

    private async Task SamplerMarkLoopAsync(CancellationToken token)
    {
        var markSeen = false; // after a mark, one more read without it ends it in the engine
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(SamplerReadInterval, token).ConfigureAwait(false);
                var bot = _bot;
                if (bot == null || !IsCollectingActive())
                    continue;
                var raw = Environment.GetEnvironmentVariable(SamplerMark.EnvironmentVariable);
                var marked = !string.IsNullOrEmpty(raw);
                if (!marked && !markSeen)
                    continue;
                markSeen = marked;
                var running = false;
                string? loaded = null;
                var players = 0;
                try
                {
                    running = bot.Manager.ScriptRunning;
                    loaded = bot.Manager.LoadedScript;
                    if (marked && bot.Map.Loaded)
                        players = bot.Map.PlayerCount;
                }
                catch
                {
                    // The client is changing maps or stopping a script: the mark is judged without these values.
                }
                EnqueueWork(() => _engine.NoteSamplerMark(raw, running, loaded, players));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Never let the mark reader stop the plugin.
            }
        }
    }
}
