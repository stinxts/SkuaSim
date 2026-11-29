/*
name: SkuaSim Class Bench
description: Tests every class of the account on the classhall Testing Dummy (private room) with the builds of a SkuaSim bench plan (made by 'skuasim bench-plan' from the classes guide), the UltrasLW presets, every AdvancedSkills.json mode and the guide's combos, then with consumables: 10 rounds of 2 minutes per test. Records DPS, own hits/crits/damage per skill, auras, stats and deaths for SkuaSim. It re-enhances weapons, helms, capes and the class, crafts consumables up to their max stack and runs GoldFarm.cs when gold runs low. Your character name is never written.
tags: skuasim, class, dps, benchmark, enhancements, potions, tool
*/
//cs_include Scripts/CoreBots.cs
//cs_include Scripts/CoreFarms.cs
//cs_include Scripts/CoreAdvanced.cs
//cs_include Scripts/Farm/GoldFarm.cs
//cs_include Scripts/Other/Various/Potions.cs
//cs_include Scripts/UltrasLW/CoreLoneWolf.cs
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Core.Models.Skills;
using Skua.Core.Options;

/// <summary>
/// SkuaSim class benchmark, phase 1 (solo). For each class of the account (duplicates with identical skills once):
/// <list type="number">
/// <item>builds: every build of the plan (classes guide) and of the UltrasLW preset, with the default rotation;</item>
/// <item>rotations: the best build with every other rotation (AdvancedSkills.json modes, the UltrasLW skill engine,
/// the guide's explicit combos);</item>
/// <item>consumables: the best build and rotation with each consumable set (guide, UltrasLW preset).</item>
/// </list>
/// Each test is <c>rounds</c> × <c>roundSeconds</c> (plan; 10 × 120 s) on the Testing Dummy, reset between rounds. One
/// item per enhancement is prepared once (a weapon, helm or cape of the inventory or bank re-enhanced with it), so a test
/// only swaps items; the class is re-enhanced when its pattern differs. Results and progress are one file next to the
/// plan (class_bench_results.json): stopping and starting again resumes.
/// </summary>
public class SkuaSimClassBench
{
    public const string Version = "1";

    private CoreBots Core => CoreBots.Instance;
    private static CoreAdvanced Adv { get => _adv ??= new CoreAdvanced(); set => _adv = value; }
    private static CoreAdvanced? _adv;

