/*
name: SkuaSim Class Sample
description: Fights the Testing Dummy in /classhall with every class you own (inventory and bank) for a few minutes each, in a fresh private room, so the SkuaSim Collector can record how each class really fights. It uses your CoreBots solo setup (Skua's skill rotation for the class), no gear swaps and no consumables. Progress is saved after every class, so a stopped run resumes where it left off. Your character name is never written.
tags: skuasim, collector, class, sample, tool
*/
//cs_include Scripts/CoreBots.cs
using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Core.Options;

/// <summary>
/// SkuaSim class sampler. For each class item in the inventory and bank (sorted by name) it joins a new private
/// /classhall room, equips the class with CoreBots' real path (SoloClass + EquipClass), then attacks the Testing Dummy
/// (r4, Left) for <c>MinutesPerClass</c> minutes of active time: alive, target present and alone in the room. The Collector
/// plugin records the fight. Progress (one entry per "class|rank") is a small JSON file written atomically.
/// </summary>
public class SkuaSimClassSample
{
    public const string Version = "1";
    private const string Map = "classhall";
    private const string Cell = "r4";
    private const string Pad = "Left";
    private const string Target = "Testing Dummy";
    private const string Mode = "Base";

    private static IScriptInterface Bot => IScriptInterface.Instance;
    private static CoreBots Core => CoreBots.Instance;

