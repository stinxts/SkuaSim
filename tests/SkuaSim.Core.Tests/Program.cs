using System.Diagnostics;
using System.Runtime.CompilerServices;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

var installation = SkuaInstallation.Detect();
SkuaAssemblyResolver.Register(installation.ProbeDirectories);

// Child-process mode used by the cross-process determinism test.
if (args.Length >= 2 && args[0] == CoreTests.FingerprintArg)
    return CoreTests.PrintDeterminismFingerprint(installation, args[1]);
// Child-process mode used by the class sampler's shared progress file test.
if (args.Length >= 4 && args[0] == ClassSampleSharingTests.ChildArg)
    return ClassSampleSharingTests.RunChild(installation, args[1], args[2], args[3]);

return CoreTests.RunAll(installation);

internal static class CoreTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RunAll(SkuaInstallation installation)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skuasim_core_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var startDir = Directory.GetCurrentDirectory();

        try
        {
            var runner = new SimulationRunner(installation);
            FreezeLiveData(runner, tempDir);
            if (Environment.GetEnvironmentVariable("SKUASIM_CORE_ONLY") == "sharing") // test 48 only
            {
                ClassSampleSharingTests.Run(runner, tempDir);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("SKUASIM_CORE_ONLY") == "sampler") // the class sampler tests only (29, 39, 39b, 48)
            {
                TestClassSampleScript(runner, tempDir);
                TestClassSampleWeaponPass(runner, tempDir);
                TestClassSampleTiers(runner, tempDir);
                ClassSampleSharingTests.Run(runner, tempDir);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("SKUASIM_CORE_ONLY") == "tiers") // quick loop on the sampler tiers test
            {
                TestClassSampleTiers(runner, tempDir);
                return 0;
            }

            TestEndToEndAndDeterminism(runner, tempDir);
            TestCompileAndInspectScript(runner, tempDir);
            TestSessionPauseResumeAndLiveSnapshot(runner, tempDir);
            TestSpeedPacingAndStopWhilePaused(runner, tempDir);
            TestXpLevelProgression(runner, tempDir);
            TestMaxRealSecondsExcludesCompile(installation, tempDir);
            TestStatProgressionAndEnhancements(runner, tempDir);
            TestClassCombatDodgeCritHealAndDeterminism(runner, tempDir);
            TestCatalogClassCalibration(installation, tempDir);
            TestBoostsEnhancementUnlocksAndLongVirtualDuration(runner, tempDir);
            TestKillQuestHintsOnDemandMonstersAndStallDetector(runner, tempDir);
            TestCrossProcessDeterminism(tempDir);
            TestSchemaV2QuestGatedAndUnknownRateDrops(runner, tempDir);
            TestRealDataRewardsRespawnHouseResetsAndCalendar(runner, tempDir);
            TestBackgroundTaskDeterminism(runner, tempDir);
            TestQuestPetsAndUnlockItems(runner, tempDir);
            TestClassProfilesAndSharedData(tempDir);
            TestPvpMatchMtcidAndTrophies(runner, tempDir);
            TestServerWarnings(runner, tempDir);
            TestInjectedFaults(runner, tempDir);
            TestScenarioAssertions(runner, tempDir);
            TestFrozenDataSnapshots(runner, tempDir);
            TestServerList(runner, tempDir);
            TestQuestGateNamesResolved(runner, tempDir);
            TestDiagnosticGeneratorAndBugReport(runner, tempDir);
            TestFarmTargetsWithCarriedOverQuests(runner, tempDir);
            TestAutoAttackAndSkillRotations(installation, tempDir);
            TestClassSampleScript(runner, tempDir);
            TestClassUnknownsAndPerClassRank(installation, tempDir);
            TestRngDomainsCombatDoesNotShiftDrops(runner, tempDir);
            TestEventDrivenCombat(runner, tempDir);
            TestRealCooldownsAndMana(runner, tempDir);
            TestAutoAttackAfterSkillAurasAndRules(runner, tempDir);
            AqwWikiClassCatalogTests.Run(tempDir);
            ClassMechanicsSpecTests.Run();
            ClassMechanicsParserTests.Run();
            TestClassOnlyContributions(tempDir);
            TestClassSampleWeaponPass(runner, tempDir);
            TestClassSampleTiers(runner, tempDir);
            TestClientStatModel();
            TestWeaponDamageSpreadAndCrit(runner, tempDir);
            TestHasteCapInCooldownMath(runner, tempDir);
            TestRestRules(runner, tempDir);
            TestWaitTimeoutsArePolls(runner, tempDir);
            TestWaitForComparesReferences(runner, tempDir);
            TestSkillRangeSeenByScripts(runner, tempDir);
            PassiveRegenTests.Run(runner, tempDir);
            ClassSampleSharingTests.Run(runner, tempDir);
            CombatExitTests.Run(runner, tempDir);
            TestClassSampleAutoEnhance(runner, tempDir);
            TestGameDataHeldByCollector(tempDir);
            MeasuredDamageTests.Run(installation, tempDir);
            MeasuredManaTests.Run(installation, tempDir);
            MeasuredExtrasTests.Run(installation, tempDir);
            MeasuredSustainTests.Run(installation, tempDir);
            WorldLockTests.Run();
            ClassClonesTests.Run(tempDir);
            ClassCloneLookupTests.Run(installation, tempDir);

            Console.WriteLine("All SkuaSim.Core tests passed successfully!");
            return 0;
        }
        finally
        {
            Directory.SetCurrentDirectory(startDir);
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    /// <summary>
    /// Copies the live data folder and makes the copy the default for this process and its children (the runner looks in the
    /// current directory first). Game clients with the Collector rewrite gamedata.json during the tests, and two runs that
    /// must be identical would then read different data.
    /// </summary>
    private static void FreezeLiveData(SimulationRunner runner, string tempDir)
    {
        if (runner.FindDefaultGameDataPath() is not { } live || !File.Exists(live))
            return;
        var source = Path.GetDirectoryName(Path.GetFullPath(live))!;
        var root = Path.Combine(tempDir, "frozen");
        var contrib = Path.Combine(source, "contrib");
        var files = Directory.GetFiles(source, "*.json").Where(f => Path.GetFileName(f) is not ("packet_schemas.json" or "kill_journal.json"));
        if (Directory.Exists(contrib))
            files = files.Concat(Directory.GetFiles(contrib));
        foreach (var file in files)
        {
            var target = Path.Combine(root, "data", Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = File.Create(target);
            input.CopyTo(output);
        }
        Directory.SetCurrentDirectory(root);
    }

    private static void TestEndToEndAndDeterminism(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("1. Testing end-to-end farm + quest + shop script execution & expanded snapshot...");
        var sampleScript = Path.Combine(tempDir, "SampleFarmBot.cs");
        File.WriteAllText(sampleScript, """
        //cs_include Scripts/CoreBots.cs
        using Skua.Core.Interfaces;

        public class SampleFarmBot
        {
            public IScriptInterface Bot => IScriptInterface.Instance;
            public CoreBots Core => CoreBots.Instance;

            public void ScriptMain(IScriptInterface bot)
            {
                Core.SetOptions(disableClassSwap: true);

                // 1. Unbank an item from the scenario bank
                Core.Unbank("Ancient Relic");

                // 2. Complete quest #2 (Chieftain's Head) by farming on northmountain cell r2
                Core.RegisterQuests(2);
                while (!Bot.ShouldExit && Bot.Quests.Completed.Count < 1 && Bot.Player.Gold < 510000) // safety cap only: the quest watcher (a background flow) turns the quest in
                {
                    Core.KillMonster("northmountain", "r2", "Left", "*", log: false);
                }
                Core.CancelRegisteredQuests();

                // 3. Farm a direct drop item (5x Mystic Shard)
                Core.KillMonster("northmountain", "r2", "Left", "*", "Mystic Shard", 5, isTemp: false, log: false);

                Core.SetOptions(false);
            }
        }
        """);

        var scenario = new Scenario
        {
            Name = "SampleFarmBot Verification",
            Seed = 777,
            Player = new PlayerSetup
            {
                Username = "Tester",
                Level = 100,
                Gold = 500_000,
                Class = "ArchPaladin",
                MaxHealth = 10_000,
                DamagePerSecond = 8_000
            },
            Bank = new List<ItemSetup>
            {
                new() { Name = "Ancient Relic", Quantity = 3 }
            }
        };

        var report1 = runner.Run(new SimulationRunOptions
        {
            ScriptPath = sampleScript,
            Scenario = scenario,
            SeedOverride = 777
        });

        Assert(report1.Outcome == SimulationOutcome.Completed, $"Expected Completed, got {report1.Outcome} ({report1.ExceptionText ?? report1.StopReason})");
        Assert(report1.QuestsCompleted >= 1, $"Expected at least 1 quest completed, got {report1.QuestsCompleted}");
        Assert(report1.FinalState.Inventory.Any(i => i.Name == "Ancient Relic" && i.Quantity == 3), "Expected Ancient Relic x3 unbanked into inventory");
        Assert(report1.FinalState.Inventory.Any(i => i.Name == "Mystic Shard" && i.Quantity >= 5), "Expected Mystic Shard x5 farmed into inventory");
        Assert(report1.FinalState.Username == "Tester", "Expected FinalState.Username == Tester");
        Assert(report1.FinalState.MaxHealth == 10_000, "Expected FinalState.MaxHealth == 10000");
        Assert(report1.FinalState.EquippedClass == "ArchPaladin", $"Expected ArchPaladin equipped, got {report1.FinalState.EquippedClass}");
        Assert(report1.FinalState.Kills == report1.Kills && report1.Kills > 0, "Expected FinalState.Kills to match report");
        Assert(report1.FinalState.MapCells.Count > 0 && report1.FinalState.MapMonsters.Count > 0, "Expected map cells and monsters in snapshot");
        Assert(report1.FinalState.QuestDetails.Any(q => q.Id == 2 && q.TurnIns >= 1), "Expected Quest #2 turn-in in QuestDetails");
        Assert(report1.FinalState.MapsVisited.Contains("northmountain", StringComparer.OrdinalIgnoreCase), "Expected northmountain in MapsVisited");
        Console.WriteLine($"   OK: Completed in {report1.VirtualDuration} virtual time ({report1.RealDuration.TotalSeconds:F2}s real), Kills={report1.Kills}, QuestsCompleted={report1.QuestsCompleted}");

        // Export Scenario: the end of run 1 becomes the start of a new run (chained scripts).
        var exported = report1.EndScenario;
        Assert(exported != null && exported.Seed == scenario.Seed && exported.StartDate == report1.StartUtc + TimeSpan.FromSeconds(Math.Floor(report1.VirtualDuration.TotalSeconds)),
            "The exported scenario must start at the end of the run (same seed setting)");
        Assert(exported!.Player.Level == report1.FinalState.Level && exported.Player.Gold == report1.FinalState.Gold &&
               exported.Player.Class == "ArchPaladin" && exported.Location.Map == report1.FinalState.Map &&
               exported.Quests.Completed.SequenceEqual(report1.FinalState.CompletedQuests.OrderBy(id => id)),
            $"The exported scenario must keep level, gold, class, location and completed quests (lv {exported.Player.Level}/{report1.FinalState.Level}, " +
            $"gold {exported.Player.Gold}/{report1.FinalState.Gold}, class {exported.Player.Class}, map {exported.Location.Map}/{report1.FinalState.Map}, " +
            $"completed [{string.Join(",", exported.Quests.Completed)}] vs [{string.Join(",", report1.FinalState.CompletedQuests)}])");
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<Scenario>(exported.ToJson(), Scenario.JsonOptions)!;
        var idleScript = Path.Combine(tempDir, "IdleBot.cs");
        File.WriteAllText(idleScript, "using Skua.Core.Interfaces;\npublic class IdleBot { public void ScriptMain(IScriptInterface bot) { bot.Sleep(1000); } }\n");
        var chained = runner.Run(new SimulationRunOptions { ScriptPath = idleScript, Scenario = reloaded });
        Assert(chained.Outcome == SimulationOutcome.Completed && chained.Seed == scenario.Seed &&
               chained.FinalState.Gold == report1.FinalState.Gold && chained.FinalState.Level == report1.FinalState.Level &&
               chained.FinalState.Inventory.Any(i => i.Name == "Ancient Relic" && i.Quantity == 3) &&
               chained.FinalState.Inventory.Any(i => i.Name == "Mystic Shard" && i.Quantity >= 5) &&
               chained.FinalState.CompletedQuests.Count == report1.FinalState.CompletedQuests.Count && chained.FinalState.EquippedClass == "ArchPaladin",
            $"A run from the exported scenario must start with the same character ({chained.Outcome}: {chained.ExceptionText ?? chained.StopReason})");
        Console.WriteLine($"   OK: Exported scenario reloaded (Lv {chained.FinalState.Level}, {chained.FinalState.Inventory.Count} items)");

        Console.WriteLine("2. Testing virtual clock determinism (same seed => identical outcome)...");
        var report2 = runner.Run(new SimulationRunOptions
        {
            ScriptPath = sampleScript,
            Scenario = scenario,
            SeedOverride = 777
        });

        Assert(report1.VirtualDuration == report2.VirtualDuration, $"Virtual duration mismatch: {report1.VirtualDuration} vs {report2.VirtualDuration}");
        Assert(report1.Kills == report2.Kills, $"Kills mismatch: {report1.Kills} vs {report2.Kills}");
        Assert(report1.FinalState.Gold == report2.FinalState.Gold, $"Gold mismatch: {report1.FinalState.Gold} vs {report2.FinalState.Gold}");
        Console.WriteLine($"   OK: Deterministic across runs (VirtualDuration={report2.VirtualDuration}, Kills={report2.Kills}, Gold={report2.FinalState.Gold})");
    }

    private static void TestCompileAndInspectScript(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("3. Testing standalone Compile & InspectScript option discovery...");
        var inspectScript = Path.Combine(tempDir, "InspectableBot.cs");
        File.WriteAllText(inspectScript, """
        using System.Collections.Generic;
        using Skua.Core.Interfaces;
        using Skua.Core.Options;

        public class InspectableBot
        {
            public enum FarmMode { Safe, Fast, Turbo }

            public string OptionsStorage = "InspectStorage";

            public List<IOption> Options = new()
            {
                new Option<bool>("AutoSell", "Auto Sell", "Sell junk", true),
                new Option<FarmMode>("Mode", "Farm Mode", "Execution speed", FarmMode.Fast)
            };

            public List<IOption> ExtraSelect = new()
            {
                new Option<int>("BatchSize", "Batch Size", "Items per batch", 25)
            };

            public void ScriptMain(IScriptInterface bot)
            {
            }
        }
        """);

        var compile = runner.Compile(inspectScript);
        Assert(compile.Success && compile.Main != null, "Expected InspectableBot to compile cleanly");
        Assert(compile.Main!.ScriptMainClasses.Contains("InspectableBot"), "Expected InspectableBot in ScriptMainClasses");

        var inspection = runner.InspectScript(inspectScript);
        Assert(inspection.Success, $"Expected InspectScript to succeed, got: {inspection.ErrorMessage}");
        Assert(inspection.ScriptClass == "InspectableBot", $"Unexpected ScriptClass: {inspection.ScriptClass}");
        Assert(inspection.OptionsStorage == "InspectStorage", $"Unexpected OptionsStorage: {inspection.OptionsStorage}");
        Assert(inspection.Options.Count == 3, $"Expected 3 options, got {inspection.Options.Count}");

        var modeOpt = inspection.Options.FirstOrDefault(o => o.Name == "Mode");
        Assert(modeOpt != null, "Expected 'Mode' option");
        Assert(modeOpt!.ValueType == "Enum", $"Expected Enum type for Mode, got {modeOpt.ValueType}");
        Assert(modeOpt.DefaultValue is string s && s == "Fast", $"Expected Mode default 'Fast' string, got {modeOpt.DefaultValue}");
        Assert(modeOpt.AllowedValues.SequenceEqual(new[] { "Safe", "Fast", "Turbo" }), "Expected FarmMode enum values");

        var batchOpt = inspection.Options.FirstOrDefault(o => o.Name == "BatchSize");
        Assert(batchOpt != null && batchOpt.Category == "ExtraSelect" && batchOpt.DefaultValue is int b && b == 25, "Expected ExtraSelect BatchSize=25");

        var brokenScript = Path.Combine(tempDir, "BrokenBot.cs");
        File.WriteAllText(brokenScript, "public class BrokenBot { public void ScriptMain(IScriptInterface bot) { int x = ; } }");
        var brokenInspection = runner.InspectScript(brokenScript);
        Assert(!brokenInspection.Success && brokenInspection.CompileResult.Errors.Count > 0, "Expected compile errors for BrokenBot");

        // Also test Skua MultiOptions ordering + whitespace section headers (" ")
        var multiScript = Path.Combine(tempDir, "MultiOptionsBot.cs");
        File.WriteAllText(multiScript, """
        using System.Collections.Generic;
        using Skua.Core.Interfaces;
        using Skua.Core.Options;

        public class MultiOptionsBot
        {
            public string OptionsStorage = "MultiTest";
            public string[] MultiOptions = { "Generic", "Select" };

            // Declared intentionally AFTER Select in MultiOptions order to verify MultiOptions ordering
            public List<IOption> Select = new()
            {
                new Option<bool>("1001", "Buy Sword", "Mode [select] only", false)
            };

            public List<IOption> Generic = new()
            {
                new Option<bool>("SkipOptions", "Skip options", "Skip popup", false),
                new Option<string>(" ", "Mode Explanation [all]", "Gets all items", "click here")
            };

            public void ScriptMain(IScriptInterface bot) { }
        }
        """);
        var multiInspection = runner.InspectScript(multiScript);
        Assert(multiInspection.Success, $"MultiOptions inspect failed: {multiInspection.ErrorMessage}");
        Assert(multiInspection.Options.Count == 3, $"Expected 3 multi options (including header), got {multiInspection.Options.Count}");
        Assert(multiInspection.Options[0].Category == "Generic" && multiInspection.Options[0].Name == "SkipOptions",
            $"Expected Generic first per MultiOptions order, got {multiInspection.Options[0].Category}/{multiInspection.Options[0].Name}");
        Assert(multiInspection.Options[1].IsHeader && multiInspection.Options[1].DisplayName == "Mode Explanation [all]",
            "Expected whitespace option to be flagged IsHeader=true");
        Assert(multiInspection.Options[2].Category == "Select" && multiInspection.Options[2].ValueType == "System.Boolean",
            "Expected Select boolean option second");

        Console.WriteLine($"   OK: Discovered {inspection.Options.Count} option(s), MultiOptions ordering & headers verified, compile diagnostics clean");
    }

    private static void TestSessionPauseResumeAndLiveSnapshot(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("4. Testing async SimulationSession Pause/Resume, stall immunity & live incremental trace...");
        var pauseScript = Path.Combine(tempDir, "SessionPauseBot.cs");
        File.WriteAllText(pauseScript, """
        using Skua.Core.Interfaces;

        public class SessionPauseBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("testarena", "r1", "Left");
                bot.Log("step-0");
                for (var i = 1; i <= 5 && !bot.ShouldExit; i++)
                {
                    bot.Sleep(150);
                    bot.Log($"step-{i}");
                }
                bot.Kill.Monster("Boss Guard");
                bot.Drops.Pickup("Guard Token");
            }
        }
        """);

        var scenario = new Scenario
        {
            Name = "Live Session Test",
            Seed = 123,
            Player = new PlayerSetup
            {
                Username = "LiveHero",
                Class = "Legion Revenant",
                DamagePerSecond = 6_000
            },
            Factions = new List<FactionSetup>
            {
                new() { Name = "Doomwood", Rank = 4 }
            },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["testarena"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup>
                    {
                        new()
                        {
                            Name = "Boss Guard",
                            Cell = "r1",
                            MaxHP = 5_000,
                            Level = 50,
                            Drops = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["Guard Token"] = 1.0
                            }
                        }
                    }
                }
            },
            Limits = new LimitsSetup
            {
                MaxRealSeconds = 20,
                StallRealSeconds = 2.0
            }
        };

        using var session = runner.Start(
            new SimulationRunOptions { ScriptPath = pauseScript, Scenario = scenario },
            new SimulationSessionOptions { InitialSpeedMultiplier = 4.0 });

        var logCursor = 0;
        long traceCursor = 0;
        var streamedLogs = new List<TraceEntry>();

        var sawStep1 = SpinWaitUntil(() =>
        {
            var batch = session.ReadScriptLogsSince(logCursor, out logCursor);
            streamedLogs.AddRange(batch);
            return streamedLogs.Any(l => l.Text == "step-1") || session.State == SimulationState.Completed;
        }, TimeSpan.FromSeconds(10));

        Assert(sawStep1, "Timed out waiting for step-1 log");
        session.Pause();
        var becamePaused = SpinWaitUntil(() => session.State == SimulationState.Paused && session.IsPaused, TimeSpan.FromSeconds(2));
        Assert(becamePaused, $"Expected session to pause, state was {session.State}");

        var pausedSnap = session.GetLiveSnapshot();
        Assert(pausedSnap.World.Username == "LiveHero", $"Expected LiveHero, got {pausedSnap.World.Username}");
        Assert(pausedSnap.World.EquippedClass == "Legion Revenant", $"Expected Legion Revenant, got {pausedSnap.World.EquippedClass}");
        Assert(pausedSnap.World.CellMonsters.Any(m => m.Name == "Boss Guard"), "Expected Boss Guard in live CellMonsters");
        Assert(pausedSnap.World.Factions.Any(f => f.Name == "Doomwood" && f.Rank == 4), "Expected Doomwood rank 4 in live Factions");
        Assert(pausedSnap.TotalApiCalls > 0 && !string.IsNullOrEmpty(pausedSnap.LastApiCall), "Expected live API telemetry");

        var timelineBatch = session.ReadTimelineSince(traceCursor, out traceCursor, out var dropped);
        Assert(timelineBatch.Count > 0 && !dropped, "Expected live timeline entries without drops");

        // Wait longer than StallRealSeconds (2.0s) while paused; stall detector must remain suspended.
        Thread.Sleep(2300);
        Assert(session.State == SimulationState.Paused, $"Expected session to stay Paused across >2s stall window, state is {session.State}");
        var afterHoldSnap = session.GetLiveSnapshot();
        Assert(afterHoldSnap.VirtualTime == pausedSnap.VirtualTime, $"Expected virtual clock frozen during pause ({pausedSnap.VirtualTime} vs {afterHoldSnap.VirtualTime})");

        session.Resume();
        Assert(session.Completion.Wait(15_000), "Timed out waiting for resumed session to complete");
        var report = session.Completion.GetAwaiter().GetResult();

        Assert(report.Outcome == SimulationOutcome.Completed, $"Expected Completed after resume, got {report.Outcome} ({report.ExceptionText ?? report.StopReason})");
        Assert(report.FinalState.Inventory.Any(i => i.Name == "Guard Token" && i.Quantity >= 1), "Expected Guard Token drop picked up");

        while (true)
        {
            var tail = session.ReadScriptLogsSince(logCursor, out logCursor);
            if (tail.Count == 0)
                break;
            streamedLogs.AddRange(tail);
        }
        Assert(streamedLogs.Count == report.ScriptLogs.Count, $"Expected {report.ScriptLogs.Count} incremental logs, got {streamedLogs.Count}");
        Assert(streamedLogs.Select(l => l.Text).SequenceEqual(report.ScriptLogs.Select(l => l.Text)), "Expected incremental logs to match report logs identically");

        var finalLive = session.GetLiveSnapshot();
        Assert(finalLive.PausedTime >= TimeSpan.FromMilliseconds(1800), $"Expected >=1.8s recorded PausedTime, got {finalLive.PausedTime}");
        Console.WriteLine($"   OK: Paused {finalLive.PausedTime.TotalSeconds:F2}s safely (>2s stall limit), active={report.RealDuration.TotalSeconds:F2}s, logs={streamedLogs.Count}");
    }

    private static void TestSpeedPacingAndStopWhilePaused(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("5. Testing SpeedMultiplier pacing determinism & immediate Stop while StartPaused...");
        var pacedScript = Path.Combine(tempDir, "PacedBot.cs");
        File.WriteAllText(pacedScript, """
        using Skua.Core.Interfaces;

        public class PacedBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                for (var i = 0; i < 4; i++)
                {
                    bot.Sleep(200);
                    bot.Log($"tick-{i}");
                }
            }
        }
        """);

        var scenario = new Scenario { Name = "Pacing Test", Seed = 55 };
        var instantReport = runner.Run(new SimulationRunOptions { ScriptPath = pacedScript, Scenario = scenario });

        using var pacedSession = runner.Start(
            new SimulationRunOptions { ScriptPath = pacedScript, Scenario = scenario },
            new SimulationSessionOptions { InitialSpeedMultiplier = 8.0 });
        Assert(pacedSession.Completion.Wait(10_000), "Timed out waiting for paced run");
        var pacedReport = pacedSession.Completion.GetAwaiter().GetResult();

        Assert(instantReport.VirtualDuration == pacedReport.VirtualDuration, "Expected paced run to have identical virtual duration to instant run");
        Assert(pacedReport.RealDuration >= TimeSpan.FromMilliseconds(55), $"Expected >=55ms paced real duration for 800ms at 8x, got {pacedReport.RealDuration.TotalMilliseconds:F0}ms");

        var loopScript = Path.Combine(tempDir, "LoopBot.cs");
        File.WriteAllText(loopScript, """
        using Skua.Core.Interfaces;

        public class LoopBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                while (!bot.ShouldExit)
                {
                    bot.Sleep(500);
                }
            }
        }
        """);

        using var stopSession = runner.Start(
            new SimulationRunOptions { ScriptPath = loopScript, Scenario = scenario },
            new SimulationSessionOptions { StartPaused = true });

        var paused = SpinWaitUntil(() => stopSession.State == SimulationState.Paused && stopSession.IsPaused, TimeSpan.FromSeconds(60));
        Assert(paused, $"Expected StartPaused session to enter Paused state, got {stopSession.State}");
        Thread.Sleep(150);
        Assert(stopSession.GetLiveSnapshot().VirtualTime == TimeSpan.Zero, "Expected StartPaused virtual time to stay zero before execution");

        var stopSw = Stopwatch.StartNew();
        stopSession.Stop("cancelled while paused");
        Assert(stopSession.Completion.Wait(3_000), "Expected Stop while StartPaused to finish promptly");
        var stopReport = stopSession.Completion.GetAwaiter().GetResult();
        stopSw.Stop();

        Assert(stopReport.Outcome == SimulationOutcome.LimitReached, $"Expected LimitReached on user stop, got {stopReport.Outcome}");
        Assert(stopReport.StopReason == "cancelled while paused", $"Unexpected StopReason: {stopReport.StopReason}");
        Console.WriteLine($"   OK: Paced 8x took {pacedReport.RealDuration.TotalMilliseconds:F0}ms real for {pacedReport.VirtualDuration.TotalMilliseconds:F0}ms virtual; Stop-while-paused unwound in {stopSw.ElapsedMilliseconds}ms");
    }

    private static void TestXpLevelProgression(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("6. Testing XP -> Level progression, MaxHealth scaling & Lv 100 cap...");
        var levelScript = Path.Combine(tempDir, "LevelingBot.cs");
        File.WriteAllText(levelScript, """
        using Skua.Core.Interfaces;

        public class LevelingBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("xpfield", "r1", "Left");
                while (!bot.ShouldExit && bot.Player.Level < 4)
                {
                    bot.Kill.Monster("*");
                }
                bot.Log($"Reached Lv {bot.Player.Level} (XP {bot.Player.XP}/{bot.Player.RequiredXP})");
            }
        }
        """);

        Scenario BuildScenario(int startLevel, int maxHp) => new()
        {
            Name = "XP Progression Test",
            Seed = 99,
            Player = new PlayerSetup
            {
                Username = "LevelTester",
                Level = startLevel,
                MaxHealth = maxHp,
                Class = "Mage",
                DamagePerSecond = 2_000
            },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["xpfield"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup>
                    {
                        new() { Name = "Training Slime", Cell = "r1", MaxHP = 400, Level = 5 }
                    }
                }
            },
            Limits = new LimitsSetup
            {
                MaxVirtualMinutes = 10,
                MaxRealSeconds = 20
            }
        };

        var r1 = runner.Run(new SimulationRunOptions { ScriptPath = levelScript, Scenario = BuildScenario(1, 350) });
        Assert(r1.Outcome == SimulationOutcome.Completed, $"Expected Completed, got {r1.Outcome} ({r1.ExceptionText ?? r1.StopReason})");
        Assert(r1.FinalState.Level >= 4, $"Expected Level >= 4, got {r1.FinalState.Level}");
        Assert(r1.FinalState.MaxHealth == 350 + 35 * (r1.FinalState.Level - 1), $"Expected MaxHealth scaling on level-up, got {r1.FinalState.MaxHealth}");

        // Verify Lv 100 cap does not overflow or exceed 100
        var capScript = Path.Combine(tempDir, "CapBot.cs");
        File.WriteAllText(capScript, """
        using Skua.Core.Interfaces;

        public class CapBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("xpfield", "r1", "Left");
                bot.Kill.Monster("*");
                bot.Kill.Monster("*");
                var ratio = (double)bot.Player.XP / bot.Player.RequiredXP;
                bot.Log($"Lv {bot.Player.Level}, ratio={ratio}");
            }
        }
        """);

        var rCap = runner.Run(new SimulationRunOptions { ScriptPath = capScript, Scenario = BuildScenario(100, 10_000) });
        Assert(rCap.Outcome == SimulationOutcome.Completed, $"Expected Completed for cap check, got {rCap.Outcome}");
        Assert(rCap.FinalState.Level == 100 && rCap.FinalState.MaxHealth == 10_000, $"Expected Level=100 & MaxHealth=10000 at cap, got Lv {rCap.FinalState.Level} HP {rCap.FinalState.MaxHealth}");
        Console.WriteLine($"   OK: Leveled Lv 1 -> Lv {r1.FinalState.Level} in {r1.Kills} kills (MaxHP {r1.FinalState.MaxHealth}); cap at Lv 100 safe");
    }

    private static void TestMaxRealSecondsExcludesCompile(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("7. Testing MaxRealSeconds excludes cold Roslyn compile duration...");
        var coldRunner = new SimulationRunner(installation);
        var coreScript = Path.Combine(tempDir, "ColdCompileBot.cs");
        File.WriteAllText(coreScript, """
        //cs_include Scripts/CoreBots.cs
        using Skua.Core.Interfaces;

        public class ColdCompileBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Sleep(250);
                bot.Log("execution completed after cold compile");
            }
        }
        """);

        var shortLimitScenario = new Scenario
        {
            Name = "Short Execution Real Limit",
            Seed = 11,
            Limits = new LimitsSetup
            {
                MaxRealSeconds = 1.5,
                MaxVirtualMinutes = 5,
                StallRealSeconds = 10
            }
        };

        var report = coldRunner.Run(new SimulationRunOptions
        {
            ScriptPath = coreScript,
            Scenario = shortLimitScenario
        });

        Assert(report.CompileDuration > TimeSpan.FromSeconds(1.5), $"Expected cold compile > 1.5s to verify isolation, got {report.CompileDuration.TotalSeconds:F2}s");
        Assert(report.Outcome == SimulationOutcome.Completed, $"Expected Completed despite compile ({report.CompileDuration.TotalSeconds:F2}s) > MaxRealSeconds (1.5s), got {report.Outcome} ({report.StopReason ?? report.ExceptionText})");
        Console.WriteLine($"   OK: Cold compile took {report.CompileDuration.TotalSeconds:F2}s (> 1.5s limit), script still executed and completed cleanly");
    }

    private static void TestStatProgressionAndEnhancements(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("8. Testing AQW stat progression, enhancement patterns, 50% haste cap & enhanceItemShop packet...");
        var statScript = Path.Combine(tempDir, "StatCheckBot.cs");
        File.WriteAllText(statScript, """
        using System.Linq;
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Items;

        public class StatCheckBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                var s = bot.Player.Stats;
                bot.Log($"STATS STR={s.Strength} INT={s.Intellect} END={s.Endurance} DEX={s.Dexterity} WIS={s.Wisdom} LCK={s.Luck} AP={s.AttackPower} SP={s.SpellPower} HP={bot.Player.MaxHealth} Crit={s.CriticalChance:F3} CritMult={s.CriticalMultiplier:F2} Haste={s.Haste:F3} Dodge={s.EvasionChance:F3}");

                // Optionally enhance Default Staff via %xt%zm%enhanceItemShop% packet
                var staff = bot.Inventory.Items.FirstOrDefault(i => i.Name == "Default Staff");
                if (staff != null && bot.Player.Level >= 10)
                {
                    var beforeSp = s.SpellPower;
                    bot.Send.Packet($"%xt%zm%enhanceItemShop%1%{staff.ID}%51001%141%");
                    var after = bot.Player.Stats;
                    bot.Log($"AFTER_ENH BeforeSP={beforeSp} AfterSP={after.SpellPower} EnhPat={staff.EnhancementPatternID} EnhLvl={staff.EnhancementLevel}");
                }
            }
        }
        """);

        // (a) Lv 1 unenhanced Mage
        var lv1 = runner.Run(new SimulationRunOptions
        {
            ScriptPath = statScript,
            Scenario = new Scenario
            {
                Name = "Lv1 Unenhanced Mage",
                Seed = 10,
                Player = new PlayerSetup { Level = 1, Class = "Mage", ClassRank = 1 },
                Inventory = new List<ItemSetup>
                {
                    new() { Name = "Default Staff", Category = "Staff", Equipped = true, EnhancementLevel = 0, EnhancementPatternID = 0 }
                },
                Limits = new LimitsSetup { MaxRealSeconds = 20 }
            }
        });
        Assert(lv1.Outcome == SimulationOutcome.Completed, $"Lv1 failed: {lv1.ExceptionText ?? lv1.StopReason}");
        Assert(lv1.FinalState.MaxHealth is >= 360 and <= 450, $"Expected realistic Lv1 Mage MaxHP (~370), got {lv1.FinalState.MaxHealth}");
        Assert(lv1.FinalState.Intellect > lv1.FinalState.Strength, "Lv1 Mage should favor INT over STR");

        // (b) Lv 100 Full Wizard Mage vs Lv 100 Full Lucky Mage
        List<ItemSetup> BuildFullSet(int enhPat, int enhLvl, int? procId = null) => new()
        {
            new() { Name = "Arcane Staff", Category = "Staff", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = enhLvl, ProcID = procId },
            new() { Name = "Mage", Category = "Class", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = enhLvl },
            new() { Name = "Wizard Hood", Category = "Helm", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = enhLvl },
            new() { Name = "Spell Cape", Category = "Cape", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = enhLvl }
        };

        var wiz100 = runner.Run(new SimulationRunOptions
        {
            ScriptPath = statScript,
            Scenario = new Scenario
            {
                Name = "Lv100 Wizard Mage",
                Seed = 10,
                Player = new PlayerSetup { Level = 100, Class = "Mage", ClassRank = 10 },
                Inventory = BuildFullSet(6, 100),
                Limits = new LimitsSetup { MaxRealSeconds = 20 }
            }
        });
        var luck100 = runner.Run(new SimulationRunOptions
        {
            ScriptPath = statScript,
            Scenario = new Scenario
            {
                Name = "Lv100 Lucky Mage",
                Seed = 10,
                Player = new PlayerSetup { Level = 100, Class = "Mage", ClassRank = 10 },
                Inventory = BuildFullSet(9, 100),
                Limits = new LimitsSetup { MaxRealSeconds = 20 }
            }
        });
        Assert(wiz100.FinalState.Intellect > luck100.FinalState.Intellect && wiz100.FinalState.SpellPower > luck100.FinalState.SpellPower,
            $"Wizard should have higher INT/SP than Lucky (Wiz INT={wiz100.FinalState.Intellect}, Luck INT={luck100.FinalState.Intellect})");
        Assert(luck100.FinalState.Luck > wiz100.FinalState.Luck && luck100.FinalState.CritMultiplier > wiz100.FinalState.CritMultiplier,
            $"Lucky should have higher LCK/CritMult than Wizard (Luck={luck100.FinalState.Luck} CritMult={luck100.FinalState.CritMultiplier:F2})");
        Assert(wiz100.FinalState.MaxHealth > lv1.FinalState.MaxHealth * 5, "Lv 100 Mage MaxHP must scale far above Lv 1");

        // (c) Verify 50% Haste cap under stacked Forge specials (Vim Helm 25 + Avarice Cape 12 + Dauntless Weapon Proc 14)
        var hasteCap = runner.Run(new SimulationRunOptions
        {
            ScriptPath = statScript,
            Scenario = new Scenario
            {
                Name = "Lv100 Forge Haste Cap",
                Seed = 10,
                Player = new PlayerSetup { Level = 100, Class = "Chrono Assassin", ClassRank = 10 },
                Inventory = new List<ItemSetup>
                {
                    new() { Name = "Forge Blade", Category = "Sword", Equipped = true, EnhancementPatternID = 9, EnhancementLevel = 100, ProcID = 14 },
                    new() { Name = "Chrono Assassin", Category = "Class", Equipped = true, EnhancementPatternID = 9, EnhancementLevel = 100 },
                    new() { Name = "Vim Hood", Category = "Helm", Equipped = true, EnhancementPatternID = 25, EnhancementLevel = 100 },
                    new() { Name = "Avarice Cape", Category = "Cape", Equipped = true, EnhancementPatternID = 12, EnhancementLevel = 100 }
                },
                Limits = new LimitsSetup { MaxRealSeconds = 20 }
            }
        });
        // The server sends haste raw (MECHANICS_RESEARCH.md §1.6): the 50 % cap applies only in the cooldown math.
        Assert(hasteCap.FinalState.Haste > 0 && CoreStatRatings.HasteCooldownCoefficient(hasteCap.FinalState.Haste) >= 0.5,
            $"Haste is reported raw and the cooldown coefficient never drops below 0.5, got haste {hasteCap.FinalState.Haste}");

        // (d) Verify live %xt%zm%enhanceItemShop% boosts stats dynamically
        var enhTest = runner.Run(new SimulationRunOptions
        {
            ScriptPath = statScript,
            Scenario = new Scenario
            {
                Name = "Live Enhance Packet",
                Seed = 10,
                Player = new PlayerSetup { Level = 20, Class = "Mage", ClassRank = 5, Gold = 5000 },
                Inventory = new List<ItemSetup>
                {
                    new() { Name = "Default Staff", Id = 16, Category = "Staff", Equipped = true, EnhancementLevel = 0, EnhancementPatternID = 0 }
                },
                Limits = new LimitsSetup { MaxRealSeconds = 20 }
            }
        });
        Assert(enhTest.Outcome == SimulationOutcome.Completed, $"Enhance packet run failed: {enhTest.ExceptionText}");
        var afterLine = enhTest.ScriptLogs.FirstOrDefault(l => l.Text.Contains("AFTER_ENH"));
        Assert(afterLine != null && afterLine.Text.Contains("EnhPat=6") && afterLine.Text.Contains("EnhLvl=20"),
            $"Expected EnhPat=6 EnhLvl=20 after enhanceItemShop, got '{afterLine?.Text}'");
        var beforePart = int.Parse(afterLine!.Text.Split("BeforeSP=")[1].Split(' ')[0]);
        var afterPart = int.Parse(afterLine.Text.Split("AfterSP=")[1].Split(' ')[0]);
        Assert(afterPart > beforePart, $"Expected SpellPower increase after Wizard enhance ({beforePart} -> {afterPart})");
        Console.WriteLine($"   OK: Lv1 HP={lv1.FinalState.MaxHealth}, Lv100 Wiz INT={wiz100.FinalState.Intellect}/SP={wiz100.FinalState.SpellPower}, Luck CritMult={luck100.FinalState.CritMultiplier:F2}, HasteCap={hasteCap.FinalState.Haste:F2}");
    }

    private static void TestClassCombatDodgeCritHealAndDeterminism(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("9. Testing class dodge, crit, self-heal, natural XP HP scaling & RNG determinism...");
        var combatScript = Path.Combine(tempDir, "CombatBot.cs");
        File.WriteAllText(combatScript, """
        using Skua.Core.Interfaces;

        public class CombatBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("arena", "r1", "Left");
                for (int i = 0; i < 6 && !bot.ShouldExit; i++)
                    bot.Kill.Monster("*");
            }
        }
        """);

        Scenario BuildCombatScenario(string cls, int level, int enhPat) => new()
        {
            Name = $"{cls} Arena Test",
            Seed = 2026,
            Player = new PlayerSetup { Level = level, Class = cls, ClassRank = 10 },
            Inventory = new List<ItemSetup>
            {
                new() { Name = "Test Blade", Category = "Sword", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = level },
                new() { Name = cls, Category = "Class", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = level },
                new() { Name = "Test Helm", Category = "Helm", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = level },
                new() { Name = "Test Cape", Category = "Cape", Equipped = true, EnhancementPatternID = enhPat, EnhancementLevel = level }
            },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["arena"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup>
                    {
                        new() { Name = "Arena Bruiser", Cell = "r1", MaxHP = 25_000, Level = 30 }
                    }
                }
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 20 }
        };

        var ynr1 = runner.Run(new SimulationRunOptions { ScriptPath = combatScript, Scenario = BuildCombatScenario("Yami no Ronin", 80, 3) });
        var ynr2 = runner.Run(new SimulationRunOptions { ScriptPath = combatScript, Scenario = BuildCombatScenario("Yami no Ronin", 80, 3) });
        var ap = runner.Run(new SimulationRunOptions { ScriptPath = combatScript, Scenario = BuildCombatScenario("ArchPaladin", 80, 9) });

        Assert(ynr1.Outcome == SimulationOutcome.Completed && ap.Outcome == SimulationOutcome.Completed, "Combat test did not complete");
        // Dodge from the client stat model (above the 0.04 base); the archetype's invented +0.55 dodge passive is gone.
        Assert(ynr1.FinalState.EvasionChance > CoreStatRatings.BaseDodge && ynr1.FinalState.PlayerDodges > 0,
            $"Expected Yami no Ronin dodge above the base & recorded dodges, got Dodge={ynr1.FinalState.EvasionChance:F2}, Dodges={ynr1.FinalState.PlayerDodges}");
        Assert(ap.FinalState.PlayerCrits > 0 && ap.FinalState.TotalHealingDone > 0,
            $"Expected ArchPaladin crits & healing during combat, got Crits={ap.FinalState.PlayerCrits}, Healed={ap.FinalState.TotalHealingDone}");
        Assert(ynr1.FinalState.PlayerDodges == ynr2.FinalState.PlayerDodges &&
               ynr1.FinalState.PlayerCrits == ynr2.FinalState.PlayerCrits &&
               ynr1.FinalState.TotalDamageDealt == ynr2.FinalState.TotalDamageDealt &&
               ynr1.VirtualDuration == ynr2.VirtualDuration,
            "Same seed must produce identical crits, dodges, damage, and virtual duration");

        // Natural AQW HP progression without hardcoded MaxHealth override
        var lvUpScenario = new Scenario
        {
            Name = "Natural AQW LevelUp",
            Seed = 55,
            Player = new PlayerSetup { Level = 1, Class = "Mage", ClassRank = 1 },
            Inventory = new List<ItemSetup>
            {
                new() { Name = "Default Staff", Category = "Staff", Equipped = true, EnhancementLevel = 0, EnhancementPatternID = 0 }
            },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["arena"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup>
                    {
                        // Level set by the scenario (overrides the captured Frogzard): base XP = 10 x 15 per kill.
                        new() { Name = "Frogzard", Cell = "r1", MaxHP = 60, Level = 15 }
                    }
                }
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 20 }
        };
        var nat = runner.Run(new SimulationRunOptions { ScriptPath = combatScript, Scenario = lvUpScenario });
        Assert(nat.Outcome == SimulationOutcome.Completed && nat.FinalState.Level > 1 && nat.FinalState.MaxHealth > 400,
            $"Expected realistic Lv1->Lv{nat.FinalState.Level} HP scaling (>400), got MaxHP={nat.FinalState.MaxHealth}");

        Console.WriteLine($"   OK: YnR Dodges={ynr1.FinalState.PlayerDodges}, AP Healed={ap.FinalState.TotalHealingDone}/Crits={ap.FinalState.PlayerCrits}, Nat LvUp 1->{nat.FinalState.Level} HP={nat.FinalState.MaxHealth}");
    }

    /// <summary>
    /// Auto attack: a class whose slot 0 is not automatic (auto: false, like Chrono ShadowHunter's "Fire!") deals only
    /// its other skills' share when the rotation never uses skill 0, the full DPS when it does, and nothing with the
    /// executor stopped until the script fires skill 0. An automatic slot 0 keeps hitting with the executor stopped
    /// until Combat.CancelAutoAttack, which keeps the target. Skua.Core 2.1.6 rules (PLAN.md): the executor is off until
    /// Start, Start with nothing loaded and a class missing from the file run the generic rotation 0|1|2|3|4, Stop cancels
    /// the auto attack and target, a missing mode takes the first mode, LoadAdvanced sets SkillUseMode/SkillTimeout, only
    /// UserAdvancedSkills.json is read, and only the first digit of a skill id is parsed.
    /// </summary>
    private static void TestAutoAttackAndSkillRotations(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("28. Testing auto attack: non-automatic slot 0, skill rotations, executor stop and CancelAutoAttack...");
        var dataPath = Path.Combine(tempDir, "autoattack_gamedata.json");
        // Every skill has a damage value here, so the split between slot 0 and the skills is known; skills captured
        // with damage 0 (unknown weight) are covered by test 30.
        File.WriteAllText(dataPath, """
        {
          "SchemaVersion": 5,
          "Classes": {
            "Test Gunslinger": {
              "Name": "Test Gunslinger",
              "Skills": [
                { "Slot": 0, "SkillID": 1, "Name": "Fire!", "Type": "aa", "Damage": 1.05, "CooldownMs": 150, "MpCost": 15, "Auto": false },
                { "Slot": 1, "SkillID": 2, "Name": "Reload", "Type": "p", "Damage": 0.3, "CooldownMs": 6000 },
                { "Slot": 2, "SkillID": 3, "Name": "Tracer Rounds", "Type": "p", "Damage": 0.3, "CooldownMs": 3000, "MpCost": 5 },
                { "Slot": 3, "SkillID": 4, "Name": "FMJ Rounds", "Type": "p", "Damage": 1.47, "CooldownMs": 1500, "MpCost": 5 },
                { "Slot": 4, "SkillID": 5, "Name": "Silver Bullet", "Type": "p", "Damage": 0.3, "CooldownMs": 6000, "MpCost": 5 }
              ]
            }
          }
        }
        """);
        // The user's file has the class (Farm without skill 0, then Base); the downloaded AdvancedSkills.json is only the seed
        // copy of the User file in Skua.Core 2.1.6, so it is never read while the User file exists.
        var userSkills = Path.Combine(tempDir, "UserAdvancedSkills.json");
        File.WriteAllText(userSkills, """
        { "": {}, "Test Gunslinger": {
            "Farm": { "skillUseMode": "UseIfAvailable", "skillTimeout": 250, "skills": [ { "skillId": 1, "rules": [ { "type": "Aura", "auraName": "Rounds Empty" } ] }, { "skillId": 2 }, { "skillId": 3 }, { "skillId": 4 } ] },
            "Base": { "skillUseMode": "WaitForCooldown", "skillTimeout": 150, "skills": [ { "skillId": 0 }, { "skillId": 3 }, { "skillId": 0 }, { "skillId": 1 }, { "skillId": 4 } ] } } }
        """);
        var defaultSkills = Path.Combine(tempDir, "AdvancedSkills.json");
        File.WriteAllText(defaultSkills, """{ "Test Gunslinger": { "Base": { "skills": [ { "skillId": 4 } ] } } }""");

        var script = Path.Combine(tempDir, "AutoAttackBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class AutoAttackBot
        {
            int last = -1;
            int Delta(IScriptInterface bot)
            {
                var hp = bot.Player.Target?.HP ?? -1;
                var d = last < 0 ? 0 : last - hp;
                last = hp;
                return d;
            }

            public void ScriptMain(IScriptInterface bot)
            {
                var cls = bot.Player.CurrentClass?.Name;
                if (cls == "Test Gunslinger")
                    bot.Skills.StartAdvanced(cls, false, ClassUseMode.Farm);
                bot.Combat.Attack("Training Dummy");
                Delta(bot);
                bot.Sleep(10000);
                var first = Delta(bot);
                if (cls == "Test Gunslinger")
                {
                    bot.Skills.StartAdvanced(cls, false, ClassUseMode.Base);
                    bot.Sleep(10000);
                    var withSlot0 = Delta(bot);
                    var baseMode = $"{bot.Skills.SkillUseMode}/{bot.Skills.SkillTimeout}";
                    bot.Skills.Stop();
                    var stopTarget = bot.Player.HasTarget;
                    bot.Combat.Attack("Training Dummy");
                    Delta(bot);
                    bot.Sleep(10000);
                    var stopped = Delta(bot);
                    for (int i = 0; i < 20; i++) { bot.Skills.UseSkill(0); bot.Sleep(500); }
                    var manual0 = Delta(bot);
                    // No "Solo" mode: Skua takes the class's first mode in file order (Farm), not Base.
                    bot.Skills.LoadAdvanced(cls, false, ClassUseMode.Solo);
                    var soloMode = $"{bot.Skills.SkillUseMode}/{bot.Skills.SkillTimeout}";
                    bot.Skills.LoadAdvanced("12 | 3", 333, SkillUseMode.WaitForCooldown);
                    var stringMode = $"{bot.Skills.SkillUseMode}/{bot.Skills.SkillTimeout}";
                    bot.Log($"FARM={first} BASE={withSlot0} STOPPED={stopped} MANUAL0={manual0} STOPTARGET={stopTarget} " +
                            $"BASEMODE={baseMode} SOLOMODE={soloMode} STRINGMODE={stringMode}");
                }
                else
                {
                    var notStarted = first;
                    // Skills.Start() with nothing loaded runs the generic rotation 0 | 1 | 2 | 3 | 4.
                    bot.Skills.Start();
                    Delta(bot);
                    bot.Sleep(10000);
                    var generic = Delta(bot);
                    // Skills.Stop() also cancels the auto attack and the target.
                    bot.Skills.Stop();
                    var stopTarget = bot.Player.HasTarget;
                    bot.Combat.Attack("Training Dummy");
                    Delta(bot);
                    bot.Sleep(10000);
                    var autoOnly = Delta(bot);
                    bot.Combat.CancelAutoAttack();
                    bot.Sleep(10000);
                    var cancelled = Delta(bot);
                    var target = bot.Player.HasTarget;
                    // A class missing from UserAdvancedSkills.json gets the generic rotation too.
                    bot.Skills.StartAdvanced(cls, false, ClassUseMode.Base);
                    var missingMode = bot.Skills.SkillUseMode;
                    bot.Combat.Attack("Training Dummy");
                    Delta(bot);
                    bot.Sleep(10000);
                    var missing = Delta(bot);
                    bot.Log($"NOTSTARTED={notStarted} FULL={generic} AUTOONLY={autoOnly} CANCELLED={cancelled} MISSING={missing} " +
                            $"TARGET={target} STOPTARGET={stopTarget} MISSINGMODE={missingMode}");
                }
            }
        }
        """);

        SimulationReport Run(string cls) => new SimulationRunner(installation).Run(new SimulationRunOptions
        {
            ScriptPath = script,
            GameDataPath = dataPath,
            AdvancedSkillsPaths = [userSkills, defaultSkills],
            Scenario = new Scenario
            {
                Name = "Auto attack",
                Seed = 7,
                Player = new PlayerSetup { Level = 100, Class = cls, ClassRank = 10, Invulnerable = true, DamagePerSecond = 1000 },
                Location = new LocationSetup { Map = "dummyarena", Cell = "r1", Pad = "Left" },
                Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
                {
                    ["dummyarena"] = new MapSetup
                    {
                        Cells = new List<string> { "Enter", "r1" },
                        Monsters = new List<MonsterSetup> { new() { Name = "Training Dummy", Cell = "r1", MaxHP = 5_000_000, Level = 1 } }
                    }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 60 }
            }
        });

        int Value(string log, string key) => int.Parse(System.Text.RegularExpressions.Regex.Match(log, key + @"=(-?\d+)").Groups[1].Value);

        var gun = Run("Test Gunslinger");
        Assert(gun.Outcome == SimulationOutcome.Completed, $"Gunslinger run failed: {gun.ExceptionText ?? gun.StopReason}");
        var g = gun.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("FARM=")) ?? "";
        Assert(g.Length > 0, "Gunslinger result log missing");
        int farm = Value(g, "FARM"), full = Value(g, "BASE"), stopped = Value(g, "STOPPED"), manual0 = Value(g, "MANUAL0");
        // The two sets have different use modes (Farm moves on, Base waits for each entry), so their totals are not comparable.
        Assert(farm > 0 && full > 0, $"Both rotations must deal damage: {g}");
        Assert(stopped == 0, $"Executor stopped + non-automatic slot 0: no damage expected: {g}");
        Assert(manual0 > 0 && manual0 < full, $"Skills.UseSkill(0) alone must deal the slot-0 share only: {g}");
        Assert(g.Contains("STOPTARGET=False"), $"Skills.Stop() must cancel the target: {g}");
        Assert(g.Contains("BASEMODE=WaitForCooldown/150"), $"LoadAdvanced must set SkillUseMode/SkillTimeout from the class set: {g}");
        Assert(g.Contains("SOLOMODE=UseIfAvailable/250"), $"A missing mode must fall back to the first mode in file order (Farm): {g}");
        Assert(g.Contains("STRINGMODE=WaitForCooldown/333"), $"LoadAdvanced(skills, timeout, mode) must set SkillUseMode/SkillTimeout: {g}");
        Assert(gun.Warnings.Any(w => w.Text.Contains("'Fire!' is not automatic") && w.Text.Contains("UserAdvancedSkills.json: Test Gunslinger/Farm")),
            "Expected the non-automatic slot 0 warning naming the user's Farm rotation");
        Assert(gun.Warnings.Any(w => w.Text.Contains("deals no damage")), "Expected the no-damage warning while nothing fires");

        var war = Run("Warrior");
        Assert(war.Outcome == SimulationOutcome.Completed, $"Warrior run failed: {war.ExceptionText ?? war.StopReason}");
        var w = war.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("NOTSTARTED=")) ?? "";
        Assert(w.Length > 0, "Warrior result log missing");
        int wFull = Value(w, "FULL"), notStarted = Value(w, "NOTSTARTED"), autoOnly = Value(w, "AUTOONLY"), cancelled = Value(w, "CANCELLED");
        // B2: the generic rotation waits on each entry in turn, so with Prepared Strike's 12 s cooldown the skills fire
        // about once per 12 s and add little over a 10 s window; crit luck can outweigh them.
        Assert(notStarted > 0 && notStarted < wFull * 1.15, $"Executor never started: only the automatic slot 0 hits, with its share only: {w}");
        Assert(autoOnly > 0 && autoOnly < wFull, $"Executor stopped: an automatic slot 0 keeps hitting, with its share only: {w}");
        Assert(w.Contains("STOPTARGET=False"), $"Skills.Stop() must cancel the target: {w}");
        Assert(cancelled == 0 && w.Contains(" TARGET=True"), $"CancelAutoAttack stops the hits and keeps the target: {w}");
        Assert(!war.Warnings.Any(x => x.Text.Contains("is not automatic")), "An automatic slot 0 must not warn");
        var missing = Value(w, "MISSING");
        Assert(missing > wFull * 0.9 && missing < wFull * 1.1 && w.Contains("MISSINGMODE=UseIfAvailable"),
            $"A class missing from UserAdvancedSkills.json must run the generic rotation (full damage, UseIfAvailable): {w}");

        // Parser and loader details (Skua.Core 2.1.6): first-digit skill ids ("12" is skill 1 whose rule text "2" parses
        // to no rule, B3: ParseUseRule), User file only, parse error = all generic.
        var parsed = SkillRotation.Parse("12 | 3H>50 | 9 | x | 0");
        Assert(parsed != null && string.Join(",", parsed.SkillIds) == "1,3,0" && string.Join(",", parsed.RuleFlags) == "False,True,False",
            $"Only the first digit is the skill id: got [{string.Join(",", parsed?.SkillIds ?? [])}]");
        var onlyUser = AdvancedSkillSets.Load([userSkills, defaultSkills]);
        Assert(onlyUser.Files.Count == 1 && onlyUser.Files[0] == "UserAdvancedSkills.json", "Only the User file must be read");
        var seedOnly = AdvancedSkillSets.Load([Path.Combine(tempDir, "NoSuchUserAdvancedSkills.json"), defaultSkills]);
        Assert(seedOnly.Find("Test Gunslinger", "Farm")?.SkillIds.SequenceEqual([4]) == true, "Without a User file the seed copy is read (first mode used)");
        var broken = Path.Combine(tempDir, "BrokenUserAdvancedSkills.json");
        File.WriteAllText(broken, "{ \"Test Gunslinger\": { ");
        var warned = new List<string>();
        var brokenSets = AdvancedSkillSets.Load([broken, defaultSkills], warned.Add);
        Assert(brokenSets.Files.Count == 0 && brokenSets.Find("Test Gunslinger", "Base") == null && warned.Count == 1,
            "A User file that does not parse leaves no rotation (every class generic) and is reported once");

        Console.WriteLine($"   OK: gunslinger {g}; warrior {w}");
    }

    private static void TestClassUnknownsAndPerClassRank(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("30. Testing class unknowns (damage-0 skills, slot 0 under rules, invented archetype) and per-class rank...");
        var dir = Path.Combine(tempDir, "class_unknowns");
        Directory.CreateDirectory(dir);
        var dataPath = Path.Combine(dir, "gamedata.json");
        // "Test Gunslinger": skills 1-2 captured with damage 0 (as real DoT/buff skills are, e.g. Rogue "Footwork").
        // "Test Archivist": every damage known; its Solo rotation uses skill 0 only under an Aura rule, like the real
        // AdvancedSkills.json "Archivist of Time/Solo" (skill 0 while "Lore Inscribed" has fewer than 1 stack).
        File.WriteAllText(dataPath, """
        {
          "SchemaVersion": 5,
          "Classes": {
            "Test Gunslinger": {
              "Name": "Test Gunslinger",
              "Skills": [
                { "Slot": 0, "SkillID": 1, "Name": "Fire!", "Type": "aa", "Damage": 1.05, "CooldownMs": 150, "Auto": false },
                { "Slot": 1, "SkillID": 2, "Name": "Reload", "Type": "p", "Damage": 0, "CooldownMs": 6000 },
                { "Slot": 2, "SkillID": 3, "Name": "Tracer Rounds", "Type": "m", "Damage": 0, "CooldownMs": 3000 },
                { "Slot": 3, "SkillID": 4, "Name": "FMJ Rounds", "Type": "p", "Damage": 1.47, "CooldownMs": 1500 },
                { "Slot": 4, "SkillID": 5, "Name": "Silver Bullet", "Type": "p", "Damage": 0.3, "CooldownMs": 6000 }
              ]
            },
            "Test Archivist": {
              "Name": "Test Archivist",
              "Skills": [
                { "Slot": 0, "SkillID": 11, "Name": "Inscribe", "Type": "aa", "Damage": 1.0, "CooldownMs": 1000, "Auto": false },
                { "Slot": 1, "SkillID": 12, "Name": "Page", "Type": "m", "Damage": 0.5, "CooldownMs": 3000 },
                { "Slot": 2, "SkillID": 13, "Name": "Margin", "Type": "m", "Damage": 0.5, "CooldownMs": 3000 },
                { "Slot": 3, "SkillID": 14, "Name": "Index", "Type": "m", "Damage": 0.5, "CooldownMs": 3000 },
                { "Slot": 4, "SkillID": 15, "Name": "Folio", "Type": "m", "Damage": 1.5, "CooldownMs": 3000 }
              ]
            }
          }
        }
        """);
        var userSkills = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(userSkills, """
        { "Test Gunslinger": {
            "Farm": { "skills": [ { "skillId": 1 }, { "skillId": 2 }, { "skillId": 3 }, { "skillId": 4 } ] },
            "Base": { "skills": [ { "skillId": 0 }, { "skillId": 1 }, { "skillId": 2 }, { "skillId": 3 }, { "skillId": 4 } ] } },
          "Test Archivist": {
            "Farm": { "skills": [ { "skillId": 1 }, { "skillId": 2 }, { "skillId": 3 }, { "skillId": 4 } ] },
            "Base": { "skills": [ { "skillId": 0, "rules": [ { "type": "None" } ] }, { "skillId": 1 }, { "skillId": 4 } ] },
            "Solo": { "skills": [ { "skillId": 0, "rules": [ { "type": "Aura", "value": 1, "comparison": "less", "auraName": "Lore Inscribed", "auraTarget": "self" } ] }, { "skillId": 1 }, { "skillId": 4 } ] } } }
        """);
        var script = Path.Combine(dir, "ClassUnknownsBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class ClassUnknownsBot
        {
            int last = -1;
            int Delta(IScriptInterface bot)
            {
                var hp = bot.Player.Target?.HP ?? -1;
                var d = last < 0 ? 0 : last - hp;
                last = hp;
                return d;
            }
            int Phase(IScriptInterface bot, string cls, ClassUseMode mode)
            {
                bot.Skills.StartAdvanced(cls, false, mode);
                Delta(bot);
                bot.Sleep(10000);
                return Delta(bot);
            }

            public void ScriptMain(IScriptInterface bot)
            {
                var cls = bot.Player.CurrentClass?.Name;
                if (cls == "Mage")
                {
                    string Ranks() => $"{bot.Player.CurrentClass?.Name}={bot.Player.CurrentClassRank}/{bot.Inventory.GetItem(bot.Player.CurrentClass?.Name ?? "")?.Quantity}";
                    var log = Ranks();
                    bot.Inventory.EquipItem("Rogue"); log += " " + Ranks();
                    bot.Inventory.EquipItem("Warrior"); log += " " + Ranks();
                    bot.Inventory.EquipItem("Mage"); log += " " + Ranks();
                    bot.Log("RANKS " + log);
                    return;
                }
                bot.Combat.Attack("Training Dummy");
                var farm = Phase(bot, cls, ClassUseMode.Farm);
                var full = Phase(bot, cls, ClassUseMode.Base);
                var solo = Phase(bot, cls, ClassUseMode.Solo);
                bot.Log($"FARM={farm} BASE={full} SOLO={solo}");
            }
        }
        """);

        SimulationReport Run(PlayerSetup player, List<ItemSetup>? inventory = null) => new SimulationRunner(installation).Run(new SimulationRunOptions
        {
            ScriptPath = script,
            GameDataPath = dataPath,
            AdvancedSkillsPaths = [userSkills],
            Scenario = new Scenario
            {
                Name = "Class unknowns",
                Seed = 7,
                Player = player,
                Inventory = inventory ?? new(),
                Location = new LocationSetup { Map = "dummyarena", Cell = "r1", Pad = "Left" },
                Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
                {
                    ["dummyarena"] = new MapSetup
                    {
                        Cells = new List<string> { "Enter", "r1" },
                        Monsters = new List<MonsterSetup> { new() { Name = "Training Dummy", Cell = "r1", MaxHP = 5_000_000, Level = 1 } }
                    }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 60 }
            }
        });
        int Value(string log, string key) => int.Parse(System.Text.RegularExpressions.Regex.Match(log, key + @"=(-?\d+)").Groups[1].Value);
        string ResultLog(SimulationReport r) => r.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("FARM=")) ?? "";

        // 1. Damage-0 skills fire in the Farm rotation (no skill 0): the split is unknown, so the damage is not reduced.
        var gun = Run(new PlayerSetup { Level = 100, Class = "Test Gunslinger", ClassRank = 10, Invulnerable = true, DamagePerSecond = 1000 });
        Assert(gun.Outcome == SimulationOutcome.Completed, $"Gunslinger run failed: {gun.ExceptionText ?? gun.StopReason}");
        var g = ResultLog(gun);
        int gFarm = Value(g, "FARM"), gFull = Value(g, "BASE");
        Assert(gFarm > 0 && gFarm > gFull * 0.8, $"An unknown skill weight must not lower the damage when slot 0 does not fire: {g}");
        Assert(gun.Warnings.Any(w => w.Text.Contains("'Reload'") && w.Text.Contains("'Tracer Rounds'") && w.Text.Contains("no damage value")),
            "Expected the unknown-weight warning naming the damage-0 skills");
        Assert(gun.Warnings.Any(w => w.Text.Contains("'Fire!' is not automatic") && w.Text.Contains("does not reduce the damage")),
            "The non-automatic slot-0 warning must say the damage is not reduced when the split is unknown");
        // 3. The archetype table is invented data: reported per class, here through the collector's stat model.
        Assert(gun.SynthesizedData.Any(s => s.Key == "class-archetype:test gunslinger" && s.Description.Contains("collector stat model")),
            $"Expected the invented archetype to be reported: [{string.Join(", ", gun.SynthesizedData.Select(s => s.Key))}]");
        Assert(gun.SynthesizedData.Single(s => s.Key == "class-archetype:test gunslinger").Description.Contains("damagePerSecond replaces the DPS"),
            "With a scenario damagePerSecond the archetype report must say only the DPS is replaced");

        // 2. Known weights: no skill 0 loses its share; skill 0 with a "None" rule always fires; skill 0 under an Aura rule
        // is counted as firing (upper bound) and warned about once.
        var arc = Run(new PlayerSetup { Level = 100, Class = "Test Archivist", ClassRank = 10, Invulnerable = true, DamagePerSecond = 1000 });
        Assert(arc.Outcome == SimulationOutcome.Completed, $"Archivist run failed: {arc.ExceptionText ?? arc.StopReason}");
        var a = ResultLog(arc);
        int aFarm = Value(a, "FARM"), aFull = Value(a, "BASE"), aSolo = Value(a, "SOLO");
        // Long-run ratio Base/Farm = 4/3 (Base: 0|1|4 at the GCD; Farm: 1-4); a 10 s window holds ~8 uses, so the measured
        // ratio moves with the class's haste (client stat model since §3.2 item 1: 1.18 at haste 0.16). 1.1 keeps the
        // behaviour (slot 0's share is lost) without depending on where the window cuts the rotation.
        Assert(aFarm > 0 && aFull > aFarm * 1.1, $"Known weights: a rotation without skill 0 must lose slot 0's share: {a}");
        Assert(aSolo > aFarm * 1.2, $"Skill 0 under a rule is counted as firing (upper bound): {a}");
        Assert(arc.Warnings.Count(w => w.Text.Contains("uses skill 0 'Inscribe' only under rules")) == 1 &&
               arc.Warnings.Any(w => w.Text.Contains("Test Archivist/Solo")),
            "Expected one warning for the Solo rotation's conditional skill 0 (and none for the 'None' rule of Base)");
        Assert(!arc.Warnings.Any(w => w.Text.Contains("no damage value")), "Known weights must not warn about unknown weights");
        var warArc = Run(new PlayerSetup { Level = 100, Class = "Warrior", ClassRank = 10, Invulnerable = true });
        Assert(warArc.SynthesizedData.Any(s => s.Key == "class-archetype:warrior" && s.Description.Contains("table row \"warrior\"")),
            "A table class must report the matched row");

        // 5. Rank follows each class item's CP (AQW iQty). Rogue at 3,600 CP is rank 3; a legacy Warrior item
        // (quantity 1) takes the scenario's classRank 4 (10,000 CP); back on the Mage, rank 10 again.
        var ranks = Run(new PlayerSetup { Level = 100, Class = "Mage", ClassRank = 4, Invulnerable = true },
            new List<ItemSetup>
            {
                new() { Name = "Mage", Category = "Class", Quantity = 302_500, Equipped = true },
                new() { Name = "Rogue", Category = "Class", Quantity = 3_600 },
                new() { Name = "Warrior", Category = "Class" }
            });
        Assert(ranks.Outcome == SimulationOutcome.Completed, $"Rank run failed: {ranks.ExceptionText ?? ranks.StopReason}");
        var r = ranks.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("RANKS ")) ?? "";
        Assert(r == "RANKS Mage=10/302500 Rogue=3/3600 Warrior=4/10000 Mage=10/302500", $"Rank must follow the worn class item's CP: {r}");
        Assert(ranks.FinalState.ClassRank == 10, $"Final class rank must be the Mage's, got {ranks.FinalState.ClassRank}");

        Console.WriteLine($"   OK: gunslinger {g}; archivist {a}; {r}");
    }

    private static void TestCatalogClassCalibration(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("10. Testing Collector Class & Skill profile loading into SimulationRunner...");
        var dataPath = Path.Combine(tempDir, "custom_gamedata.json");
        File.WriteAllText(dataPath, """
        {
          "SchemaVersion": 1,
          "Classes": {
            "Chrono Testblade": {
              "Name": "Chrono Testblade",
              "InferredStatModel": "Dodge Melee",
              "Skills": [
                { "Slot": 0, "ActID": 1, "SkillID": 1, "Name": "Chrono Slash", "Type": "p", "Damage": 1.0, "CooldownMs": 1500, "Auto": true },
                { "Slot": 1, "ActID": 2, "SkillID": 2, "Name": "Time Stitch", "Type": "h", "Damage": -1.5, "CooldownMs": 6000, "IsHealHint": true }
              ],
              "Combat": {
                "Hits": 80,
                "Crits": 40,
                "TotalDamageDealt": 120000,
                "LevelSumForDamage": 6000,
                "HealEvents": 20,
                "TotalHealingDone": 18000,
                "LevelSumForHeal": 1000,
                "AttacksTaken": 50,
                "DodgesTaken": 30
              }
            }
          }
        }
        """);

        var skillScript = Path.Combine(tempDir, "SkillInspectBot.cs");
        File.WriteAllText(skillScript, """
        using Skua.Core.Interfaces;

        public class SkillInspectBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Log($"SKILL0={bot.Player.Skills[0].Name} SKILL1={bot.Player.Skills[1].Name} Dodge={bot.Player.Stats.EvasionChance:F2}");
            }
        }
        """);

        var customRunner = new SimulationRunner(installation);
        var rep = customRunner.Run(new SimulationRunOptions
        {
            ScriptPath = skillScript,
            GameDataPath = dataPath,
            Scenario = new Scenario
            {
                Name = "Catalog Class Calibration",
                Seed = 1,
                Player = new PlayerSetup { Level = 50, Class = "Chrono Testblade", ClassRank = 10 },
                Limits = new LimitsSetup { MaxRealSeconds = 20 }
            }
        });

        Assert(rep.Outcome == SimulationOutcome.Completed, $"Catalog calibration failed: {rep.ExceptionText ?? rep.StopReason}");
        Assert(rep.ScriptLogs.Any(l => l.Text.Contains("SKILL0=Chrono Slash") && l.Text.Contains("SKILL1=Time Stitch")),
            "Expected Bot.Player.Skills to populate from captured Collector sAct skills");
        // The captured dodge rate (30 of 50 = 0.6) is not blended (it includes auras): the stat is the client model's dodge
        // of a level-50 Dodge Melee (M2), and the collected rate is shown next to it in the stat-model report.
        var catReport = rep.SynthesizedData.FirstOrDefault(s => s.Key == "class-category:chrono testblade")?.Description ?? "";
        var rawDodge = double.Parse(System.Text.RegularExpressions.Regex.Match(catReport, @"\(raw\), dodge ([0-9.]+)").Groups[1].Value,
            System.Globalization.CultureInfo.InvariantCulture);
        Assert(catReport.Contains("(M2 ") || catReport.Contains("category M2"), $"The class is a Dodge Melee (M2): {catReport}");
        Assert(Math.Abs(rep.FinalState.EvasionChance - rawDodge) < 0.0006,
            $"Expected the client model's dodge {rawDodge}, not a blend toward the observed 0.6, got {rep.FinalState.EvasionChance:F4}");
        Console.WriteLine($"   OK: Custom captured skills, client-model dodge not blended (Evasion={rep.FinalState.EvasionChance:F2})");
    }

    private static void TestBoostsEnhancementUnlocksAndLongVirtualDuration(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("11. Testing Equipment/Consumable Boosts, Awe/Forge Unlock Quests & Unlimited/Multi-Day Virtual Clock...");

        var boostScript = Path.Combine(tempDir, "BoostAndUnlockBot.cs");
        File.WriteAllText(boostScript, """
        using System.Linq;
        using Skua.Core.Interfaces;
        using Skua.Core.Models;
        using Skua.Core.Models.Items;

        public class BoostAndUnlockBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                var grimRank = bot.Reputation.GetRank("Grimskull Trolling");
                var weap = bot.Inventory.Items.FirstOrDefault(i => i.Equipped && i.ItemGroup == "Weapon");
                var armor = bot.Inventory.Items.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Armor);
                var helm = bot.Inventory.Items.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Helm);
                var xpBoostOn = bot.Boosts.UseExperienceBoost;
                bot.Log($"UNLOCKS GrimRank={grimRank} Weap={weap?.Name} WeapMeta={weap?.Meta} Armor={armor?.Name} Helm={helm?.Name} XpBoost={xpBoostOn}");

                // Advance > 2 days of virtual time to verify multi-day formatting & unlimited mode
                bot.Sleep(2 * 24 * 60 * 60 * 1000 + 3_600_000);
            }
        }
        """);

        var boostedScenario = new Scenario
        {
            Name = "Endgame Boosts + Unlocks + Unlimited Virtual",
            Seed = 7,
            Player = new PlayerSetup { Level = 100, Class = "Void Highlord", ClassRank = 10 },
            Boosts = new BoostsSetup
            {
                XpBoost = true,
                GoldBoost = true,
                ClassPointsBoost = true,
                RepBoost = true,
                ServerBoost = true,
                EquipmentBoosts = new List<GearSlotBoostSetup>
                {
                    new() { Slot = "Weapon", ItemName = "Necrotic Sword of Doom", Meta = "dmgAll:1.51" },
                    new() { Slot = "Armor", ItemName = "Radiant Goddess of War" },
                    new() { Slot = "Helm", ItemName = "Head of the Legion Beast" },
                    new() { Slot = "Cape", ItemName = "Awescended Omni Wings" },
                    new() { Slot = "Pet", ItemName = "Polly Roger" }
                }
            },
            Enhancements = new EnhancementsSetup
            {
                UnlockedAwe = new List<string> { "Spiral Carve", "Awe Blast" },
                UnlockedForge = new List<string> { "Valiance", "Dauntless", "Anima", "Vainglory", "Hearty" }
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 0, MaxRealSeconds = 0 } // 0 = Unlimited virtual & real time!
        };

        // Verify AQW highest-in-category stacking across multi-boost real AQW gear via StatEngine preview
        var preview = StatEngine.PreviewScenarioStats(boostedScenario, GameDataCatalog.Load(null, null));
        Assert(Math.Abs(preview.GearBoosts.DamageAllMultiplier - 1.51) < 0.001, $"Expected NSoD dmgAll 1.51, got {preview.GearBoosts.DamageAllMultiplier}");
        Assert(Math.Abs(preview.GearBoosts.RaceDamageMultipliers["Undead"] - 1.50) < 0.001, $"Expected RGoW Undead 1.50 (overriding HotLB 1.40 & Polly 1.30), got {preview.GearBoosts.RaceDamageMultipliers["Undead"]}");
        Assert(Math.Abs(preview.GearBoosts.XpMultiplier - 1.30) < 0.001, $"Expected HotLB XP 1.30, got {preview.GearBoosts.XpMultiplier}");
        Assert(Math.Abs(preview.GearBoosts.ClassPointsMultiplier - 1.50) < 0.001, $"Expected RGoW/Awescended CP 1.50, got {preview.GearBoosts.ClassPointsMultiplier}");
        Assert(Math.Abs(preview.GearBoosts.RepMultiplier - 1.50) < 0.001, $"Expected RGoW/Awescended Rep 1.50, got {preview.GearBoosts.RepMultiplier}");
        Assert(Math.Abs(preview.GearBoosts.GoldMultiplier - 1.30) < 0.001, $"Expected Gold 1.30, got {preview.GearBoosts.GoldMultiplier}");

        var plainScenario = new Scenario
        {
            Name = "Plain VHL No Boosts",
            Seed = 7,
            Player = new PlayerSetup { Level = 100, Class = "Void Highlord", ClassRank = 10 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 20 }
        };

        var repBoosted = runner.Run(new SimulationRunOptions { ScriptPath = boostScript, Scenario = boostedScenario });
        var repPlain = runner.Run(new SimulationRunOptions { ScriptPath = boostScript, Scenario = plainScenario });

        Assert(repBoosted.Outcome == SimulationOutcome.Completed, $"Boosted unlimited run failed: {repBoosted.ExceptionText ?? repBoosted.StopReason}");
        Assert(repBoosted.VirtualDuration.TotalDays >= 2.0, $"Expected >2 virtual days in unlimited mode, got {repBoosted.VirtualDuration}");
        Assert(repBoosted.FinalState.CompletedQuests.Contains(2937) &&
               repBoosted.FinalState.CompletedQuests.Contains(8741) &&
               repBoosted.FinalState.CompletedQuests.Contains(9172) &&
               repBoosted.FinalState.CompletedQuests.Contains(9466),
            "Expected Awe (#2937) and Forge (#8741 Valiance, #9172 Dauntless, #9466 Hearty) quests auto-unlocked");
        Assert(repBoosted.ScriptLogs.Any(l =>
                l.Text.Contains("GrimRank=7") &&
                l.Text.Contains("Weap=Necrotic Sword of Doom") &&
                l.Text.Contains("WeapMeta=dmgAll:1.51") &&
                l.Text.Contains("Armor=Radiant Goddess of War") &&
                l.Text.Contains("Helm=Head of the Legion Beast") &&
                l.Text.Contains("XpBoost=True")),
            $"Expected real AQW boosted items & GrimRank=7 in logs, got: {string.Join(" | ", repBoosted.ScriptLogs.Select(l => l.Text))}");
        Assert(repBoosted.FinalState.EffectiveDps > repPlain.FinalState.EffectiveDps * 1.4,
            $"Expected +51% dmgAll & Forge enhancements to raise DPS significantly (Boosted={repBoosted.FinalState.EffectiveDps:F0} vs Plain={repPlain.FinalState.EffectiveDps:F0})");

        // Verify SimClock multi-day formatting
        var clk = new SimClock(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var formatted2Days = clk.Format(2L * 24 * 60 * 60 * 1000 + 3_600_000);
        Assert(formatted2Days == "2d 01:00:00.000", $"Unexpected multi-day clock format: {formatted2Days}");

        Console.WriteLine($"   OK: Boosts/Unlocks/Unlimited verified (DPS {repPlain.FinalState.EffectiveDps:F0} -> {repBoosted.FinalState.EffectiveDps:F0}, Clock={formatted2Days})");
    }

    private static void TestKillQuestHintsOnDemandMonstersAndStallDetector(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("12. Testing KillQuest AST hints, on-demand monsters on synthesized maps & no-progress (Stalled) detector...");

        // (a) KillQuest(id, map, "name") and KillQuest(id, map, new[] {...}) feed synthesized maps;
        // (b) a monster requested by a runtime-built name is spawned on demand instead of looping forever.
        var hintScript = Path.Combine(tempDir, "KillQuestHintBot.cs");
        File.WriteAllText(hintScript, """
        using System.Linq;
        using Skua.Core.Interfaces;

        public class KillQuestHintBot
        {
            // Stand-ins with CoreStory's signatures: only the literal arguments matter to the hint extractor.
            public void KillQuest(int questId, string mapName, string monsterName) { }
            public void KillQuest(int questId, string mapName, string[] monsterNames) { }

            public void ScriptMain(IScriptInterface bot)
            {
                KillQuest(165, "zzsimlair", "Sim Wyvern");
                KillQuest(166, "zzsimpeak", new[] { "Alpha Beast", "Beta Beast" });

                bot.Map.Join("zzsimlair");
                bot.Log("LAIR " + string.Join(",", bot.Monsters.MapMonsters.Select(m => m.Name).Distinct()));
                bot.Map.Join("zzsimpeak");
                bot.Log("PEAK " + string.Join(",", bot.Monsters.MapMonsters.Select(m => m.Name).Distinct()));

                bot.Map.Join("zzsimvoid");
                var runtimeName = string.Concat("Runtime", " Golem");
                bot.Kill.Monster(runtimeName);
            }
        }
        """);

        var strongPlayer = new PlayerSetup { Username = "Tester", Level = 100, MaxHealth = 10_000, DamagePerSecond = 8_000 };
        var hintReport = runner.Run(new SimulationRunOptions
        {
            ScriptPath = hintScript,
            Scenario = new Scenario { Name = "KillQuest hints", Player = strongPlayer, Limits = new LimitsSetup { MaxVirtualMinutes = 30 } },
            SeedOverride = 5
        });
        var logs = string.Join(" | ", hintReport.ScriptLogs.Select(l => l.Text));
        Assert(hintReport.Outcome == SimulationOutcome.Completed, $"Hint run expected Completed, got {hintReport.Outcome} ({hintReport.ExceptionText ?? hintReport.StopReason})");
        Assert(hintReport.ScriptLogs.Any(l => l.Text.StartsWith("LAIR") && l.Text.Contains("Sim Wyvern")), $"Expected 'Sim Wyvern' synthesized from KillQuest(string) hint, logs: {logs}");
        Assert(hintReport.ScriptLogs.Any(l => l.Text.StartsWith("PEAK") && l.Text.Contains("Alpha Beast") && l.Text.Contains("Beta Beast")), $"Expected both monsters from KillQuest(string[]) hint, logs: {logs}");
        Assert(hintReport.KillsByMonster.GetValueOrDefault("Runtime Golem") >= 1, $"Expected the on-demand 'Runtime Golem' to be killed, kills: {string.Join(", ", hintReport.KillsByMonster.Select(k => $"{k.Key}={k.Value}"))}");

        // (c) A tight polling loop that never progresses (the /lair bug shape) must stop as Stalled, deterministically.
        var stallScript = Path.Combine(tempDir, "NoProgressLoopBot.cs");
        File.WriteAllText(stallScript, """
        using Skua.Core.Interfaces;

        public class NoProgressLoopBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzsimloop");
                while (!bot.ShouldExit)
                    bot.TempInv.Contains("Never Drops", 12);
            }
        }
        """);

        var stallScenario = new Scenario
        {
            Name = "No progress loop",
            Player = strongPlayer,
            Limits = new LimitsSetup { MaxVirtualMinutes = 120, MaxNoProgressMinutes = 3 }
        };
        var stall = runner.Run(new SimulationRunOptions { ScriptPath = stallScript, Scenario = stallScenario, SeedOverride = 5 });
        Assert(stall.Outcome == SimulationOutcome.Stalled, $"Expected Stalled, got {stall.Outcome} ({stall.ExceptionText ?? stall.StopReason})");
        Assert(stall.VirtualDuration >= TimeSpan.FromMinutes(3) && stall.VirtualDuration < TimeSpan.FromMinutes(4),
            $"Expected the stall to be detected right after 3 virtual minutes, got {stall.VirtualDuration}");
        Assert(stall.StopReason?.Contains("Contains") == true, $"Expected the repeated TempInv.Contains call to be named, got: {stall.StopReason}");

        var stallAgain = runner.Run(new SimulationRunOptions { ScriptPath = stallScript, Scenario = stallScenario, SeedOverride = 5 });
        Assert(stallAgain.Outcome == SimulationOutcome.Stalled && stallAgain.VirtualDuration == stall.VirtualDuration,
            $"Stall detection must be deterministic: {stall.VirtualDuration} vs {stallAgain.VirtualDuration}");

        // Disabled (0) must fall back to the virtual time limit.
        stallScenario.Limits.MaxNoProgressMinutes = 0;
        stallScenario.Limits.MaxVirtualMinutes = 4;
        var disabled = runner.Run(new SimulationRunOptions { ScriptPath = stallScript, Scenario = stallScenario, SeedOverride = 5 });
        Assert(disabled.Outcome == SimulationOutcome.LimitReached, $"Expected LimitReached with the detector disabled, got {disabled.Outcome}");

        Console.WriteLine($"   OK: KillQuest hints + on-demand monster verified; Stalled after {stall.VirtualDuration} ({stall.TotalApiCalls:N0} calls)");
    }

    private static void TestSchemaV2QuestGatedAndUnknownRateDrops(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("14. Testing schema v2 drops: quest-gated drops need the quest active; unknown rates are synthesized, never 0 %...");
        var gameDataPath = Path.Combine(tempDir, "gamedata_v2_test.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 2,
          "Maps": { "zzgatemap": { "Name": "zzgatemap", "Cells": { "Enter": ["Spawn"], "r1": ["Left"] },
            "Monsters": { "1": { "MapID": 1, "MonsterID": 990001, "Name": "Gate Beast", "Cell": "r1", "Level": 5, "MaxHP": 300 } } } },
          "Monsters": { "id:990001": { "Key": "id:990001", "ID": 990001, "Name": "Gate Beast", "Level": 5, "MaxHP": 300, "KillCount": 50,
            "KillsWhileQuestActive": { "802": 10 },
            "Drops": {
              "990101": { "ItemID": 990101, "ItemName": "Gated Fang", "DropEvents": 10, "TrackedDropEvents": 10, "EligibleKills": 10,
                          "QuestGated": true, "RequiredQuestIds": [802], "RateBasis": "quest_active_kills" },
              "990102": { "ItemID": 990102, "ItemName": "Official Pelt", "IsOfficialDrop": true, "DropEvents": 0, "EligibleKills": 50, "RateBasis": "unverified" }
            } } }
        }
        """);

        var script = Path.Combine(tempDir, "GatedDropBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class GatedDropBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzgatemap");
                for (var i = 0; i < 6; i++)
                {
                    bot.Hunt.Monster("Gate Beast");
                    bot.Sleep(13_000); // single spawn: wait for its respawn (no measured respawn here: official ~4 s)
                }
            }
        }
        """);

        Scenario MakeScenario(bool questActive) => new()
        {
            Name = questActive ? "Gated quest active" : "Gated quest inactive",
            Player = new PlayerSetup { Username = "Tester", Level = 100, MaxHealth = 10_000, DamagePerSecond = 8_000 },
            Quests = new QuestSetup { Active = questActive ? new List<int> { 802 } : new List<int>() },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
        };

        var inactive = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario(false), GameDataPath = gameDataPath, SeedOverride = 3 });
        var active = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario(true), GameDataPath = gameDataPath, SeedOverride = 3 });

        Assert(inactive.Outcome == SimulationOutcome.Completed && active.Outcome == SimulationOutcome.Completed,
            $"Both runs must complete ({inactive.Outcome}: {inactive.StopReason}; {active.Outcome}: {active.StopReason})");
        Assert(inactive.Kills >= 6 && active.Kills >= 6, $"Expected 6 kills per run (inactive={inactive.Kills}, active={active.Kills})");
        Assert(inactive.DropsByItem.GetValueOrDefault("Gated Fang") == 0,
            $"A quest-gated drop must not drop without its quest active (got {inactive.DropsByItem.GetValueOrDefault("Gated Fang")})");
        Assert(active.DropsByItem.GetValueOrDefault("Gated Fang") >= 6,
            $"With the quest active the measured 100 % gated rate must apply (got {active.DropsByItem.GetValueOrDefault("Gated Fang")})");
        Assert(inactive.DropsByItem.GetValueOrDefault("Official Pelt") > 0 &&
               inactive.SynthesizedData.Any(s => s.Key.StartsWith("droprate:gate beast:990102")),
            "An official drop with no measured rate must use a flagged synthesized chance instead of 0 %");
        Console.WriteLine($"   OK: Gated Fang inactive=0 / active={active.DropsByItem["Gated Fang"]}, Official Pelt synthesized={inactive.DropsByItem["Official Pelt"]}");
    }

    /// <summary>
    /// The run's random streams are split per domain (combat, monsters, drops, quests, rooms, script; SimContext,
    /// StableHash.Of(seed, domain)): two runs that differ only in how many combat and monster-attack rolls each kill
    /// takes (player DPS and monster HP) must get the same drops per kill, in the same order. With the old single
    /// Random every extra combat roll shifted the drop rolls.
    /// </summary>
    private static void TestRngDomainsCombatDoesNotShiftDrops(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("31. Testing per-domain RNG streams: a combat change does not shift the drops...");
        const int kills = 24;
        var script = Path.Combine(tempDir, "RngDomainBot.cs");
        File.WriteAllText(script, $$"""
        using System.Linq;
        using Skua.Core.Interfaces;

        public class RngDomainBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzrngmap", "r1", "Left");
                for (int i = 0; i < {{kills}} && !bot.ShouldExit; i++)
                {
                    bot.Kill.Monster("Rng Beast");
                    bot.Log($"KILL{i}=" + string.Join(",", bot.Drops.CurrentDrops.OrderBy(n => n)));
                    bot.Drops.RejectAll(true);
                    bot.Sleep(2_000); // single spawn: wait for its respawn (world.monsterRespawnSeconds = 1)
                }
            }
        }
        """);

        Scenario Make(int dps, int monsterHp) => new()
        {
            Name = $"RNG domains dps={dps} hp={monsterHp}",
            Player = new PlayerSetup { Level = 100, MaxHealth = 1_000_000, DamagePerSecond = dps },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["zzrngmap"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup>
                    {
                        new()
                        {
                            Name = "Rng Beast", Cell = "r1", MaxHP = monsterHp, Level = 10,
                            Drops = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["Rng Fang"] = 0.5, ["Rng Pelt"] = 0.3, ["Rng Gem"] = 0.1
                            }
                        }
                    }
                }
            },
            World = new WorldSetup { SynthesizeDrops = false, MonsterRespawnSeconds = 1 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 120, MaxRealSeconds = 60 }
        };

        SimulationReport Run(int dps, int hp, int seed) =>
            runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = Make(dps, hp), SeedOverride = seed });

        List<string> DropsPerKill(SimulationReport r) =>
            r.ScriptLogs.Select(l => l.Text).Where(t => t.StartsWith("KILL")).ToList();

        var slow = Run(400, 4_000, 7);   // ~10 damage ticks (crit + variance rolls) and many monster attacks per kill
        var fast = Run(50_000, 1_000, 7); // one tick per kill
        var slowAgain = Run(400, 4_000, 7);
        var otherSeed = Run(400, 4_000, 8);

        foreach (var r in new[] { slow, fast, slowAgain, otherSeed })
            Assert(r.Outcome == SimulationOutcome.Completed && r.Kills == kills,
                $"Each run must complete with {kills} kills ({r.Outcome}: {r.StopReason}, kills={r.Kills})");
        Assert(slow.FinalState.TotalDamageDealt != fast.FinalState.TotalDamageDealt &&
               slow.VirtualDuration > fast.VirtualDuration,
            $"The two variants must roll combat differently (damage {slow.FinalState.TotalDamageDealt} vs {fast.FinalState.TotalDamageDealt}, " +
            $"virtual time {slow.VirtualDuration} vs {fast.VirtualDuration})");

        var slowDrops = DropsPerKill(slow);
        var fastDrops = DropsPerKill(fast);
        Assert(slowDrops.Count == kills && fastDrops.Count == kills, $"Expected {kills} kill logs ({slowDrops.Count}, {fastDrops.Count})");
        Assert(slowDrops.Any(d => d.EndsWith("=")) && slowDrops.Any(d => !d.EndsWith("=")),
            "The drop sequence must mix kills with and without drops, or it proves nothing");
        Assert(slowDrops.SequenceEqual(fastDrops),
            "A combat change (DPS / monster HP) must not shift the drops: per-kill drops differ\n   slow: " +
            string.Join(" ", slowDrops) + "\n   fast: " + string.Join(" ", fastDrops));
        Assert(slowDrops.SequenceEqual(DropsPerKill(slowAgain)) && slow.FinalState.TotalDamageDealt == slowAgain.FinalState.TotalDamageDealt,
            "Same scenario and seed must repeat drops and combat");
        Assert(!slowDrops.SequenceEqual(DropsPerKill(otherSeed)), "Another seed must change the drop luck");
        Console.WriteLine($"   OK: {kills} kills, same drops per kill with damage {slow.FinalState.TotalDamageDealt} vs {fast.FinalState.TotalDamageDealt}; " +
                          $"drops: {string.Join(" ", slowDrops.Take(6))} ...");
    }

    /// <summary>
    /// Phase 1 stage B1: combat runs as per-source events. Same-millisecond events run in (time, stable key, creation
    /// order), and splitting the round into per-source hits keeps the average damage per second.
    /// </summary>
    /// <summary>
    /// The client stat model (Game.applyCoreStatRatings, Game4000r9.swf): reproduces a real anonymized stu packet (the
    /// Collector test's level-77 Wizard sample: _INT 194… innate, $INT 428… totals), finds the category from the innate
    /// stats, and the category resolver keeps its order: packet sClassCat > captured innate stats > AQW Wiki > archetype.
    /// </summary>
    private static void TestClientStatModel()
    {
        Console.WriteLine("40. Testing the client stat model (applyCoreStatRatings), class categories and their sources...");
        static bool Near(double a, double b) => Math.Abs(a - b) < 0.00015;

        Assert(CoreStatRatings.BaseHp(1) == 360 && CoreStatRatings.BaseHp(100) == 2000, "baseHP is 360 at level 1 and 2,000 at 100");
        Assert(CoreStatRatings.InnateStats(1) == 15 && CoreStatRatings.InnateStats(100) == 762, "innate stat pool 15 -> 762");
        Assert(Near(CoreStatRatings.LevelDivisor(100), 7.875), $"level divisor at 100 is 7.875, got {CoreStatRatings.LevelDivisor(100)}");

        // Real stu (tests/SkuaSim.Collector.Tests, schema v5 sample): innate _STR 35 _END 118 _DEX 65 _INT 194 _WIS 88 _LCK 88.
        var innate = new Dictionary<string, int> { ["STR"] = 35, ["END"] = 118, ["DEX"] = 65, ["INT"] = 194, ["WIS"] = 88, ["LCK"] = 88 };
        var matches = CoreStatRatings.MatchInnateStats(77, innate);
        Assert(matches.Count == 1 && matches[0] == ClassCategory.C1, $"The innate stats are a level-77 C1 (Wizard), got [{string.Join(",", matches)}]");

        var d = CoreStatRatings.Apply(ClassCategory.C1, 77, new PrimaryStats(Str: 35, End: 166, Dex: 65, Int: 428, Wis: 181, Lck: 181));
        Assert(d.AttackPower == 70 && d.SpellPower == 983, $"AP/SP of the real stu are 70/983, got {d.AttackPower}/{d.SpellPower}");
        Assert(Near(d.Crit, 0.2882) && Near(d.CritMultiplier, 2.8232) && Near(d.Haste, 0.2142) && Near(d.Dodge, 0.1744) &&
               Near(d.Hit, 0.0794) && Near(d.MagicOut, 1.6258) && Near(d.MagicIn, 0.3742),
            $"Every derived stat equals the real stu: crit {d.Crit:F4} scm {d.CritMultiplier:F4} haste {d.Haste:F4} dodge {d.Dodge:F4} " +
            $"hit {d.Hit:F4} cmo {d.MagicOut:F4} cmi {d.MagicIn:F4}");

        // Behaviour per category: Lucky (S1) gets 1.4 x STR as AP, LCK adds AP and SP; casters' INT adds haste, melee's does not.
        var s = new PrimaryStats(100, 100, 100, 100, 100, 100);
        Assert(CoreStatRatings.Apply(ClassCategory.S1, 100, s).AttackPower == 140 + 100, "S1: AP = round(1.4 STR) + LCK");
        Assert(CoreStatRatings.Apply(ClassCategory.C2, 100, s).Haste > CoreStatRatings.Apply(ClassCategory.M1, 100, s).Haste,
            "C2 INT haste (0.5) is above M1, whose INT gives no haste");
        Assert(CoreStatRatings.Apply(ClassCategory.M1, 100, s).MagicOut == 1.0, "Only casters and M3 get magic damage out from INT");

        // Names: the client's stats panel labels are the AQW Wiki's "Stat Model" values.
        foreach (var c in Enum.GetValues<ClassCategory>())
            Assert(CoreStatRatings.ParseCategory(CoreStatRatings.StatModelName(c)) == c && CoreStatRatings.ParseCategory(c.ToString().ToLowerInvariant()) == c,
                $"Category {c} round-trips through its label and code");
        Assert(CoreStatRatings.ParseCategory("Adventurer") == null && CoreStatRatings.ParseCategory("  tank   melee ") == ClassCategory.M1,
            "Unknown labels give null; spacing and case are ignored");

        // Resolver order.
        var archetype = StatEngine.ResolveArchetype("Zz Unlisted Class", null, out var basis);
        var wiki = new ClassCategoryIndex();
        wiki.Add("Zz Unlisted Class", ClassCategory.C3, "https://aqwwiki.wikidot.com/zz");
        var captured = new SkuaSim.Collector.Models.CapturedClassProfile { Name = "Zz Unlisted Class" };
        captured.StatsByLevel[77] = new SkuaSim.Collector.Models.CapturedLevelStatSnapshot { Level = 77, BaseStats = innate };
        var r = ClassCategoryResolver.Resolve("Zz Unlisted Class", null, null, null, archetype, basis);
        Assert(r.Source == ClassCategorySource.Archetype && r.IsSynthesized, "Nothing known: the archetype's stat model, synthesized");
        r = ClassCategoryResolver.Resolve("zz unlisted class", null, null, wiki, archetype, basis);
        Assert(r is { Source: ClassCategorySource.WikiCatalog, Category: ClassCategory.C3 }, $"The wiki category wins over the archetype, got {r}");
        r = ClassCategoryResolver.Resolve("Zz Unlisted Class", null, captured, wiki, archetype, basis);
        Assert(r is { Source: ClassCategorySource.CapturedInnateStats, Category: ClassCategory.C1 }, $"Captured innate stats win over the wiki, got {r}");
        r = ClassCategoryResolver.Resolve("Zz Unlisted Class", "M4", captured, wiki, archetype, basis);
        Assert(r is { Source: ClassCategorySource.Packet, Category: ClassCategory.M4 }, $"A packet sClassCat wins over everything, got {r}");
        // A minority of rows under the wrong class (a class change race) does not decide the category.
        captured.StatsByProfile["x"] = new SkuaSim.Collector.Models.CapturedLevelStatSnapshot
            { Level = 100, BaseStats = new() { ["STR"] = 206, ["END"] = 229, ["DEX"] = 168, ["INT"] = 38, ["WIS"] = 76, ["LCK"] = 46 } };
        Assert(ClassCategoryResolver.FitInnateStats(captured) == null, "A 1-1 vote between categories decides nothing");
        captured.StatsByProfile["y"] = new SkuaSim.Collector.Models.CapturedLevelStatSnapshot { Level = 77, BaseStats = innate };
        Assert(ClassCategoryResolver.FitInnateStats(captured) is { Category: ClassCategory.C1, Votes: 2, Decided: 3 }, "2 of 3 votes decide C1");
        var wikiConflict = new ClassCategoryIndex();
        wikiConflict.Add("Twin", ClassCategory.M1, "a");
        wikiConflict.Add("Twin", ClassCategory.M2, "b");
        Assert(wikiConflict.Find("Twin") == null, "Wiki pages that disagree on a name give no category");

        // ComputeProfile uses the resolved category: stats are exactly the client model's (no invented passives added).
        // (Level 5: the preview leaves the class item unenhanced below level 10, so the stats are the innate ones.)
        var preview = StatEngine.PreviewScenarioStats(new Scenario { Player = new PlayerSetup { Level = 5, Class = "Zz Unlisted Class", ClassRank = 10 } },
            GameDataCatalog.Load(null, null), wiki);
        var innate5 = CoreStatRatings.CategoryInnateStats(ClassCategory.C3, 5);
        var expected = CoreStatRatings.Apply(ClassCategory.C3, 5, innate5);
        Assert(preview.StatModel == nameof(AqwStatModel.PowerCaster) &&
               Math.Abs(preview.Haste - expected.Haste) < 1e-6 && Math.Abs(preview.CriticalMultiplier - expected.CritMultiplier) < 1e-6 &&
               Math.Abs(preview.EvasionChance - expected.Dodge) < 1e-6,
            $"The profile is the client model of the wiki category: {preview.StatModel}, haste {preview.Haste}/{expected.Haste}, scm {preview.CriticalMultiplier}/{expected.CritMultiplier}");
        Assert(preview.ComputedMaxHealth == CoreStatRatings.BaseHp(5) + 5 * (int)innate5.End,
            $"Max HP = baseHP + 5 x END, got {preview.ComputedMaxHealth}");
        Console.WriteLine($"   OK: real stu reproduced (C1 L77: AP {d.AttackPower}, SP {d.SpellPower}, crit {d.Crit:F4}, scm {d.CritMultiplier:F4}); resolver order packet > innate > wiki > archetype");
    }

    /// <summary>
    /// Weapon damage: the client's wDPS (Barber weapon-pass values of research r2_moonlord.md §4), a uniform ± iRng spread
    /// and crit = hit × $scm. In a run, a weapon whose captured iRng is 0 lands only two hit values (normal, crit), and a
    /// weapon without a captured iRng is reported and keeps the old ±15 % spread.
    /// </summary>
    private static void TestWeaponDamageSpreadAndCrit(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("41. Testing weapon DPS (wDPS), the uniform +/- iRng damage spread and crit damage...");
        Assert(CoreStatRatings.WeaponDps(1, 761) == 91 && CoreStatRatings.WeaponDps(100, 761) == 161 && CoreStatRatings.WeaponDps(100, 929) == 178,
            "wDPS = round(baseHP(EnhLvl)/20 x 0.85) + round(AP/10): 15 + 76 at EnhLvl 1, 85 + 93 at 100 (captured Barber profiles)");
        Assert(CoreStatRatings.WeaponBaseDps(100, 0) == CoreStatRatings.WeaponBaseDps(100) && CoreStatRatings.WeaponBaseDps(0) == CoreStatRatings.WeaponBaseDps(1),
            "EnhDPS 0 counts as 100 and no enhancement as level 1, like the client");
        Assert(CoreStatRatings.MagicDps(100, 983) == 85 + 98, "mDPS uses SP");

        Assert(CoreStatRatings.RangeFactor(0, 0.0) == 1.0 && CoreStatRatings.RangeFactor(0, 0.999) == 1.0, "iRng 0 is one exact value");
        Assert(Math.Abs(CoreStatRatings.RangeFactor(10, 0.0) - 0.9) < 1e-12 && Math.Abs(CoreStatRatings.RangeFactor(10, 1.0) - 1.1) < 1e-12,
            "iRng 10 spans 90 %-110 %");
        var rng = new Random(StableHash.Of(42, "test/range"));
        var bins = new int[10];
        double sum = 0, min = double.MaxValue, max = double.MinValue;
        const int n = 20_000;
        for (var i = 0; i < n; i++)
        {
            var f = CoreStatRatings.RangeFactor(20, rng.NextDouble());
            sum += f; min = Math.Min(min, f); max = Math.Max(max, f);
            bins[Math.Min(9, (int)((f - 0.8) / 0.04))]++;
        }
        Assert(Math.Abs(sum / n - 1.0) < 0.005 && min >= 0.8 && max <= 1.2, $"Symmetric around the middle: mean {sum / n:F4}, [{min:F3}, {max:F3}]");
        Assert(bins.All(b => b > n / 10 * 0.9 && b < n / 10 * 1.1), $"Uniform: every tenth of the range holds ~10 % ({string.Join(",", bins)})");

        var data = Path.Combine(tempDir, "weapon_range_gamedata.json");
        File.WriteAllText(data, """
        { "SchemaVersion": 6, "Items": { "777001": { "ID": 777001, "Name": "Zz Flat Blade", "Category": "Sword", "ItemRange": 0 } } }
        """);
        var script = Path.Combine(tempDir, "WeaponRangeBot.cs");
        File.WriteAllText(script, """
        using System.Collections.Generic;
        using Skua.Core.Interfaces;

        public class WeaponRangeBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("range", "r1", "Left");
                bot.Combat.Attack("Zz Range Dummy");
                var hits = new List<int>();
                var last = bot.Player.Target?.HP ?? 0;
                for (var i = 0; i < 1200 && !bot.ShouldExit; i++)
                {
                    bot.Sleep(50);
                    var t = bot.Player.Target;
                    if (t == null) break;
                    if (t.HP < last) hits.Add(last - t.HP);
                    last = t.HP;
                }
                bot.Log("HITS " + string.Join(",", hits));
            }
        }
        """);
        SimulationReport RunWith(string weaponName, int? weaponId) => new SimulationRunner(runner.Installation).Run(new SimulationRunOptions
        {
            ScriptPath = script,
            GameDataPath = data,
            Scenario = new Scenario
            {
                Name = "Weapon range " + weaponName,
                Seed = 4141,
                Player = new PlayerSetup { Level = 60, Class = "Zz Range Tester", ClassRank = 10, Invulnerable = true },
                Inventory = [new() { Name = weaponName, Id = weaponId, Category = "Sword", Equipped = true, EnhancementPatternID = 1, EnhancementLevel = 60 }],
                Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
                {
                    ["range"] = new() { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Zz Range Dummy", Cell = "r1", MaxHP = 50_000_000, Level = 60 }] }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 30 }
            }
        });
        List<int> Hits(SimulationReport rep) =>
            (rep.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("HITS ")) ?? "HITS ")[5..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();

        var flat = RunWith("Zz Flat Blade", 777001);
        Assert(flat.Outcome == SimulationOutcome.Completed, $"Flat blade run failed: {flat.ExceptionText ?? flat.StopReason}");
        var flatHits = Hits(flat);
        var values = flatHits.Distinct().OrderBy(v => v).ToList();
        Assert(flatHits.Count >= 20 && values.Count <= 2, $"iRng 0: every normal hit is equal and every crit is equal, got {values.Count} values over {flatHits.Count} hits");
        if (values.Count == 2)
        {
            var ratio = values[1] / (double)values[0];
            Assert(Math.Abs(ratio - flat.FinalState.CritMultiplier) < 0.02 * flat.FinalState.CritMultiplier + 2.0 / values[0],
                $"A crit is the hit x $scm: {values[1]}/{values[0]} = {ratio:F3} vs scm {flat.FinalState.CritMultiplier:F3}");
        }
        Assert(!flat.SynthesizedData.Any(s => s.Key == "weapon-range:zz flat blade"), "A captured iRng is not reported as synthesized");

        var unknown = RunWith("Zz Unknown Blade", 777002);
        var unknownHits = Hits(unknown);
        Assert(unknown.SynthesizedData.Any(s => s.Key == "weapon-range:zz unknown blade"), "A weapon without a captured iRng is reported");
        Assert(unknownHits.Distinct().Count() > 2, $"Without iRng the fallback spread varies the hits ({unknownHits.Distinct().Count()} values)");
        Console.WriteLine($"   OK: wDPS matches the captured Barber values; iRng 0 -> hits {string.Join("/", values)} (scm {flat.FinalState.CritMultiplier:F2}); unknown iRng -> {unknownHits.Distinct().Count()} values, reported");
    }

    /// <summary>
    /// Caps where the client applies them: haste stays raw in the stats (the server sends up to 5.34) and the 50 % cap
    /// is applied in the cooldown math (World.as:9461), so an auto attack with raw haste above 0.5 fires every cd × 0.5.
    /// </summary>
    private static void TestHasteCapInCooldownMath(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("42. Testing the client-side caps: raw haste in the stats, 50 % cap only in the cooldown math...");
        Assert(CoreStatRatings.HasteCooldownCoefficient(5.34) == 0.5 && CoreStatRatings.HasteCooldownCoefficient(-3) == 2.0 &&
               Math.Abs(CoreStatRatings.HasteCooldownCoefficient(0.3) - 0.7) < 1e-12, "1 - clamp(haste, -1, 0.5)");

        var script = Path.Combine(tempDir, "HasteCapBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class HasteCapBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("hastecap", "r1", "Left");
                bot.Combat.Attack("Zz Haste Dummy");
                bot.Sleep(60_000);
                bot.Log($"HASTE {bot.Player.Stats.Haste}");
            }
        }
        """);
        var rep = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script,
            Scenario = new Scenario
            {
                Name = "Haste cap in cooldown math",
                Seed = 4242,
                // Forge haste: Dauntless weapon proc (+25 %), Avarice cape (+10 %), on a DEX-heavy loadout.
                Player = new PlayerSetup { Level = 100, Class = "Zz Haste Tester", ClassRank = 10, Invulnerable = true },
                Inventory =
                [
                    new() { Name = "Zz Forge Blade", Category = "Sword", Equipped = true, EnhancementPatternID = 9, EnhancementLevel = 100, ProcID = 14 },
                    new() { Name = "Zz Haste Tester", Category = "Class", Equipped = true, EnhancementPatternID = 9, EnhancementLevel = 100 },
                    new() { Name = "Zz Hood", Category = "Helm", Equipped = true, EnhancementPatternID = 9, EnhancementLevel = 100 },
                    new() { Name = "Zz Avarice Cape", Category = "Cape", Equipped = true, EnhancementPatternID = 12, EnhancementLevel = 100 }
                ],
                Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
                {
                    ["hastecap"] = new() { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Zz Haste Dummy", Cell = "r1", MaxHP = 50_000_000, Level = 100 }] }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 30 }
            }
        });
        Assert(rep.Outcome == SimulationOutcome.Completed, $"Haste cap run failed: {rep.ExceptionText ?? rep.StopReason}");
        var haste = rep.FinalState.Haste;
        Assert(haste > 0.5, $"The loadout's raw haste is above the 50 % cap and is reported raw, got {haste:F3}");
        // Auto attack only (no executor): one hit every 2,000 ms x 0.5 = 1,000 ms over 60 s (first hit at once).
        var expectedAttacks = 60_000 / 1000 + 1;
        Assert(Math.Abs(rep.FinalState.SkillUses[0] - expectedAttacks) <= 1,
            $"The auto attack fires every cd x 0.5 at the cap: {rep.FinalState.SkillUses[0]} attacks in 60 s, expected ~{expectedAttacks} " +
            $"(uncapped haste {haste:F2} would give ~{(int)(60_000 / (2000 * (1 - haste))) + 1})");
        Console.WriteLine($"   OK: raw haste {haste:F3} reported, {rep.FinalState.SkillUses[0]} auto attacks in 60 s (cooldown x 0.5)");
    }

    /// <summary>
    /// Rest (client World.rest, World.as:7883-7922): ignored in combat, one request per 2 s at most (the rest timer), and
    /// a request restores nothing at once: HP comes back with the server's regeneration ticks (test 47).
    /// </summary>
    private static void TestRestRules(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("43. Testing Rest: out of combat only, one request every 2 s, HP back on the regeneration ticks...");
        var script = Path.Combine(tempDir, "RestBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class RestBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("restarena", "r1", "Left");
                bot.Player.Rest();
                bot.Player.Rest();                          // the rest timer is still running: ignored
                bot.Combat.Attack("Zz Rest Dummy");
                bot.Sleep(90_000);
                var hpIn = bot.Player.Health;
                bot.Player.Rest();                          // in combat: ignored
                var hpInAfter = bot.Player.Health;
                bot.Combat.CancelAutoAttack();
                bot.Combat.CancelTarget();
                bot.Map.Jump("Enter", "Spawn");
                bot.Sleep(3200);
                var inCombat = bot.Player.InCombat;
                var before = bot.Player.Health;             // the overdue idle gain has come, the next one is 6 ticks away
                bot.Player.Rest();
                var after = bot.Player.Health;
                bot.Sleep(1100);                            // one regeneration tick
                var ticked = bot.Player.Health;
                bot.Log($"REST hpIn={hpIn} hpInAfter={hpInAfter} before={before} after={after} ticked={ticked} max={bot.Player.MaxHealth} inCombat={inCombat}");
            }
        }
        """);
        var rep = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script,
            Scenario = new Scenario
            {
                Name = "Rest rules",
                Seed = 4343,
                Player = new PlayerSetup { Level = 30, Class = "Zz Rest Tester", ClassRank = 10, MaxHealth = 20_000 },
                Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
                {
                    ["restarena"] = new() { Cells = ["Enter", "r1"], Monsters =
                    [
                        new() { Name = "Zz Rest Dummy", Cell = "r1", MaxHP = 50_000_000, Level = 40 }
                    ] }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 30 }
            }
        });
        Assert(rep.Outcome == SimulationOutcome.Completed, $"Rest run failed: {rep.ExceptionText ?? rep.StopReason}");
        var line = rep.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("REST ")) ?? "";
        int Val(string key) => int.Parse(line.Split(key + "=")[1].Split(' ')[0]);
        Assert(line.Contains("inCombat=False"), $"The player left combat before the last rest: {line}");
        Assert(Val("hpIn") < Val("max") && Val("hpInAfter") == Val("hpIn"), $"Rest in combat heals nothing: {line}");
        var step = SimWorld.RegenHealthStep(Val("max"));
        Assert(Val("before") <= Val("hpIn") + step, $"At most one idle gain in the 3 s after the fight: {line}");
        Assert(Val("after") == Val("before"), $"The rest request itself restores nothing: {line}");
        Assert(Val("ticked") == Math.Min(Val("max"), Val("before") + step) && Val("before") < Val("max"), $"The next tick restores 15 % of max HP: {line}");
        Assert(rep.FinalState.RestRequests == 2 && rep.FinalState.RestCallsIgnored == 2,
            $"2 requests (first call, after combat) and 2 ignored calls (timer running, in combat), got {rep.FinalState.RestRequests}/{rep.FinalState.RestCallsIgnored}");
        Assert(rep.SynthesizedData.All(s => !s.Key.StartsWith("rest")), "The measured rest is not reported as synthesized");
        Console.WriteLine($"   OK: {line}; requests {rep.FinalState.RestRequests}, ignored {rep.FinalState.RestCallsIgnored}");
    }

    /// <summary>
    /// Wait.For compares object references like Skua.Core (ScriptWait.cs:366-369): the same object matches at once; boxed
    /// values that are equal never match, so the wait times out and the run warns once.
    /// </summary>
    private static void TestWaitForComparesReferences(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("45. Testing Wait.For reference comparison (Skua.Core ScriptWait) and its one warning...");
        SimulationReport Run(string name, string body)
        {
            var script = Path.Combine(tempDir, name + ".cs");
            File.WriteAllText(script, $$"""
            using System;
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    string Try(Func<object> f, object value)
                    {
                        var t0 = DateTime.Now;
                        var ok = bot.Wait.For(f, value, 5);
                        return $"{(long)(DateTime.Now - t0).TotalMilliseconds}/{ok}";
                    }
                    {{body}}
                }
            }
            """);
            var rep = runner.Run(new SimulationRunOptions
            {
                ScriptPath = script,
                Scenario = new Scenario
                {
                    Name = name, Seed = 4545,
                    Player = new PlayerSetup { Level = 30, Class = "Zz Wait Tester", ClassRank = 10 },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 30 }
                }
            });
            Assert(rep.Outcome == SimulationOutcome.Completed, $"{name} failed: {rep.ExceptionText ?? rep.StopReason}");
            return rep;
        }
        string Line(SimulationReport r) => r.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("FOR ")) ?? "";
        int Warned(SimulationReport r) => r.Warnings.Count(w => w.Text.Contains("Wait.For got"));

        var same = Run("WaitForSameBot", """
            var o = new object(); var s = "text"; object box = 7;
            bot.Log($"FOR {Try(() => o, o)} {Try(() => s, s)} {Try(() => box, box)} {Try(() => null, null)} {Try(() => 1, 2)}");
            """);
        Assert(Line(same) == "FOR 0/True 0/True 0/True 0/True 500/False", $"The same object matches at once, a different value times out: {Line(same)}");
        Assert(Warned(same) == 0, "No warning when the references match or the values differ");

        var boxed = Run("WaitForBoxedBot", """
            var n = 7; var b = true;
            bot.Log($"FOR {Try(() => n, 7)} {Try(() => b, true)} {Try(() => n, 7)}");
            """);
        Assert(Line(boxed) == "FOR 500/False 500/False 500/False", $"Equal boxed values never match, the wait runs to its timeout: {Line(boxed)}");
        Assert(Warned(boxed) == 1, $"One warning per run, got {Warned(boxed)}");
        Console.WriteLine($"   OK: same object {Line(same)}; boxed values {Line(boxed)}, 1 warning");
    }

    /// <summary>
    /// Bot.Player.Skills ranges: 20000 with InfiniteRange on (Skua's default); with it off the stored sAct range, and an
    /// invented, reported one when it is unknown (0 in schema v7 data, Skua's 20000 in v6 data).
    /// </summary>
    private static void TestSkillRangeSeenByScripts(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("46. Testing skill ranges seen by scripts (InfiniteRange on/off, unknown ranges in v6 and v7 data)...");
        var script = Path.Combine(tempDir, "SkillRangeBot.cs");
        File.WriteAllText(script, """
        using System.Linq;
        using Skua.Core.Interfaces;

        public class SkillRangeBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                string Ranges() => string.Join(",", bot.Player.Skills.Select(s => s.Range));
                var on = Ranges();
                bot.Options.InfiniteRange = false;
                var off = Ranges();
                bot.Options.InfiniteRange = true;
                bot.Log($"RANGE {on} {off} {Ranges()}");
            }
        }
        """);
        SimulationReport Run(string name, int schema, int unknownRange)
        {
            var dir = Path.Combine(tempDir, "skill_range_" + name);
            Directory.CreateDirectory(dir);
            var data = Path.Combine(dir, "gamedata.json");
            string Skill(int slot, int range) =>
                $$"""{ "Slot": {{slot}}, "SkillID": {{slot + 1}}, "Name": "Skill {{slot}}", "Type": "p", "Damage": 1.0, "CooldownMs": 3000, "Range": {{range}} }""";
            File.WriteAllText(data, $$"""
            { "SchemaVersion": {{schema}}, "Classes": { "Test Ranger": { "Name": "Test Ranger", "Skills": [
              {{Skill(0, 301)}}, {{Skill(1, 505)}}, {{Skill(2, unknownRange)}}, {{Skill(3, 808)}}, {{Skill(4, 3000)}}, {{Skill(5, 301)}} ] } } }
            """);
            var rep = runner.Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = data,
                Scenario = new Scenario
                {
                    Name = "Skill range " + name, Seed = 4646,
                    Player = new PlayerSetup { Level = 30, Class = "Test Ranger", ClassRank = 10 },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 30 }
                }
            });
            Assert(rep.Outcome == SimulationOutcome.Completed, $"Skill range run ({name}) failed: {rep.ExceptionText ?? rep.StopReason}");
            return rep;
        }

        const string infinite = "20000,20000,20000,20000,20000,20000";
        foreach (var (name, schema, unknown) in new[] { ("v7", 7, 0), ("v6", 6, 20000) })
        {
            var rep = Run(name, schema, unknown);
            var parts = (rep.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("RANGE ")) ?? "").Split(' ');
            Assert(parts.Length == 4 && parts[1] == infinite && parts[3] == infinite, $"{name}: InfiniteRange on shows 20000 everywhere: {string.Join(' ', parts)}");
            var off = parts[2].Split(',').Select(int.Parse).ToArray();
            Assert(off[0] == 301 && off[1] == 505 && off[3] == 808 && off[4] == 3000 && off[5] == 301, $"{name}: InfiniteRange off shows the stored ranges: {parts[2]}");
            Assert(off[2] is > 0 and not 20000, $"{name}: an unknown range is never shown as 0 or as Skua's 20000: {parts[2]}");
            var synth = rep.SynthesizedData.Where(s => s.Key.StartsWith("skill-range:")).ToList();
            Assert(synth.Count == 1 && synth[0].Description.Contains("'Skill 2'") && !synth[0].Description.Contains("'Skill 1'"),
                $"{name}: only the invented range is reported, got [{string.Join(" | ", synth.Select(s => s.Description))}]");
            Console.WriteLine($"   OK ({name}): on {parts[1]}, off {parts[2]}");
        }
        Assert(Run("known", 7, 401).SynthesizedData.All(s => !s.Key.StartsWith("skill-range:")), "Nothing is invented when every range is known");
    }

    /// <summary>
    /// Wait timeouts are polls × WAIT_SLEEP like Skua.Core's ScriptWait (ForTrue, ScriptWait.cs:418-444; WAIT_SLEEP 100,
    /// line 141), measured in virtual ms: ForTrue(false, 10) gives up after 1,000 ms, a sleep override of 30 after 300 ms,
    /// ForCellChange after 25 polls (WAIT_SLEEP / 4, line 245), OverrideTimeout uses the family timeout (Player 15).
    /// </summary>
    private static void TestWaitTimeoutsArePolls(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("44. Testing wait timeouts as polls x WAIT_SLEEP (Skua.Core ScriptWait), in virtual ms...");
        var script = Path.Combine(tempDir, "WaitTimingBot.cs");
        File.WriteAllText(script, """
        using System;
        using Skua.Core.Interfaces;

        public class WaitTimingBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                long Ms(Func<bool> wait, out bool result)
                {
                    var t0 = DateTime.Now;
                    result = wait();
                    return (long)(DateTime.Now - t0).TotalMilliseconds;
                }
                bot.Map.Join("waitmap", "Enter", "Spawn");
                var sleep = bot.Wait.WAIT_SLEEP;
                var a = Ms(() => bot.Wait.ForTrue(() => false, 10), out var ra);
                var b = Ms(() => bot.Wait.ForTrue(() => false, 10, 30), out var rb);
                var c = Ms(() => bot.Wait.ForCellChange("Nowhere"), out var rc);
                var d = Ms(() => bot.Wait.ForTrue(() => true, 10), out var rd);
                bot.Combat.Attack("Wait Dummy");
                bot.Wait.OverrideTimeout = true;
                var e = Ms(() => bot.Wait.ForCombatExit(2), out var re);
                bot.Wait.OverrideTimeout = false;
                var f = Ms(() => bot.Wait.ForCombatExit(2), out var rf);
                bot.Log($"WAIT sleep={sleep} a={a}/{ra} b={b}/{rb} c={c}/{rc} d={d}/{rd} e={e}/{re} f={f}/{rf}");
            }
        }
        """);
        var rep = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script,
            Scenario = new Scenario
            {
                Name = "Wait timing",
                Seed = 4444,
                Player = new PlayerSetup { Level = 30, Class = "Zz Wait Tester", ClassRank = 10, Invulnerable = true },
                Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
                {
                    ["waitmap"] = new() { Cells = ["Enter"], Monsters = [new() { Name = "Wait Dummy", Cell = "Enter", MaxHP = 50_000_000, Level = 30 }] }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 30 }
            }
        });
        Assert(rep.Outcome == SimulationOutcome.Completed, $"Wait timing run failed: {rep.ExceptionText ?? rep.StopReason}");
        var line = rep.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("WAIT ")) ?? "";
        string V(string key) => line.Split(' ').First(p => p.StartsWith(key + "="))[(key.Length + 1)..];
        Assert(V("sleep") == "100", $"WAIT_SLEEP is 100 ms as in Skua.Core: {line}");
        Assert(V("a") == "1000/False", $"ForTrue(false, 10) gives up after 10 polls of 100 ms: {line}");
        Assert(V("b") == "300/False", $"ForTrue(false, 10, 30) gives up after 10 polls of 30 ms: {line}");
        Assert(V("c") == "2500/False", $"ForCellChange polls WAIT_SLEEP / 4 = 25 times: {line}");
        Assert(V("d") == "0/True", $"A true predicate returns at once: {line}");
        Assert(V("e") == "1500/False" && V("f") == "200/False",
            $"In combat, ForCombatExit(2) gives up after 2 polls, or 15 (PlayerActionTimeout) with OverrideTimeout: {line}");
        Console.WriteLine($"   OK: {line}");
    }

    /// <summary>
    /// The sampler enhances the worn gear and the sampled weapon for the class (CoreAdvanced's SmartEnhance, shops as the
    /// Collector captured them), and ends with a message when the gold does not pay for it, after cleaning up.
    /// </summary>
    private static void TestClassSampleAutoEnhance(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("50. Testing the class sample tool's auto enhancement and its stop when the gold runs out...");
        var liveData = runner.FindDefaultGameDataPath();
        if (liveData == null || !File.Exists(liveData))
        {
            Console.WriteLine("   SKIPPED: no gamedata.json with the enhancement shops");
            return;
        }
        var dir = Path.Combine(tempDir, "class_sample_enhance");
        Directory.CreateDirectory(dir);
        using var local = new LocalAppDataScope(Path.Combine(dir, "local"));
        var data = Path.Combine(dir, "gamedata.json");
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(liveData))!;
        File.WriteAllText(data, System.Text.Json.JsonSerializer.Serialize(new
        {
            SchemaVersion = SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion,
            Shops = root["Shops"],
            Items = new Dictionary<string, object>
            {
                ["990611"] = new { ID = 990611, Name = "Zz Worn Blade", Category = "Sword", ItemGroup = "Weapon", ItemRange = 10 },
                ["990612"] = new { ID = 990612, Name = "Zz Wide Blade", Category = "Sword", ItemGroup = "Weapon", ItemRange = 50 }
            }
        }));
        (SimulationReport Report, string Logs, System.Text.Json.JsonElement File) Run(string name, int gold, bool enhance)
        {
            var progress = Path.Combine(dir, name + ".json");
            var s = ClassSampleScenario(progress, true, 60, ("UltraPhase", false), ("FarmPhase", false), ("MiniBossPhase", false), ("RegenPhase", false), ("AutoEnhance", enhance));
            s.Player.Invulnerable = true;
            s.Player.Gold = gold;
            s.Inventory[0].EnhancementPatternID = 1;
            s.Inventory[0].EnhancementLevel = 1;
            s.Inventory.AddRange(new ItemSetup[]
            {
                new() { Name = "Zz Worn Blade", Id = 990611, Category = "Sword", Equipped = true, EnhancementPatternID = 1, EnhancementLevel = 25 },
                new() { Name = "Zz Hood", Id = 990613, Category = "Helm", Equipped = true, EnhancementPatternID = 1, EnhancementLevel = 1 },
                new() { Name = "Zz Cloak", Id = 990614, Category = "Cape", Equipped = true, EnhancementPatternID = 1, EnhancementLevel = 1 }
            });
            s.Bank = new() { new() { Name = "Zz Wide Blade", Id = 990612, Category = "Sword", EnhancementPatternID = 1, EnhancementLevel = 1 } };
            var report = runner.Run(new SimulationRunOptions { ScriptPath = RepoFile("tools", "skua", "SkuaSim_ClassSample.cs"), Scenario = s, GameDataPath = data });
            Assert(report.Outcome == SimulationOutcome.Completed, $"{name}: the run must complete ({report.Outcome}: {report.StopReason} {report.ExceptionText})\n{LogText(report)}");
            return (report, LogText(report), ClassSampleProgress(progress));
        }
        ItemSetup Item(SimulationReport r, int id) => r.EndScenario!.Inventory.Concat(r.EndScenario.Bank ?? []).Single(i => i.Id == id);

        // 1. Enough gold: every worn item and the bank weapon get the player's level; worn and sampled weapon the same one.
        var rich = Run("rich", 50_000_000, true);
        var (worn, wide) = (Item(rich.Report, 990611), Item(rich.Report, 990612));
        Assert(new[] { 990611, 990612, 990613, 990614 }.All(id => Item(rich.Report, id).EnhancementLevel == 100) &&
               (worn.EnhancementPatternID, worn.ProcID) == (wide.EnhancementPatternID, wide.ProcID),
            $"All gear is enhanced to 100 and both weapons alike ({worn.EnhancementPatternID}:{worn.ProcID} / {wide.EnhancementPatternID}:{wide.ProcID}):\n{rich.Logs}");
        var entries = rich.File.GetProperty("entries");
        Assert(entries.GetProperty("Mage|10|w990612").GetProperty("status").GetString() == "done" && !rich.Logs.Contains("Out of gold"),
            $"The weapon phase is done: {entries}\n{rich.Logs}");

        // 2. No gold: stops before the first phase and says so; the gear is untouched.
        var poor = Run("poor", 100, true);
        Assert(poor.Logs.Contains("STOPPED: Out of gold") && !poor.Logs.Contains("1 target, 60 s") && !poor.Logs.Contains("All classes sampled") &&
               Item(poor.Report, 990611).EnhancementLevel == 25 && !poor.File.TryGetProperty("clients", out _),
            $"Without gold the script stops, tells the user and frees its claims:\n{poor.Logs}");

        // 3. The gold runs out at the sampled weapon: the main phase is kept, the weapon goes back to the bank.
        var spent = 50_000_000 - rich.Report.EndScenario!.Player.Gold;
        var half = Run("half", 300_000 + (int)spent - 1, true);
        var halfEntries = half.File.GetProperty("entries");
        Assert(half.Logs.Contains("STOPPED: Out of gold") && halfEntries.GetProperty("Mage|10").GetProperty("status").GetString() == "done" &&
               !halfEntries.TryGetProperty("Mage|10|w990612", out _) && half.Report.EndScenario!.Bank!.Any(i => i.Id == 990612) &&
               Item(half.Report, 990611).Equipped,
            $"Out of gold at the weapon: main phase kept, weapon banked, worn weapon back on:\n{half.Logs}");

        // 4. Turned off: nothing is spent.
        var off = Run("off", 5_000, false);
        Assert(off.Logs.Contains("All classes sampled") && off.Report.EndScenario!.Player.Gold == 5_000 && Item(off.Report, 990612).EnhancementLevel == 1,
            $"With the option off nothing is enhanced:\n{off.Logs}");
        Console.WriteLine($"   OK: gear and weapon enhanced alike for {spent:N0} gold, stop and message without gold (at the start and at a weapon), off = untouched");
    }

    /// <summary>Loading waits while the Collector replaces gamedata.json, and never keeps it from replacing the file.</summary>
    private static void TestGameDataHeldByCollector(string tempDir)
    {
        Console.WriteLine("51. Testing a gamedata.json that a running Collector holds...");
        var dir = Path.Combine(tempDir, "held_gamedata");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "gamedata.json");
        File.WriteAllText(path, $"{{\"SchemaVersion\":{SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion}}}");
        var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(() => { Thread.Sleep(400); held.Dispose(); });
        var catalog = SkuaSim.Core.Data.GameDataCatalog.Load(path, null);
        release.Wait();
        Assert(catalog.CapturedPath != null, "The database loads once the Collector lets go of the file");
        Console.WriteLine("   OK: loaded after the file was released");
    }

    private static void TestClassSampleTiers(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("39b. Testing the class sample tool's three weapon tests (fixed, medium, high) and its target lists...");
        var script = RepoFile("tools", "skua", "SkuaSim_ClassSample.cs");
        var dir = Path.Combine(tempDir, "class_sample_tiers");
        Directory.CreateDirectory(dir);
        using var local = new LocalAppDataScope(Path.Combine(dir, "local"));
        var data = Path.Combine(dir, "gamedata.json");
        var ranges = new (int Id, string Name, int Range)[] { (990701, "Zz Fixed Blade", 3), (990702, "Zz Medium Blade", 33), (990703, "Zz High Blade", 90) };
        File.WriteAllText(data, System.Text.Json.JsonSerializer.Serialize(new
        {
            SchemaVersion = SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion,
            Items = ranges.ToDictionary(r => r.Id.ToString(), r => new { ID = r.Id, r.Name, Category = "Sword", ItemGroup = "Weapon", ItemRange = r.Range })
        }));
        ItemSetup Weapon((int Id, string Name, int Range) r, bool equipped = false) => new() { Name = r.Name, Id = r.Id, Category = "Sword", Equipped = equipped };
        Scenario Make(string progress, string classText, string[] missingMaps, params (int Id, string Name, int Range)[] owned)
        {
            var s = ClassSampleScenario(progress, true, 120, ("LegacyDummyFlow", false), ("WeaponPass", false), ("RegenPhase", false));
            s.Player.Invulnerable = true;
            s.Inventory[0].Description = classText;
            foreach (var w in owned) s.Inventory.Add(Weapon(w));
            // The script's target table (MonMapIDs 1.. per map in list order); /classhall comes from the helper.
            var table = new (string Map, string Cell, string Name, int Count)[]
            {
                ("swordhavenfalls", "r10", "Chaos Lord Alteon", 1), ("icestormunder", "r2", "Frost Spirit", 15),
                ("alteonbattle", "Enter", "ULTRA Alteon", 1), ("sepulchurebattle", "Enter", "ULTRA Sepulchure", 1)
            };
            foreach (var t in table) // a "missing" map has its monster in another cell: the jump works, the monster is not there
            {
                var cell = missingMaps.Contains(t.Map) ? "Elsewhere" : t.Cell;
                s.Maps[t.Map] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "Spawn", t.Cell, cell }.Distinct().ToList(),
                    Monsters = new() { new() { Name = t.Name, Cell = cell, Count = t.Count, MaxHP = 50_000_000, Level = 60 } }
                };
            }
            return s;
        }
        SimulationReport Run(Scenario s) => runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = s, GameDataPath = data });
        System.Text.Json.JsonElement[] Phases(System.Text.Json.JsonElement f) => f.GetProperty("entries").EnumerateObject()
            .Where(e => e.Value.TryGetProperty("phases", out _)).SelectMany(e => e.Value.GetProperty("phases").EnumerateObject().Select(p => p.Value)).ToArray();
        string[] Targets(string path) => Phases(ClassSampleProgress(path)).Where(v => v.TryGetProperty("target", out _)).Select(v => v.GetProperty("target").GetString()!).Distinct().Order().ToArray();

        var progress = Path.Combine(dir, "progress.json");
        var report = Run(Make(progress, "", [], ranges));
        var text = LogText(report);
        var file = ClassSampleProgress(progress);
        var keys = file.GetProperty("entries").EnumerateObject().Select(p => p.Name).ToList();
        Assert(keys.Any(k => k.EndsWith("|tfixed")) && keys.Any(k => k.EndsWith("|tmedium")) && keys.Any(k => k.EndsWith("|thigh")),
            "Each weapon test keeps its own entries: " + string.Join(", ", keys.Take(12)) + " | " + report.Outcome + " " + report.StopReason + " " + report.ExceptionText + " | log tail " + string.Join(" // ", report.ScriptLogs.Where(l => l.Text.Contains("ClassSample")).Skip(10).Take(22).Select(l => l.Text)));
        var fights = Phases(file).Where(v => v.TryGetProperty("tier", out _) && v.TryGetProperty("kind", out _)).ToArray();
        var tiers = fights.Select(v => (Tier: v.GetProperty("tier").GetString(), Weapon: v.GetProperty("weaponId").GetInt32(), Range: v.GetProperty("weaponRange").GetInt32())).Distinct().ToList();
        Assert(tiers.Contains(("fixed", 990701, 3)) && tiers.Contains(("medium", 990702, 33)) && tiers.Contains(("high", 990703, 90)),
            "Phase records carry the tier, the weapon and its iRng, picked by iRng: " + string.Join(", ", tiers) + " | log " + text[..Math.Min(text.Length, 1500)]);
        Assert(fights.All(v => v.TryGetProperty("target", out _) && v.TryGetProperty("selectorReason", out _)), "Fight phases record the chosen target and why");
        var kinds = fights.Select(v => v.GetProperty("kind").GetString()).GroupBy(k => k).ToDictionary(g => g.Key!, g => g.Count());
        Assert(kinds.GetValueOrDefault("solo") == 3 && kinds.GetValueOrDefault("farm") == 3 && kinds.GetValueOrDefault("hard") == 3, "Per weapon test: solo, farm and hard: " + string.Join(", ", kinds));
        var plain = string.Join(",", Targets(progress));
        Assert(plain == "alteonbattle-enter,classhall-r4,icestormunder-r2", "No race bonus: dummy, Frost Spirits, Ultra Alteon: " + plain);
        // The race bonus of the class item's description picks the targets.
        var dragon = Path.Combine(dir, "progress_dragon.json");
        Run(Make(dragon, "Deals bonus damage to Dragonkin and Human monsters.", [], ranges[0]));
        Assert(string.Join(",", Targets(dragon)) == "icestormunder-r2,sepulchurebattle-enter,swordhavenfalls-r10", "Dragonkin + Human bonus: Chaos Lord Alteon, Ultra Sepulchure: " + string.Join(",", Targets(dragon)));
        var both = Path.Combine(dir, "progress_both.json");
        Run(Make(both, "Deals bonus damage to Human, Undead monsters.", [], ranges[0]));
        Assert(Targets(both).Contains("alteonbattle-enter") && !Targets(both).Contains("sepulchurebattle-enter"), "Human and Undead bonus: Ultra Alteon");
        // Without a medium and a high weapon those two tests are skipped and logged, not farmed for.
        var onlyFixed = Path.Combine(dir, "progress_fixed.json");
        var t2 = LogText(Run(Make(onlyFixed, "", [], ranges[0])));
        Assert(t2.Contains("no medium weapon") && t2.Contains("no high weapon"), "A missing tier is logged and skipped: " + t2[..Math.Min(t2.Length, 300)]);
        var keys2 = ClassSampleProgress(onlyFixed).GetProperty("entries").EnumerateObject().Select(p => p.Name).ToList();
        Assert(!keys2.Any(k => k.EndsWith("|tmedium") || k.EndsWith("|thigh")), "No entries for a skipped tier");
        // The hard screen is not there: logged and skipped, the other phases still run.
        var noHard = Path.Combine(dir, "progress_nohard.json");
        var t3 = LogText(Run(Make(noHard, "", ["alteonbattle"], ranges[0])));
        Assert(t3.Contains("target alteonbattle-enter skipped") && Targets(noHard).SequenceEqual(new[] { "classhall-r4", "icestormunder-r2" }), "An unreachable target is skipped: " + string.Join(",", Targets(noHard)));
        Console.WriteLine($"   OK: TIERS {keys.Count} entries, weapons by iRng {string.Join(",", tiers.Select(v => v.Tier + ":" + v.Weapon))}; missing tiers skipped; race bonus picks Dragonkin/Human/Undead targets; unreachable target skipped");
    }

    private static void TestClassSampleWeaponPass(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("39. Testing the class sample tool's weapon pass and resume of version 1 and 2 progress files...");
        var script = RepoFile("tools", "skua", "SkuaSim_ClassSample.cs");
        var dir = Path.Combine(tempDir, "class_sample_weapons");
        Directory.CreateDirectory(dir);
        using var local = new LocalAppDataScope(Path.Combine(dir, "local")); // the script's account key
        // Test-only weapons whose damage range (iRng) comes from this collected data, as the client's item object has it.
        var data = Path.Combine(dir, "gamedata.json");
        var ranges = new (int Id, string Name, int? Range)[]
        {
            (990601, "Zz Worn Sword", 10), (990602, "Zz Same Range Axe", 10), (990603, "Zz Middle Mace", 20),
            (990604, "Zz Low Dagger", 5), (990605, "Zz Other Middle Bow", 20), (990606, "Zz High Staff", 35), (990607, "Zz Unread Polearm", null)
        };
        File.WriteAllText(data, System.Text.Json.JsonSerializer.Serialize(new
        {
            SchemaVersion = SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion,
            Items = ranges.ToDictionary(r => r.Id.ToString(), r => new { ID = r.Id, r.Name, Category = "Sword", ItemGroup = "Weapon", ItemRange = r.Range })
        }));
        ItemSetup Weapon(int id, bool equipped = false) => new() { Name = ranges.Single(r => r.Id == id).Name, Id = id, Category = "Sword", Equipped = equipped };
        Scenario Make(string progressPath, bool reset, double maxMinutes, params (string, object)[] options)
        {
            var s = ClassSampleScenario(progressPath, reset, maxMinutes,
                new (string, object)[] { ("UltraPhase", false), ("FarmPhase", false), ("MiniBossPhase", false), ("RegenPhase", false) }.Concat(options).ToArray());
            s.Player.Invulnerable = true; // no deaths: exact phase times; HP never drops, which the regeneration phase must cope with
            s.Inventory.AddRange(new[] { Weapon(990601, equipped: true), Weapon(990602), Weapon(990603) });
            s.Bank = new() { Weapon(990604), Weapon(990605), Weapon(990606), Weapon(990607) };
            return s;
        }
        SimulationReport Run(Scenario s) => runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = s, GameDataPath = data });
        List<string> WeaponNames(System.Text.Json.JsonElement entries, string status) => entries.EnumerateObject()
            .Where(p => p.Name.Contains("|w") && p.Value.GetProperty("status").GetString() == status)
            .Select(p => p.Value.GetProperty("weaponName").GetString()!).ToList();
        string Names(IEnumerable<ItemSetup>? items) => string.Join(", ", (items ?? []).Select(i => i.Name ?? "").Where(n => n.StartsWith("Zz", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        // The weapons out of the bank belong to one account (here the only one).
        IEnumerable<string> OutOfBank(System.Text.Json.JsonElement file) =>
            file.GetProperty("accounts").EnumerateObject().Single().Value.GetProperty("weaponsOutOfBank").EnumerateObject().Select(p => p.Name);
        const string allBanked = "Zz High Staff, Zz Low Dagger, Zz Other Middle Bow, Zz Unread Polearm";

        // 1. By damage range: the lowest and the highest, both from the bank, which is looked through once.
        var progress = Path.Combine(dir, "progress.json");
        var scenario = Make(progress, true, 60);
        scenario.Inventory.Add(new() { Name = "Rogue", Category = "Class", Quantity = ClassSampleRank10Cp });
        var first = Run(scenario);
        var logs = LogText(first);
        Assert(first.Outcome == SimulationOutcome.Completed, $"The weapon pass run must complete ({first.Outcome}: {first.StopReason} {first.ExceptionText})");
        Assert(logs.Contains("Checking the damage range of 4 bank weapon(s)") && logs.Contains("Other weapons: 2 (Zz Low Dagger, range 5; Zz High Staff, range 35)."),
            $"The widest spread is chosen; the worn weapon's range and one without a range are left out:\n{logs}");
        var root = ClassSampleProgress(progress);
        var entries = root.GetProperty("entries");
        Assert(entries.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(
                new[] { "Mage|10", "Mage|10|w990604", "Mage|10|w990606", "Rogue|10", "Rogue|10|w990604", "Rogue|10|w990606" }),
            $"One entry per class and per class and weapon, got [{string.Join(", ", entries.EnumerateObject().Select(p => p.Name))}]");
        var low = entries.GetProperty("Mage|10|w990604");
        Assert(low.GetProperty("status").GetString() == "done" && low.GetProperty("seconds").GetInt32() == 60 && low.GetProperty("weaponRange").GetInt32() == 5 &&
               low.GetProperty("weaponId").GetInt32() == 990604 && low.GetProperty("class").GetString() == "Mage" && low.GetProperty("cell").GetString() == "r4" &&
               low.GetProperty("modeUsed").GetString() == "Base" && low.GetProperty("scriptVersion").GetString() == "4",
            $"A weapon entry has its weapon fields and the full phase time: {low}");
        Assert(root.GetProperty("weaponRanges").EnumerateObject().Select(p => $"{p.Name}={p.Value}").SequenceEqual(new[] { "990604=5", "990605=20", "990606=35", "990607=-1" }) &&
               !OutOfBank(root).Any(),
            "The bank weapons' ranges are kept and none is still out of the bank");
        Assert(Names(first.EndScenario!.Bank) == allBanked && first.EndScenario.Inventory.Any(i => i.Name == "Zz Worn Sword" && i.Equipped),
            $"The bank weapons are banked again and the worn weapon is back on: {Names(first.EndScenario.Bank)} / {Names(first.EndScenario.Inventory)}\n{logs}");
        // Equips happen out of combat, away from the dummy: no 2 minute wait between weapons.
        Assert(first.VirtualDuration.TotalMinutes < 2 * 3 + 2.5, $"Six 1 min phases and the bank check must stay short, took {first.VirtualDuration}");

        // 2. A stop while a bank weapon is in use: the next run does not check the bank again, finishes it and banks it.
        var stopPath = Path.Combine(dir, "progress_stop.json");
        var lowStart = DateTime.Parse(low.GetProperty("endUtc").GetString()!, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal) - first.StartUtc;
        var stopped = Run(Make(stopPath, true, lowStart.TotalMinutes - 0.5));
        var stopRoot = ClassSampleProgress(stopPath);
        Assert(stopped.Outcome == SimulationOutcome.LimitReached && WeaponNames(stopRoot.GetProperty("entries"), "partial").SequenceEqual(new[] { "Zz Low Dagger" }) &&
               OutOfBank(stopRoot).SequenceEqual(new[] { "990604" }) && !stopRoot.TryGetProperty("clients", out _),
            $"The stopped weapon is partial and remembered as out of the bank: {stopRoot}\n{LogText(stopped)}");
        var next = Make(stopPath, false, 60);
        next.Inventory = stopped.EndScenario!.Inventory;
        next.Bank = stopped.EndScenario.Bank;
        Assert(next.Inventory.Any(i => i.Name == "Zz Low Dagger"), "After a stop the weapon is still in the inventory");
        var resumed = Run(next);
        Assert(resumed.Outcome == SimulationOutcome.Completed && !LogText(resumed).Contains("Checking the damage range") && !LogText(resumed).Contains(": 1 target,") &&
               WeaponNames(ClassSampleProgress(stopPath).GetProperty("entries"), "done").Count == 2 && Names(resumed.EndScenario!.Bank) == allBanked,
            $"The next run finishes the weapons and banks them all ({Names(resumed.EndScenario?.Bank)}):\n{LogText(resumed)}");

        // 3. Named weapons: the given order; the worn one and an unknown name are left out.
        var named = Path.Combine(dir, "progress_named.json");
        var namedRun = Run(Make(named, true, 60, ("WeaponPassWeapons", "Zz Middle Mace, Not An Owned Blade, Zz Unread Polearm, Zz Worn Sword")));
        Assert(namedRun.Outcome == SimulationOutcome.Completed && LogText(namedRun).Contains("Weapon \"Not An Owned Blade\" is not a usable weapon in the inventory or the bank; left out.") &&
               LogText(namedRun).Contains("Other weapons: 2 (Zz Middle Mace, range 20; Zz Unread Polearm, range unknown).") &&
               WeaponNames(ClassSampleProgress(named).GetProperty("entries"), "done").SequenceEqual(new[] { "Zz Middle Mace", "Zz Unread Polearm" }),
            $"The named weapons are used in the given order:\n{LogText(namedRun)}");

        // 4. Older progress files (the shapes versions 1 and 2 wrote): a long enough main sample and a done weapon still
        // count; a shorter main sample is done again; the version 2 mana phase does not replace the regeneration phase.
        var v2 = Path.Combine(dir, "progress_v2.json");
        File.WriteAllText(v2, """
        {"entries":{
          "Mage|10":{"class":"Mage","rank":10,"status":"done","activeSeconds":300,"deaths":0,"rotationSource":"UserAdvancedSkills","mode":"Base","reason":null,"scriptVersion":"2","startUtc":"2026-01-01T12:00:00Z","endUtc":"2026-01-01T12:05:00Z",
            "mana":{"status":"done","autoSeconds":30,"manaAfterAuto":100,"spendSeconds":20,"manaAfterSpend":100,"idleSeconds":30,"manaAfterIdle":100,"maxMana":100,"deaths":0}},
          "Mage|10|w990604":{"class":"Mage","rank":10,"status":"done","activeSeconds":120,"deaths":0,"rotationSource":"UserAdvancedSkills","mode":"Base","reason":null,"scriptVersion":"2","startUtc":"2026-01-01T12:05:00Z","endUtc":"2026-01-01T12:07:00Z","weaponId":990604,"weaponName":"Zz Low Dagger","weaponRange":5},
          "Rogue|10":{"class":"Rogue","rank":10,"status":"partial","activeSeconds":20,"deaths":0,"rotationSource":"none","mode":"Base","reason":"script stopped","scriptVersion":"1","startUtc":"2026-01-01T12:10:00Z","endUtc":"2026-01-01T12:11:00Z"}
        },"scriptVersion":"2"}
        """);
        var old = Make(v2, false, 60, ("RegenPhase", true));
        old.Inventory.Add(new() { Name = "Rogue", Category = "Class", Quantity = ClassSampleRank10Cp });
        var oldRun = Run(old);
        var oldLogs = LogText(oldRun);
        var oldEntries = ClassSampleProgress(v2).GetProperty("entries");
        Assert(oldRun.Outcome == SimulationOutcome.Completed && !oldLogs.Contains("Mage (rank 10): 1 target") && oldLogs.Contains("Rogue (rank 10): 1 target, 60 s") &&
               !oldLogs.Contains("Mage (rank 10): weapon Zz Low Dagger") && oldLogs.Contains("Mage (rank 10): weapon Zz High Staff"),
            $"Only what is missing is done:\n{oldLogs}");
        var oldMage = oldEntries.GetProperty("Mage|10");
        Assert(oldMage.GetProperty("phases").GetProperty("main").GetProperty("seconds").GetInt32() == 300 &&
               oldMage.GetProperty("phases").GetProperty("main").GetProperty("reason").GetString() == "from version 2" &&
               oldMage.GetProperty("phases").GetProperty("regen").GetProperty("status").GetString() == "done" &&
               oldMage.GetProperty("mana").GetProperty("idleSeconds").GetInt32() == 30 && oldMage.GetProperty("status").GetString() == "done",
            $"The version 2 entry is kept and gains the missing phase: {oldMage}");

        // 5. A damaged file starts over instead of stopping the script.
        var broken = Path.Combine(dir, "progress_broken.json");
        File.WriteAllText(broken, "{ \"entries\": ");
        var brokenRun = Run(Make(broken, false, 60, ("WeaponPass", false)));
        Assert(brokenRun.Outcome == SimulationOutcome.Completed && LogText(brokenRun).Contains("Progress file unreadable") &&
               ClassSampleProgress(broken).GetProperty("entries").GetProperty("Mage|10").GetProperty("status").GetString() == "done",
            $"An unreadable progress file starts over:\n{LogText(brokenRun)}");
        var kept = Directory.GetFiles(dir, "progress_broken.json.unreadable-*");
        Assert(kept.Length == 1 && File.ReadAllText(kept[0]) == "{ \"entries\": ", "The unreadable file is kept as a copy before anything is written");
        Console.WriteLine("   OK: lowest and highest range used and banked again, bank checked once, stopped weapon finished by the next run, named weapons, v1/v2 progress resumed");
    }

    private static void TestClassOnlyContributions(string tempDir)
    {
        Console.WriteLine("35. Testing shared tester files with class data only (no maps/monsters: imported and merged)...");
        var dataDir = Path.Combine(tempDir, "class_only_contrib");
        Directory.CreateDirectory(dataDir);
        var gameDataPath = Path.Combine(dataDir, "gamedata.json");
        var own = new SkuaSim.Collector.Models.GameDatabase();
        own.Maps["sharedmap"] = new SkuaSim.Collector.Models.CapturedMap { Name = "sharedmap", Visits = 1 };
        SkuaSim.Collector.Storage.GameDatabaseStore.WriteFile(gameDataPath, own);

        // A tester who only benched classes (e.g. in the class hall): Classes only.
        var bench = new SkuaSim.Collector.Models.GameDatabase { ContributorId = "ffffffffffffffffffffffffffffffff", ExportedUtc = new DateTime(2026, 12, 10) };
        var cls = new SkuaSim.Collector.Models.CapturedClassProfile { Name = "Bench Class" };
        cls.Combat.Hits = 40;
        cls.Combat.Crits = 10;
        bench.Classes["Bench Class"] = cls;
        var benchPath = Path.Combine(tempDir, "bench_only.json");
        SkuaSim.Collector.Storage.GameDatabaseStore.WriteFile(benchPath, bench);

        var import = GameDataContributions.Import(benchPath, gameDataPath, ownContributorId: null);
        Assert(import.StoredAs != null, $"A class-only export must be imported; got '{import.Message}'");
        var catalog = GameDataCatalog.Load(gameDataPath, null);
        Assert(catalog.Contributions.Count == 1 && catalog.Contributions[0].Status == "merged",
            $"The class-only contribution must merge; got {string.Join(", ", catalog.Contributions.Select(c => c.FileName + ":" + c.Status))}");
        Assert(catalog.Captured.Classes.TryGetValue("Bench Class", out var merged) && merged.Combat.Hits == 40 && merged.Combat.Crits == 10 &&
               catalog.Captured.Maps.ContainsKey("sharedmap"),
            "The class-only contribution adds its class data next to the own maps");
        Console.WriteLine("   OK: class-only shared file imported and merged");
    }

    private static void TestEventDrivenCombat(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("34. Testing event-driven combat (same-time event order, per-source hits keep the DPS)...");

        // Scheduler order: due time first, then the stable key, then creation order; key 0 keeps creation order.
        var scheduler = new SimScheduler();
        var ran = new List<string>();
        scheduler.Schedule(1000, "c", () => ran.Add("source1"), SimWorld.CombatEventOrder.PlayerSource + 1);
        scheduler.Schedule(1000, "c", () => ran.Add("source0"), SimWorld.CombatEventOrder.PlayerSource);
        scheduler.Schedule(1000, "c", () => ran.Add("monster"), SimWorld.CombatEventOrder.MonsterAttack + 7);
        scheduler.Schedule(1000, "w", () => ran.Add("world1"));
        scheduler.Schedule(1000, "c", () => ran.Add("upkeep"), SimWorld.CombatEventOrder.PlayerUpkeep);
        scheduler.Schedule(1000, "w", () => ran.Add("world2"));
        scheduler.Schedule(999, "w", () => ran.Add("earlier"), SimWorld.CombatEventOrder.PlayerSource + 4);
        while (scheduler.TryDequeueDue(1000, out var ev))
            ev!.Action();
        Assert(string.Join(",", ran) == "earlier,world1,world2,upkeep,monster,source0,source1",
            $"Same-time events must run by stable key, then creation order: {string.Join(",", ran)}");

        // Average damage per second is unchanged: with every source firing, 100,000 HP at 1,000 DPS take about 100 rounds.
        var script = Path.Combine(tempDir, "EventCombatBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class EventCombatBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzeventmap", "r1", "Left");
                bot.Skills.Start(); // generic rotation 0-4: every damage source fires
                bot.Kill.Monster("Event Beast");
            }
        }
        """);
        const int hp = 100_000, dps = 1_000;
        var scenario = new Scenario
        {
            Name = "Event-driven combat",
            Player = new PlayerSetup { Level = 100, MaxHealth = 1_000_000, DamagePerSecond = dps, Invulnerable = true },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["zzeventmap"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup> { new() { Name = "Event Beast", Cell = "r1", MaxHP = hp, Level = 10 } }
                }
            },
            World = new WorldSetup { SynthesizeDrops = false },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60 }
        };
        SimulationReport Run() => runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 11 });
        var a = Run();
        var b = Run();
        Assert(a.Outcome == SimulationOutcome.Completed && a.Kills == 1, $"The kill run must complete ({a.Outcome}: {a.StopReason}, kills={a.Kills})");
        var seconds = a.VirtualDuration.TotalSeconds;
        // B2: the DPS is what every source deals at its own cooldown; Skua's generic rotation waits on each entry in turn
        // (here a 10-12 s skill holds the cycle), so the kill can only take longer than 100 s, never shorter.
        Assert(seconds > 85 && seconds < 200, $"{hp:N0} HP at {dps:N0} DPS must take at least about 100 s of combat, took {seconds:F1} s");
        Assert(a.VirtualDuration == b.VirtualDuration && a.FinalState.TotalDamageDealt == b.FinalState.TotalDamageDealt &&
               a.FinalState.PlayerCrits == b.FinalState.PlayerCrits,
            "Same scenario and seed must repeat the combat events exactly");
        Console.WriteLine($"   OK: order {string.Join(",", ran)}; {hp:N0} HP killed in {seconds:F1} s virtual, damage {a.FinalState.TotalDamageDealt:N0}, crits {a.FinalState.PlayerCrits}");
    }

    /// <summary>
    /// Phase 1 stage B2: skills fire by their real cooldown (cd × haste), the global cooldown (1500 ms × haste) holds
    /// every non-auto skill, mana is spent and a skill without enough mana is refused (only with a scenario mana regen),
    /// and Skua's executor waits on each rotation entry in strict order. The class is unknown on purpose so its skills
    /// are SkuaSim's default slots (cooldowns 2/3/6/8/12 s, mana 0/10/15/20/30), not live captured data.
    /// </summary>
    private static void TestRealCooldownsAndMana(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("36. Testing real cooldowns, global cooldown, mana and the strict rotation...");
        var manual = Path.Combine(tempDir, "CooldownBot.cs");
        File.WriteAllText(manual, """
        using Skua.Core.Interfaces;

        public class CooldownBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzcdmap", "r1", "Left");
                bool noTarget = bot.Skills.CanUseSkill(1);
                bot.Combat.Attack("CD Beast");
                int mana0 = bot.Player.Mana;
                bool used1 = bot.Skills.UseSkill(1);
                int mana1 = bot.Player.Mana;
                bool gcdBlocks = !bot.Skills.CanUseSkill(2);
                int gcd = 0;
                while (!bot.Skills.CanUseSkill(2) && gcd < 10000) { bot.Sleep(10); gcd += 10; }
                bool used2 = bot.Skills.UseSkill(2);
                bool again2 = bot.Skills.UseSkill(2);
                int cd1 = gcd;
                while (!bot.Skills.CanUseSkill(1) && cd1 < 20000) { bot.Sleep(10); cd1 += 10; }
                string drain = "";
                for (int i = 0; i < 3; i++)
                {
                    int waited = 0;
                    while (!bot.Skills.CanUseSkill(4) && waited < 30000) { bot.Sleep(50); waited += 50; }
                    bot.Skills.UseSkill(4);
                    drain += bot.Player.Mana + ",";
                }
                bool readyAfterRefusal = bot.Skills.CanUseSkill(4);
                bot.Log($"B2 noTarget={noTarget} used1={used1} mana0={mana0} mana1={mana1} gcdBlocks={gcdBlocks} gcd={gcd} used2={used2} again2={again2} cd1={cd1} drain={drain} ready4={readyAfterRefusal}");
            }
        }
        """);
        var rotation = Path.Combine(tempDir, "RotationBot.cs");
        File.WriteAllText(rotation, """
        using Skua.Core.Interfaces;

        public class RotationBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzcdmap", "r1", "Left");
                bot.Skills.StartAdvanced("0 | 1 | 2 | 3 | 4", 250, SkillUseMode.WaitForCooldown); // the strict mode: waits on each entry
                bot.Combat.Attack("CD Beast");
                bot.Sleep(120000);
            }
        }
        """);
        Scenario MakeScenario(double? manaRegen) => new()
        {
            Name = "Cooldowns",
            Player = new PlayerSetup
            {
                Level = 100, Class = "Zz Bench Class", ClassRank = 10, MaxHealth = 1_000_000, DamagePerSecond = 10,
                Invulnerable = true, ManaRegenPerSecond = manaRegen
            },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["zzcdmap"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup> { new() { Name = "CD Beast", Cell = "r1", MaxHP = 50_000_000, Level = 10 } }
                }
            },
            World = new WorldSetup { SynthesizeDrops = false },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60 }
        };

        var m = runner.Run(new SimulationRunOptions { ScriptPath = manual, Scenario = MakeScenario(0), SeedOverride = 5 });
        Assert(m.Outcome == SimulationOutcome.Completed, $"The cooldown script must complete ({m.Outcome}: {m.StopReason})");
        var line = m.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.Contains("B2 ")) ?? "";
        string Value(string key) => line.Split(' ').FirstOrDefault(p => p.StartsWith(key + "="))?[(key.Length + 1)..] ?? "?";
        var h = 1.0 - Math.Clamp(m.FinalState.Haste, -1.0, 0.5);
        int expectedGcd = (int)Math.Round(1500 * h), expectedCd1 = (int)Math.Round(3000 * h);
        Assert(Value("noTarget") == "False", $"CanUseSkill needs a living target (Skua's canUseSkill): {line}");
        Assert(Value("used1") == "True" && Value("mana0") == "100" && Value("mana1") == "90",
            $"Skill 1 must fire and cost its 10 mana: {line}");
        Assert(Value("gcdBlocks") == "True" && Math.Abs(int.Parse(Value("gcd")) - expectedGcd) <= 10,
            $"The global cooldown must hold skill 2 for about {expectedGcd} ms (1500 ms x haste {h:F2}): {line}");
        Assert(Value("used2") == "True" && Value("again2") == "False", $"A skill on cooldown must not be usable again: {line}");
        // Skill 2 (used at the measured GCD end) restarts the global cooldown, which also holds skill 1 (Skua applies the
        // GCD to every slot): at 2 x GCD ~ 3000 ms x haste the later of the two decides, depending on the class's haste.
        expectedCd1 = Math.Max(expectedCd1, int.Parse(Value("gcd")) + expectedGcd);
        Assert(Math.Abs(int.Parse(Value("cd1")) - expectedCd1) <= 10,
            $"Skill 1 must be ready again after about {expectedCd1} ms (3000 ms x haste {h:F2}): {line}");
        Assert(Value("drain") == "45,15,15," && Value("ready4") == "True" && m.FinalState.SkillsRefusedForMana == 1,
            $"With no regen, skill 4 (30 mana) must fire twice from 75 mana and then be refused without starting its cooldown: {line}, refused {m.FinalState.SkillsRefusedForMana}");

        SimulationReport RunRotation() => runner.Run(new SimulationRunOptions { ScriptPath = rotation, Scenario = MakeScenario(null), SeedOverride = 5 });
        var a = RunRotation();
        var b = RunRotation();
        var uses = a.FinalState.SkillUses;
        var hr = 1.0 - Math.Clamp(a.FinalState.Haste, -1.0, 0.5);
        Assert(a.Outcome == SimulationOutcome.Completed, $"The rotation script must complete ({a.Outcome}: {a.StopReason})");
        Assert(uses.Skip(1).Take(4).Max() - uses.Skip(1).Take(4).Min() <= 1,
            $"The strict rotation must use skills 1-4 once per cycle each: {string.Join("/", uses)}");
        Assert(uses[4] <= 120_000 / (12_000 * hr) + 1 && uses[4] >= 120_000 / (12_000 * hr + 2_000) - 1,
            $"The rotation must wait on skill 4's {12_000 * hr:F0} ms cooldown each cycle: {string.Join("/", uses)}");
        Assert(uses[0] >= 120_000 / (2_000 * hr) - 2, $"The auto attack must keep its own {2_000 * hr:F0} ms timer: {string.Join("/", uses)}");
        Assert(a.SynthesizedData.Any(s => s.Key == "mana-regen"), "Without a mana regen source the run must report that mana is not enforced");
        Assert(uses.SequenceEqual(b.FinalState.SkillUses) && a.FinalState.TotalDamageDealt == b.FinalState.TotalDamageDealt,
            "Same scenario and seed must repeat the skill uses exactly");
        Console.WriteLine($"   OK: haste x{h:F2}, GCD {Value("gcd")} ms, skill 1 ready after {Value("cd1")} ms, mana {Value("drain")}; rotation uses {string.Join("/", uses)}");
    }

    /// <summary>
    /// Phase 1 stage B3 + the client's auto attack after an offensive skill (Game4000r9.swf <c>World.testAction</c>):
    /// a skill turns a cancelled auto attack back on; auras, stacks, DoT ticks and passives come only from a class
    /// mechanics spec (a test fixture here, for the invented bench class); the rotation's use rules are read the way
    /// Skua.Core 2.1.6 reads them and evaluated on the simulated auras and HP.
    /// </summary>
    private static void TestAutoAttackAfterSkillAurasAndRules(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("37. Testing the auto attack after a skill, auras, DoT ticks and evaluated rotation rules...");

        // Rule text exactly as Skua builds it from UserAdvancedSkills.json and parses it back.
        var json = """
        [
          { "skillId": 4, "rules": [
              { "type": "Health", "value": 70, "comparison": "greater", "isPercentage": true },
              { "type": "Mana", "value": 70, "comparison": "less", "isPercentage": true },
              { "type": "Aura", "value": 0, "comparison": "less", "auraName": "Corporeal Ascension", "auraTarget": "self" } ] },
          { "skillId": 1, "isMultiAura": true, "multiAuraOperator": "OR", "rules": [
              { "type": "MultiAura", "value": 0, "comparison": "less", "auraName": "Mirrored Pact", "auraTarget": "self" },
              { "type": "MultiAura", "value": 2, "comparison": "greater", "auraName": "Arcane Pact", "auraTarget": "target" } ] },
          { "skillId": 2, "isMultiAura": true, "rules": [
              { "type": "Aura", "value": 0, "comparison": "less", "auraName": "Dropped", "auraTarget": "self" } ] },
          { "skillId": 3, "skipOnMatch": true, "rules": [ { "type": "Wait", "timeout": 500 } ] }
        ]
        """;
        var text = SkuaRuleText.FromJsonText(json);
        Assert(text == "4 H>70% M<70% A<\"Corporeal Ascension\" 0 | 1 MA<\"Mirrored Pact\" 0: MA>\"Arcane Pact\" 2 TARGET | 2  | 3 WW500S",
            $"JSON rules must turn into Skua's text form: {text}");
        var parsed = SkuaRuleText.ParseSkills(text);
        Assert(parsed.Select(p => p.SkillId).SequenceEqual([4, 1, 2, 3]), "Skill ids in order");
        Assert(parsed[0].Rules.Select(r => r.Kind).SequenceEqual([SkillRuleKind.Health, SkillRuleKind.Mana, SkillRuleKind.Aura]) &&
               parsed[0].Rules[0] is { Greater: true, Value: 70, IsPercentage: true } &&
               parsed[0].Rules[2].AuraChecks[0] is { AuraName: "corporeal ascension", AuraTarget: "self", Greater: false },
            "Health > 70 %, Mana < 70 %, self aura absent");
        Assert(parsed[1].Rules is [{ Kind: SkillRuleKind.MultiAura, AnyOf: true }] && parsed[1].Rules[0].AuraChecks.Count == 2 &&
               parsed[1].Rules[0].AuraChecks[1] is { AuraTarget: "target", Greater: true, StackCount: 2 },
            "MultiAura OR with a target check");
        Assert(parsed[2].Rules is [{ Kind: SkillRuleKind.None }], "Skua drops an Aura rule in a set marked isMultiAura");
        Assert(parsed[3].Rules is [{ Kind: SkillRuleKind.Wait, Value: 500, ShouldSkip: true }], "Wait 500 ms, skip entry");

        // The bench class's mechanics: a test fixture (the class is invented, so are its numbers).
        Magnitude M(double v, string unit) => new() { Value = v, Unit = unit, Source = SpecSource.Hand, Quote = "test fixture" };
        var specs = new ClassSpecsFile
        {
            Specs =
            [
                new ClassSpec
                {
                    Id = "zz-bench-class", Name = "Zz Bench Class",
                    Members = [new ClassSpecMember { Name = "Zz Bench Class", Slug = "zz-bench-class" }],
                    Skills =
                    [
                        new SkillSpec
                        {
                            Name = "Zz Strike", Slot = 1,
                            Effects =
                            [
                                new ApplyAura { Name = "Zz Mark", Target = SpecTarget.Target, Duration = M(8, "s"), MaxStacks = M(3, "stacks") },
                                new OverTime { Kind = "dot", AuraName = "Zz Burn", Target = SpecTarget.Target, PerTick = M(50, "%"), TickInterval = M(2, "s"), Duration = M(6, "s") }
                            ]
                        },
                        new SkillSpec
                        {
                            Name = "Zz Rush", Slot = 2,
                            Effects = [new ApplyAura { Name = "Zz Haste", Target = SpecTarget.Self, Duration = M(10, "s"), StatMods = [new StatMod { Stat = SpecStat.Haste, Amount = M(20, "%") }] }]
                        },
                        new SkillSpec
                        {
                            Name = "Zz Focus", Kind = "passive",
                            Effects = [new ApplyAura { Name = "Zz Passive", StatMods = [new StatMod { Stat = SpecStat.DamageOut, Amount = M(10, "%") }] }]
                        }
                    ]
                }
            ]
        };
        var specsPath = Path.Combine(tempDir, "zz_class_specs.json");
        specs.Save(specsPath);
        var noSpecsPath = Path.Combine(tempDir, "no_such_class_specs.json");

        Scenario MakeScenario(int? mortalHealth = null) => new()
        {
            Name = "B3",
            Player = new PlayerSetup { Level = 100, Class = "Zz Bench Class", ClassRank = 10, MaxHealth = mortalHealth ?? 1_000_000, DamagePerSecond = 1000, Invulnerable = mortalHealth == null },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["zzauramap"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup> { new() { Name = "Aura Beast", Cell = "r1", MaxHP = 50_000_000, Level = mortalHealth == null ? 10 : 100 } }
                }
            },
            World = new WorldSetup { SynthesizeDrops = false },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60 }
        };
        SimulationReport Run(string script, string specsFile, int? mortalHealth = null) =>
            runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario(mortalHealth), SeedOverride = 9, ClassSpecsPath = specsFile });

        // 1. The auto attack after an offensive skill.
        string Script(string name, string body)
        {
            var path = Path.Combine(tempDir, name + ".cs");
            File.WriteAllText(path, $$"""
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Map.Join("zzauramap", "r1", "Left");
                    {{body}}
                }
            }
            """);
            return path;
        }
        var off = Run(Script("AaOff", "bot.Combat.Attack(\"Aura Beast\"); bot.Combat.CancelAutoAttack(); bot.Sleep(20000);"), noSpecsPath);
        var on = Run(Script("AaOn", "bot.Combat.Attack(\"Aura Beast\"); bot.Combat.CancelAutoAttack(); bot.Sleep(100); bot.Skills.UseSkill(1); bot.Sleep(20000);"), noSpecsPath);
        var h = 1.0 - Math.Clamp(on.FinalState.Haste, -1.0, 0.5);
        Assert(off.Outcome == SimulationOutcome.Completed && on.Outcome == SimulationOutcome.Completed, $"Both auto attack scripts must complete ({off.StopReason} / {on.StopReason})");
        Assert(off.FinalState.SkillUses[0] == 0, $"A cancelled auto attack must not hit: {string.Join("/", off.FinalState.SkillUses)}");
        Assert(on.FinalState.SkillUses[1] == 1 && on.FinalState.SkillUses[0] >= 20_000 / (2_000 * h) - 1,
            $"An offensive skill must turn the auto attack back on (its {2_000 * h:F0} ms timer): {string.Join("/", on.FinalState.SkillUses)}");
        Assert(on.SynthesizedData.Any(s => s.Key.StartsWith("skilltarget:zz bench class:1", StringComparison.Ordinal)),
            "A skill without a captured target kind must be reported when it decides the auto attack");

        // 2. Auras, stacks, DoT ticks, a passive and rules evaluated on them.
        var rotation = Script("AuraRotation", """
            bot.Skills.LoadAdvanced("1 | 2 A>\"Zz Mark\" 3 TARGET | 3 A<\"Zz Haste\" 0 | 4 H<10%", 250, SkillUseMode.UseIfAvailable);
            bot.Skills.Start();
            bot.Combat.Attack("Aura Beast");
            bot.Sleep(60000);
            bot.Log($"B3 passive={bot.Self.GetAuraStacks("zz passive")} mark={bot.Target.GetAuraStacks("Zz Mark")} burn={bot.Target.HasActiveAura("Zz Burn")}");
            """);
        var a = Run(rotation, specsPath);
        var b = Run(rotation, specsPath);
        var plain = Run(rotation, noSpecsPath);
        var line = a.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.Contains("B3 ")) ?? "";
        var u = a.FinalState.SkillUses;
        Assert(a.Outcome == SimulationOutcome.Completed, $"The aura rotation must complete ({a.Outcome}: {a.StopReason})");
        Assert(line.Contains("passive=1") && line.Contains("mark=3") && line.Contains("burn=True"),
            $"The passive is a permanent self aura; skill 1 stacks Zz Mark to its max of 3 and keeps Zz Burn on the target: {line}");
        Assert(u[4] == 0, $"H<10% never passes at full HP: skill 4 must never fire: {string.Join("/", u)}");
        Assert(u[2] > 0 && u[3] > 0 && u[3] < u[1],
            $"Skill 2 fires once the mark has 3 stacks; skill 3 only while Zz Haste is off: {string.Join("/", u)}");
        Assert(plain.FinalState.SkillUses[2] == 0 && plain.SynthesizedData.Any(s => s.Key == "rule-aura:zz bench class:zz mark"),
            $"Without a spec no aura exists, so the 'mark >= 3' entry never fires and the rule is reported: {string.Join("/", plain.FinalState.SkillUses)}");
        Assert(a.FinalState.AuraTicks >= 60_000 / 2_000 - 2 && a.FinalState.AuraTickDamage > 0 && plain.FinalState.AuraTicks == 0,
            $"Zz Burn must tick every 2 s while skill 1 keeps it on: {a.FinalState.AuraTicks} ticks, {a.FinalState.AuraTickDamage} damage");
        Assert(a.SynthesizedData.Any(s => s.Key == "weapon-unit"), "The DoT's weapon damage basis must be reported until B4");
        Assert(u.SequenceEqual(b.FinalState.SkillUses) && a.FinalState.TotalDamageDealt == b.FinalState.TotalDamageDealt &&
               a.FinalState.AuraTickDamage == b.FinalState.AuraTickDamage,
            "Same scenario and seed must repeat the auras, ticks and skill uses exactly");

        // 3. The player's death resets the fight: full HP, no aura, and the 6 s DoT deals nothing more.
        var death = Run(Script("AuraDeath", """
            bot.Skills.LoadAdvanced("1", 250, SkillUseMode.UseIfAvailable);
            bot.Skills.Start();
            bot.Combat.Attack("Aura Beast");
            bool burned = false, hurt = false, full = true;
            while (bot.Player.Alive) { burned |= bot.Target.HasActiveAura("Zz Burn"); var m = bot.Monsters.CurrentMonsters[0]; hurt |= m.HP < m.MaxHP; bot.Sleep(50); }
            for (int i = 0; i < 160; i++) { var m = bot.Monsters.CurrentMonsters[0]; full &= m.HP == m.MaxHP; bot.Sleep(50); }
            bot.Log($"B3DEATH burned={burned} hurt={hurt} full={full}");
            """), specsPath, mortalHealth: 2_000);
        Assert(death.ScriptLogs.Any(l => l.Text.Contains("B3DEATH burned=True hurt=True full=True")),
            $"A death must reset the monster for good: {death.Outcome} {death.StopReason} {string.Join("; ", death.ScriptLogs.Select(l => l.Text))}");
        Console.WriteLine($"   OK: auto attack after a skill {on.FinalState.SkillUses[0]} hits (cancelled: {off.FinalState.SkillUses[0]}); " +
                          $"rotation uses {string.Join("/", u)} (no spec: {string.Join("/", plain.FinalState.SkillUses)}); " +
                          $"{a.FinalState.AuraTicks} DoT ticks, {a.FinalState.AuraTickDamage:N0} damage; {line}");
    }

    /// <summary>
    /// Farm targets with quests carried over from the real game (diagnostic scenarios keep the character's active quests):
    /// an active quest needing some other item must not hide the item the script hunts (a merge ingredient, Grimgaol's
    /// Champion's Seal), and an uncaptured map item gives what the quest the script accepted last needs, not what an
    /// older scenario quest needs.
    /// </summary>
    private static void TestFarmTargetsWithCarriedOverQuests(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("27. Testing farm targets: carried-over quests do not hide hunted items or steal map items...");
        var gameDataPath = Path.Combine(tempDir, "gamedata_farmtargets.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 2,
          "Maps": { "zzsealmap": { "Name": "zzsealmap", "Cells": { "Enter": ["Spawn"], "r1": ["Left"] },
            "Monsters": { "1": { "MapID": 1, "MonsterID": 990011, "Name": "Seal Beast", "Cell": "r1", "Level": 5, "MaxHP": 300 } } } },
          "Monsters": { "id:990011": { "Key": "id:990011", "ID": 990011, "Name": "Seal Beast", "Level": 5, "MaxHP": 300 } },
          "Quests": {
            "990501": { "ID": 990501, "Name": "Old Errand", "Requirements": [ { "ItemID": 990601, "ItemName": "Distant Relic", "Quantity": 1, "Temp": false } ] },
            "990502": { "ID": 990502, "Name": "Strike the Rock", "Requirements": [ { "ItemID": 990602, "ItemName": "Rock Struck", "Quantity": 1, "Temp": false } ] }
          }
        }
        """);

        var script = Path.Combine(tempDir, "FarmTargetBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class FarmTargetBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzsealmap");
                bot.Drops.Add("Wanted Seal");
                bot.Hunt.ForItem("Seal Beast", "Wanted Seal", 1);
                bot.Quests.EnsureAccept(990502);
                bot.Map.GetMapItem(777);
                bot.Log(bot.Inventory.Contains("Rock Struck") ? "ROCK=yes" : "ROCK=no");
            }
        }
        """);

        var scenario = new Scenario
        {
            Name = "Carried-over quest",
            Player = new PlayerSetup { Username = "Tester", Level = 100, MaxHealth = 10_000, DamagePerSecond = 8_000 },
            Quests = new QuestSetup { Active = new List<int> { 990501 } },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
        };
        var report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, GameDataPath = gameDataPath });

        Assert(report.Outcome == SimulationOutcome.Completed,
            $"The hunt for 'Wanted Seal' must finish although quest 990501 needs another item ({report.Outcome}: {report.StopReason})");
        Assert(report.DropsByItem.GetValueOrDefault("Wanted Seal") >= 1, "'Wanted Seal' must drop (synthesized and flagged)");
        Assert(report.SynthesizedData.Any(s => s.Key.StartsWith("drop:seal beast:") && s.Description.Contains("'Wanted Seal'")),
            "The invented 'Wanted Seal' drop must be flagged");
        var mapItem = report.SynthesizedData.FirstOrDefault(s => s.Key == "mapitem:zzsealmap:777");
        Assert(mapItem != null && mapItem.Description.Contains("'Rock Struck'"),
            $"Map item 777 must be assumed to give the last accepted quest's 'Rock Struck' (got: {mapItem?.Description ?? "no record"})");
        Assert(report.ScriptLogs.Any(l => l.Text.Contains("ROCK=yes")), "The script must own 'Rock Struck' after GetMapItem");
        Console.WriteLine("   OK: Wanted Seal dropped despite the carried-over quest; map item gave Rock Struck");
    }

    /// <summary>
    /// A quest-gated drop known only by quest names (monsterDrops "questGated" with an empty "sReqQuests") is resolved at
    /// load time to every quest with that name, so its rate uses the quest-active kills and it only drops while one of
    /// those quests is active. Duplicate names keep every ID; unknown names are listed, never guessed.
    /// </summary>
    internal static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SkuaSim.slnx")))
                return Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
        throw new FileNotFoundException("SkuaSim.slnx not found above the test binaries.");
    }

    /// <summary>
    /// The Skua diagnostic generator (tools/skua/SkuaSim_Diagnostic.cs), run inside the simulator: the scenario it writes
    /// reproduces the character (stats, items, story slots, dailies via world.getAchievement, reputation, boosts, Forge
    /// unlocks, client options, the script's saved options), never contains the character name or name-like options,
    /// and running it again on its own output gives the same character. Then the bug report is filled from a run.
    /// </summary>
    private static void TestDiagnosticGeneratorAndBugReport(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("26. Testing the diagnostic generator round trip and the bug report...");
        var diagScript = RepoFile("tools", "skua", "SkuaSim_Diagnostic.cs");
        var dir = Path.Combine(tempDir, "diagnostic");
        Directory.CreateDirectory(dir);
        var cfg = Path.Combine(dir, "Reported.cfg");
        File.WriteAllLines(cfg, new[]
        {
            "Options:player1=SecretAlt", "Options:Leader=SecretLeader", "Options:Mode=SecretName", "Options:RoomNumber=1234",
            "Setup:PrivateRoomNumber=5", "Options:Select Dailies Set=All"
        });

        Dictionary<string, System.Text.Json.JsonElement> DiagOptions(string outDir) => new(StringComparer.OrdinalIgnoreCase)
        {
            ["OutputFolder"] = System.Text.Json.JsonSerializer.SerializeToElement(outDir),
            ["ScriptOptionsFile"] = System.Text.Json.JsonSerializer.SerializeToElement(cfg),
            ["ReportedScript"] = System.Text.Json.JsonSerializer.SerializeToElement("Story/Example.cs")
        };
        var source = new Scenario
        {
            Name = "Diagnostic source",
            StartDate = new DateTime(2026, 11, 20, 19, 0, 0, DateTimeKind.Utc),
            Player = new PlayerSetup
            {
                Username = "SecretName", Level = 77, Xp = 1234, Gold = 4321, Coins = 55, IsMember = false, Class = "Rogue",
                ClassRank = 6, ClassPoints = 70_000, InventorySlots = 120, CompleteEquipment = false
            },
            Location = new LocationSetup { Map = "greenguardwest", Cell = "West3", Pad = "Left" },
            Inventory = new()
            {
                new() { Name = "Rogue", Category = "Class", Equipped = true, EnhancementPatternID = 1, EnhancementLevel = 70 },
                new() { Name = "Zz Diag Blade", Category = "Sword", Equipped = true, EnhancementPatternID = 10, EnhancementLevel = 70, ProcID = 1, Meta = "gold:1.30" },
                new() { Name = "Zz Diag Helm", Category = "Helm", Equipped = true, EnhancementPatternID = 1, EnhancementLevel = 70 },
                new() { Name = "Zz Diag Cape", Category = "Cape", Equipped = true, EnhancementPatternID = 1, EnhancementLevel = 70 },
                new() { Name = "Dragon Scale", Quantity = 7, MaxStack = 10 }
            },
            Bank = new() { new() { Name = "Ancient Relic", Quantity = 3 } },
            Quests = new QuestSetup { Active = new() { 2 }, DailiesCompleted = new() { 187, 328 }, SlotProgress = new() { ["32"] = 5 } },
            Factions = new() { new() { Name = "Good", Id = 2, Rank = 5, TotalRep = 25_000 } },
            Boosts = new BoostsSetup { GoldBoost = true },
            Enhancements = new EnhancementsSetup { UnlockedForge = new() { "Forge (Weapon)" } },
            Options = DiagOptions(Path.Combine(dir, "out1")),
            BotOptions = new(StringComparer.OrdinalIgnoreCase)
            {
                ["PrivateRooms"] = System.Text.Json.JsonSerializer.SerializeToElement(false),
                ["ActionDelay"] = System.Text.Json.JsonSerializer.SerializeToElement(900)
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
        };

        Scenario RunDiagnostic(Scenario input, string outDir)
        {
            var report = runner.Run(new SimulationRunOptions { ScriptPath = diagScript, Scenario = input });
            Assert(report.Outcome == SimulationOutcome.Completed, $"The diagnostic must complete ({report.Outcome}: {report.StopReason} {report.ExceptionText})");
            Assert(report.UnimplementedCalls.Count == 0, $"The diagnostic must only use simulated API members, touched: {string.Join(", ", report.UnimplementedCalls.Keys)}");
            var files = Directory.GetFiles(outDir, "diagnostic_*.json");
            Assert(files.Length == 1 && Path.GetFileName(files[0]) == "diagnostic_20261120-190000_Example.json",
                $"Expected one diagnostic named after the virtual capture time and the script, got [{string.Join(", ", files.Select(Path.GetFileName))}]");
            var text = File.ReadAllText(files[0]);
            foreach (var secret in new[] { "SecretName", "SecretAlt", "SecretLeader" })
                Assert(!text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"The diagnostic must never contain '{secret}'");
            var loaded = Scenario.Load(files[0]);
            loaded.SourcePath = files[0];
            return loaded;
        }

        var first = RunDiagnostic(source, Path.Combine(dir, "out1"));
        var p = first.Player;
        Assert(p.Username == "Reporter" && p.Level == 77 && p.Xp == 1234 && p.Gold == 4321 && p.Coins == 55 && !p.IsMember &&
               p.Class == "Rogue" && p.ClassRank == 6 && p.ClassPoints == 70_000 && p.InventorySlots == 120 && !p.CompleteEquipment,
            $"Player fields must be captured (got {System.Text.Json.JsonSerializer.Serialize(p)})");
        Assert(first.Location.Map == "greenguardwest" && first.Location.Cell == "West3" && first.Location.Pad == "Left", "Location must be captured");
        Assert(first.StartDate == source.StartDate, $"startDate must be the capture time, got {first.StartDate:o}");
        Assert(first.Inventory.Any(i => i.Name == "Rogue" && i.Equipped && i.EnhancementLevel == 70 && i.EnhancementPatternID == 1) &&
               first.Inventory.Any(i => i.Name == "Zz Diag Blade" && i.Equipped && i.EnhancementPatternID == 10 && i.ProcID == 1 && i.Meta == "gold:1.30") &&
               first.Inventory.Any(i => i.Name == "Dragon Scale" && i.Quantity == 7) && first.Inventory.Count == 5,
            $"Inventory must be captured as it is, got [{string.Join(", ", first.Inventory.Select(i => i.Name))}]");
        Assert(first.Bank.Count == 1 && first.Bank[0].Name == "Ancient Relic" && first.Bank[0].Quantity == 3, "Bank must be captured");
        Assert(first.Quests.Active.SequenceEqual(new[] { 2 }), "Active quests must be captured");
        // AQW keeps one flag per (field, index): every quest sharing the flag of 187 (id0/9) or 328 (id0/0) reads as done.
        var questFlags = System.Text.Json.JsonDocument.Parse(File.ReadAllText(SkuaInstallation.Detect().QuestDataFile)).RootElement
            .EnumerateArray()
            .Where(q => q.TryGetProperty("Field", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.String && f.GetString()!.Length > 0)
            .ToDictionary(q => q.GetProperty("ID").GetInt32(), q => (q.GetProperty("Field").GetString(), q.GetProperty("Index").GetInt32()));
        var expectedDailies = questFlags.Where(kv => kv.Value == questFlags[187] || kv.Value == questFlags[328]).Select(kv => kv.Key).Order().ToList();
        Assert(first.Quests.DailiesCompleted.SequenceEqual(expectedDailies) && expectedDailies.Contains(187) && expectedDailies.Contains(328),
            $"Dailies done must come from world.getAchievement: expected [{string.Join(",", expectedDailies)}], got [{string.Join(",", first.Quests.DailiesCompleted)}]");
        Assert(first.Quests.SlotProgress.GetValueOrDefault("32") == 5 && first.Quests.SlotProgress.GetValueOrDefault("21") == 27,
            $"Story slots must be captured (32 = 5, Forge unlock slot 21 = 27), got {System.Text.Json.JsonSerializer.Serialize(first.Quests.SlotProgress)}");
        Assert(first.Enhancements.UnlockedForge.SequenceEqual(new[] { "Forge (Weapon)" }) && first.Enhancements.UnlockedAwe.Count == 0,
            $"Forge unlocks must be derived from the slots, got [{string.Join(", ", first.Enhancements.UnlockedForge)}]");
        Assert(first.Factions.Count == 1 && first.Factions[0].Name == "Good" && first.Factions[0].TotalRep == 25_000, "Reputation must be captured");
        Assert(first.Boosts.GoldBoost && !first.Boosts.XpBoost, "Running boosts must be captured (Boosts.IsBoostActive)");
        Assert(first.BotOptions.TryGetValue("PrivateRooms", out var pr) && pr.ValueKind == System.Text.Json.JsonValueKind.False &&
               first.BotOptions.TryGetValue("ActionDelay", out var ad) && ad.GetInt32() == 900 && !first.BotOptions.ContainsKey("CustomName"),
            "Client options must be captured (never CustomName)");
        Assert(first.Options.Count == 3 && first.Options["RoomNumber"].GetString() == "1234" &&
               first.Options["Setup:PrivateRoomNumber"].GetString() == "5" && first.Options["Select Dailies Set"].GetString() == "All",
            $"Script options must be copied without name-like keys or the character name, got {System.Text.Json.JsonSerializer.Serialize(first.Options)}");
        Assert(first.Script == "Story/Example.cs", "The reported script must be named in the scenario");

        // Round trip: the diagnostic of the diagnostic's character is the same character.
        var again = Scenario.Load(first.SourcePath!);
        again.Options = DiagOptions(Path.Combine(dir, "out2"));
        again.Player.Username = "SecretName"; // the same real character (its .cfg holds its own name)
        var second = RunDiagnostic(again, Path.Combine(dir, "out2"));
        string State(Scenario s) => System.Text.Json.JsonSerializer.Serialize(new
        {
            s.Player, s.Location, s.Inventory, s.Bank, s.House, s.TempInventory, s.Quests, s.Factions, s.Boosts, s.Enhancements, s.BotOptions, s.Options
        }, Scenario.JsonOptions);
        Assert(State(first) == State(second), "Running the diagnostic on its own output must give the same character");

        // Bug report from a run of a (buggy) script on the diagnostic's character.
        var buggy = Path.Combine(dir, "BuggyScript.cs");
        File.WriteAllText(buggy, """
        using Skua.Core.Interfaces;

        public class BuggyScript
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Log("Checking the relic");
                if (bot.Bank.Contains("Ancient Relic", 3))
                    throw new System.InvalidOperationException("relic logic is wrong");
            }
        }
        """);
        var bugRun = runner.Run(new SimulationRunOptions { ScriptPath = buggy, Scenario = first });
        Assert(bugRun.Outcome == SimulationOutcome.ScriptException, $"The buggy script must throw on this character, got {bugRun.Outcome}");
        var md = BugReportWriter.ToMarkdown(first, bugRun, first.SourcePath);
        foreach (var expected in new[] { "# Bug report — `Story/Example.cs`", "## What went wrong", "## Character (from the diagnostic)",
                     "| Level / class | 77 / Rogue (rank 6) |", "| Client options changed from Skua's defaults | PrivateRooms=False, ActionDelay=900 |", "**ScriptException**", "relic logic is wrong", "Checking the relic",
                     "## How much to trust this reproduction", "## Regression test (after the fix)", "skuasim run --scenario" })
            Assert(md.Contains(expected, StringComparison.Ordinal), $"The bug report must contain '{expected}'");
        Assert(!md.Contains("SecretName", StringComparison.OrdinalIgnoreCase), "The bug report must not contain the character name");
        Assert(!bugRun.SynthesizedData.Any(s => s.Key.StartsWith("item:zz diag", StringComparison.Ordinal)),
            "Items given in full by a diagnostic (ID, category, max stack) are real data, never reported as invented");

        // AC items take no bank space (CoreBots banks them with no free slot; seen on a real diagnostic: 187 non-AC items
        // in 210 slots next to 4,074 AC items).
        var bankScript = Path.Combine(dir, "BankSlotsBot.cs");
        File.WriteAllText(bankScript, """
        using Skua.Core.Interfaces;

        public class BankSlotsBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Log($"used={bot.Bank.UsedSlots} free={bot.Bank.FreeSlots}");
                bot.Log($"ac={bot.Inventory.ToBank("Zz AC Trinket")} plain={bot.Inventory.ToBank("Zz Plain Rock")}");
            }
        }
        """);
        var bankRun = runner.Run(new SimulationRunOptions
        {
            ScriptPath = bankScript,
            Scenario = new Scenario
            {
                Player = new PlayerSetup { Username = "Tester", BankSlots = 1, CompleteEquipment = false },
                Inventory = new()
                {
                    new() { Name = "Zz AC Trinket", Id = 990401, Category = "Item", MaxStack = 1, Coins = true },
                    new() { Name = "Zz Plain Rock", Id = 990402, Category = "Item", MaxStack = 10 }
                },
                Bank = new()
                {
                    new() { Name = "Zz Banked Rock", Id = 990403, Category = "Item", MaxStack = 10 },
                    new() { Name = "Zz Banked AC", Id = 990404, Category = "Item", MaxStack = 1, Coins = true }
                }
            }
        });
        var bankLogs = string.Join(" | ", bankRun.ScriptLogs.Select(l => l.Text));
        Assert(bankLogs.Contains("used=1 free=0") && bankLogs.Contains("ac=True plain=False"),
            $"AC items must not use bank slots: {bankLogs}");
        Console.WriteLine($"   OK: diagnostic round trip ({first.Inventory.Count} inv / {first.Bank.Count} bank, {first.Quests.SlotProgress.Count} slots, " +
                          $"{first.Quests.DailiesCompleted.Count} dailies, {first.Options.Count} options, 3 private values left out), bug report filled");
    }

    internal const string ClassSampleUser = "SecretSampler";
    internal const int ClassSampleRank10Cp = 302_500; // CP of rank 10: the script keys progress by "class|rank" from the item's CP

    /// <summary>
    /// A level 100 member in battleon with /classhall as the Collector captured it (gamedata.json Maps/classhall: cells,
    /// dummies, MonsterIDs, levels and max HP), and the sampler's options.
    /// </summary>
    internal static Scenario ClassSampleScenario(string progressPath, bool reset, double maxVirtualMinutes, params (string Name, object Value)[] options)
    {
        // "Start over" is done once per 15 minutes now (one reset marker per group): a test that wants a fresh file starts without one.
        if (reset && File.Exists(progressPath))
            File.Delete(progressPath);
        MonsterSetup Dummy(string name, string cell, int id, int count, int maxHp, int level) =>
            new() { Name = name, Cell = cell, Id = id, Count = count, MaxHP = maxHp, Level = level };
        var scenario = new Scenario
        {
            Name = "Class sample test",
            Player = new PlayerSetup
            {
                Username = ClassSampleUser, Level = 100, Gold = 0, IsMember = true, Class = "Mage", ClassRank = 10,
                InventorySlots = 40, BankSlots = 30
            },
            Location = new LocationSetup { Map = "battleon", Cell = "Enter", Pad = "Spawn" },
            Inventory = new() { new() { Name = "Mage", Category = "Class", Quantity = ClassSampleRank10Cp, Equipped = true } },
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["classhall"] = new MapSetup
                {
                    Cells = new() { "Enter", "Wait", "r2", "r3", "r4", "r4c", "r4d", "r4e", "r4f", "r4g", "r4h", "Cut1", "Blank" },
                    Monsters = new()
                    {
                        Dummy("Testing Dummy", "r4", 4494, 1, 100_000_000, 75), Dummy("Boss Dummy", "r4c", 4495, 1, 1_000_000, 50),
                        Dummy("Mob Dummy", "r4d", 5139, 3, 4_000, 30), Dummy("Mob Dummy", "r4e", 5139, 6, 4_000, 30),
                        Dummy("Elite Dummy", "r4f", 4493, 3, 12_500, 55), Dummy("Mini Boss Dummy", "r4g", 4911, 3, 50_000, 65),
                        Dummy("Ultra Dummy", "r4h", 3791, 1, 10_000_000, 100)
                    }
                }
            },
            Options = new(StringComparer.OrdinalIgnoreCase)
            {
                ["MinutesPerPhase"] = System.Text.Json.JsonSerializer.SerializeToElement(1),
                ["ProgressPath"] = System.Text.Json.JsonSerializer.SerializeToElement(progressPath),
                ["ResetProgress"] = System.Text.Json.JsonSerializer.SerializeToElement(reset),
                ["AutoEnhance"] = System.Text.Json.JsonSerializer.SerializeToElement(false), // on by default in the script; test 50 turns it on
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = maxVirtualMinutes, StallRealSeconds = 30 }
        };
        // The old /classhall flow (version 3) is no longer offered as options: its settings go to the script through the
        // environment variable only the tests set. These tests cover that flow unless they say otherwise.
        var legacy = new System.Text.Json.Nodes.JsonObject { ["LegacyDummyFlow"] = true, ["WeaponPass"] = true };
        var legacyNames = new HashSet<string> { "LegacyDummyFlow", "MainPhase", "UltraPhase", "FarmPhase", "MiniBossPhase", "WeaponPass", "WeaponPassMaxWeapons", "WeaponPassWeapons", "BossPhase", "MobPhase", "ElitePhase" };
        foreach (var (name, value) in options)
        {
            if (legacyNames.Contains(name))
                legacy[name] = System.Text.Json.JsonSerializer.SerializeToNode(value);
            else
                scenario.Options[name] = System.Text.Json.JsonSerializer.SerializeToElement(value);
        }
        Environment.SetEnvironmentVariable("SKUASIM_CLASSSAMPLE_LEGACY", legacy.ToJsonString());
        return scenario;
    }

    internal static System.Text.Json.JsonElement ClassSampleProgress(string path)
    {
        var text = File.ReadAllText(path);
        Assert(!text.Contains(ClassSampleUser, StringComparison.OrdinalIgnoreCase), "The progress file must never contain the account/character name");
        return System.Text.Json.JsonDocument.Parse(text).RootElement;
    }

    internal static string LogText(SimulationReport r) => string.Join("\n", r.ScriptLogs.Select(l => l.Text));

    private static void TestClassSampleScript(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("29. Testing the class sample tool script (tools/skua/SkuaSim_ClassSample.cs)...");
        var dir = Path.Combine(tempDir, "class_sample");
        Directory.CreateDirectory(dir);
        using var local = new LocalAppDataScope(Path.Combine(dir, "local")); // the script's account key
        // The script itself, plus a probe: "Rest packets" is on before the run and logged after the sampler's stop handler.
        var source = File.ReadAllText(RepoFile("tools", "skua", "SkuaSim_ClassSample.cs"));
        const string readsOption = "var restPackets = Bot.Options.RestPackets;", subscribes = "Bot.Events.ScriptStopping += RestoreRestPackets;";
        Assert(source.Contains(readsOption) && source.Contains(subscribes), "The probe's anchor lines must exist in the script");
        // Every map of the script's target table must be a Collector bench map, or its fights never reach the bench rooms.
        var tableMaps = System.Text.RegularExpressions.Regex.Matches(source, "new\\(\"[a-z0-9]+-[a-z0-9]+\", \"([a-z0-9]+)\"")
            .Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert(tableMaps.Count >= 2, $"The target table must be found in the script (found {tableMaps.Count} maps)");
        foreach (var m in tableMaps)
            Assert(SkuaSim.Collector.Models.CapturedBenchRoom.BenchMaps.Contains(m), $"Target map {m} is missing from CapturedBenchRoom.BenchMaps");
        Console.WriteLine($"   OK: TARGET MAPS {string.Join(",", tableMaps)} all in BenchMaps");
        var script = Path.Combine(dir, "ClassSampleProbe.cs");
        File.WriteAllText(script, source.Replace(readsOption, "Bot.Options.RestPackets = true; " + readsOption)
            .Replace(subscribes, subscribes + " Bot.Events.ScriptStopping += _ => { Bot.Log($\"PROBE rest={Bot.Options.RestPackets}\"); return true; };"));

        // Every run reads one copy of the live gamedata.json, so a Collector flush during the test cannot change the
        // combat data between the runs that are compared.
        var liveData = runner.FindDefaultGameDataPath();
        string? pinnedData = null;
        if (liveData != null && File.Exists(liveData))
        {
            pinnedData = Path.Combine(dir, "gamedata.json");
            File.Copy(liveData, pinnedData);
        }
        var trace = Path.Combine(dir, "trace.jsonl");
        SimulationReport Run(Scenario s, string? tracePath = null) =>
            runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = s, GameDataPath = pinnedData, TraceOutputPath = tracePath });
        // ArchMage is the class with a Farm mode in Skua's AdvancedSkills.json; Mage and Warrior have only Base.
        Scenario Make(string progressPath, bool reset, double maxVirtualMinutes)
        {
            var s = ClassSampleScenario(progressPath, reset, maxVirtualMinutes, ("BossPhase", true), ("MobPhase", true), ("ElitePhase", true), ("WeaponPass", false));
            s.Inventory.Add(new() { Name = "ArchMage", Category = "Class", Quantity = ClassSampleRank10Cp });
            s.Bank = new() { new() { Name = "Warrior", Category = "Class", Quantity = ClassSampleRank10Cp } };
            return s;
        }
        System.Text.Json.JsonElement Entries(string path) => ClassSampleProgress(path).GetProperty("entries");
        var cells = new Dictionary<string, (string Cell, string Mode)>
        {
            ["main"] = ("r4", "Base"), ["ultra"] = ("r4h", "Base"), ["boss"] = ("r4c", "Base"), ["farm6"] = ("r4e", "Farm"),
            ["farm3"] = ("r4d", "Farm"), ["elite3"] = ("r4f", "Farm"), ["miniboss3"] = ("r4g", "Farm")
        };

        // 1. Three classes (worn, inventory, bank): every phase, in one private room (nobody else comes in).
        var progress = Path.Combine(dir, "progress_a.json");
        var first = Run(Make(progress, reset: true, maxVirtualMinutes: 120), trace);
        Assert(first.Outcome == SimulationOutcome.Completed, $"The class sample must complete ({first.Outcome}: {first.StopReason} {first.ExceptionText})");
        var logs = LogText(first);
        Assert(logs.Contains("[ClassSample] 3 classes found, 3 to do; 1 min per phase, about ") && logs.Contains(" min per class, about ") && logs.Contains(" h) for this client alone."),
            $"The script must find the 3 classes (inventory + bank) and say how long it takes:\n{logs}");
        Assert(logs.Contains("[ClassSample] All classes sampled."), "The script must reach its end");
        Assert(logs.Contains("PROBE rest=True"), $"The user's Rest packets option must be back after the run:\n{logs}");
        var entries = Entries(progress);
        Assert(entries.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(new[] { "ArchMage|10", "Mage|10", "Warrior|10" }),
            $"Expected one entry per class|rank, got [{string.Join(", ", entries.EnumerateObject().Select(p => p.Name))}]");
        foreach (var e in entries.EnumerateObject())
        {
            var v = e.Value;
            Assert(v.GetProperty("status").GetString() == "done" && v.GetProperty("reason").ValueKind == System.Text.Json.JsonValueKind.Null &&
                   v.GetProperty("rank").GetInt32() == 10 && v.GetProperty("class").GetString() == e.Name.Split('|')[0] && v.GetProperty("scriptVersion").GetString() == "4",
                $"{e.Name}: the entry's fields: {v}");
            Assert(v.GetProperty("rotationSource").GetString() is "UserAdvancedSkills" or "AdvancedSkills" or "none",
                $"{e.Name}: rotationSource must be one of the three documented values");
            var phases = v.GetProperty("phases");
            Assert(phases.EnumerateObject().Select(p => p.Name).SequenceEqual(cells.Keys.Append("regen")),
                $"{e.Name}: every enabled phase, in order: {string.Join(", ", phases.EnumerateObject().Select(p => p.Name))}");
            foreach (var (key, (cell, mode)) in cells)
            {
                var p = phases.GetProperty(key);
                var fullTime = p.GetProperty("seconds").GetInt32() == 60 && p.GetProperty("reason").ValueKind == System.Text.Json.JsonValueKind.Null;
                var died = p.GetProperty("deaths").GetInt32() >= 3 && p.GetProperty("reason").GetString()?.StartsWith("time cap reached after", StringComparison.Ordinal) == true;
                Assert(p.GetProperty("status").GetString() == "done" && (fullTime || died) && p.GetProperty("wallSeconds").GetInt32() <= 60 + 120 + 15,
                    $"{e.Name} {key}: done after the phase length, or after its time cap when the class keeps dying: {p}");
                var used = mode == "Farm" && e.Name.StartsWith("ArchMage", StringComparison.Ordinal) ? "Farm" : "Base";
                Assert(p.GetProperty("cell").GetString() == cell && p.GetProperty("modeRequested").GetString() == mode && p.GetProperty("modeUsed").GetString() == used,
                    $"{e.Name} {key}: cell {cell}, asked {mode}, used {used}: {p}");
                Assert(p.GetProperty("startUtc").GetString()!.StartsWith("2026-01-01T", StringComparison.Ordinal) &&
                       string.CompareOrdinal(p.GetProperty("startUtc").GetString(), p.GetProperty("endUtc").GetString()) < 0,
                    $"{e.Name} {key}: start/end must be the virtual scenario time, start before end");
            }
            Assert(phases.GetProperty("main").GetProperty("seconds").GetInt32() == 60, $"{e.Name}: the Testing Dummy phase lasts its full time");
            var regen = phases.GetProperty("regen");
            var steps = regen.GetProperty("steps");
            Assert(regen.GetProperty("status").GetString() == "done" &&
                   steps.EnumerateObject().Select(s => s.Name).SequenceEqual(new[] { "autoOnly", "combatNoAttack", "idle", "manualRest", "restPackets" }),
                $"{e.Name}: the five regeneration steps in order: {regen}");
            foreach (var step in steps.EnumerateObject())
            {
                var end = step.Value.GetProperty("end").GetString();
                Assert(end == "time" && step.Value.GetProperty("seconds").GetInt32() == 12 ||
                       end == "full" && step.Name is "idle" or "manualRest" or "restPackets" &&
                       step.Value.GetProperty("hpEnd").GetInt32() == step.Value.GetProperty("hpMax").GetInt32(),
                    $"{e.Name} {step.Name}: a fifth of the phase, or until HP and mana are full: {step.Value}");
                Assert(step.Value.GetProperty("hpBelowMax").GetBoolean() == step.Value.GetProperty("hpStart").GetInt32() < step.Value.GetProperty("hpMax").GetInt32(),
                    $"{e.Name} {step.Name}: says whether HP started below its maximum");
            }
            // Cancelling the target does not end the fight: the dummy keeps hitting, so the whole step passes in combat without
            // a new attack (real runs of 2026-12-12: 36 s and 0 attacks).
            var noAttack = steps.GetProperty("combatNoAttack");
            Assert(noAttack.GetProperty("end").GetString() == "time" && noAttack.GetProperty("attacks").GetInt32() == 0,
                $"{e.Name}: in combat for the whole step without attacking again: {noAttack}");
            // ArchMage heals itself in the simulator, so its HP cannot be kept down: its phase still ends normally.
            Assert((e.Name != "Mage|10" || steps.GetProperty("idle").GetProperty("hpBelowMax").GetBoolean()) &&
                   steps.GetProperty("manualRest").GetProperty("restRequests").GetInt32() >= 1,
                $"{e.Name}: HP is really below its maximum when its return is measured: {steps}");
        }
        // The mode the progress file reports is the one Skua's loader (here the simulator's) really started.
        var rotations = File.ReadLines(trace).Where(l => l.Contains("rotation loaded", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert(rotations.Any(l => l.Contains("ArchMage") && l.Contains("Farm")), $"ArchMage's Farm rotation must really run: {string.Join("\n", rotations.Distinct().Take(8))}");
        var rooms = System.Text.RegularExpressions.Regex.Matches(logs, @"\[ClassSample\] Joined classhall-(\d+)\.")
            .Select(m => m.Groups[1].Value).ToList();
        Assert(rooms.Count == 1 && int.Parse(rooms[0]) is >= 100000 and < 1000000,
            $"One private /classhall room is enough while nobody joins it, got [{string.Join(", ", rooms)}]");
        Assert(first.EndScenario!.Inventory.Single(i => i.Equipped && i.Category == "Class").Name == "Mage", "The class worn before the run is back on");
        var firstJson = File.ReadAllText(progress);

        var rootNames = ClassSampleProgress(progress).EnumerateObject().Select(p => p.Name).ToList();
        Assert(!rootNames.Contains("clients"), $"A client that ended has no claim left in the file: {string.Join(", ", rootNames)}");

        // 2. Resume: a second run without ResetProgress samples nothing again and leaves the file as it was.
        var resumed = Run(Make(progress, reset: false, maxVirtualMinutes: 60));
        Assert(resumed.Outcome == SimulationOutcome.Completed, $"The resumed run must complete ({resumed.Outcome}: {resumed.StopReason} {resumed.ExceptionText})");
        var resumedLogs = LogText(resumed);
        // The script checks "class|rank" from the item's CP before joining a room. A class item's quantity is its CP (test 30).
        Assert(resumedLogs.Contains("3 classes found, 0 to do") && !resumedLogs.Contains("Joined classhall-"), $"Nothing is left to do:\n{resumedLogs}");
        Assert(System.Text.RegularExpressions.Regex.Matches(resumedLogs, @"\(rank 10\) already done, skipped\.").Count == 3,
            "Every class must be reported as already done");
        Assert(File.ReadAllText(progress) == firstJson, "A resumed run with nothing to do must not rewrite the progress");

        // 3. Determinism: the same scenario and seed write the same progress JSON (start/end are virtual time).
        var progressB = Path.Combine(dir, "progress_b.json");
        var again = Run(Make(progressB, reset: true, maxVirtualMinutes: 120));
        Assert(again.Outcome == SimulationOutcome.Completed, $"The repeated run must complete ({again.Outcome})");
        Assert(File.ReadAllText(progressB) == firstJson, "Two runs with the same seed must write the same progress JSON");
        // The rooms come from the script's "private readonly Random _rng = new()" field: the clock is bound before the
        // script class is created, so that field is seeded from the run seed too.
        Assert(System.Text.RegularExpressions.Regex.Matches(LogText(again), @"Joined classhall-(\d+)\.").Select(m => m.Groups[1].Value).SequenceEqual(rooms),
            "Two runs with the same seed must pick the same private rooms");

        // Minimal regression for that: a Random created by a field initializer repeats with the seed and follows it.
        var fieldRandomScript = Path.Combine(dir, "FieldRandomBot.cs");
        File.WriteAllText(fieldRandomScript, """
        using System;
        using Skua.Core.Interfaces;

        public class FieldRandomBot
        {
            private readonly Random _r = new();

            public void ScriptMain(IScriptInterface bot)
            {
                bot.Log($"field={_r.Next()} local={new Random().Next()}");
            }
        }
        """);
        string FieldRandom(int seed) => string.Join(" | ", runner.Run(new SimulationRunOptions
        {
            ScriptPath = fieldRandomScript, Scenario = new Scenario { Player = new PlayerSetup { Username = "Tester" } }, SeedOverride = seed
        }).ScriptLogs.Select(l => l.Text).Where(t => t.StartsWith("field=", StringComparison.Ordinal)));
        var fieldA = FieldRandom(7);
        Assert(fieldA.StartsWith("field=", StringComparison.Ordinal) && fieldA == FieldRandom(7),
            $"A field-initializer Random must give the same values in two runs with the same seed ('{fieldA}')");
        Assert(fieldA != FieldRandom(8), "A field-initializer Random must be seeded from the run seed");

        // 4. Edge cases: a member-only class on a free account, and a banked class with a full inventory.
        var edges = ClassSampleScenario(Path.Combine(dir, "progress_edges.json"), true, 60,
            ("UltraPhase", false), ("FarmPhase", false), ("MiniBossPhase", false), ("RegenPhase", false), ("WeaponPass", false));
        edges.Bank = new() { new() { Name = "Warrior", Category = "Class", Quantity = ClassSampleRank10Cp } };
        edges.Player.IsMember = false;
        edges.Player.CompleteEquipment = false;
        edges.Player.InventorySlots = 3; // exactly the three items below: no free slot for the banked Warrior
        edges.Inventory = new()
        {
            new() { Name = "Mage", Category = "Class", Quantity = ClassSampleRank10Cp, Equipped = true },
            // Test-only names: the script only reads the member flag (bUpg) before skipping; the blade keeps SkuaSim
            // from adding its own weapon, so the slot count is exact.
            new() { Name = "Zz Member Class", Category = "Class", Quantity = ClassSampleRank10Cp, Member = true },
            new() { Name = "Zz Sample Blade", Category = "Sword", Equipped = true }
        };
        var edgeRun = Run(edges);
        Assert(edgeRun.Outcome == SimulationOutcome.Completed, $"The edge-case run must complete ({edgeRun.Outcome}: {edgeRun.StopReason} {edgeRun.ExceptionText})");
        var edgeLogs = LogText(edgeRun);
        var edgeEntries = Entries(edges.Options["ProgressPath"].GetString()!);
        // Why a class was skipped is only true for this account, so it is kept apart from the entries all accounts share.
        var account = ClassSampleProgress(edges.Options["ProgressPath"].GetString()!).GetProperty("accounts").EnumerateObject().Single().Value;
        // Skipped classes are keyed by the rank read from the item's CP (never equipped), so match on the class name.
        string Skipped(string cls) => account.GetProperty("skipped").EnumerateObject()
            .Single(e => e.Name.StartsWith(cls + "|", StringComparison.Ordinal)).Value.GetProperty("reason").GetString()!;
        System.Text.Json.JsonElement Entry(string cls) => edgeEntries.EnumerateObject().Single(e => e.Name.StartsWith(cls + "|", StringComparison.Ordinal)).Value;
        Assert(edgeEntries.EnumerateObject().Count() == 1, $"Only the sampled class has an entry:\n{edgeLogs}");
        Assert(Skipped("Zz Member Class") == "member-only class, not a member", $"A member-only class on a free account must be skipped:\n{edgeLogs}");
        Assert(Skipped("Warrior").StartsWith("inventory full", StringComparison.Ordinal),
            $"A banked class with a full inventory must be skipped with 'inventory full...':\n{edgeLogs}");
        Assert(Entry("Mage").GetProperty("status").GetString() == "done" &&
               Entry("Mage").GetProperty("phases").EnumerateObject().Select(p => p.Name).SequenceEqual(new[] { "main" }),
            $"The worn class still runs on a free account with a full inventory, with only the phases that are on:\n{edgeLogs}");
        Assert(edgeRun.EndScenario?.Bank.Any(i => i.Name == "Warrior") ?? true, "A skipped banked class must stay in the bank");

        // 5. Stop in the middle of a phase (virtual-minute limit): the phases before it stay done, the stopped one is
        // saved as partial and the next run only adds the time it still misses.
        var stopPath = Path.Combine(dir, "progress_stop.json");
        Scenario Short(bool reset, double max) => ClassSampleScenario(stopPath, reset, max, ("UltraPhase", false), ("WeaponPass", false));
        var stopped = Run(Short(true, 1.7));
        Assert(stopped.Outcome == SimulationOutcome.LimitReached, $"The stopped run must end at the virtual limit, got {stopped.Outcome}: {stopped.StopReason}");
        Assert(File.Exists(stopPath), $"A stop in the middle of a class must still save it:\n{LogText(stopped)}");
        Assert(LogText(stopped).Contains("PROBE rest=True"), "The user's Rest packets option must be back after a stop too");
        var stopEntry = Entries(stopPath).GetProperty("Mage|10");
        var stopPhases = stopEntry.GetProperty("phases");
        Assert(stopEntry.GetProperty("status").GetString() == "partial" &&
               stopPhases.EnumerateObject().Select(p => $"{p.Name}:{p.Value.GetProperty("status").GetString()}").SequenceEqual(new[] { "main:done", "farm6:partial" }) &&
               stopPhases.GetProperty("farm6").GetProperty("reason").GetString() == "script stopped",
            $"The finished phase is done and the stopped one partial, got {stopEntry}");
        var partialSeconds = stopPhases.GetProperty("farm6").GetProperty("seconds").GetInt32();
        Assert(partialSeconds is > 0 and < 60, $"A partial phase has less than its full time, got {partialSeconds}");
        var mainBefore = stopPhases.GetProperty("main").ToString();
        var afterStop = Run(Short(false, 60));
        Assert(afterStop.Outcome == SimulationOutcome.Completed, $"The run after a stop must complete ({afterStop.Outcome})");
        Assert(LogText(afterStop).Contains($"6 targets, {60 - partialSeconds} s,") && !LogText(afterStop).Contains(": 1 target,"),
            $"The next run only adds the missing time of the stopped phase:\n{LogText(afterStop)}");
        var after = Entries(stopPath).GetProperty("Mage|10");
        Assert(after.GetProperty("status").GetString() == "done" && after.GetProperty("phases").GetProperty("main").ToString() == mainBefore &&
               after.GetProperty("phases").GetProperty("farm6").GetProperty("seconds").GetInt32() == 60 &&
               after.GetProperty("phases").GetProperty("regen").GetProperty("status").GetString() == "done",
            $"The class is complete after the second run: {after}");

        // 6. A stop inside the regeneration phase's last step, while the script has "Rest packets" switched on.
        var regenPath = Path.Combine(dir, "progress_regen_stop.json");
        Scenario RegenOnly(double max) => ClassSampleScenario(regenPath, true, max,
            ("MainPhase", false), ("UltraPhase", false), ("FarmPhase", false), ("MiniBossPhase", false), ("WeaponPass", false));
        var regenRun = Run(RegenOnly(60));
        var regenEnd = DateTime.Parse(Entries(regenPath).GetProperty("Mage|10").GetProperty("phases").GetProperty("regen").GetProperty("endUtc").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var regenStop = Run(RegenOnly((regenEnd - regenRun.StartUtc).TotalMinutes - 3.0 / 60));
        var regenEntry = Entries(regenPath).GetProperty("Mage|10").GetProperty("phases").GetProperty("regen");
        Assert(regenRun.Outcome == SimulationOutcome.Completed && regenStop.Outcome == SimulationOutcome.LimitReached &&
               regenEntry.GetProperty("status").GetString() == "partial" && regenEntry.GetProperty("reason").GetString() == "script stopped" &&
               regenEntry.GetProperty("steps").GetProperty("restPackets").GetProperty("end").GetString() == "stopped" &&
               LogText(regenStop).Contains("PROBE rest=True"),
            $"A stop in the last step keeps the phase partial and puts the option back: {regenEntry}\n{LogText(regenStop)}");

        Console.WriteLine($"   OK: 3 classes, 8 phases each, in room {rooms[0]} (ArchMage with its Farm rotation, the others with Base), resume skipped all, " +
                          $"member-only and full-inventory skipped, stopped phase continued from {partialSeconds} s, Rest packets restored, deterministic, free of the name");
    }

    private static void TestQuestGateNamesResolved(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("25. Testing quest-gated drop names resolved to quest IDs...");
        var dir = Path.Combine(tempDir, "gate_names");
        Directory.CreateDirectory(dir);
        var gameDataPath = Path.Combine(dir, "gamedata.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 4,
          "Maps": { "zzgatenames": { "Name": "zzgatenames", "Cells": { "Enter": ["Spawn"], "r1": ["Left"] },
            "Monsters": { "1": { "MapID": 1, "MonsterID": 990301, "Name": "Name Beast", "Cell": "r1", "Level": 5, "MaxHP": 300 } } } },
          "Monsters": { "id:990301": { "Key": "id:990301", "ID": 990301, "Name": "Name Beast", "Level": 5, "MaxHP": 300, "CreditedKills": 100,
            "CreditedKillsByActiveQuestSet": { "": 50, "990311": 30, "990312": 20 },
            "Drops": { "990321": { "ItemID": 990321, "ItemName": "Named Gate Horn", "IsOfficialDrop": true, "QuestGated": true,
                                   "QuestGatedNames": ["Zz Twin Quest", "Zz Lost Quest"],
                                   "CreditedDropEvents": 50, "CreditedTrackedDropEvents": 50 } } } }
        }
        """);
        var questDataPath = Path.Combine(dir, "QuestData.json");
        File.WriteAllText(questDataPath, """
        [ { "ID": 990311, "Name": "Zz Twin Quest", "Requirements": [], "Rewards": [], "AcceptRequirements": [] },
          { "ID": 990312, "Name": "Zz Twin Quest", "Requirements": [], "Rewards": [], "AcceptRequirements": [] },
          { "ID": 990313, "Name": "Zz Other Quest", "Requirements": [], "Rewards": [], "AcceptRequirements": [] } ]
        """);

        var catalog = GameDataCatalog.Load(gameDataPath, questDataPath);
        var drop = catalog.Captured.Monsters["id:990301"].Drops[990321];
        Assert(drop.RequiredQuestIds.SetEquals(new[] { 990311, 990312 }),
            $"Both quests named 'Zz Twin Quest' must be kept, got [{string.Join(",", drop.RequiredQuestIds.Order())}]");
        Assert(drop.CreditedEligibleKills == 50 && drop.CreditedRateBasis == "quest_active_kills" && drop.EstimatedDropChance == 1.0,
            $"The rate must use the 50 quest-active kills (got {drop.CreditedEligibleKills}, {drop.CreditedRateBasis}, {drop.EstimatedDropChance})");
        Assert(catalog.QuestGateNames.ResolvedDrops == 1 && catalog.QuestGateNames.UnresolvedNames.SequenceEqual(new[] { "Zz Lost Quest" }),
            $"Expected 1 resolved drop and 'Zz Lost Quest' unresolved, got {catalog.QuestGateNames}");
        var onDisk = SkuaSim.Collector.Storage.GameDatabaseStore.ReadSharedFile(gameDataPath);
        Assert(onDisk.Monsters["id:990301"].Drops[990321].RequiredQuestIds.Count == 0, "gamedata.json itself must never change");

        var script = Path.Combine(tempDir, "GateNamesBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class GateNamesBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzgatenames");
                for (var i = 0; i < 4; i++)
                {
                    bot.Hunt.Monster("Name Beast");
                    bot.Sleep(13_000);
                }
            }
        }
        """);
        Scenario MakeScenario(List<int> active) => new()
        {
            Name = "Gate names",
            Player = new PlayerSetup { Username = "Tester", Level = 100, MaxHealth = 10_000, DamagePerSecond = 8_000 },
            Quests = new QuestSetup { Active = active },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
        };
        var inactive = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario(new() { 990313 }), GameDataPath = gameDataPath, QuestDataPath = questDataPath });
        var active = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario(new() { 990312 }), GameDataPath = gameDataPath, QuestDataPath = questDataPath });
        Assert(inactive.Outcome == SimulationOutcome.Completed && active.Outcome == SimulationOutcome.Completed,
            $"Both runs must complete ({inactive.Outcome}: {inactive.StopReason}; {active.Outcome}: {active.StopReason})");
        Assert(inactive.DropsByItem.GetValueOrDefault("Named Gate Horn") == 0,
            $"Without one of its quests active the drop must not drop (got {inactive.DropsByItem.GetValueOrDefault("Named Gate Horn")})");
        Assert(active.DropsByItem.GetValueOrDefault("Named Gate Horn") >= 4,
            $"With the second 'Zz Twin Quest' active the measured 100 % rate must apply (got {active.DropsByItem.GetValueOrDefault("Named Gate Horn")})");
        Console.WriteLine($"   OK: names -> [990311, 990312], unresolved 'Zz Lost Quest', inactive=0 / active={active.DropsByItem["Named Gate Horn"]}");
    }

    /// <summary>
    /// Frozen data snapshots: "skuasim snapshot create" copies what a run reads; a run with the snapshot gives the same
    /// result as the live data it was made from and keeps giving it after the live file changes; snapshots are never
    /// overwritten, a changed file is reported, and a missing snapshot fails the run instead of using live data.
    /// </summary>
    private static void TestFrozenDataSnapshots(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("23. Testing frozen data snapshots (create, run, live drift, tamper warning, missing snapshot)...");
        var liveDir = Path.Combine(tempDir, "snapshot_live");
        Directory.CreateDirectory(liveDir);
        var gameDataPath = Path.Combine(liveDir, "gamedata.json");
        string GameData(int pelts) => $$"""
        {
          "SchemaVersion": 4,
          "Maps": { "zzsnapmap": { "Name": "zzsnapmap", "Cells": { "Enter": ["Spawn"], "r1": ["Left"] },
            "Monsters": { "1": { "MapID": 1, "MonsterID": 990201, "Name": "Snap Beast", "Cell": "r1", "Level": 5, "MaxHP": 300 } } } },
          "Monsters": { "id:990201": { "Key": "id:990201", "ID": 990201, "Name": "Snap Beast", "Level": 5, "MaxHP": 300, "CreditedKills": 100,
            "Drops": { "990202": { "ItemID": 990202, "ItemName": "Snap Pelt", "CreditedDropEvents": {{pelts}} } } } }
        }
        """;
        File.WriteAllText(gameDataPath, GameData(50));

        var script = Path.Combine(tempDir, "SnapshotBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class SnapshotBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzsnapmap");
                for (var i = 0; i < 20; i++)
                {
                    bot.Hunt.Monster("Snap Beast");
                    bot.Sleep(13_000);
                }
            }
        }
        """);
        var scenario = new Scenario
        {
            Name = "Snapshot",
            Player = new PlayerSetup { Username = "Tester", Level = 100, MaxHealth = 10_000, DamagePerSecond = 8_000 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
        };
        var noQuests = Path.Combine(liveDir, "no_QuestData.json");
        SimulationReport Run(string? snapshot) => runner.Run(new SimulationRunOptions
        {
            ScriptPath = script, Scenario = scenario, SeedOverride = 5, GameDataPath = gameDataPath, QuestDataPath = noQuests, DataSnapshot = snapshot
        });

        var root = DataSnapshot.FolderFor(gameDataPath);
        var snap = DataSnapshot.Create("t1", gameDataPath, null, null, root, new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc), "test");
        Assert(snap.Directory == Path.Combine(liveDir, "snapshots", "t1") && File.Exists(snap.GameDataPath) &&
               File.Exists(Path.Combine(snap.Directory, DataSnapshot.ManifestFileName)), "The snapshot folder must hold gamedata.json and snapshot.json");
        Assert(snap.Manifest.Monsters == 1 && snap.Manifest.CreditedKills == 100 && snap.Manifest.Files.Count == 1 && snap.Verify().Count == 0,
            $"Manifest must describe the frozen data (monsters={snap.Manifest.Monsters}, files={snap.Manifest.Files.Count}, problems={snap.Verify().Count})");
        Assert(DataSnapshot.ResolveDirectory("t1", root) == snap.Directory && DataSnapshot.ResolveDirectory("nope", root) == null,
            "A snapshot must resolve by name under the snapshots folder");

        // The AQW Wiki class catalog and class specs are frozen with the data (Phase 1 stage 0); absent files are skipped.
        var classesPath = Path.Combine(liveDir, AqwClassCatalog.DefaultFileName);
        File.WriteAllText(classesPath, "{\"classes\":[]}");
        var snapClasses = DataSnapshot.Create("t1-classes", gameDataPath, null, null, root, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc), null, null, null,
            [classesPath, Path.Combine(liveDir, ClassSpecsFile.DefaultFileName)]);
        File.WriteAllText(classesPath, "{\"classes\":[{}]}");
        Assert(File.ReadAllText(snapClasses.ClassCatalogPath) == "{\"classes\":[]}" && !File.Exists(snapClasses.ClassSpecsPath) &&
               snapClasses.Manifest.Files.Any(f => f.Name == AqwClassCatalog.DefaultFileName) && snapClasses.Verify().Count == 0,
            "The snapshot must freeze the class catalog (and skip a missing specs file)");
        File.Delete(classesPath);

        var live = Run(null);
        var frozen = Run(snap.Directory);
        Assert(live.Outcome == SimulationOutcome.Completed && frozen.Outcome == SimulationOutcome.Completed,
            $"Both runs must complete ({live.Outcome}: {live.StopReason}; {frozen.Outcome}: {frozen.StopReason})");
        var livePelts = live.DropsByItem.GetValueOrDefault("Snap Pelt");
        Assert(livePelts > 0 && frozen.DropsByItem.GetValueOrDefault("Snap Pelt") == livePelts && frozen.Kills == live.Kills,
            $"The snapshot must give the same run as the live data it froze (live {live.Kills} kills/{livePelts} pelts, snapshot {frozen.Kills}/{frozen.DropsByItem.GetValueOrDefault("Snap Pelt")})");
        Assert(frozen.DataInfo?.StartsWith("snapshot t1 (") == true && live.DataInfo?.StartsWith("live ") == true &&
               frozen.ToMarkdown().Contains("**Game Data:** `snapshot t1"), $"The report must name the data used (got '{frozen.DataInfo}' / '{live.DataInfo}')");

        // The collector keeps writing: the live rate changes, the snapshot run does not.
        File.WriteAllText(gameDataPath, GameData(100));
        var liveAfter = Run(null);
        var frozenAfter = Run(snap.Directory);
        Assert(liveAfter.DropsByItem.GetValueOrDefault("Snap Pelt") > livePelts,
            $"The changed live data (100 % rate) must change the live run (got {liveAfter.DropsByItem.GetValueOrDefault("Snap Pelt")} vs {livePelts})");
        Assert(frozenAfter.DropsByItem.GetValueOrDefault("Snap Pelt") == livePelts && frozenAfter.Warnings.Count == frozen.Warnings.Count,
            "The snapshot run must not change when the live data changes");

        // The scenario can name the snapshot too.
        var viaScenario = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script, SeedOverride = 5, GameDataPath = gameDataPath, QuestDataPath = noQuests,
            Scenario = new Scenario { Name = scenario.Name, Player = scenario.Player, Limits = scenario.Limits, DataSnapshot = snap.Directory }
        });
        Assert(viaScenario.DropsByItem.GetValueOrDefault("Snap Pelt") == livePelts && viaScenario.DataInfo?.StartsWith("snapshot t1") == true,
            "\"dataSnapshot\" in the scenario must select the snapshot");

        var overwriteRefused = false;
        try { DataSnapshot.Create("t1", gameDataPath, null, null, root, DateTime.UtcNow); }
        catch (IOException) { overwriteRefused = true; }
        Assert(overwriteRefused, "An existing snapshot must never be overwritten");
        Assert(!DataSnapshot.IsValidName("..\\x") && !DataSnapshot.IsValidName("a/b") && DataSnapshot.IsValidName("2026-11-24"),
            "Snapshot names must not be paths");

        File.AppendAllText(snap.GameDataPath, " ");
        var tampered = Run(snap.Directory);
        Assert(tampered.Warnings.Any(w => w.Text.Contains("gamedata.json was changed after the snapshot was made")),
            "A snapshot file changed after creation must be reported");

        var missing = Run(Path.Combine(liveDir, "snapshots", "does-not-exist"));
        Assert(missing.Outcome == SimulationOutcome.ScriptException && missing.StopReason?.Contains("not found") == true && missing.Kills == 0,
            $"A missing snapshot must fail the run, never fall back to live data (got {missing.Outcome}: {missing.StopReason})");
        Console.WriteLine($"   OK: live = snapshot ({live.Kills} kills, {livePelts} pelts); live drift {liveAfter.DropsByItem.GetValueOrDefault("Snap Pelt")} pelts, snapshot unchanged; tamper warned; missing fails");
    }

    /// <summary>
    /// Script background work (Task.Run + await Task.Delay with a token, new Random(), Task.WaitAll — the CoreBots
    /// registered-quest pattern) runs one thread at a time in virtual-time order, so the same seed repeats the run
    /// exactly, including the interleaving of main and background log lines.
    /// </summary>
    /// <summary>
    /// PvP NPC match (Bludrut Brawl): "mtcid" moves by the collected cell numbers, the enemy captain's death wins and adds
    /// min(10, 1 + Restorers + 2 x Brawlers) Combat Trophies straight to the inventory (verified on 26 real matches:
    /// 7 without the Restorers, 10 with them), the legacy captured "Combat Trophy" captain drop is not rolled, and killed
    /// NPCs do not respawn during the match.
    /// </summary>
    private static void TestPvpMatchMtcidAndTrophies(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("19. Testing PvP matches (mtcid cell numbers, Bludrut Brawl trophies, no NPC respawn)...");
        var gameDataPath = Path.Combine(tempDir, "gamedata_pvp_test.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 3,
          "Maps": { "bludrutbrawl": { "Name": "bludrutbrawl",
            "Cells": { "Enter0": ["Spawn"], "Crossupper": [], "Resource1A": [], "Morale1A": [], "Captain1": [] },
            "CellNumbers": { "14": { "Crossupper": 13 }, "18": { "Resource1A": 13 }, "15": { "Morale1A": 20 }, "28": { "Captain1": 19 } },
            "Monsters": {
              "9": { "MapID": 9, "MonsterID": 313, "Name": "(B) Defensive Restorer", "Cell": "Resource1A", "Level": 255, "MaxHP": 5000 },
              "10": { "MapID": 10, "MonsterID": 313, "Name": "(B) Defensive Restorer", "Cell": "Resource1A", "Level": 255, "MaxHP": 5000 },
              "13": { "MapID": 13, "MonsterID": 311, "Name": "(B) Brawler", "Cell": "Morale1A", "Level": 255, "MaxHP": 10000 },
              "16": { "MapID": 16, "MonsterID": 309, "Name": "Team B Captain", "Cell": "Captain1", "Level": 255, "MaxHP": 15000 } } } },
          "Monsters": { "id:309": { "Key": "id:309", "ID": 309, "Name": "Team B Captain", "Level": 255, "MaxHP": 15000, "KillCount": 37,
            "Drops": { "4889": { "ItemID": 4889, "ItemName": "Combat Trophy", "DropEvents": 37, "TrackedDropEvents": 37, "EligibleKills": 37, "RateBasis": "all_kills" } } } },
          "Items": { "4889": { "ID": 4889, "Name": "Combat Trophy", "Category": "Item", "MaxStack": 5000, "Coins": true } }
        }
        """);

        static string Script(bool killAds) => $$"""
        using Skua.Core.Interfaces;

        public class BrawlBot
        {
            private static void Move(IScriptInterface bot, int n) { bot.Send.Packet($"%xt%zm%mtcid%{bot.Map.RoomID}%{n}%"); bot.Sleep(2500); }

            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("bludrutbrawl-999999", "Enter0", "Spawn");
                Move(bot, 99); // unknown number: the character stays
                bot.Log("after99=" + bot.Player.Cell);
                if ({{(killAds ? "true" : "false")}})
                {
                    Move(bot, 14);
                    Move(bot, 18);
                    bot.Kill.Monster(9);
                    bot.Kill.Monster(10);
                    bot.Sleep(10_000);
                    bot.Log("restorersAlive=" + bot.Monsters.MapMonsters.Count(m => m.MapID <= 10 && m.HP > 0));
                }
                Move(bot, 15);
                bot.Kill.Monster(13);
                Move(bot, 28);
                bot.Log("cell=" + bot.Player.Cell);
                bot.Kill.Monster(16);
                bot.Sleep(3000);
                bot.Log("trophies=" + bot.Inventory.GetQuantity("Combat Trophy") + " drops=" + bot.Drops.CurrentDrops.Count());
                // CoreBots.CanBuy reads ACs through Flash; CoreBots.SellItem sells with a raw packet.
                bot.Log("coins=" + bot.Flash.GetGameObject<int>("world.myAvatar.objData.intCoins"));
                bot.Send.Packet($"%xt%zm%sellItem%{bot.Map.RoomID}%4889%1%123%");
                bot.Log("afterSell=" + bot.Inventory.GetQuantity("Combat Trophy"));
            }
        }
        """;

        SimulationReport RunBrawl(bool killAds)
        {
            var path = Path.Combine(tempDir, killAds ? "BrawlAdsBot.cs" : "BrawlBot.cs");
            File.WriteAllText(path, Script(killAds));
            return runner.Run(new SimulationRunOptions
            {
                ScriptPath = path,
                GameDataPath = gameDataPath,
                Scenario = new Scenario
                {
                    Name = "Brawl",
                    Player = new PlayerSetup { Username = "Tester", Level = 100, Coins = 1234, MaxHealth = 100_000, DamagePerSecond = 20_000 },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
                }
            });
        }

        var noAds = RunBrawl(killAds: false);
        var ads = RunBrawl(killAds: true);
        string Logs(SimulationReport r) => string.Join(" | ", r.ScriptLogs.Select(l => l.Text));
        Assert(noAds.Outcome == SimulationOutcome.Completed && ads.Outcome == SimulationOutcome.Completed,
            $"Both runs must complete ({noAds.Outcome}: {noAds.StopReason}; {ads.Outcome}: {ads.StopReason})");
        Assert(Logs(noAds).Contains("after99=Enter0") && noAds.Warnings.Any(w => w.Text.Contains("mtcid 99")),
            $"An uncollected cell number must not move the character and must warn: {Logs(noAds)}");
        Assert(Logs(noAds).Contains("cell=Captain1"), $"mtcid must move by the collected cell numbers: {Logs(noAds)}");
        Assert(Logs(noAds).Contains("trophies=3 drops=0") && noAds.PvpMatchesWon == 1,
            $"Brawler (2) + win (1) = 3 trophies, added to the inventory, no Combat Trophy drop rolled: {Logs(noAds)}");
        Assert(Logs(ads).Contains("restorersAlive=0") && Logs(ads).Contains("trophies=5 drops=0"),
            $"Killed Restorers stay dead and add 1 each (2 + 2 + 1 = 5): {Logs(ads)}");
        Assert(Logs(noAds).Contains("coins=1234") && Logs(noAds).Contains("afterSell=2"),
            $"Flash intCoins must return the ACs and the sellItem packet must sell: {Logs(noAds)}");
        Console.WriteLine($"   OK: no ads 3 trophies, with 2 Restorers 5 trophies, mtcid moves, unknown number warns, intCoins + sellItem packet");
    }

    /// <summary>
    /// Server warnings (texts from the collector's ServerMessages, 2026-11-24): refused joins (member-only from the
    /// scenario and from collected TargetMaps, seasonal "not available"), refused purchases (gold, AC, full bag) and
    /// refused pickups (item in the bank, full stack) reach the script through ExtensionPacketReceived with the real
    /// packet shapes, the refused action does not happen, and the report lists the messages.
    /// </summary>
    /// <summary>
    /// AQW server list: parsed from a real response of the public API, served by Bot.Servers, named relogins checked
    /// against it (member-only / full for non-members, offline, unknown), the scenario list wins, and the invented
    /// stand-in is reported as synthesized only when a script uses it.
    /// </summary>
    private static void TestServerList(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("24. Testing the AQW server list (servers.json, scenario servers, refused named relogins)...");
        // Real response of https://game.aq.com/game/api/data/servers (2026-11-24, first entries; public data).
        const string apiSample = """
        [{"sName":"Twilly","sIP":"sock7.aq.com","iCount":948,"iMax":1000,"bOnline":1,"iChat":0,"bUpg":0,"sLang":"xx","iPort":5593,"iLevel":0,"accessLevel":0},
         {"sName":"Twig","sIP":"sock8.aq.com","iCount":433,"iMax":1000,"bOnline":1,"iChat":0,"bUpg":0,"sLang":"xx","iPort":5589,"iLevel":0,"accessLevel":0},
         {"sName":"Artix","sIP":"sock7.aq.com","iCount":1501,"iMax":1500,"bOnline":1,"iChat":2,"bUpg":0,"sLang":"it","iPort":5588,"iLevel":0,"accessLevel":0},
         {"sName":"Sir Ver","sIP":"sock7.aq.com","iCount":88,"iMax":1200,"bOnline":1,"iChat":2,"bUpg":1,"sLang":"en","iPort":5589,"iLevel":0,"accessLevel":0},
         {"sName":"Swordhaven (EU)","sIP":"euro.aqw.artix.com","iCount":13,"iMax":1000,"bOnline":1,"iChat":2,"bUpg":0,"sLang":"it","iPort":5588,"iLevel":0,"accessLevel":0}]
        """;
        var parsed = AqwServerList.ParseApi(apiSample, new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc));
        Assert(parsed.Servers.Count == 5 && parsed.Servers[3] is { Name: "Sir Ver", MemberOnly: true, Port: 5589, PlayerCount: 88, MaxPlayers: 1200 },
            "The API response must parse into the server list in order");
        Assert(parsed.Servers[2].RefusalFor(isMember: false) != null && parsed.Servers[2].RefusalFor(isMember: true) == null,
            "A full server refuses non-members only (the live list shows members above the cap)");
        var serversPath = Path.Combine(tempDir, "servers_test.json");
        parsed.Save(serversPath);
        Assert(AqwServerList.TryLoad(serversPath)?.Fingerprint() == parsed.Fingerprint(), "servers.json must round-trip");

        var script = Path.Combine(tempDir, "ServerBot.cs");
        File.WriteAllText(script, """
        using System.Linq;
        using Skua.Core.Interfaces;

        public class ServerBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Log("servers=" + string.Join(",", bot.Servers.CachedServers.Select(s => s.Name + (s.Upgrade ? "*" : ""))));
                bot.Log("sirver=" + bot.Servers.Relogin("Sir Ver") + " loggedIn=" + bot.Player.LoggedIn);
                bot.Log("artix=" + bot.Servers.Relogin("Artix"));
                bot.Log("nowhere=" + bot.Servers.Relogin("Nowhere"));
                bot.Log("twig=" + bot.Servers.Relogin("Twig") + " loggedIn=" + bot.Player.LoggedIn + " last=" + bot.Servers.LastName);
            }
        }
        """);
        var quietScript = Path.Combine(tempDir, "QuietServerBot.cs");
        File.WriteAllText(quietScript, """
        using Skua.Core.Interfaces;

        public class QuietServerBot
        {
            public void ScriptMain(IScriptInterface bot) => bot.Log("level=" + bot.Player.Level);
        }
        """);

        Scenario NonMember() => new() { Name = "Servers", Player = new PlayerSetup { IsMember = false }, Limits = new LimitsSetup { MaxVirtualMinutes = 5 } };

        var report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = NonMember(), ServersPath = serversPath });
        var logs = string.Join(" | ", report.ScriptLogs.Select(l => l.Text));
        Assert(report.Outcome == SimulationOutcome.Completed, $"Run must complete ({report.Outcome}: {report.StopReason}) {logs}");
        Assert(logs.Contains("servers=Twilly,Twig,Artix,Sir Ver*,Swordhaven (EU)"), $"Bot.Servers must serve servers.json: {logs}");
        Assert(logs.Contains("sirver=False loggedIn=False") && logs.Contains("artix=False") && logs.Contains("nowhere=False"),
            $"Member-only, full and unknown servers must refuse a non-member and leave them logged out: {logs}");
        Assert(logs.Contains("twig=True loggedIn=True last=Twig"), $"An open server must accept the login: {logs}");
        Assert(!report.SynthesizedData.Any(s => s.Key == "servers") && report.ServersInfo?.Contains("servers_test.json") == true,
            $"A server list from file is not synthesized and the report names it ({report.ServersInfo})");

        var memberScenario = NonMember();
        memberScenario.Player.IsMember = true;
        memberScenario.Servers = new List<ServerSetup>
        {
            new() { Name = "Sir Ver", Ip = "sock7.aq.com", MemberOnly = true, PlayerCount = 10, MaxPlayers = 1200 },
            new() { Name = "Artix", Ip = "sock7.aq.com", PlayerCount = 1501, MaxPlayers = 1500 },
            new() { Name = "Twig", Ip = "sock8.aq.com", Online = false }
        };
        report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = memberScenario, ServersPath = serversPath });
        logs = string.Join(" | ", report.ScriptLogs.Select(l => l.Text));
        Assert(logs.Contains("servers=Sir Ver*,Artix,Twig") && logs.Contains("sirver=True") && logs.Contains("artix=True") && logs.Contains("twig=False"),
            $"The scenario list must win; members enter member-only and full servers, nobody enters an offline one: {logs}");
        Assert(report.ServersInfo?.StartsWith("scenario") == true, $"Report must name the scenario list ({report.ServersInfo})");

        var missing = Path.Combine(tempDir, "no_servers_here.json");
        report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = NonMember(), ServersPath = missing });
        Assert(report.SynthesizedData.Any(s => s.Key == "servers"), "Without a server list the stand-in must be reported as synthesized");
        report = runner.Run(new SimulationRunOptions { ScriptPath = quietScript, Scenario = NonMember(), ServersPath = missing });
        Assert(!report.SynthesizedData.Any(s => s.Key == "servers") && report.ServersInfo == null,
            "A script that never uses Bot.Servers must not get a synthesized server list in its report");
        Console.WriteLine("   OK: server list parsed from the API, served, refusals (member-only/full/offline/unknown), scenario override, lazy synthesis");
    }

    private static void TestServerWarnings(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("20. Testing server warnings (refused joins / purchases / pickups -> ExtensionPacketReceived)...");
        var gameDataPath = Path.Combine(tempDir, "gamedata_warnings_test.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 3,
          "Maps": { "zzgemmap": { "Name": "zzgemmap", "Cells": { "Enter": ["Spawn"] },
            "Monsters": { "1": { "MapID": 1, "MonsterID": 990401, "Name": "Gem Beast", "Cell": "Enter", "Level": 5, "MaxHP": 300 } } } },
          "Monsters": { "id:990401": { "Key": "id:990401", "ID": 990401, "Name": "Gem Beast", "Level": 5, "MaxHP": 300, "KillCount": 10,
            "Drops": {
              "990501": { "ItemID": 990501, "ItemName": "Banked Token", "DropEvents": 10, "TrackedDropEvents": 10, "EligibleKills": 10, "RateBasis": "all_kills" },
              "990502": { "ItemID": 990502, "ItemName": "Full Gem", "DropEvents": 10, "TrackedDropEvents": 10, "EligibleKills": 10, "RateBasis": "all_kills" } } } },
          "Shops": { "9101": { "ID": 9101, "Name": "Warning Shop", "Items": [
            { "ShopItemID": 1, "ID": 990601, "Name": "Pricey Sword", "Category": "Sword", "Cost": 5000, "Coins": false },
            { "ShopItemID": 2, "ID": 990602, "Name": "AC Helm", "Category": "Helm", "Cost": 500, "Coins": true },
            { "ShopItemID": 3, "ID": 990603, "Name": "Cheap Gem", "Category": "Item", "Cost": 1, "Coins": false, "MaxStack": 10 } ] } },
          "Items": { "990651": { "ID": 990651, "Name": "Mystery Helm", "Category": "Helm", "Coins": true, "MaxStack": 1 } },
          "ServerMessages": { "warning|\"<Q>\" is an Membership-Only Map.": { "Kind": "warning", "Text": "\"<Q>\" is an Membership-Only Map.", "Count": 1,
            "PrecededBy": { "cmd:tfer": 1 }, "TargetMaps": { "zzmembermap": 1 } } }
        }
        """);

        var script = Path.Combine(tempDir, "WarningBot.cs");
        File.WriteAllText(script, """
        using System.Collections.Generic;
        using Skua.Core.Interfaces;

        public class WarningBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                var seen = new List<string>();
                bot.Events.ExtensionPacketReceived += packet =>
                {
                    string type = packet["params"].type;
                    dynamic data = packet["params"].dataObj;
                    if (type == "str")
                        seen.Add((string)data[0] + ":" + (string)data[2]);
                    else if ((string)data.cmd == "buyItem")
                        seen.Add("json:buyItem:" + (int)data.bitSuccess + ":" + (string)(data.strMessage ?? ""));
                };

                bot.Map.Join("lowe");
                bot.Map.Join("zzmembermap");
                bot.Map.Join("walpurgisnacht");
                bot.Log("mapAfterRefusals=" + bot.Map.Name);

                bot.Map.Join("zzgemmap");
                bot.Kill.Monster("Gem Beast");
                bot.Sleep(1000);
                bot.Drops.Pickup("Banked Token");
                bot.Drops.Pickup("Full Gem");
                bot.Log("bankedTokenInInventory=" + bot.Inventory.Contains("Banked Token") + " fullGem=" + bot.Inventory.GetQuantity("Full Gem"));

                bot.Shops.Load(9101);
                bot.Sleep(1000);
                bot.Shops.BuyItem("Pricey Sword");
                bot.Shops.BuyItem("AC Helm");
                bot.Shops.BuyItem("Cheap Gem");
                bot.Log("bought=" + bot.Inventory.Contains("Pricey Sword") + bot.Inventory.Contains("AC Helm") + bot.Inventory.Contains("Cheap Gem"));
                bot.Shops.Load(9999); // never captured
                bot.Sleep(1000);
                bot.Shops.BuyItem("Mystery Helm");
                bot.Shops.BuyItem("Never Seen Relic");
                bot.Log("seen=" + string.Join(" || ", seen));
            }
        }
        """);

        var report = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script,
            GameDataPath = gameDataPath,
            Scenario = new Scenario
            {
                Name = "Server warnings",
                Player = new PlayerSetup { Username = "Tester", Level = 50, Gold = 100, Coins = 0, IsMember = false, InventorySlots = 1,
                    CompleteEquipment = false, MaxHealth = 10_000, DamagePerSecond = 5_000 },
                Inventory = new List<ItemSetup> { new() { Name = "Full Gem", Id = 990502, Quantity = 10, MaxStack = 10 } },
                Bank = new List<ItemSetup> { new() { Name = "Banked Token", Id = 990501, Quantity = 5, MaxStack = 100 } },
                World = new WorldSetup { MemberOnlyMaps = new List<string> { "lowe" }, UnavailableMaps = new List<string> { "walpurgisnacht" } },
                Limits = new LimitsSetup { MaxVirtualMinutes = 10 }
            }
        });

        var logs = string.Join(" | ", report.ScriptLogs.Select(l => l.Text));
        Assert(report.Outcome == SimulationOutcome.Completed, $"Run must complete ({report.Outcome}: {report.StopReason}) {logs}");
        Assert(logs.Contains("mapAfterRefusals=battleon"), $"Refused joins must leave the character where it was: {logs}");
        foreach (var expected in new[]
        {
            "warning:\"lowe\" is an Membership-Only Map.",
            "warning:\"zzmembermap\" is an Membership-Only Map.",
            "warning:\"walpurgisnacht\" is not available.",
            "warning:Item already in your Bank.",
            "warning:Already have a full stack of that item.",
            "json:buyItem:0:Item is not buyable. Not enough Gold",
            "json:buyItem:0:Item is not buyable. Not enough Adventure Coins",
            "json:buyItem:0:Item is not buyable. Bag Item Inventory full",
        })
            Assert(logs.Contains(expected), $"Missing server message '{expected}': {logs}");
        Assert(logs.Contains("bankedTokenInInventory=False fullGem=10") && logs.Contains("bought=FalseFalseFalse"),
            $"Refused pickups/purchases must not change the inventory: {logs}");
        Assert(report.ServerMessages.GetValueOrDefault("Item is not buyable. Not enough Gold") == 1 &&
               report.ToMarkdown().Contains("## Server Warnings & Messages"),
            "The report must list the server messages sent");
        Assert(report.SynthesizedData.Any(s => s.Key == "accost:mystery helm") && report.SynthesizedData.Any(s => s.Key == "currency:never seen relic"),
            "Buying an AC item or an unknown item from an uncaptured shop must flag the unknown price");
        Console.WriteLine($"   OK: {report.ServerMessages.Values.Sum()} server messages (member/seasonal joins, gold/AC/bag purchases, bank/full-stack pickups)");
    }

    /// <summary>
    /// Scenario fault injection: each kind fires on the configured occurrence, refuses the action (or swallows drops),
    /// sends its message, and the same scenario gives the same faults on a second run.
    /// </summary>
    private static void TestInjectedFaults(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("21. Testing scenario fault injection (joinFail, dropDrought, tooSoonAfterCombat, buyDesync, slowDown, disconnect)...");
        var gameDataPath = Path.Combine(tempDir, "gamedata_faults_test.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 3,
          "Maps": { "zzgemmap": { "Name": "zzgemmap", "Cells": { "Enter": ["Spawn"] },
            "Monsters": { "1": { "MapID": 1, "MonsterID": 990701, "Name": "Shard Beast", "Cell": "Enter", "Level": 5, "MaxHP": 300 } } } },
          "Monsters": { "id:990701": { "Key": "id:990701", "ID": 990701, "Name": "Shard Beast", "Level": 5, "MaxHP": 300, "KillCount": 10,
            "Drops": { "990801": { "ItemID": 990801, "ItemName": "Gem Shard", "Temp": true, "DropEvents": 10, "TrackedDropEvents": 10, "EligibleKills": 10, "RateBasis": "all_kills" } } } },
          "Shops": { "9201": { "ID": 9201, "Name": "Fault Shop", "Items": [
            { "ShopItemID": 1, "ID": 990901, "Name": "Cheap Gem", "Category": "Item", "Cost": 1, "Coins": false, "MaxStack": 10 } ] } }
        }
        """);

        var script = Path.Combine(tempDir, "FaultBot.cs");
        File.WriteAllText(script, """
        using System.Collections.Generic;
        using Skua.Core.Interfaces;

        public class FaultBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                var seen = new List<string>();
                bot.Events.ExtensionPacketReceived += packet =>
                {
                    string type = packet["params"].type;
                    dynamic data = packet["params"].dataObj;
                    if (type == "str")
                        seen.Add((string)data[2]);
                    else if (data.strMessage != null)
                        seen.Add((string)data.strMessage);
                };

                bot.Map.Join("zzgemmap");
                bot.Log("join1=" + bot.Map.Name);
                bot.Map.Join("zzgemmap");
                bot.Log("join2=" + bot.Map.Name);

                for (var i = 0; i < 3; i++)
                {
                    bot.Kill.Monster("Shard Beast");
                    bot.Sleep(6000);
                }
                bot.Log("shards=" + bot.TempInv.GetQuantity("Gem Shard"));

                bot.Shops.Load(9201);
                bot.Shops.BuyItem("Cheap Gem");
                bot.Log("afterRefusedLoad=" + bot.Inventory.GetQuantity("Cheap Gem"));
                bot.Shops.Load(9201);
                bot.Shops.BuyItem("Cheap Gem");
                bot.Log("afterDesync=" + bot.Inventory.GetQuantity("Cheap Gem"));
                bot.Shops.BuyItem("Cheap Gem");
                bot.Log("afterBuy=" + bot.Inventory.GetQuantity("Cheap Gem"));

                bot.Shops.SellItem("Cheap Gem");
                bot.Log("afterSlowSell=" + bot.Inventory.GetQuantity("Cheap Gem"));
                bot.Shops.SellItem("Cheap Gem");
                bot.Log("afterSell=" + bot.Inventory.GetQuantity("Cheap Gem"));

                bot.Map.Join("battleon");
                bot.Log("loggedInRightAfter=" + bot.Player.LoggedIn);
                bot.Sleep(10_000);
                bot.Log("loggedInLater=" + bot.Player.LoggedIn + " map=" + bot.Map.Name);
                bot.Log("seen=" + string.Join(" || ", seen));
            }
        }
        """);

        SimulationReport Run() => runner.Run(new SimulationRunOptions
        {
            ScriptPath = script,
            GameDataPath = gameDataPath,
            Scenario = new Scenario
            {
                Name = "Faults",
                Player = new PlayerSetup { Username = "Tester", Level = 50, Gold = 1000, CompleteEquipment = false, MaxHealth = 10_000, DamagePerSecond = 5_000 },
                BotOptions = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.OrdinalIgnoreCase)
                {
                    ["AutoRelogin"] = System.Text.Json.JsonDocument.Parse("true").RootElement
                },
                Faults = new List<FaultSetup>
                {
                    new() { Kind = "joinFail", Nth = new List<int> { 1 } },
                    new() { Kind = "dropDrought", Nth = new List<int> { 1 }, Kills = 2 },
                    new() { Kind = "tooSoonAfterCombat", Action = "loadShop" },
                    new() { Kind = "buyDesync", Target = "Cheap Gem", Nth = new List<int> { 2 } }, // #1 = the buy without a loaded shop
                    new() { Kind = "slowDown", Action = "sell" },
                    new() { Kind = "disconnect", Action = "join", Nth = new List<int> { 3 } },
                    new() { Kind = "noSuchFault" },
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 10 }
            }
        });

        var report = Run();
        var logs = string.Join(" | ", report.ScriptLogs.Select(l => l.Text));
        Assert(report.Outcome == SimulationOutcome.Completed, $"Run must complete ({report.Outcome}: {report.StopReason}) {logs}");
        foreach (var expected in new[]
        {
            "join1=battleon", "join2=zzgemmap", "shards=1", "afterRefusedLoad=0", "afterDesync=0", "afterBuy=1",
            "afterSlowSell=1", "afterSell=0", "loggedInRightAfter=False", "loggedInLater=True map=battleon",
            "You cannot do that too soon after combat.", "Item is not buyable. Item Inventory full. Re-login to syncronize your real bag slot amount.",
            "Please slow down. Last action was too soon!",
        })
            Assert(logs.Contains(expected), $"Missing '{expected}': {logs}");
        Assert(report.InjectedFaults.Count == 6 && report.Warnings.Any(w => w.Text.Contains("noSuchFault")),
            $"6 faults must fire and the unknown kind must be reported: {string.Join(" / ", report.InjectedFaults)}");
        var again = Run();
        Assert(again.InjectedFaults.SequenceEqual(report.InjectedFaults), "The same scenario must inject the same faults at the same times");
        Console.WriteLine($"   OK: {report.InjectedFaults.Count} faults fired, script effects as expected, identical on a second run");
    }

    private static void TestScenarioAssertions(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("22. Testing scenario asserts (pass, fail, gained, invalid, compile error, JSON round-trip)...");
        var gameDataPath = Path.Combine(tempDir, "gamedata_asserts_test.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 3,
          "Maps": { "zzassertmap": { "Name": "zzassertmap", "Cells": { "Enter": ["Spawn"] },
            "Monsters": { "1": { "MapID": 1, "MonsterID": 990711, "Name": "Assert Beast", "Cell": "Enter", "Level": 5, "MaxHP": 300 } } } },
          "Monsters": { "id:990711": { "Key": "id:990711", "ID": 990711, "Name": "Assert Beast", "Level": 5, "MaxHP": 300, "KillCount": 10,
            "Drops": { "990811": { "ItemID": 990811, "ItemName": "Assert Shard", "Temp": true, "DropEvents": 10, "TrackedDropEvents": 10, "EligibleKills": 10, "RateBasis": "all_kills" } } } },
          "Shops": { "9211": { "ID": 9211, "Name": "Assert Shop", "Items": [
            { "ShopItemID": 1, "ID": 990911, "Name": "Assert Gem", "Category": "Item", "Cost": 100, "Coins": false, "MaxStack": 10 } ] } }
        }
        """);

        var script = Path.Combine(tempDir, "AssertBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class AssertBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzassertmap");
                for (var i = 0; i < 3; i++)
                {
                    bot.Kill.Monster("Assert Beast");
                    bot.Sleep(6000);
                }
                bot.Shops.Load(9211);
                bot.Shops.BuyItem("Assert Gem");
                bot.Shops.BuyItem("Assert Gem");
                bot.Log("assert bot done");
            }
        }
        """);

        var scenarioJson = """
        {
          "Name": "Asserts",
          "Script": "AssertBot.cs",
          "Player": { "Username": "Tester", "Level": 50, "Gold": 1000, "CompleteEquipment": false, "MaxHealth": 10000, "DamagePerSecond": 5000 },
          "Limits": { "MaxVirtualMinutes": 10 },
          "Asserts": [
            { "check": "outcome", "is": ["Completed"] },
            { "check": "item", "name": "assert gem", "in": "inventory", "exactly": 2 },
            { "check": "item", "name": "Assert Gem", "gained": true, "min": 2 },
            { "check": "gold", "gained": true, "min": -200, "max": -100 },
            { "check": "kills", "name": "Assert Beast", "exactly": 3 },
            { "check": "deaths" },
            { "check": "drops", "name": "Assert Shard" },
            { "check": "map", "is": ["zzassertmap"] },
            { "check": "mapVisited", "name": "zzassertmap" },
            { "check": "scriptLog", "text": "ASSERT BOT DONE", "exactly": 1 },
            { "check": "questTurnIns", "max": 0 },
            { "check": "virtualMinutes", "max": 10 },
            { "check": "unimplemented" },
            { "check": "level", "min": 60, "description": "expected failure: level 60" },
            { "check": "kills", "max": 2 },
            { "check": "noSuchCheck" },
            { "check": "item" },
            { "check": "level" },
            { "check": "deaths", "gained": true }
          ]
        }
        """;
        var scenarioPath = Path.Combine(tempDir, "asserts_scenario.json");
        File.WriteAllText(scenarioPath, scenarioJson);
        var scenario = Scenario.Load(scenarioPath);
        Assert(scenario.Asserts.Count == 19 && scenario.Script == "AssertBot.cs", "Asserts and script must load from JSON (case-insensitive keys)");
        var roundTrip = JsonSerializerRoundTrip(scenario);
        Assert(roundTrip.Asserts.Count == 19 && roundTrip.Asserts[1].Exactly == 2 && roundTrip.Asserts[0].Is.SequenceEqual(new[] { "Completed" }),
            "Asserts must survive a save/load round-trip (scenario editor)");

        var report = runner.Run(new SimulationRunOptions { ScriptPath = script, GameDataPath = gameDataPath, Scenario = scenario });
        var logs = string.Join(" | ", report.ScriptLogs.Select(l => l.Text));
        Assert(report.Outcome == SimulationOutcome.Completed, $"Run must complete ({report.Outcome}: {report.StopReason}) {logs}");
        Assert(report.Assertions.Count == 19, $"Every assert must produce a result, got {report.Assertions.Count}");
        string Show(AssertionResult a) => $"#{a.Index} {a.Check} {(a.Passed ? "PASS" : "FAIL")} [{a.Description}] expected {a.Expected}, got {a.Actual}";
        var all = string.Join(Environment.NewLine, report.Assertions.Select(Show));
        for (var i = 0; i < 13; i++)
            Assert(report.Assertions[i].Passed, $"Assert #{i + 1} must pass:{Environment.NewLine}{all}");
        for (var i = 13; i < 19; i++)
            Assert(!report.Assertions[i].Passed, $"Assert #{i + 1} must fail:{Environment.NewLine}{all}");
        Assert(report.Assertions[2].Actual.Contains("+2"), $"Gained must show the change: {Show(report.Assertions[2])}");
        Assert(report.Assertions[13].Description == "expected failure: level 60" && report.Assertions[13].Actual == "50", Show(report.Assertions[13]));
        Assert(report.Assertions[14].Actual == "3", $"kills max 2 must report 3: {Show(report.Assertions[14])}");
        foreach (var i in new[] { 15, 16, 17, 18 })
            Assert(report.Assertions[i].Actual.StartsWith("invalid:"), $"Assert #{i + 1} must be reported invalid: {Show(report.Assertions[i])}");
        Assert(report.AssertionsFailed == 6, $"6 asserts must fail, got {report.AssertionsFailed}");
        var markdown = report.ToMarkdown();
        Assert(markdown.Contains("## Scenario Assertions") && markdown.Contains("**FAILED** (13/19 passed)"), "Markdown must show the assertion section and summary");

        // A compile error: only the outcome assert can be evaluated; the rest fail as "did not run".
        var broken = Path.Combine(tempDir, "BrokenAssertBot.cs");
        File.WriteAllText(broken, "public class BrokenAssertBot { public void ScriptMain(Skua.Core.Interfaces.IScriptInterface bot) { this does not compile } }");
        var brokenReport = runner.Run(new SimulationRunOptions
        {
            ScriptPath = broken,
            GameDataPath = gameDataPath,
            Scenario = new Scenario
            {
                Asserts = new List<AssertSetup>
                {
                    new() { Check = "outcome", Is = new List<string> { "CompileError" } },
                    new() { Check = "deaths" }
                }
            }
        });
        Assert(brokenReport.Outcome == SimulationOutcome.CompileError && brokenReport.Assertions.Count == 2
               && brokenReport.Assertions[0].Passed && !brokenReport.Assertions[1].Passed
               && brokenReport.Assertions[1].Actual.Contains("did not run"),
            $"Compile error asserts: {string.Join(" / ", brokenReport.Assertions.Select(Show))}");

        // Deterministic: the same scenario gives the same assertion results.
        var again = runner.Run(new SimulationRunOptions { ScriptPath = script, GameDataPath = gameDataPath, Scenario = Scenario.Load(scenarioPath) });
        Assert(again.Assertions.SequenceEqual(report.Assertions), "The same scenario must give the same assertion results");
        Console.WriteLine($"   OK: 13 asserts passed, 6 expected failures (2 wrong values, 4 invalid), compile-error handling, identical on a second run");
    }

    private static Scenario JsonSerializerRoundTrip(Scenario scenario) =>
        System.Text.Json.JsonSerializer.Deserialize<Scenario>(scenario.ToJson(), Scenario.JsonOptions)!;

    private static void TestBackgroundTaskDeterminism(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("16. Testing background tasks (Task.Run / Task.Delay / Task.WaitAll / new Random) run in a fixed order...");
        var script = Path.Combine(tempDir, "BackgroundBot.cs");
        File.WriteAllText(script, """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using Skua.Core.Interfaces;

        public class BackgroundBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                var cts = new CancellationTokenSource();
                var tasks = new List<Task>();
                for (int w = 0; w < 3; w++)
                {
                    int id = w;
                    tasks.Add(Task.Run(async () =>
                    {
                        Random rng = new();
                        try
                        {
                            while (!cts.Token.IsCancellationRequested)
                            {
                                bot.Log($"bg{id} t={bot.Player.Gold} r={rng.Next(1000)}");
                                await Task.Delay(300 + 100 * id, cts.Token);
                            }
                        }
                        catch (OperationCanceledException) { }
                    }, cts.Token));
                }
                for (int i = 0; i < 12; i++)
                {
                    bot.Kill.Monster("Boss Guard");
                    bot.Log($"main kill {i} gold={bot.Player.Gold}");
                }
                cts.Cancel();
                bool stopped = Task.WaitAll(tasks.ToArray(), TimeSpan.FromSeconds(5));
                bot.Log($"stopped={stopped} r={new Random().Next(1000)}");
            }
        }
        """);

        Scenario MakeScenario() => new()
        {
            Name = "Background determinism",
            Seed = 4242,
            Player = new PlayerSetup { Username = "Bg", Level = 60, Gold = 1000, Class = "Warrior", MaxHealth = 50_000, DamagePerSecond = 3_000 },
            Location = new LocationSetup { Map = "bgarena", Cell = "r1", Pad = "Left" },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["bgarena"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup> { new() { Name = "Boss Guard", Cell = "r1", MaxHP = 4_000, Level = 40 } }
                }
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60 }
        };

        string Fingerprint(SimulationReport r) => string.Join("\n", r.ScriptLogs.Select(l => $"{l.VirtualMs} {l.Text}"));
        var a = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario() });
        var b = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario() });

        Assert(a.Outcome == SimulationOutcome.Completed, $"Expected Completed, got {a.Outcome} ({a.ExceptionText ?? a.StopReason})");
        var logs = a.ScriptLogs.Select(l => l.Text).ToList();
        Assert(logs.Count(l => l.StartsWith("main kill")) == 12 && logs.Any(l => l.StartsWith("bg0")) && logs.Any(l => l.StartsWith("bg2")),
            $"Main and background logs expected:\n{string.Join("\n", logs.Take(20))}");
        Assert(logs.Any(l => l.StartsWith("stopped=True")), "Task.WaitAll must see the cancelled background tasks finish (virtual timeout)");
        Assert(!a.Warnings.Any(w => w.Text.Contains("outside the simulator")), "No background task may fall back to free-running");
        Assert(Fingerprint(a) == Fingerprint(b) && a.FinalState.Gold == b.FinalState.Gold && a.VirtualDuration == b.VirtualDuration,
            $"Same seed must repeat the interleaving exactly:\n--- run 1\n{Fingerprint(a)}\n--- run 2\n{Fingerprint(b)}");
        Console.WriteLine($"   OK: {logs.Count} log lines identical in 2 runs ({logs.Count(l => l.StartsWith("bg"))} from background tasks), {a.VirtualDuration} virtual");
    }

    /// <summary>
    /// Quest pets (QuestData accept requirements): quest 5755 "Time for Some Spring Cleaning" needs the Shogun Paragon Pet
    /// in the inventory (the bank does not count — AQW rule), IsAvailable follows Skua's checks, world.getQuestValue
    /// returns story progress, and a checked-but-missing pet is listed in the report.
    /// </summary>
    private static void TestQuestPetsAndUnlockItems(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("17. Testing quest pets / unlock items (inventory rule, IsAvailable, getQuestValue, report list)...");
        var script = Path.Combine(tempDir, "PetQuestBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class PetQuestBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bool owned = bot.Inventory.Contains("Shogun Paragon Pet", 1) || bot.Bank.Contains("Shogun Paragon Pet", 1);
                int slot = bot.Flash.CallGameFunction<int>("world.getQuestValue", 31);
                bool available = bot.Quests.IsAvailable(5755);
                bot.Quests.Accept(5755);
                bot.Log($"owned={owned} slot={slot} available={available} accepted={bot.Quests.IsInProgress(5755)}");
            }
        }
        """);

        SimulationReport Run(string where)
        {
            var scenario = new Scenario
            {
                Name = $"Shogun pet in {where}",
                Seed = 1,
                Player = new PlayerSetup { Username = "Pet", Level = 100, Class = "Warrior" },
                Quests = new QuestSetup { Completed = new List<int> { 793 } }, // Legion story done: quest slot 31 = 5
                Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 60 }
            };
            var pet = new ItemSetup { Name = "Shogun Paragon Pet", Id = 38621, Category = "Pet" };
            if (where == "inventory") scenario.Inventory.Add(pet);
            if (where == "bank") scenario.Bank.Add(pet);
            var report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario });
            Assert(report.Outcome == SimulationOutcome.Completed, $"{where}: expected Completed, got {report.Outcome} ({report.ExceptionText ?? report.StopReason})");
            return report;
        }
        string Line(SimulationReport r) => r.ScriptLogs.Select(l => l.Text).LastOrDefault(t => t.Contains("owned=")) ?? "";

        var none = Run("none");
        var bank = Run("bank");
        var inv = Run("inventory");
        Assert(Line(none).Contains("owned=False slot=5 available=False accepted=False"), $"No pet: {Line(none)}");
        Assert(Line(bank).Contains("owned=True slot=5 available=False accepted=False"), $"Pet in the bank must not open the quest: {Line(bank)}");
        Assert(Line(inv).Contains("owned=True slot=5 available=True accepted=True"), $"Pet in the inventory opens the quest: {Line(inv)}");
        Assert(none.MissingUnlockItems.Any(m => m.Name == "Shogun Paragon Pet" && m.Opens.Contains("5755")),
            "A checked pet the character does not own must be listed with the quest it opens");
        Assert(!inv.MissingUnlockItems.Any(m => m.Name == "Shogun Paragon Pet"), "An owned pet must not be listed as missing");
        Console.WriteLine($"   OK: none/bank/inventory = {Line(none)} | {Line(bank)} | {Line(inv)}");
    }

    private static void TestRealDataRewardsRespawnHouseResetsAndCalendar(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("15. Testing real-data consumption (kill rewards, respawn, rep, quest-gated map items, house items, daily reset, AE calendar)...");
        // AQW boosts add up: 1000 rep + server boost = 2000; 1000 XP + XP boost + 50 % gear = 2500; live 210 gold -> 525.
        Assert(Math.Abs(1000 * RewardBoosts.Combine(1.0, false, true) - 2000) < 0.01 &&
               Math.Abs(1000 * RewardBoosts.Combine(1.5, true, false) - 2500) < 0.01 &&
               Math.Abs(210 * RewardBoosts.Combine(1.5, false, true) - 525) < 0.01,
            "Reward boosts must be additive (highest gear bonus + consumable +100 % + server +100 %)");
        var gameDataPath = Path.Combine(tempDir, "gamedata_v3_test.json");
        File.WriteAllText(gameDataPath, """
        {
          "SchemaVersion": 3,
          "Factions": { "990060": { "ID": 990060, "Name": "Test Faction" } },
          "Items": {
            "52566": { "ID": 52566, "Name": "Star of the Sandsea", "Category": "Quest Item", "MaxStack": 1, "Temp": true },
            "990401": { "ID": 990401, "Name": "Choice Gem", "Category": "Item", "MaxStack": 10 }
          },
          "Maps": { "zzrewardmap": { "Name": "zzrewardmap", "Cells": { "Enter": ["Spawn"], "r1": ["Left"], "r2": ["Left"] },
            "Monsters": {
              "1": { "MapID": 1, "MonsterID": 990201, "Name": "Reward Wolf", "Cell": "r1", "Level": 30, "MaxHP": 300,
                     "Respawn": { "Samples": 5, "TotalMs": 12500, "MinMs": 2400, "MaxMs": 2600 } },
              "2": { "MapID": 2, "MonsterID": 990202, "Name": "Plain Imp", "Cell": "r2", "Level": 20, "MaxHP": 300 } },
            "MapItems": { "5044": { "MapItemID": 5044, "GrantedItemIDs": [52566], "RequiredQuestIds": [7277] } } } },
          "Monsters": {
            "id:990201": { "Key": "id:990201", "ID": 990201, "Name": "Reward Wolf", "Level": 30, "MaxHP": 300, "KillCount": 10,
              "KillRewards": { "Samples": 10, "ExpSamples": 10, "TotalBaseExp": 3000, "GoldSamples": 10, "TotalBaseGold": 900,
                               "RepSamples": 10, "TotalBaseRep": 500, "FactionIds": [990060] } },
            "id:990202": { "Key": "id:990202", "ID": 990202, "Name": "Plain Imp", "Level": 20, "MaxHP": 300 } },
          "Quests": { "990301": { "ID": 990301, "Name": "Captured Daily", "Field": "id0", "Slot": -1,
            "Rewards": [ { "ItemID": 990401, "ItemName": "Choice Gem", "Quantity": 1, "RatePercent": 100.0, "RewardType": 0 } ],
            "ObservedReward": { "Samples": 3, "Exp": 0, "Gold": 50, "Rep": 1000, "FactionID": 990060 } } }
        }
        """);

        var script = Path.Combine(tempDir, "RealDataBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class RealDataBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzrewardmap");
                var gold0 = bot.Player.Gold;
                bot.Hunt.Monster("Reward Wolf");
                bot.Log($"WOLF gold+={bot.Player.Gold - gold0}");
                bot.Sleep(1_500);
                bot.Log($"AFTER1500 alive={bot.Monsters.MapMonsters.Exists(m => m.Name == "Reward Wolf" && m.HP > 0)}");
                bot.Sleep(1_500);
                bot.Log($"AFTER3000 alive={bot.Monsters.MapMonsters.Exists(m => m.Name == "Reward Wolf" && m.HP > 0)}");
                var gold1 = bot.Player.Gold;
                bot.Hunt.Monster("Plain Imp");
                bot.Log($"IMP gold+={bot.Player.Gold - gold1}");

                bot.Map.GetMapItem(5044);
                bot.Log($"STAR={bot.Inventory.GetQuantity("Star of the Sandsea") + bot.TempInv.GetQuantity("Star of the Sandsea")}");

                bot.Log($"HOUSEQUEST accept={bot.Quests.EnsureAccept(9555)}");

                bot.Log($"DAILY1 accept={bot.Quests.EnsureAccept(990301)} complete={bot.Quests.EnsureComplete(990301)}");
                bot.Log($"DAILY2 accept={bot.Quests.EnsureAccept(990301)}");
                bot.Sleep(5 * 60_000); // crosses 00:00 server time
                bot.Log($"DAILY3 accept={bot.Quests.EnsureAccept(990301)}");
            }
        }
        """);

        // 2026-11-21 04:57 UTC = 2026-11-20 23:57 US Eastern (EST): the daily reset happens 3 virtual minutes in.
        Scenario MakeScenario(bool withHouseItem, bool questActive, bool calendar) => new()
        {
            Name = "Real data",
            StartDate = new DateTime(2026, 11, 21, 4, 57, 0, DateTimeKind.Utc),
            Player = new PlayerSetup { Username = "Tester", Level = 60, MaxHealth = 10_000, DamagePerSecond = 8_000 },
            House = withHouseItem ? new List<ItemSetup> { new() { Name = "Prime Fiend Shard" } } : new List<ItemSetup>(),
            Quests = new QuestSetup { Active = questActive ? new List<int> { 7277 } : new List<int>() },
            Boosts = new BoostsSetup { AeCalendarServerBoosts = calendar },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
        };

        // Real calendar excerpt (artix.com/calendar list entry + event page text).
        var calendarPath = Path.Combine(tempDir, "ae_calendar_test.json");
        var cal = AeCalendar.ParseListPage(
            "{title: 'Double Gold Boost 11.20.26',url: 'http://www.artix.com/calendar/double-gold-boost-112026/' + '?d=11%2f20%2f2026+2%3a07%3a00+PM',start: '2026-11-20'}," +
            "{title: 'Members: Free Keys Available',url: 'http://www.artix.com/calendar/members-free-keys/' + '?d=10%2f1%2f2026+9%3a00%3a00+AM',start: '2026-10-01'}," +
            "{title: 'Members: Free Keys Available',url: 'http://www.artix.com/calendar/members-free-keys/' + '?d=11%2f1%2f2026+9%3a00%3a00+AM',start: '2026-11-01'}",
            DateTime.UtcNow);
        Assert(AeCalendar.ApplyDetailPage(cal.Events.Single(e => e.Title.StartsWith("Double Gold")),
                "<title>Double Gold Boost 11.20.26 on Artix Entertainment</title><h1>Double Gold Boost 11.20.26</h1> 72 hour DOUBLE Gold boost on all servers in AQWorlds!"),
            "The boost duration must be read from the event page text after the title");
        Assert(cal.Events.Count(e => e.Title.StartsWith("Members")) == 2, "A URL reused on non-consecutive days must be separate occurrences");
        var goldBoost = cal.Events.Single(e => e.Title.StartsWith("Double Gold"));
        Assert(goldBoost.Kind == AeCalendarKinds.ServerBoost && goldBoost.Gold && !goldBoost.Xp && goldBoost.DurationHours == 72 &&
               goldBoost.StartEastern == new DateTime(2026, 11, 20, 14, 7, 0), $"Double Gold must start 2:07 PM ET and last 72 h ({goldBoost.StartEastern}, {goldBoost.DurationHours} h)");
        Assert(cal.ServerBoostsAt(new DateTime(2026, 11, 21, 4, 57, 0, DateTimeKind.Utc)).Gold &&
               !cal.ServerBoostsAt(new DateTime(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc)).Gold, "Server boosts must follow the Eastern-time window");
        cal.Save(calendarPath);

        var baseline = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario(true, false, false), GameDataPath = gameDataPath, SeedOverride = 5 });
        var questOn = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = MakeScenario(false, true, true), GameDataPath = gameDataPath, CalendarPath = calendarPath, SeedOverride = 5 });
        string Logs(SimulationReport r) => string.Join(" | ", r.ScriptLogs.Select(l => l.Text));
        bool Has(SimulationReport r, string text) => r.ScriptLogs.Any(l => l.Text.Contains(text));

        Assert(baseline.Outcome == SimulationOutcome.Completed && questOn.Outcome == SimulationOutcome.Completed,
            $"Both runs must complete ({baseline.Outcome}: {baseline.StopReason}; {questOn.Outcome}: {questOn.StopReason})");
        Assert(Has(baseline, "WOLF gold+=90") && Has(baseline, "IMP gold+=60"),
            $"Kill gold must use the measured average (90) and the 3 x level rule (60): {Logs(baseline)}");
        Assert(baseline.SynthesizedData.Any(s => s.Key == "killgold:plain imp") && !baseline.SynthesizedData.Any(s => s.Key == "killgold:reward wolf"),
            "Only the rule-based reward may be flagged as synthesized");
        Assert(Has(baseline, "AFTER1500 alive=False") && Has(baseline, "AFTER3000 alive=True"),
            $"The spawn's measured 2.5 s respawn must be used: {Logs(baseline)}");
        Assert(baseline.FinalState.Factions.Any(f => f.Name == "Test Faction" && f.TotalRep == 50 + 1000),
            $"Kill rep (50) and the observed quest rep (1000) must go to the named faction: {string.Join(", ", baseline.FinalState.Factions.Select(f => $"{f.Name}={f.TotalRep}"))}");
        Assert(Has(baseline, "STAR=0") && Has(questOn, "STAR=1"), $"A quest map item needs its quest active: {Logs(baseline)} || {Logs(questOn)}");
        Assert(Has(baseline, "HOUSEQUEST accept=True") && Has(questOn, "HOUSEQUEST accept=False"),
            $"A house-item accept requirement must be satisfied by the house inventory: {Logs(baseline)} || {Logs(questOn)}");
        Assert(baseline.FinalState.Inventory.Any(i => i.Name == "Choice Gem"), "A captured quest's reward (RatePercent 100) must be given");
        Assert(Has(baseline, "DAILY1 accept=True complete=True") && Has(baseline, "DAILY2 accept=False") && Has(baseline, "DAILY3 accept=True") &&
               baseline.ServerResets == 1, $"The daily must reset at 00:00 server time ({baseline.ServerResets} reset(s)): {Logs(baseline)}");
        Assert(Has(questOn, "WOLF gold+=180") && questOn.CalendarBoosts.Any(b => b.Contains("Gold")) && baseline.CalendarBoosts.Count == 0,
            $"The calendar's Double Gold must double kill gold only when enabled: {Logs(questOn)}");
        // Class points per kill = ceil((230 + 25 x rank) x gap ratio): real values from a Shaman rank 1 -> 10 run in
        // icestormarena (gap = character level - monster level).
        int Cp(int rank, int gap) => (int)Math.Ceiling((230 + 25 * rank) * SimWorld.ClassPointsGapRatio(gap) - 1e-9);
        Assert(Cp(4, 10) == 330 && Cp(5, 5) == 355 && Cp(6, -155) == 380 &&     // full value up to 10 levels below
               Cp(3, 15) == 153 && Cp(6, 15) == 190 && Cp(5, 15) == 178 &&     // -10 %/level from 11 levels: 50 % at 15
               Cp(3, 25) == 16 && Cp(2, 50) == 14 && Cp(1, 95) == 13 && Cp(6, 35) == 19, // floor of 5 % (-95 % cap)
            "Class points must follow 230 + 25 x rank with the AQW level-gap penalty, rounded up");
        Assert(!baseline.SynthesizedData.Any(s => s.Key.StartsWith("classpoints:")), "Class points are a verified rule, never synthesized");

        // Boss mechanic: Escherion takes no damage while the Staff of Inversion lives; a fought monster reports state 2.
        var staff = new SimMonster { MapID = 2, Name = "Staff of Inversion", Cell = "Boss", MaxHP = 1000, HP = 1000 };
        var escherion = new SimMonster { MapID = 3, Name = "Escherion", Cell = "Boss", MaxHP = 6000, HP = 6000, Engaged = true };
        Assert(BossMechanics.ProtectorFor("escherion", escherion, new[] { staff, escherion }) == staff && escherion.State == 2,
            "Escherion must be protected by a living Staff of Inversion and report state 2 while fought");
        staff.HP = 0;
        Assert(BossMechanics.ProtectorFor("escherion", escherion, new[] { staff, escherion }) == null &&
               BossMechanics.ProtectorFor("otherMap", escherion, new[] { escherion }) == null, "No protection once the staff is dead or on other maps");

        // Complete equipment (default): empty Weapon/Helm/Cape slots get basic gear enhanced at the character's level;
        // when disabled only a weapon is ensured (AQW has no weaponless state).
        bool HasGear(SimulationReport r, string name) => r.FinalState.Inventory.Any(i => i.Name == name && i.Equipped);
        Assert(HasGear(baseline, "Simulated Weapon") && HasGear(baseline, "Simulated Helm") && HasGear(baseline, "Simulated Cape") &&
               !HasGear(baseline, "Simulated Pet") && baseline.SynthesizedData.Any(s => s.Key == "gear:complete"),
            $"Empty slots must be completed and flagged: {string.Join(", ", baseline.FinalState.Inventory.Where(i => i.Equipped).Select(i => i.Name))}");
        var bareScenario = MakeScenario(true, false, false);
        bareScenario.Player.CompleteEquipment = false;
        var bare = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = bareScenario, GameDataPath = gameDataPath, SeedOverride = 5 });
        Assert(HasGear(bare, "Simulated Weapon") && !HasGear(bare, "Simulated Helm") && !HasGear(bare, "Simulated Cape"),
            "With completeEquipment=false only a weapon is ensured");
        Console.WriteLine($"   OK: gold 90/60 (measured/rule), respawn 2.5 s, rep 1050, quest map item gated, house item accepted, daily reset at 00:00 ET, calendar 2x gold, CP rule");
    }

    internal const string FingerprintArg = "--determinism-fingerprint";

    /// <summary>
    /// Runs the same scenario in two separate processes and compares the results. Same-process reruns cannot catch
    /// per-process randomness such as string.GetHashCode(), which used to leak into monster and faction IDs.
    /// </summary>
    private static void TestCrossProcessDeterminism(string tempDir)
    {
        Console.WriteLine("13. Testing determinism across separate processes (same seed => identical IDs and outcome)...");
        var workDir = Path.Combine(tempDir, "fingerprint");
        Directory.CreateDirectory(workDir);

        var first = RunFingerprintChild(workDir);
        var second = RunFingerprintChild(workDir);
        Assert(first == second, $"Cross-process results differ:\n  run 1: {first}\n  run 2: {second}");
        Console.WriteLine($"   OK: Identical in 2 processes ({first})");
    }

    private static string RunFingerprintChild(string workDir)
    {
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
        var psi = new ProcessStartInfo(processPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        // Under "dotnet SkuaSim.Core.Tests.dll" the host is dotnet.exe, so pass the test assembly first.
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(CoreTests).Assembly.Location);
        psi.ArgumentList.Add(FingerprintArg);
        psi.ArgumentList.Add(workDir);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the fingerprint child process.");
        var stderrTask = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(180_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new Exception("Fingerprint child process timed out.");
        }
        var line = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT "));
        Assert(process.ExitCode == 0 && line != null, $"Fingerprint child failed (exit {process.ExitCode}): {stdout}\n{stderrTask.Result}");
        return line!["FINGERPRINT ".Length..];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PrintDeterminismFingerprint(SkuaInstallation installation, string workDir)
    {
        var script = Path.Combine(workDir, "FingerprintBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;

        public class FingerprintBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzfpmap");
                for (var i = 0; i < 3; i++)
                    bot.Hunt.Monster("Fp Slime");
                bot.Sleep(5_000);
            }
        }
        """);

        var scenario = new Scenario
        {
            Name = "Cross-process fingerprint",
            Player = new PlayerSetup { Username = "Tester", Level = 50, MaxHealth = 5_000, DamagePerSecond = 600 },
            // No Id on the monster or the faction: both IDs are derived from their names.
            Factions = new List<FactionSetup> { new() { Name = "Fp Faction", Rank = 3 } },
            Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
            {
                ["zzfpmap"] = new MapSetup
                {
                    Cells = new List<string> { "Enter", "r1" },
                    Monsters = new List<MonsterSetup> { new() { Name = "Fp Slime", Cell = "r1", Count = 2, MaxHP = 2_000, Level = 20 } }
                }
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30 }
        };

        var report = new SimulationRunner(installation).Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 99 });
        var fs = report.FinalState;
        Console.WriteLine("FINGERPRINT " + string.Join(" ",
            $"outcome={report.Outcome}",
            $"virtualMs={(long)report.VirtualDuration.TotalMilliseconds}",
            $"kills={report.Kills}",
            $"gold={fs.Gold}",
            $"hp={fs.Health}",
            $"monIds={string.Join(",", fs.MapMonsters.Select(m => $"{m.MapId}:{m.MonId}:{m.Hp}"))}",
            $"factions={string.Join(",", fs.Factions.Select(f => $"{f.Id}:{f.TotalRep}"))}"));
        return report.Outcome == SimulationOutcome.Completed ? 0 : 1;
    }

    private static bool SpinWaitUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (predicate())
                return true;
            Thread.Sleep(20);
        }
        return predicate();
    }

    /// <summary>
    /// Phase 3.5 items 16 and the tester-data flow: class combat is blended only from compatible profiles (level band,
    /// patterns, rank group), and other testers' shared exports in data\contrib\ are imported (newest per contributor,
    /// own export and ID-less files rejected) and merged in memory when the catalog loads.
    /// </summary>
    private static void TestClassProfilesAndSharedData(string tempDir)
    {
        Console.WriteLine("18. Testing class combat profiles (level band / gear) and shared tester data (import + merge)...");

        // --- Combat profile matching ---
        var cls = new SkuaSim.Collector.Models.CapturedClassProfile { Name = "Void Highlord" };
        cls.CombatByProfile["L91-100|R10|W9:100|C9:100|H9:100|K9:100"] = new() { Hits = 80, Crits = 20, AttacksTaken = 50, DodgesTaken = 10 };
        cls.CombatByProfile["L91-100|R10|W9:95|C9:100|H9:100|K9:100"] = new() { Hits = 10, Crits = 10 };
        cls.CombatByProfile["L21-30|R5|W6:25|C6:25|H6:25|K6:25"] = new() { Hits = 30, Crits = 1 };
        var exact = ClassCombatProfileMatch.Find(cls, 100, 10, "W9:100|C9:100|H9:100|K9:100");
        Assert(exact != null && exact.Stats.Crits == 20 && exact.Description.EndsWith("(exact)"), $"Exact profile expected, got {exact?.Description}");
        var samePatterns = ClassCombatProfileMatch.Find(cls, 95, 10, "W9:90|C9:90|H9:90|K9:90");
        Assert(samePatterns != null && samePatterns.Stats.Crits == 30 && samePatterns.Stats.Hits == 90,
            $"Same band + patterns should add both endgame profiles, got {samePatterns?.Description}");
        Assert(ClassCombatProfileMatch.Find(cls, 30, 10, "W9:30|C9:30|H9:30|K9:30") == null,
            "An endgame profile must not be blended into a level-30 character");
        Assert(ClassCombatProfileMatch.Find(cls, 100, 5, "W9:100|C9:100|H9:100|K9:100") == null,
            "Rank 5 is not compatible with rank 10 profiles (rank 10 passive)");
        Assert(ClassCombatProfileMatch.Find(cls, 25, 5, "W6:25|C6:25|H6:25|K6:25") is { } low && low.Stats.Hits == 30, "Low-level profile expected");

        // --- Shared tester data ---
        var dataDir = Path.Combine(tempDir, "shared_data");
        Directory.CreateDirectory(dataDir);
        var gameDataPath = Path.Combine(dataDir, "gamedata.json");
        SkuaSim.Collector.Models.GameDatabase MakeDb(long kills, string? contributor, DateTime? exported)
        {
            var db = new SkuaSim.Collector.Models.GameDatabase { ContributorId = contributor, ExportedUtc = exported };
            db.Maps["sharedmap"] = new SkuaSim.Collector.Models.CapturedMap { Name = "sharedmap", Visits = 1 };
            db.Monsters["id:777001"] = new SkuaSim.Collector.Models.CapturedMonster { Key = "id:777001", ID = 777001, Name = "Shared Slime", KillCount = kills, Level = 5 };
            return db;
        }
        void Save(SkuaSim.Collector.Models.GameDatabase db, string path) => SkuaSim.Collector.Storage.GameDatabaseStore.WriteFile(path, db);

        Save(MakeDb(10, null, null), gameDataPath);
        var testerA = Path.Combine(tempDir, "testerA_old.json");
        var testerANew = Path.Combine(tempDir, "testerA_new.json");
        var testerB = Path.Combine(tempDir, "testerB.json");
        var own = Path.Combine(tempDir, "own.json");
        var noId = Path.Combine(tempDir, "noid.json");
        Save(MakeDb(5, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", new DateTime(2026, 11, 20)), testerA);
        Save(MakeDb(7, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", new DateTime(2026, 11, 22)), testerANew);
        Save(MakeDb(100, "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", new DateTime(2026, 11, 21)), testerB);
        Save(MakeDb(1, "cccccccccccccccccccccccccccccccc", new DateTime(2026, 11, 21)), own);
        Save(MakeDb(1, null, null), noId);

        const string ownId = "cccccccccccccccccccccccccccccccc";
        Assert(GameDataContributions.Import(testerA, gameDataPath, ownId).StoredAs != null, "Tester A import failed");
        Assert(GameDataContributions.Import(testerANew, gameDataPath, ownId).StoredAs != null, "Tester A's newer export must replace the older one");
        Assert(GameDataContributions.Import(testerA, gameDataPath, ownId).StoredAs == null, "An older export must not replace a newer one");
        Assert(GameDataContributions.Import(testerB, gameDataPath, ownId).StoredAs != null, "Tester B import failed");
        Assert(GameDataContributions.Import(own, gameDataPath, ownId).StoredAs == null, "This PC's own export must be rejected");
        Assert(GameDataContributions.Import(noId, gameDataPath, ownId).StoredAs == null, "A file without contributor ID must be rejected");

        var catalog = GameDataCatalog.Load(gameDataPath, null);
        Assert(catalog.Contributions.Count == 2 && catalog.Contributions.All(c => c.Status == "merged"),
            $"Expected 2 merged contributions, got {string.Join(", ", catalog.Contributions.Select(c => c.FileName + ":" + c.Status))}");
        Assert(catalog.Captured.Monsters["id:777001"].KillCount == 10 + 7 + 100, $"Kills must add up (10 own + 7 A + 100 B), got {catalog.Captured.Monsters["id:777001"].KillCount}");
        Assert(GameDataCatalog.Load(gameDataPath, null, includeContributions: false).Captured.Monsters["id:777001"].KillCount == 10,
            "Without contributions only the own data is loaded");
        var ownFile = SkuaSim.Collector.Storage.GameDatabaseStore.ReadSharedFile(gameDataPath);
        Assert(ownFile.Monsters["id:777001"].KillCount == 10, "gamedata.json itself must never change");

        // --- AQW Wiki enhancement tables (AqwEnhancementTable) ---
        bool Near(int actual, int expected, int tol = 1) => Math.Abs(actual - expected) <= tol;
        var wizArmor = AqwEnhancementTable.StatsFor(6, 100, EnhancementSlot.Armor);
        Assert(wizArmor is { Int: 75, Wis: 30, End: 15, Lck: 30, Str: 0, Dex: 0 }, $"Wizard armor L100 must be 75/30/15/30 (wiki), got {wizArmor}");
        var wizWeapon = AqwEnhancementTable.StatsFor(6, 100, EnhancementSlot.Weapon);
        Assert(wizWeapon is { Int: 100, Wis: 40, End: 20, Lck: 40 }, $"Wizard weapon L100 must be 100/40/20/40 (Wizard Awe), got {wizWeapon}");
        var fighter60 = AqwEnhancementTable.StatsFor(2, 60, EnhancementSlot.Armor);
        Assert(Near(fighter60.Str, 40) && Near(fighter60.Dex, 12) && Near(fighter60.End, 39), $"Fighter armor L60 ~40/12/39 (wiki), got {fighter60}");
        var wizCape51 = AqwEnhancementTable.StatsFor(6, 51, EnhancementSlot.Cape);
        Assert(Near(wizCape51.Total, 60, 3), $"Wizard cape L51 ~60 points (wiki 30/12/6/12), got {wizCape51.Total}");
        var vim = AqwEnhancementTable.StatsFor(25, 100, EnhancementSlot.Helm);
        Assert(Near(vim.Dex, 198, 3) && Near(vim.End, -137, 3) && Near(vim.Lck, 76, 2), $"Vim helm L100 ~15/198/-137/76 (wiki), got {vim}");
        var forgeCape = AqwEnhancementTable.StatsFor(30, 100, EnhancementSlot.Cape);
        Assert(Near(forgeCape.Str, 30) && Near(forgeCape.Int, 30) && Near(forgeCape.Lck, 61), $"Lament cape L100 ~30/30/61 (wiki), got {forgeCape}");
        var dauntless = AqwEnhancementTable.StatsFor(10, 100, EnhancementSlot.Weapon, procId: 14);
        Assert(dauntless is { Str: 88, Dex: 26, End: 86 }, $"Dauntless weapon L100 must be 88/26/86 (wiki), got {dauntless}");
        Assert(AqwEnhancementTable.StatsFor(6, 1, EnhancementSlot.Weapon) is { Int: 3, Wis: 1, End: 1, Lck: 1 }, "Wizard Awe L1 must be 3/1/1/1");
        Console.WriteLine("   OK: compatible-only combat blending, newest export per contributor, merged in memory, wiki enhancement tables");
    }
}