    public string OptionsStorage = "SkuaSimClassBench";
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<bool>("SkipOption", "Skip this window next time",
            "You will be able to return to this screen via [Scripts] -> [Edit Script Options] if you wish to change anything.", false),
        new Option<string>("PlanFile", "Plan file",
            "class_bench_plan.json made by 'skuasim bench-plan --guide <classes guide.xlsx>' (empty = %LOCALAPPDATA%\\SkuaSim Bench\\class_bench_plan.json). " +
            "The results are written next to it.", ""),
        new Option<string>("AdvancedSkillsFile", "AdvancedSkills.json",
            "The skill sets whose modes are tested (empty = <Skua folder>\\AdvancedSkills.json).", ""),
        new Option<int>("GoldReserve", "Gold reserve",
            "Before enhancing or crafting, Farm/GoldFarm.cs runs when the gold is below this.", 5_000_000),
        new Option<int>("ConsumableStock", "Consumable stock",
            "Before a consumable test, a consumable with fewer units than this (inventory + bank) is crafted up to its max stack.", 50),
        new Option<int>("MaxTests", "Tests per run", "How many tests this run does before it stops (0 = until every class is done).", 0),
        // Read by PotionBuyer (Other/Various/Potions.cs) when it crafts.
        new Option<bool>("BuyReagents", "Buy reagents when crafting",
            "PotionBuyer option: buy the potion reagents with gold instead of farming them.", false),
        new Option<bool>("MaxAll", "(PotionBuyer) Max all", "PotionBuyer option, keep off: the bench crafts one consumable at a time.", false),
    };

    private const string ResultsFileName = "class_bench_results.json";
    /// <summary>The Forge enhancement pattern ID (CoreAdvanced: HelmSpecial.Forge = CapeSpecial.Forge = 10).</summary>
    private const int ForgePattern = 10;
    private const string LoneWolfRotation = "UltrasLW";
    private static readonly ItemCategory[] WeaponCategories =
    {
        ItemCategory.Sword, ItemCategory.Axe, ItemCategory.Dagger, ItemCategory.Gun, ItemCategory.HandGun, ItemCategory.Rifle,
        ItemCategory.Bow, ItemCategory.Mace, ItemCategory.Gauntlet, ItemCategory.Polearm, ItemCategory.Staff, ItemCategory.Wand,
        ItemCategory.Whip
    };

    /// <summary>What PotionBuyer can craft (its default list; Other/Various/Potions.cs).</summary>
    private static readonly HashSet<string> Craftable = new(StringComparer.OrdinalIgnoreCase)
    {
        "Judgment Tonic", "Fortitude Tonic", "Fate Tonic", "Sage Tonic", "Potent Battle Elixir", "Potent Malevolence Elixir",
        "Potent Honor Potion", "Unstable Divine Elixir", "Potent Revitalize Elixir", "Endurance Draught", "Felicitous Philtre",
        "Potent Destruction Elixir", "Body Tonic", "Soul Potion", "Unstable Battle Elixir", "Unstable Body Tonic",
        "Unstable Fate Tonic", "Unstable Keen Elixir", "Unstable Mastery Tonic", "Unstable Might Tonic", "Unstable Wise Tonic",
        "Might Tonic", "Malice Potion", "Potent Life Potion"
    };

    /// <summary>Consumables used again and again during a round (the slot-5 combat potions of CoreLoneWolf).</summary>
    private static readonly HashSet<string> CombatPotions = new(StringComparer.OrdinalIgnoreCase)
        { "Potent Honor Potion", "Felicitous Philtre" };

    /// <summary>Aura of an item when it is not the item name (CoreLoneWolf.GetPotionAuraName).</summary>
    private static readonly Dictionary<string, string> PotionAuras = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sage Tonic"] = "Sage", ["Might Tonic"] = "Might", ["Fate Tonic"] = "Fate", ["Body Tonic"] = "Body",
        ["Potent Honor Potion"] = "Potent Honor Malice", ["Felicitous Philtre"] = "Felicitous Philtre"
    };

    private IScriptInterface Bot = null!;
    private JObject _plan = new();
    private string _resultsPath = "";
    private Mutex? _lock;
    private readonly Random _rooms = new();
    private int _testsThisRun;
    private CoreLoneWolf? _lw;
    private List<(string Name, ClassPreset Preset)>? _presets;
    private JObject? _advancedSkills;
    private readonly HashSet<string> _pulledFromBank = new(StringComparer.OrdinalIgnoreCase);

    public void ScriptMain(IScriptInterface bot)
    {
        Bot = bot;
        if (!Bot.Player.LoggedIn)
        {
            Log("Log in first: the character must be in game.");
            return;
        }
        var planPath = Bot.Config!.Get<string>("PlanFile");
        if (string.IsNullOrWhiteSpace(planPath))
            planPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkuaSim Bench", "class_bench_plan.json");
        if (!File.Exists(planPath))
        {
            Log($"No plan at {planPath}. Make one with: skuasim bench-plan --guide \"<classes guide.xlsx>\"");
            return;
        }
        _plan = JObject.Parse(File.ReadAllText(planPath));
        _resultsPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(planPath))!, ResultsFileName);
        // One mutex per results file (any process, any client), like the harvester's progress file.
        _lock = new Mutex(false, @"Local\SkuaSimClassBench_" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_resultsPath.ToLowerInvariant())))[..16]);

        Core.SetOptions();
        Bot.Bank.Load();
        Adv.GearStore();
        try
        {
            Run();
        }
        finally
        {
            StopRotation();
            Bot.Events.ExtensionPacketReceived -= OnPacket;
            if (!Bot.ShouldExit)
            {
                Log("Restoring the gear that was equipped before the bench.");
                Adv.GearStore(true, true);
            }
            Core.SetOptions(false);
        }
    }

    private void Run()
    {
        var rounds = Math.Max(1, (int?)_plan["rounds"] ?? 10);
        var seconds = Math.Max(5, (int?)_plan["roundSeconds"] ?? 120);
        Log($"v{Version}: {(string?)_plan["monster"]} in {(string?)_plan["map"]} {(string?)_plan["cell"]}, {rounds} rounds x {seconds} s per test. " +
            $"Results: {_resultsPath}");
        var classes = OwnedClasses();
        Log($"{classes.Count} class(es) on the account.");
        Update(r =>
        {
            r["version"] = Version;
            r["guide"] = _plan["guide"];
            r["target"] = new JObject { ["map"] = _plan["map"], ["cell"] = _plan["cell"], ["monster"] = _plan["monster"], ["rounds"] = rounds, ["roundSeconds"] = seconds };
            return 0;
        });

        // Duplicates first (equipping each class once to read its skills), so time goes to distinct classes only.
        var distinct = FindDuplicates(classes);
        Bot.Events.ExtensionPacketReceived += OnPacket;
        foreach (var className in distinct)
        {
            if (Bot.ShouldExit || LimitReached())
                break;
            BenchClass(className, rounds, seconds);
        }
        var summary = Read(r => (r["classes"] as JObject)?.Properties()
            .GroupBy(p => (string?)p.Value["status"] ?? "?").Select(g => $"{g.Key}: {g.Count()}") ?? Enumerable.Empty<string>());
        Log($"This run did {_testsThisRun} test(s). Classes: {string.Join(", ", summary)}. Results: {_resultsPath}");
    }

    private bool LimitReached()
    {
        var max = Bot.Config!.Get<int>("MaxTests");
        return max > 0 && _testsThisRun >= max;
    }

    // ---- classes ----

    private List<string> OwnedClasses()
    {
        var names = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => i.Category == ItemCategory.Class && !i.Temp)
            .Where(i => !i.Upgrade || Bot.Player.IsMember)
            .Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return names;
    }

    /// <summary>
    /// Classes with identical skills (name, description, damage, cooldown, mana of every skill, read in game) or listed
    /// together in an UltrasLW preset are one class: the first by name is tested, the others recorded as its duplicates.
    /// </summary>
    private List<string> FindDuplicates(List<string> classes)
    {
        var known = Read(r => (r["classes"] as JObject)?.DeepClone() as JObject ?? new JObject());
        var bySignature = new Dictionary<string, string>(StringComparer.Ordinal);
        var distinct = new List<string>();
        foreach (var name in classes)
        {
            if (Bot.ShouldExit)
                break;
            var entry = known[name] as JObject;
            var signature = (string?)entry?["skills"];
            if (signature == null)
            {
                signature = SkillSignature(name);
                Update(r => { ClassEntry(r, name)["skills"] = signature; return 0; });
            }
            var aliasOf = PresetAliasOf(name, distinct);
            if (aliasOf == null && signature.Length > 0 && bySignature.TryGetValue(signature, out var same))
                aliasOf = same;
            if (aliasOf != null)
            {
                Update(r =>
                {
                    var e = ClassEntry(r, name);
                    e["status"] = "duplicate";
                    e["duplicateOf"] = aliasOf;
                    return 0;
                });
                Log($"{name}: same class as {aliasOf}, recorded as a duplicate.");
                continue;
            }
            if (signature.Length > 0)
                bySignature[signature] = name;
            distinct.Add(name);
        }
        return distinct;
    }

    private string SkillSignature(string className)
    {
        if (!EquipClassItem(className))
            return "";
        Bot.Sleep(1500);
        var skills = Bot.Player.Skills;
        if (skills == null || skills.Length == 0)
            return "";
        var text = string.Join("\n", skills.Select(s => $"{s.Name}|{s.Description}|{s.Damage}|{s.Cooldown}|{s.MP}"));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
    }

    private string? PresetAliasOf(string name, List<string> distinct)
    {
        foreach (var (_, p) in Presets())
        {
            var names = new[] { p.ClassName }.Concat(p.AlternateClassNames).ToList();
            if (!names.Any(n => Key(n) == Key(name)))
                continue;
            return distinct.FirstOrDefault(d => names.Any(n => Key(n) == Key(d)));
        }
        return null;
    }

    private void BenchClass(string className, int rounds, int seconds)
    {
        var status = Read(r => (string?)r["classes"]?[className]?["status"]);
        if (status is "done" or "untested" or "duplicate")
            return;

        var rotations = Rotations(className);
        if (rotations.Count == 0)
        {
            Update(r =>
            {
                var e = ClassEntry(r, className);
                e["status"] = "untested";
                e["note"] = "no rotation: not in AdvancedSkills.json, no UltrasLW preset, no guide combo";
                return 0;
            });
            Log($"{className}: no rotation anywhere, listed for later.");
            return;
        }
        var builds = Builds(className);
        Update(r =>
        {
            var e = ClassEntry(r, className);
            e["status"] = "testing";
            e["rotations"] = new JArray(rotations.Select(x => x.Label));
            e["builds"] = new JArray(builds.Select(b => (string?)b["name"]));
            return 0;
        });
        Log($"{className}: {builds.Count} build(s), {rotations.Count} rotation(s).");

        // 1. builds with the default rotation
        var defaultRotation = rotations[0];
        foreach (var build in builds)
            if (!RunTest(className, "build", build, defaultRotation, null, rounds, seconds))
                return;
        var bestBuild = Best(className, "build", t => (string?)t["build"]?["name"]) is { } bb
            ? builds.FirstOrDefault(b => (string?)b["name"] == bb) ?? builds[0] : builds[0];

        // 2. the best build with every other rotation
        foreach (var rotation in rotations.Skip(1))
            if (!RunTest(className, "rotation", bestBuild, rotation, null, rounds, seconds))
                return;
        var bestRotationLabel = Best(className, null, t => (string?)t["rotation"], (string?)bestBuild["name"]);
        var bestRotation = rotations.FirstOrDefault(x => x.Label == bestRotationLabel) ?? defaultRotation;

        // 3. consumables on the best build and rotation
        foreach (var set in ConsumableSets(className, bestBuild))
            if (!RunTest(className, "consumables", bestBuild, bestRotation, set, rounds, seconds))
                return;

        Update(r =>
        {
            var e = ClassEntry(r, className);
            e["status"] = "done";
            e["bestBuild"] = bestBuild["name"];
            e["bestRotation"] = bestRotation.Label;
            return 0;
        });
        Log($"{className}: done (best build {(string?)bestBuild["name"]}, best rotation {bestRotation.Label}).");
    }

    /// <summary>The highest mean DPS among the finished tests of a class (optionally of one stage / one build).</summary>
    private string? Best(string className, string? stage, Func<JObject, string?> pick, string? buildName = null) => Read(r =>
        (r["tests"] as JObject)?.Properties().Select(p => p.Value).OfType<JObject>()
            .Where(t => (string?)t["class"] == className && (string?)t["status"] == "done" && (string?)t["consumables"] == null)
            .Where(t => stage == null || (string?)t["stage"] == stage)
            .Where(t => buildName == null || (string?)t["build"]?["name"] == buildName)
            .OrderByDescending(t => (double?)t["summary"]?["meanDps"] ?? 0).Select(pick).FirstOrDefault());

    // ---- what to test ----

    private sealed class Rotation
    {
        public string Label = "";
        public string Kind = "";      // advanced | lonewolf | combo
        public string? Mode;          // AdvancedSkills.json mode
        public string? Skills;        // combo skill string
        public ClassPreset? Preset;   // UltrasLW
    }

    private List<Rotation> Rotations(string className)
    {
        var list = new List<Rotation>();
        var cls = AdvancedSkills().Properties().FirstOrDefault(p => Key(p.Name) == Key(className))?.Value as JObject;
        if (cls != null)
        {
            var modes = cls.Properties().Select(p => p.Name).ToList();
            // Base first: the mode a CBO class without a use mode gets.
            foreach (var mode in modes.OrderBy(m => m.Equals("Base", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                list.Add(new Rotation { Label = "AdvancedSkills " + mode, Kind = "advanced", Mode = mode });
        }
        foreach (var (name, preset) in Presets().Where(p => PresetNames(p.Preset).Any(n => Key(n) == Key(className))))
            list.Add(new Rotation { Label = $"{LoneWolfRotation} {name}", Kind = "lonewolf", Preset = preset });
        var planClass = PlanClass(className);
        var combos = (planClass?["combos"] as JArray)?.Select(c => (string?)c).Where(c => !string.IsNullOrWhiteSpace(c)).ToList() ?? new();
        for (var i = 0; i < combos.Count; i++)
            list.Add(new Rotation { Label = $"Guide combo {i + 1}", Kind = "combo", Skills = combos[i] });
        return list;
    }

    /// <summary>The plan's builds for the class, then the UltrasLW preset's; "Current gear" when there is none.</summary>
    private List<JObject> Builds(string className)
    {
        var list = new List<JObject>();
        var excluded = (_plan["excludedEnhancements"] as JArray)?.Select(x => (string?)x).ToHashSet(StringComparer.OrdinalIgnoreCase)
                       ?? new HashSet<string?>(StringComparer.OrdinalIgnoreCase) { "Acheron", "Hearty" };
        if (PlanClass(className)?["builds"] is JArray builds)
            list.AddRange(builds.OfType<JObject>().Select(b => (JObject)b.DeepClone()));
        foreach (var (name, p) in Presets().Where(p => PresetNames(p.Preset).Any(n => Key(n) == Key(className))))
        {
            var weapon = new[] { p.WeaponEnhancement }.Concat(p.WeaponEnhancementFallbacks)
                .FirstOrDefault(w => !excluded.Contains(w.ToString()));
            var helm = excluded.Contains(p.HelmEnhancement.ToString()) ? HelmSpecial.Forge : p.HelmEnhancement;
            var pattern = p.BaseEnhancement.ToString();
            JObject Enh(string? special) => special == null || special == "None"
                ? new JObject { ["pattern"] = pattern }
                : new JObject { ["pattern"] = pattern, ["special"] = special };
            var build = new JObject
            {
                ["name"] = $"{LoneWolfRotation} {name}",
                ["class"] = new JObject { ["pattern"] = pattern },
                ["weapon"] = Enh(weapon.ToString()),
                ["helm"] = Enh(helm.ToString()),
                ["cape"] = Enh(p.CapeEnhancement.ToString()),
                ["consumables"] = new JArray(new[] { p.Tonic, p.Elixir, p.CombatPotion }.Where(x => !string.IsNullOrWhiteSpace(x)))
            };
            if (!list.Any(b => Signature(b) == Signature(build)))
                list.Add(build);
        }
        if (list.Count == 0)
            list.Add(new JObject { ["name"] = "Current gear" });
        return list;
    }

    private List<List<string>> ConsumableSets(string className, JObject bestBuild)
    {
        var sets = new List<List<string>>();
        void Add(IEnumerable<string?>? set)
        {
            var s = set?.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();
            if (s is { Count: > 0 } && !sets.Any(o => o.SequenceEqual(s, StringComparer.OrdinalIgnoreCase)))
                sets.Add(s);
        }
        if (PlanClass(className)?["consumableSets"] is JArray planSets)
            foreach (var s in planSets.OfType<JArray>())
                Add(s.Select(x => (string?)x));
        if (PlanClass(className)?["builds"] is JArray builds)
            foreach (var b in builds.OfType<JObject>())
                Add((b["consumables"] as JArray)?.Select(x => (string?)x));
        Add((bestBuild["consumables"] as JArray)?.Select(x => (string?)x));
        foreach (var (_, p) in Presets().Where(p => PresetNames(p.Preset).Any(n => Key(n) == Key(className))))
            Add(new[] { p.Tonic, p.Elixir, p.CombatPotion });
        return sets;
    }

    private JObject? PlanClass(string className) =>
        (_plan["classes"] as JArray)?.OfType<JObject>().FirstOrDefault(c =>
            Key((string?)c["name"]) == Key(className) ||
            ((c["names"] as JArray)?.Any(n => Key((string?)n) == Key(className)) ?? false));

    private JObject AdvancedSkills()
    {
        if (_advancedSkills != null)
            return _advancedSkills;
        var path = Bot.Config!.Get<string>("AdvancedSkillsFile");
        if (string.IsNullOrWhiteSpace(path))
            path = Path.Combine(Skua.Core.Models.ClientFileSources.SkuaDIR, "AdvancedSkills.json");
        try
        {
            _advancedSkills = File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : new JObject();
        }
        catch (JsonException ex)
        {
            Log($"AdvancedSkills.json could not be read ({ex.Message}); only UltrasLW presets and guide combos are used.");
            _advancedSkills = new JObject();
        }
        return _advancedSkills;
    }

    /// <summary>Every public UltrasLW preset (methods returning ClassPreset, default arguments; a bool switch also on).</summary>
    private List<(string Name, ClassPreset Preset)> Presets()
    {
        if (_presets != null)
            return _presets;
        _presets = new();
        try
        {
            _lw ??= new CoreLoneWolf();
            foreach (var m in typeof(CoreLoneWolf).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                         .Where(m => m.ReturnType == typeof(ClassPreset) && m.GetParameters().All(p => p.IsOptional))
                         .OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                var ps = m.GetParameters();
                _presets.Add((m.Name, (ClassPreset)m.Invoke(_lw, ps.Select(p => p.DefaultValue).ToArray())!));
                if (ps.Length == 1 && ps[0].ParameterType == typeof(bool) && Equals(ps[0].DefaultValue, false))
                    _presets.Add(($"{m.Name}({ps[0].Name})", (ClassPreset)m.Invoke(_lw, new object[] { true })!));
            }
        }
        catch (Exception ex)
        {
            Log($"UltrasLW presets could not be read ({ex.GetBaseException().Message}).");
        }
        return _presets;
    }

    private static IEnumerable<string> PresetNames(ClassPreset p) => new[] { p.ClassName }.Concat(p.AlternateClassNames);

    // ---- one test ----

    /// <summary>Runs (or skips, when already recorded) one test. False when the run must stop (script stopped, limit).</summary>
    private bool RunTest(string className, string stage, JObject build, Rotation rotation, List<string>? consumables, int rounds, int seconds)
    {
        var key = $"{className}|{stage}|{(string?)build["name"]}|{rotation.Label}|{(consumables == null ? "-" : string.Join("+", consumables))}";
        var existing = Read(r => (string?)r["tests"]?[key]?["status"]);
        if (existing is "done" or "skipped")
            return true;
        if (Bot.ShouldExit || LimitReached())
            return false;

        var test = new JObject
        {
            ["class"] = className,
            ["stage"] = stage,
            ["build"] = build.DeepClone(),
            ["rotation"] = rotation.Label,
            ["consumables"] = consumables == null ? null : new JArray(consumables),
            ["startedUtc"] = DateTime.UtcNow.ToString("o")
        };
        Log($"Test {key}");

        List<string>? resolved = null;
        if (consumables != null)
        {
            resolved = ResolveConsumables(consumables, out var missing);
            if (resolved == null)
                return Skip(key, test, $"consumable(s) not available: {string.Join(", ", missing)}");
        }
        var gearProblem = PrepareGear(className, build, out var equipped);
        if (gearProblem != null)
            return Skip(key, test, gearProblem);
        test["equipped"] = equipped;
        if (!JoinBenchRoom(out var dummyId))
            return Skip(key, test, "the Testing Dummy room could not be joined");

        var roundsArray = new JArray();
        try
        {
            if (!StartRotation(className, rotation, resolved))
                return Skip(key, test, $"rotation {rotation.Label} could not start");
            for (var round = 1; round <= rounds && !Bot.ShouldExit; round++)
            {
                var result = RunRound(round, seconds, dummyId, resolved);
                roundsArray.Add(result);
                Log($"  round {round}/{rounds}: {(double?)result["dps"]:N0} DPS ({(double?)result["own"]?["dps"]:N0} own)");
            }
        }
        finally
        {
            StopRotation();
            LeaveCombat();
        }
        if (roundsArray.Count < rounds)
            return false; // stopped mid-test: nothing recorded, it runs again next time
        test["rounds"] = roundsArray;
        test["summary"] = Summary(roundsArray);
        test["status"] = "done";
        test["finishedUtc"] = DateTime.UtcNow.ToString("o");
        Update(r => { Tests(r)[key] = test; return 0; });
        _testsThisRun++;
        return true;
    }

    private bool Skip(string key, JObject test, string reason)
    {
        Log($"  skipped: {reason}");
        test["status"] = "skipped";
        test["note"] = reason;
        Update(r => { Tests(r)[key] = test; return 0; });
        return true;
    }

    private static JObject Summary(JArray rounds)
    {
        var dps = rounds.Select(r => (double?)r["dps"] ?? 0).ToList();
        var own = rounds.Select(r => (double?)r["own"]?["dps"] ?? 0).ToList();
        double Mean(List<double> v) => v.Count == 0 ? 0 : v.Average();
        double Stdev(List<double> v)
        {
            if (v.Count < 2) return 0;
            var m = v.Average();
            return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Count - 1));
        }
        long Sum(string path) => rounds.Sum(r => (long?)r.SelectToken(path) ?? 0);
        var hits = Sum("own.hits");
        var crits = Sum("own.crits");
        return new JObject
        {
            ["meanDps"] = Math.Round(Mean(dps), 1),
            ["stdevDps"] = Math.Round(Stdev(dps), 1),
            ["minDps"] = Math.Round(dps.DefaultIfEmpty(0).Min(), 1),
            ["maxDps"] = Math.Round(dps.DefaultIfEmpty(0).Max(), 1),
            ["meanOwnDps"] = Math.Round(Mean(own), 1),
            ["critRate"] = hits + crits > 0 ? Math.Round((double)crits / (hits + crits), 4) : 0,
            ["deaths"] = Sum("deaths"),
            ["dummyResets"] = Sum("dummyResets")
        };
    }

    // ---- gear ----

    /// <summary>
    /// Puts the build on: the class re-enhanced when its pattern differs, and the weapon, helm and cape of each slot's
    /// enhancement (one prepared item per enhancement). Null when ready, else why the test cannot run.
    /// </summary>
    private string? PrepareGear(string className, JObject build, out JObject equipped)
    {
        equipped = new JObject();
        if (!EquipClassItem(className))
            return $"{className} could not be equipped";
        var classEnh = build["class"] as JObject;
        if ((string?)classEnh?["pattern"] is { } pattern && Enum.TryParse<EnhancementType>(pattern, out var type))
        {
            var cls = Bot.Inventory.Items.FirstOrDefault(i => i.Name.Equals(className, StringComparison.OrdinalIgnoreCase));
            if (cls != null && cls.EnhancementPatternID != (int)type)
            {
                EnsureGold();
                Adv.EnhanceItem(className, type, CapeSpecial.None, HelmSpecial.None, WeaponSpecial.None, false, true);
                cls = Bot.Inventory.Items.FirstOrDefault(i => i.Name.Equals(className, StringComparison.OrdinalIgnoreCase));
                if (cls == null || cls.EnhancementPatternID != (int)type)
                    return $"the class could not be enhanced {pattern}";
            }
        }
        var classPattern = (string?)classEnh?["pattern"];
        foreach (var slot in new[] { "weapon", "helm", "cape" })
        {
            if (build[slot] is not JObject enh)
                continue;
            var item = PreparedItem(slot, (string?)enh["pattern"] ?? classPattern, (string?)enh["special"], out var problem);
            if (item == null)
                return problem;
            Unbank(item);
            Core.Equip(item);
            Bot.Wait.ForItemEquip(item);
            if (!Bot.Inventory.IsEquipped(item))
                return $"{item} could not be equipped";
        }
        foreach (var it in Bot.Inventory.Items.Where(i => i.Equipped && (i.Category == ItemCategory.Class || i.Category == ItemCategory.Helm ||
                     i.Category == ItemCategory.Cape || WeaponCategories.Contains(i.Category))))
            equipped[SlotOf(it.Category)] = new JObject
            {
                ["item"] = it.Name, ["pattern"] = it.EnhancementPatternID, ["proc"] = it.ProcID, ["level"] = it.EnhancementLevel
            };
        return null;
    }

    /// <summary>
    /// The item prepared for one enhancement ("weapon|Lucky|Spiral_Carve"), chosen once and kept in the results file:
    /// an item that already has it (free) or else any item of the slot, enhanced with it.
    /// </summary>
    private string? PreparedItem(string slot, string? pattern, string? special, out string? problem)
    {
        problem = null;
        if (special != null && ((_plan["excludedEnhancements"] as JArray)?.Any(x => string.Equals((string?)x, special, StringComparison.OrdinalIgnoreCase)) ?? false))
        {
            problem = $"{special} is excluded";
            return null;
        }
        // Only a plain enhancement and an Awe weapon special sit on a pattern; Forge-family specials (Ravenous, Vainglory,
        // a Forge helm…) are the same item whatever the class pattern is.
        if (special != null && !(slot == "weapon" && Enum.TryParse<WeaponSpecial>(special, out var ws) && ws <= WeaponSpecial.Powerword_Die && ws != WeaponSpecial.Forge))
            pattern = null;
        var key = $"{slot}|{pattern ?? "-"}|{special ?? "-"}";
        var known = Read(r => r["items"]?[key] as JObject);
        if ((string?)known?["state"] == "failed")
        {
            problem = (string?)known["note"];
            return null;
        }
        var assigned = Read(r => (r["items"] as JObject)?.Properties().Where(p => p.Name != key && (string?)p.Value["state"] == "ready")
            .Select(p => (string?)p.Value["item"]).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string?>());
        var itemName = (string?)known?["item"];
        var current = itemName == null ? null : FindItem(itemName);
        if (current != null && Matches(current, slot, pattern, special))
            return itemName;

        var candidates = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => SlotOf(i.Category) == slot && !i.Temp && (!i.Upgrade || Bot.Player.IsMember) && !assigned.Contains(i.Name))
            .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(i => Bot.Inventory.Items.Contains(i) ? 0 : 1).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var pick = candidates.FirstOrDefault(i => Matches(i, slot, pattern, special)) ?? (current != null && !assigned.Contains(current.Name) ? current : null)
                   ?? candidates.FirstOrDefault();
        if (pick == null)
        {
            problem = $"no free {slot} in inventory or bank for {pattern} {special}";
            return null;
        }
        if (!Matches(pick, slot, pattern, special))
        {
            Unbank(pick.Name);
            EnsureGold();
            Enhance(pick.Name, slot, pattern, special);
            var after = FindItem(pick.Name);
            if (after == null || !Matches(after, slot, pattern, special))
            {
                var why = $"{pick.Name} could not be enhanced {pattern} {special} (not unlocked, or not enough gold)";
                problem = why;
                Update(r => { Items(r)[key] = new JObject { ["item"] = pick.Name, ["state"] = "failed", ["note"] = why }; return 0; });
                return null;
            }
        }
        Update(r => { Items(r)[key] = new JObject { ["item"] = pick.Name, ["state"] = "ready" }; return 0; });
        Log($"  {key}: {pick.Name}");
        return pick.Name;
    }

    private void Enhance(string item, string slot, string? pattern, string? special)
    {
        var type = Enum.TryParse<EnhancementType>(pattern ?? "", out var t) ? t : EnhancementType.Lucky;
        var cape = slot == "cape" && Enum.TryParse<CapeSpecial>(special ?? "", out var c) ? c : CapeSpecial.None;
        var helm = slot == "helm" && Enum.TryParse<HelmSpecial>(special ?? "", out var h) ? h : HelmSpecial.None;
        var weapon = slot == "weapon" && Enum.TryParse<WeaponSpecial>(special ?? "", out var w) ? w : WeaponSpecial.None;
        Adv.EnhanceItem(item, type, cape, helm, weapon, false, true);
    }

    /// <summary>
    /// Has the item the enhancement? Helm/cape specials are pattern IDs, weapon specials proc IDs (CoreAdvanced enums);
    /// a weapon "Forge" is the Forge pattern without a proc; no special = the pattern itself.
    /// </summary>
    private static bool Matches(InventoryItem item, string slot, string? pattern, string? special)
    {
        if (item.EnhancementLevel <= 0)
            return false;
        var type = Enum.TryParse<EnhancementType>(pattern ?? "", out var t) ? (int?)t : null;
        if (special == null)
            return type != null && item.EnhancementPatternID == type && item.ProcID == 0;
        switch (slot)
        {
            case "helm":
                return Enum.TryParse<HelmSpecial>(special, out var h) && item.EnhancementPatternID == (int)h;
            case "cape":
                return Enum.TryParse<CapeSpecial>(special, out var c) && item.EnhancementPatternID == (int)c;
            default:
                if (!Enum.TryParse<WeaponSpecial>(special, out var w))
                    return false;
                if (w == WeaponSpecial.Forge)
                    return item.EnhancementPatternID == ForgePattern && item.ProcID is 0 or 1;
                // Awe specials (Spiral Carve … Powerword Die) sit on a pattern; Forge specials on the Forge pattern.
                return item.ProcID == (int)w && (w > WeaponSpecial.Powerword_Die || type == null || item.EnhancementPatternID == type);
        }
    }

    private static string SlotOf(ItemCategory c) =>
        c == ItemCategory.Helm ? "helm" : c == ItemCategory.Cape ? "cape" : c == ItemCategory.Class ? "class"
        : WeaponCategories.Contains(c) ? "weapon" : "other";

    private InventoryItem? FindItem(string name) =>
        Bot.Inventory.Items.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? Bot.Bank.Items.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private bool EquipClassItem(string className)
    {
        if (Bot.Player.CurrentClass?.Name.Equals(className, StringComparison.OrdinalIgnoreCase) == true)
            return true;
        LeaveCombat();
        Unbank(className);
        Core.Equip(className);
        Bot.Wait.ForItemEquip(className);
        return Bot.Player.CurrentClass?.Name.Equals(className, StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>Brings an item from the bank; with a full inventory, first sends back what the bench took out and no longer wears.</summary>
    private void Unbank(string item)
    {
        if (Bot.Inventory.Contains(item) || !Bot.Bank.Contains(item))
            return;
        if (Bot.Inventory.FreeSlots < 1)
        {
            var back = _pulledFromBank.Where(n => Bot.Inventory.Contains(n) && !Bot.Inventory.IsEquipped(n)).ToArray();
            if (back.Length > 0)
            {
                Core.ToBank(back);
                foreach (var b in back)
                    _pulledFromBank.Remove(b);
            }
        }
        Core.Unbank(item);
        if (Bot.Inventory.Contains(item))
            _pulledFromBank.Add(item);
    }

    private void EnsureGold()
    {
        var reserve = Bot.Config!.Get<int>("GoldReserve");
        if (Bot.Player.Gold >= reserve || Bot.ShouldExit)
            return;
        Log($"Gold below {reserve:N0}: running Farm/GoldFarm.cs.");
        StopRotation();
        new GoldFarm().DoFarmGold();
    }

    // ---- consumables ----

    /// <summary>The item to use for each name of a set (as written, then the plan's aliases), stocked up; null when one is missing.</summary>
    private List<string>? ResolveConsumables(List<string> names, out List<string> missing)
    {
        missing = new List<string>();
        var aliases = _plan["consumableAliases"] as JObject;
        var resolved = new List<string>();
        foreach (var name in names)
        {
            var candidates = new[] { name }.Concat((aliases?[name] as JArray)?.Select(a => (string?)a).Where(a => a != null).Select(a => a!) ?? Enumerable.Empty<string>()).ToList();
            var item = candidates.FirstOrDefault(c => Owned(c) > 0) ?? candidates.FirstOrDefault(c => Craftable.Contains(c));
            if (item == null || !Stock(item))
            {
                missing.Add(name);
                continue;
            }
            resolved.Add(item);
        }
        return missing.Count == 0 ? resolved : null;
    }

    private int Owned(string item) => Bot.Inventory.GetQuantity(item) + Bot.Bank.GetQuantity(item);

    /// <summary>Below the stock option: crafted up to the max stack with PotionBuyer (one item, its own path). True when some is owned.</summary>
    private bool Stock(string item)
    {
        var have = Owned(item);
        if (have < Bot.Config!.Get<int>("ConsumableStock") && Craftable.Contains(item))
        {
            var max = Bot.Inventory.TryGetItem(item, out var inv) && inv != null ? inv.MaxStack
                : Bot.Bank.TryGetItem(item, out var bank) && bank != null ? bank.MaxStack : 300;
            var quant = Math.Clamp(max, 1, 300); // PotionBuyer accepts 1-300
            Log($"  crafting {item} up to {quant} (PotionBuyer).");
            EnsureGold();
            StopRotation();
            new PotionBuyer().INeedYourStrongestPotions(new[] { item }, null, quant, Bot.Config!.Get<bool>("BuyReagents"), true);
        }
        Unbank(item);
        return Bot.Inventory.GetQuantity(item) > 0;
    }

    private static string AuraOf(string item) => PotionAuras.TryGetValue(item, out var a) ? a : item;

    /// <summary>
    /// Long buffs (tonics, elixirs, food) before a round, so the round never swaps the slot-5 item: each one whose aura has
    /// less than the round left is used again (equip the usable item, skill 5, the CoreLoneWolf UsePotion steps). The combat
    /// potion is equipped last and kept up during the round.
    /// </summary>
    private void ApplyLongConsumables(List<string> items, int seconds, JObject used)
    {
        foreach (var item in items.Where(i => !CombatPotions.Contains(i)))
        {
            var aura = Bot.Self.GetAura(AuraOf(item));
            if (aura != null && aura.ExpiresAt - DateTimeOffset.Now > TimeSpan.FromSeconds(seconds + 10))
                continue;
            UseConsumable(item, used);
        }
        var combat = items.FirstOrDefault(i => CombatPotions.Contains(i));
        if (combat != null && !Bot.Inventory.IsEquipped(combat))
        {
            Bot.Inventory.EquipUsableItem(combat);
            Bot.Wait.ForItemEquip(combat);
        }
    }

    private void UseConsumable(string item, JObject used)
    {
        if (!Bot.Inventory.Contains(item))
            return;
        if (!Bot.Inventory.IsEquipped(item))
        {
            Bot.Inventory.EquipUsableItem(item);
            Bot.Wait.ForItemEquip(item);
            Bot.Sleep(2000);
        }
        var before = Bot.Self.Auras.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var quantity = Bot.Inventory.GetQuantity(item);
        Bot.Skills.UseSkill(5);
        Bot.Sleep(1500);
        if (Bot.Inventory.GetQuantity(item) < quantity)
            used[item] = ((int?)used[item] ?? 0) + (quantity - Bot.Inventory.GetQuantity(item));
        // The aura an item gives, learned when it is not in CoreLoneWolf's list (recorded with the round).
        var gained = Bot.Self.Auras.Select(a => a.Name).Where(n => !before.Contains(n)).ToList();
        if (gained.Count == 1 && !PotionAuras.ContainsKey(item) && !gained[0].Equals(item, StringComparison.OrdinalIgnoreCase))
            PotionAuras[item] = gained[0];
    }

    /// <summary>CoreLoneWolf.MaintainPotion: skill 5 again when the combat potion's aura has under 5 s left.</summary>
    private void MaintainCombatPotion(List<string>? items, JObject used)
    {
        var combat = items?.FirstOrDefault(i => CombatPotions.Contains(i));
        if (combat == null || !Bot.Player.Alive || !Bot.Inventory.IsEquipped(combat) || !Bot.Skills.CanUseSkill(5))
            return;
        var aura = Bot.Self.GetAura(AuraOf(combat));
        if (aura != null && aura.ExpiresAt - DateTimeOffset.Now > TimeSpan.FromSeconds(5))
            return;
        var quantity = Bot.Inventory.GetQuantity(combat);
        if (Bot.Skills.UseSkill(5))
        {
            Bot.Sleep(300);
            if (Bot.Inventory.GetQuantity(combat) < quantity)
                used[combat] = ((int?)used[combat] ?? 0) + (quantity - Bot.Inventory.GetQuantity(combat));
        }
    }

    // ---- rotation ----

    private Rotation? _running;

    private bool StartRotation(string className, Rotation rotation, List<string>? consumables)
    {
        StopRotation();
        switch (rotation.Kind)
        {
            case "advanced":
                Bot.Skills.StartAdvanced(className, rotation.Mode!, false);
                break;
            case "combo":
                Bot.Skills.StartAdvanced(rotation.Skills!, 250, SkillUseMode.WaitForCooldown);
                break;
            case "lonewolf":
                _lw ??= new CoreLoneWolf();
                if (!_lw.ValidateFunctionBasedSkillsDisabled())
                    return false;
                var p = rotation.Preset!;
                _lw.StartSkillEngine(p.Skills, "ClassBench", false, "ClassBench", p.SkillMode);
                break;
            default:
                return false;
        }
        _running = rotation;
        return true;
    }

    private void StopRotation()
    {
        if (_running == null)
            return;
        if (_running.Kind == "lonewolf")
            _lw?.StopSkillEngine();
        else
            Bot.Skills.Stop();
        _running = null;
    }

    // ---- rounds ----

    /// <summary>Always a private room, like the harvester (map-&lt;number&gt;); the dummy is found by name in the plan's cell.</summary>
    private bool JoinBenchRoom(out int dummyId)
    {
        dummyId = 0;
        var map = (string?)_plan["map"] ?? "classhall";
        var cell = (string?)_plan["cell"] ?? "r4";
        var pad = (string?)_plan["pad"] ?? "Left";
        var monster = (string?)_plan["monster"] ?? "Testing Dummy";
        for (var attempt = 0; attempt < 3 && !Bot.ShouldExit; attempt++)
        {
            if (!string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase) || !Bot.Map.Loaded || Bot.Map.PlayerCount > 1)
            {
                LeaveCombat();
                Bot.Map.Join($"{map}-{_rooms.Next(10_000, 99_999)}", cell, pad);
                Bot.Wait.ForMapLoad(map, 20);
            }
            if (!string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase))
            {
                Bot.Map.Jump(cell, pad);
                Bot.Wait.ForCellChange(cell);
            }
            var dummy = Bot.Monsters.MapMonsters.FirstOrDefault(m => m.Name.Equals(monster, StringComparison.OrdinalIgnoreCase) &&
                                                                     m.Cell.Equals(cell, StringComparison.OrdinalIgnoreCase));
            if (dummy != null)
            {
                dummyId = dummy.MapID;
                return true;
            }
            Bot.Sleep(3000);
        }
        return false;
    }

    private JObject RunRound(int round, int seconds, int dummyId, List<string>? consumables)
    {
        var used = new JObject();
        LeaveCombat();
        var resetWaited = WaitForDummyReset(dummyId);
        if (consumables != null)
            ApplyLongConsumables(consumables, seconds, used);
        var stats = Bot.Player.Stats;
        var result = new JObject
        {
            ["round"] = round,
            ["dummyWasFull"] = resetWaited,
            ["stats"] = stats == null ? null : new JObject
            {
                ["haste"] = stats.Haste, ["str"] = stats.Strength, ["int"] = stats.Intellect, ["dex"] = stats.Dexterity,
                ["wis"] = stats.Wisdom, ["end"] = stats.Endurance, ["luck"] = stats.Luck, ["ap"] = stats.AttackPower,
                ["sp"] = stats.SpellPower, ["crit"] = stats.CriticalChance, ["critMultiplier"] = stats.CriticalMultiplier,
                ["evasion"] = stats.EvasionChance
            }
        };

        result["stu"] = StartStuRound();
        var acc = new RoundAccumulator();
        var selfAuras = new Dictionary<string, AuraTrack>(StringComparer.OrdinalIgnoreCase);
        var targetAuras = new Dictionary<string, AuraTrack>(StringComparer.OrdinalIgnoreCase);
        long hpDamage = 0;
        int resets = 0, deaths = 0, dummyDeaths = 0;
        var lastHp = DummyHp(dummyId);
        var started = DateTime.UtcNow;
        var aliveMs = 0.0;
        lock (_accLock)
            _acc = acc;
        try
        {
            Bot.Combat.Attack(dummyId);
            var last = started;
            while (!Bot.ShouldExit && (DateTime.UtcNow - started).TotalSeconds < seconds)
            {
                Bot.Sleep(1000);
                var now = DateTime.UtcNow;
                if (!Bot.Player.Alive)
                {
                    deaths++;
                    if (!WaitForRespawn())
                        break;
                    if (_running != null)
                    {
                        var rotation = _running;
                        StartRotation(Bot.Player.CurrentClass?.Name ?? "", rotation, consumables);
                    }
                    Bot.Map.Jump((string?)_plan["cell"] ?? "r4", (string?)_plan["pad"] ?? "Left");
                    lastHp = DummyHp(dummyId);
                    last = DateTime.UtcNow;
                    continue;
                }
                aliveMs += (now - last).TotalMilliseconds;
                last = now;
                if (!Bot.Player.HasTarget)
                    Bot.Combat.Attack(dummyId);
                var hp = DummyHp(dummyId);
                if (hp >= 0 && lastHp >= 0)
                {
                    if (hp < lastHp)
                        hpDamage += lastHp - hp;
                    else if (hp > lastHp)
                        resets++;
                }
                if (hp == 0)
                    dummyDeaths++;
                lastHp = hp;
                Track(selfAuras, Bot.Self.Auras, n => Bot.Self.GetAuraStacks(n));
                Track(targetAuras, Bot.Target.Auras, n => Bot.Target.GetAuraStacks(n));
                MaintainCombatPotion(consumables, used);
            }
        }
        finally
        {
            lock (_accLock)
                _acc = null;
        }
        var elapsed = Math.Max(1, (DateTime.UtcNow - started).TotalSeconds);
        result["seconds"] = Math.Round(elapsed, 1);
        result["aliveSeconds"] = Math.Round(aliveMs / 1000, 1);
        result["hpDamage"] = hpDamage;
        result["dps"] = Math.Round(hpDamage / elapsed, 1);
        result["dummyResets"] = resets;
        result["dummyDeaths"] = dummyDeaths;
        result["deaths"] = deaths;
        result["own"] = acc.ToJson(elapsed);
        result["otherPlayersDamage"] = acc.OtherDamage;
        result["selfAuras"] = AuraJson(selfAuras);
        result["targetAuras"] = AuraJson(targetAuras);
        result["consumablesUsed"] = used;
        result["stuChanges"] = EndStuRound();
        return result;
    }

    private int DummyHp(int dummyId) =>
        Bot.Monsters.MapMonsters.FirstOrDefault(m => m.MapID == dummyId)?.HP ?? -1;

    /// <summary>The dummy resets when nobody targets it: wait (up to 30 s) until it is full again.</summary>
    private bool WaitForDummyReset(int dummyId)
    {
        for (var waited = 0; waited < 30_000 && !Bot.ShouldExit; waited += 1000)
        {
            var m = Bot.Monsters.MapMonsters.FirstOrDefault(x => x.MapID == dummyId);
            if (m == null || m.HP >= m.MaxHP)
                return m != null;
            Bot.Sleep(1000);
        }
        return false;
    }

    private sealed class AuraTrack
    {
        public int Seconds;
        public int MaxStacks;
        public double MaxValue;
        public int MaxDuration;
    }

    private static void Track(Dictionary<string, AuraTrack> tracks, IEnumerable<Skua.Core.Models.Auras.Aura>? auras, Func<string, int> stacks)
    {
        if (auras == null)
            return;
        foreach (var a in auras.Where(a => !string.IsNullOrEmpty(a.Name)).GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
        {
            if (!tracks.TryGetValue(a.Name, out var t))
                tracks[a.Name] = t = new AuraTrack();
            t.Seconds++;
            t.MaxValue = Math.Max(t.MaxValue, a.Value);
            t.MaxDuration = Math.Max(t.MaxDuration, a.Duration);
            try { t.MaxStacks = Math.Max(t.MaxStacks, stacks(a.Name)); } catch { }
        }
    }

    private static JObject AuraJson(Dictionary<string, AuraTrack> tracks) =>
        new(tracks.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Select(t => new JProperty(t.Key, new JObject
        {
            ["seconds"] = t.Value.Seconds, ["maxStacks"] = t.Value.MaxStacks, ["maxValue"] = t.Value.MaxValue, ["maxDuration"] = t.Value.MaxDuration
        })));

    // ---- combat packets (own hits, crits, damage per skill) ----

    private readonly object _accLock = new();
    private RoundAccumulator? _acc;

    private sealed class SkillTrack
    {
        public long Hits, Crits, Misses, Dodges, Damage;
    }

    private sealed class RoundAccumulator
    {
        public readonly Dictionary<string, SkillTrack> BySkill = new(StringComparer.Ordinal);
        public long DotDamage, DotTicks, OtherDamage;

        public SkillTrack Skill(string actRef)
        {
            if (!BySkill.TryGetValue(actRef, out var s))
                BySkill[actRef] = s = new SkillTrack();
            return s;
        }

        public JObject ToJson(double seconds)
        {
            var hits = BySkill.Values.Sum(s => s.Hits);
            var crits = BySkill.Values.Sum(s => s.Crits);
            var damage = BySkill.Values.Sum(s => s.Damage) + DotDamage;
            return new JObject
            {
                ["damage"] = damage,
                ["dps"] = Math.Round(damage / Math.Max(1, seconds), 1),
                ["hits"] = hits,
                ["crits"] = crits,
                ["misses"] = BySkill.Values.Sum(s => s.Misses),
                ["dodged"] = BySkill.Values.Sum(s => s.Dodges),
                ["dotDamage"] = DotDamage,
                ["dotTicks"] = DotTicks,
                ["bySkill"] = new JObject(BySkill.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new JProperty(k.Key, new JObject
                {
                    ["hits"] = k.Value.Hits, ["crits"] = k.Value.Crits, ["misses"] = k.Value.Misses, ["dodged"] = k.Value.Dodges, ["damage"] = k.Value.Damage
                })))
            };
        }
    }

    /// <summary>
    /// "ct" packets, keys as in the SkuaSim Collector's samples: sarsa[].a[] (cInf caster, tInf "m:&lt;id&gt;", type
    /// hit/crit/miss/dodge, hp, actRef aa/a1-a4/p&lt;proc&gt;) and sara[].actionResult with typ "d" (DoT ticks). Only the
    /// counts are kept; the player is matched in memory by entity ID or name and never written.
    /// </summary>
    private void OnPacket(dynamic packet)
    {
        try
        {
            string? type = packet["params"]?.type;
            if (type != "json")
                return;
            string json = Convert.ToString(packet["params"].dataObj);
            JObject data = JObject.Parse(json);
            var cmd = (string?)data["cmd"];
            if (cmd == "stu")
            {
                MergeStu(data);
                return;
            }
            if (cmd != "ct" || _acc == null)
                return;
            var selfId = $"p:{Bot.Player.ID}";
            var selfName = $"p:{Bot.Player.Username}";
            bool IsSelf(string? c) => c != null && (c.Equals(selfId, StringComparison.OrdinalIgnoreCase) || c.Equals(selfName, StringComparison.OrdinalIgnoreCase));
            lock (_accLock)
            {
                var acc = _acc;
                if (acc == null)
                    return;
                if (data["sarsa"] is JArray sarsa)
                    foreach (var cast in sarsa.OfType<JObject>())
                    {
                        var caster = (string?)cast["cInf"];
                        if (cast["a"] is not JArray actions)
                            continue;
                        foreach (var act in actions.OfType<JObject>())
                        {
                            if (!((string?)act["tInf"] ?? "").StartsWith("m:", StringComparison.OrdinalIgnoreCase))
                                continue;
                            var hp = (long?)act["hp"] ?? 0;
                            if (!IsSelf((string?)act["cInf"] ?? caster))
                            {
                                if (hp > 0) acc.OtherDamage += hp;
                                continue;
                            }
                            var s = acc.Skill((string?)act["actRef"] ?? "?");
                            switch (((string?)act["type"] ?? "hit").ToLowerInvariant())
                            {
                                case "crit": s.Crits++; s.Damage += Math.Max(0, hp); break;
                                case "miss": s.Misses++; break;
                                case "dodge": s.Dodges++; break;
                                case "none": break;
                                default: s.Hits++; s.Damage += Math.Max(0, hp); break;
                            }
                        }
                    }
                if (data["sara"] is JArray sara)
                    foreach (var entry in sara.OfType<JObject>())
                    {
                        var act = entry["actionResult"] as JObject ?? entry;
                        if ((string?)act["typ"] != "d" || !((string?)act["tInf"] ?? "").StartsWith("m:", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var hp = (long?)act["hp"] ?? 0;
                        if (hp <= 0)
                            continue;
                        if (IsSelf((string?)act["cInf"]))
                        {
                            acc.DotDamage += hp;
                            acc.DotTicks++;
                        }
                        else
                            acc.OtherDamage += hp;
                    }
            }
        }
        catch
        {
            // A packet the bench does not understand is ignored; the round still has the dummy's HP.
        }
    }

    // ---- stu: the character's stat totals (what the client's Stats Overview is built from) ----

    // The server sends only the keys that changed (SkuaSim Collector census: most stu packets carry one or two keys), so
    // the bench merges them like the Collector does. Keys are kept as sent ("$STR", "$cai", "_INT"…); tempSta and wDPS
    // arrive with the full packets.
    private readonly Dictionary<string, double> _sta = new(StringComparer.Ordinal);
    private JObject? _tempSta;
    private int? _wDps;
    private Dictionary<string, (double Min, double Max)>? _staRange;

    private void MergeStu(JObject data)
    {
        if (data["sta"] is not JObject sta)
            return;
        var uid = (int?)data["uid"] ?? 0;
        if (uid > 0 && uid != Bot.Player.ID)
            return;
        lock (_accLock)
        {
            foreach (var p in sta.Properties())
            {
                if (p.Name.Length < 2 || (p.Name[0] != '$' && p.Name[0] != '_') || p.Value.Type is not (JTokenType.Integer or JTokenType.Float))
                    continue;
                var v = p.Value.Value<double>();
                _sta[p.Name] = v;
                if (_staRange != null)
                    _staRange[p.Name] = _staRange.TryGetValue(p.Name, out var r) ? (Math.Min(r.Min, v), Math.Max(r.Max, v)) : (v, v);
            }
            if (data["tempSta"] is JObject temp)
                _tempSta = (JObject)temp.DeepClone();
            if (data["wDPS"] is { Type: JTokenType.Integer or JTokenType.Float } w)
                _wDps = (int)Math.Round(w.Value<double>());
        }
    }

    /// <summary>The merged stu state when a round starts, and from now on the range of every key that changes.</summary>
    private JObject? StartStuRound()
    {
        lock (_accLock)
        {
            _staRange = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
            if (_sta.Count == 0)
                return null;
            return new JObject
            {
                ["sta"] = new JObject(_sta.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new JProperty(p.Key, p.Value))),
                ["tempSta"] = _tempSta?.DeepClone(),
                ["wDPS"] = _wDps
            };
        }
    }

    /// <summary>The keys that changed during the round (buffs, debuffs, consumables), with the lowest and highest value.</summary>
    private JObject EndStuRound()
    {
        lock (_accLock)
        {
            var range = _staRange ?? new Dictionary<string, (double, double)>();
            _staRange = null;
            return new JObject(range.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new JProperty(p.Key, new JObject { ["min"] = p.Value.Min, ["max"] = p.Value.Max })));
        }
    }

    // ---- movement / death ----

    private void LeaveCombat()
    {
        if (!Bot.Player.InCombat)
            return;
        Bot.Combat.CancelTarget();
        Bot.Map.Jump(Bot.Player.Cell, Bot.Player.Pad);
        Bot.Wait.ForCombatExit(10);
    }

    private bool WaitForRespawn()
    {
        for (var waited = 0; waited < 60_000 && !Bot.ShouldExit && !Bot.Player.Alive; waited += 500)
            Bot.Sleep(500);
        return Bot.Player.Alive;
    }

    // ---- results file (one per plan folder, under one mutex) ----

    private static JObject ClassEntry(JObject results, string className)
    {
        if (results["classes"] is not JObject classes)
            results["classes"] = classes = new JObject();
        if (classes[className] is not JObject entry)
            classes[className] = entry = new JObject();
        return entry;
    }

    private static JObject Tests(JObject results) =>
        results["tests"] as JObject ?? (JObject)(results["tests"] = new JObject());

    private static JObject Items(JObject results) =>
        results["items"] as JObject ?? (JObject)(results["items"] = new JObject());

    private T Read<T>(Func<JObject, T> read)
    {
        _lock!.WaitOne();
        try
        {
            return read(Load());
        }
        finally
        {
            _lock.ReleaseMutex();
        }
    }

    private T Update<T>(Func<JObject, T> change)
    {
        _lock!.WaitOne();
        try
        {
            var results = Load();
            var value = change(results);
            var tmp = _resultsPath + ".tmp";
            File.WriteAllText(tmp, results.ToString(Formatting.Indented));
            File.Move(tmp, _resultsPath, true);
            return value;
        }
        finally
        {
            _lock.ReleaseMutex();
        }
    }

    private JObject Load() => File.Exists(_resultsPath) ? JObject.Parse(File.ReadAllText(_resultsPath)) : new JObject();

    private static string Key(string? name) => new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static string Signature(JObject build) =>
        $"{build["class"]?.ToString(Formatting.None)}|{build["weapon"]?.ToString(Formatting.None)}|{build["helm"]?.ToString(Formatting.None)}|{build["cape"]?.ToString(Formatting.None)}";

    private void Log(string message) => Core.Logger(message, "ClassBench");
}