    public string OptionsStorage = "SkuaSimClassSample";
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<int>("MinutesPerClass", "Minutes per class", "Active fighting time per class (dead, alone-in-room checks and room changes don't count).", 5),
        new Option<int>("WallCapMinutes", "Time cap per class (min)", "Real time limit per class; when reached the class is saved as partial.", 10),
        new Option<string>("ProgressPath", "Progress file",
            "Where progress is saved; %VARIABLES% are expanded (empty = VibeSkua\\SkuaSim\\class_sample_progress.json).", ""),
        new Option<bool>("ResetProgress", "Start over", "Forget saved progress and sample every class again.", false),
        CoreBots.Instance.SkipOptions,
    };

    private string _progressPath = "";
    private JObject _progress = new();
    private readonly List<int> _fromBank = new();
    private readonly Random _rng = new();

    public void ScriptMain(IScriptInterface bot)
    {
        var originalClass = Bot.Player.CurrentClass?.Name;
        Core.SetOptions();
        try
        {
            Run();
        }
        finally
        {
            // On a stop, CoreBots' ScriptStopping handler (StopBotEvent) runs SetOptions(false) and StopBot, which
            // puts back the gear worn before SetOptions(); nothing more is sent from here.
            if (!Bot.ShouldExit)
                Cleanup(originalClass);
        }
    }

    private void Cleanup(string? originalClass)
    {
        Bot.Skills.Stop();
        Core.JumpWait();
        // Put the class worn before the run back on, so the last sampled class is no longer worn and can be banked.
        if (!string.IsNullOrEmpty(originalClass) && Bot.Player.CurrentClass?.Name != originalClass)
            Core.Equip(originalClass);
        ReturnToBank();
        Core.SetOptions(false);
    }

    private void Run()
    {
        var minutes = Math.Max(1, Bot.Config!.Get<int>("MinutesPerClass"));
        var capMinutes = Math.Max(minutes, Bot.Config.Get<int>("WallCapMinutes"));
        _progressPath = Environment.ExpandEnvironmentVariables((Bot.Config.Get<string>("ProgressPath") ?? "").Trim());
        if (_progressPath.Length == 0)
            _progressPath = Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim", "class_sample_progress.json");
        LoadProgress(Bot.Config.Get<bool>("ResetProgress"));

        Core.SoloGearOn = false;   // the class only: no gear set from CBO
        Core.SoloUseMode = ClassUseMode.Base;

        var classes = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => i.Category == ItemCategory.Class && !i.Temp)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ID)
            .ToList();
        Bot.Log($"[ClassSample] {classes.Count} classes, {minutes} min each; progress: {_progressPath}");

        foreach (var item in classes)
        {
            if (Bot.ShouldExit)
                return;
            ReturnToBank();

            var cpRank = RankFromClassPoints(item.Quantity);
            if (IsDone($"{item.Name}|{cpRank}"))
            {
                Bot.Log($"[ClassSample] {item.Name} (rank {cpRank}) already done, skipped.");
                continue;
            }
            var start = DateTime.UtcNow;
            if (item.Upgrade && !Bot.Player.IsMember)
            {
                Save(item.Name, cpRank, "skipped", 0, 0, start, "member-only class, not a member");
                continue;
            }

            // Take the class out of the bank ourselves, so a full inventory is a reason instead of a CoreBots loop.
            if (!Bot.Inventory.Contains(item.ID))
            {
                if (Bot.Inventory.FreeSlots < 1)
                {
                    Save(item.Name, cpRank, "skipped", 0, 0, start, "inventory full, class is in the bank");
                    continue;
                }
                Core.Unbank(item.ID);
                if (!Bot.Inventory.Contains(item.ID))
                {
                    Save(item.Name, cpRank, "skipped", 0, 0, start, "could not take the class out of the bank");
                    continue;
                }
                _fromBank.Add(item.ID);
            }

            JoinSoloRoom();
            Core.SoloClass = item.Name;
            Core.SoloUseMode = ClassUseMode.Base;
            Core.EquipClass(ClassType.Solo);
            if (Bot.ShouldExit)
                return;
            if (!string.Equals(Bot.Player.CurrentClass?.Name, item.Name, StringComparison.OrdinalIgnoreCase))
            {
                Save(item.Name, cpRank, "skipped", 0, 0, start, "equip failed");
                continue;
            }
            var rank = Bot.Player.CurrentClassRank;
            if (rank != cpRank && IsDone($"{item.Name}|{rank}"))
            {
                Bot.Log($"[ClassSample] {item.Name} (rank {rank}) already done, skipped.");
                continue;
            }

            Sample(item.Name, rank, start, TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(capMinutes));

            // Between classes: stop the skills and leave combat.
            Bot.Skills.Stop();
            Bot.Combat.CancelTarget();
            Core.JumpWait();
        }
        Bot.Log("[ClassSample] All classes sampled.");
    }

    /// <summary>Fights the dummy until <paramref name="active"/> of active time, the wall cap, or a stop.</summary>
    private void Sample(string name, int rank, DateTime start, TimeSpan active, TimeSpan cap)
    {
        Bot.Map.Jump(Cell, Pad);
        Bot.Sleep(3000); // the Collector reads the equipped class in a 2 s window

        var clock = new Stopwatch();
        var wall = Stopwatch.StartNew();
        var deaths = 0;
        Bot.Log($"[ClassSample] {name} (rank {rank}): sampling {active.TotalMinutes:0} min.");
        try
        {
            Fight(clock, wall, active, cap, ref deaths);
        }
        finally
        {
            // Also runs when a stop cancels the script in the middle (Skua cancels a Sleep): saved as partial.
            clock.Stop();
            var seconds = (int)clock.Elapsed.TotalSeconds;
            if (clock.Elapsed >= active)
                Save(name, rank, "done", seconds, deaths, start, null);
            else
                Save(name, rank, "partial", seconds, deaths, start, Bot.ShouldExit ? "script stopped" : "time cap reached");
        }
    }

    private void Fight(Stopwatch clock, Stopwatch wall, TimeSpan active, TimeSpan cap, ref int deaths)
    {
        var wasAlive = true;
        while (!Bot.ShouldExit && clock.Elapsed < active && wall.Elapsed < cap)
        {
            if (!Bot.Player.Alive)
            {
                clock.Stop();
                if (wasAlive)
                    deaths++;
                wasAlive = false;
                Bot.Sleep(500);
                continue;
            }
            wasAlive = true;
            if (!string.Equals(Bot.Map.Name, Map, StringComparison.OrdinalIgnoreCase) || Bot.Map.PlayerCount > 1)
            {
                clock.Stop();
                JoinSoloRoom();
                Bot.Map.Jump(Cell, Pad);
                continue;
            }
            if (!string.Equals(Bot.Player.Cell, Cell, StringComparison.OrdinalIgnoreCase))
            {
                clock.Stop();
                Bot.Map.Jump(Cell, Pad);
                Bot.Sleep(500);
                continue;
            }
            if (!Bot.Monsters.CurrentAvailableMonsters.Any(m => m.Name == Target))
            {
                clock.Stop();
                Bot.Sleep(500);
                continue;
            }
            if (!Bot.Player.HasTarget)
                Bot.Combat.Attack(Target);
            clock.Start();
            Bot.Sleep(500);
        }
    }

    /// <summary>Joins a new private /classhall room (random number) and retries while someone else is there.</summary>
    private void JoinSoloRoom()
    {
        for (var i = 0; i < 10 && !Bot.ShouldExit; i++)
        {
            Core.PrivateRoomNumber = _rng.Next(100000, 1000000);
            Core.Join($"{Map}-{Core.PrivateRoomNumber}", "Enter", "Spawn", ignoreCheck: true);
            if (string.Equals(Bot.Map.Name, Map, StringComparison.OrdinalIgnoreCase) && Bot.Map.PlayerCount <= 1)
            {
                Bot.Log($"[ClassSample] Joined {Map}-{Core.PrivateRoomNumber}.");
                return;
            }
        }
        Bot.Log("[ClassSample] Could not find an empty /classhall room after 10 tries.");
    }

    /// <summary>
    /// Tries once to bank again each class this script took out of the bank (not while worn). CoreBots' ToBank refuses
    /// classes on the Game4000 client, so such a class stays in the inventory; that is logged.
    /// </summary>
    private void ReturnToBank()
    {
        foreach (var id in _fromBank.ToList())
        {
            if (Bot.Inventory.Items.Any(i => i.ID == id && i.Equipped))
                continue;
            _fromBank.Remove(id);
            Core.ToBank(id);
            if (Bot.Inventory.Contains(id))
                Bot.Log($"[ClassSample] Class #{id} was taken from the bank and stays in the inventory.");
        }
    }

    // ------------------------------------------------------------------ progress

    private void LoadProgress(bool reset)
    {
        _progress = new JObject { ["entries"] = new JObject() };
        if (reset || !File.Exists(_progressPath))
            return;
        try
        {
            var loaded = JObject.Parse(File.ReadAllText(_progressPath));
            if (loaded["entries"] is JObject)
                _progress = loaded;
        }
        catch (Exception ex)
        {
            Bot.Log($"[ClassSample] Progress file unreadable ({ex.Message}); starting over.");
        }
    }

    private bool IsDone(string key) => (string?)_progress["entries"]?[key]?["status"] == "done";

    private void Save(string name, int rank, string status, int activeSeconds, int deaths, DateTime start, string? reason)
    {
        var entry = new JObject
        {
            ["class"] = name,
            ["rank"] = rank,
            ["status"] = status,
            ["activeSeconds"] = activeSeconds,
            ["deaths"] = deaths,
            ["rotationSource"] = RotationSource(name),
            ["mode"] = Mode,
            ["reason"] = reason,
            ["scriptVersion"] = Version,
            ["startUtc"] = start.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            ["endUtc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")
        };
        ((JObject)_progress["entries"]!)[$"{name}|{rank}"] = entry;
        _progress["scriptVersion"] = Version;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_progressPath))!);
        var tmp = _progressPath + ".tmp";
        File.WriteAllText(tmp, _progress.ToString(Formatting.Indented));
        File.Move(tmp, _progressPath, overwrite: true);
        Bot.Log($"[ClassSample] {name} (rank {rank}): {status}, {activeSeconds} s active, {deaths} deaths{(reason == null ? "" : $" ({reason})")}.");
    }

    /// <summary>
    /// Which Skua skill file has a rotation for the class (only reported; Skua's own skill loader picks the skills):
    /// "UserAdvancedSkills", "AdvancedSkills" or "none".
    /// </summary>
    private static string RotationSource(string className)
    {
        if (HasClass(Path.Combine(ClientFileSources.SkuaDIR, "UserAdvancedSkills.json"), className))
            return "UserAdvancedSkills";
        if (HasClass(ClientFileSources.SkuaAdvancedSkillsFile, className))
            return "AdvancedSkills";
        return "none";
    }

    private static bool HasClass(string path, string className)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            var skills = JObject.Parse(File.ReadAllText(path));
            return skills.Properties().Any(p => string.Equals(p.Name, className, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Rank of a class from its total CP: rank r (2..10) needs (5·r·(r+1))² points (rank 2 = 900, rank 10 = 302,500).</summary>
    private static int RankFromClassPoints(int cp)
    {
        var rank = 1;
        while (rank < 10 && cp >= (int)Math.Pow(5.0 * (rank + 1) * (rank + 2), 2))
            rank++;
        return rank;
    }
}
