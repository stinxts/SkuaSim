using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkuaSim.Core.Data;

/// <summary>
/// The work list of <c>tools/skua/SkuaSim_ClassBench.cs</c>, written by <c>skuasim bench-plan</c>: the target and the
/// fixed round settings (user decision: 10 rounds × 2 min on the classhall Testing Dummy), and per class of the user's
/// classes guide the enhancement builds, consumable sets and explicit combos to test. What the account owns, its
/// AdvancedSkills.json modes and the UltrasLW presets are read by the Skua script itself at run time.
/// </summary>
public sealed class ClassBenchPlan
{
    public const string DefaultFileName = "class_bench_plan.json";
    public const int CurrentVersion = 1;

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkuaSim Bench");

    /// <summary>User decision (2026-11-28): Hearty is a rarely used reputation grind, Acheron needs real money.</summary>
    public static readonly string[] ExcludedSpecials = { "Acheron", "Hearty" };

    /// <summary>
    /// The guide names some consumables by a short name; CoreLoneWolf and PotionBuyer craft the Potent / Unstable items.
    /// The Skua script tries the name as written first, then these (unverified mapping, editable in the plan file).
    /// </summary>
    public static readonly Dictionary<string, string[]> DefaultConsumableAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Battle Elixir"] = new[] { "Potent Battle Elixir", "Unstable Battle Elixir" },
        ["Malevolence Elixir"] = new[] { "Potent Malevolence Elixir" },
        ["Destruction Elixir"] = new[] { "Potent Destruction Elixir" },
        ["Revitalize Elixir"] = new[] { "Potent Revitalize Elixir" },
        ["Keen Elixir"] = new[] { "Unstable Keen Elixir" },
        ["Divine Elixir"] = new[] { "Unstable Divine Elixir" },
        ["Honor Potion"] = new[] { "Potent Honor Potion" },
        ["Potent Honor"] = new[] { "Potent Honor Potion" }
    };

    public int Version { get; set; } = CurrentVersion;
    public DateTime CreatedUtc { get; set; }
    /// <summary>File name of the guide (no folder: the path is the user's).</summary>
    public string Guide { get; set; } = "";
    public string Map { get; set; } = "classhall";
    public string Cell { get; set; } = "r4";
    public string Pad { get; set; } = "Left";
    public string Monster { get; set; } = "Testing Dummy";
    public int Rounds { get; set; } = 10;
    public int RoundSeconds { get; set; } = 120;
    public List<string> ExcludedEnhancements { get; set; } = ExcludedSpecials.ToList();
    public Dictionary<string, string[]> ConsumableAliases { get; set; } = new(DefaultConsumableAliases, StringComparer.OrdinalIgnoreCase);
    public List<BenchClass> Classes { get; set; } = new();
    /// <summary>Guide texts that name no known enhancement ("sheet / build / slot: text"), and sheets in neither layout.</summary>
    public List<string> Unread { get; set; } = new();

    public static ClassBenchPlan Build(GuideReadResult guide, string guideFileName, DateTime nowUtc)
    {
        var plan = new ClassBenchPlan { CreatedUtc = nowUtc, Guide = guideFileName };
        plan.Unread.AddRange(guide.Unread.Select(s => $"{s}: neither sheet layout"));
        var byKey = new Dictionary<string, BenchClass>(StringComparer.Ordinal);
        BenchClass Get(string name, string sheet)
        {
            var key = NameKey(name);
            if (!byKey.TryGetValue(key, out var bc))
            {
                byKey[key] = bc = new BenchClass { Name = name, Sheet = sheet };
                plan.Classes.Add(bc);
            }
            return bc;
        }

        foreach (var cls in guide.Classes)
        {
            var bc = Get(cls.Name, cls.Sheet);
            if (!NameKey(cls.Sheet).Equals(NameKey(cls.Name), StringComparison.Ordinal) && !bc.Names.Contains(cls.Sheet, StringComparer.OrdinalIgnoreCase))
                bc.Names.Add(cls.Sheet);
            bc.Role = cls.Role;
            foreach (var (k, v) in cls.Ratings)
                bc.Ratings[k] = v;
            foreach (var b in cls.Builds)
                AddBuild(plan, bc, b);
            foreach (var set in cls.ConsumableSets)
                if (!bc.ConsumableSets.Any(s => s.SequenceEqual(set, StringComparer.OrdinalIgnoreCase)))
                    bc.ConsumableSets.Add(set);
            foreach (var combo in cls.Combos.Where(c => !bc.Combos.Contains(c)))
                bc.Combos.Add(combo);
        }
        foreach (var cb in guide.ChronoIndex)
            AddBuild(plan, Get(cb.ClassName, ClassGuide.ChronoIndexSheet), cb.Build);
        plan.Classes.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return plan;
    }

    private static void AddBuild(ClassBenchPlan plan, BenchClass bc, GuideBuild b)
    {
        var build = new BenchBuild { Name = b.Name };
        foreach (var (slot, enh) in b.Slots())
        {
            if (enh.Unknown)
            {
                plan.Unread.Add($"{bc.Sheet} / {b.Name} / {slot}: {enh.Raw}");
                continue;
            }
            var e = new BenchEnhancement { Pattern = enh.Pattern, Special = enh.Special };
            switch (slot)
            {
                case GuideSlot.Class: build.Class = e; break;
                case GuideSlot.Weapon: build.Weapon = e; break;
                case GuideSlot.Helm: build.Helm = e; break;
                case GuideSlot.Cape: build.Cape = e; break;
            }
        }
        build.Consumables = b.Consumables.ToList();
        var excluded = build.Specials().FirstOrDefault(s => ExcludedSpecials.Contains(s, StringComparer.OrdinalIgnoreCase));
        if (excluded != null)
        {
            bc.Skipped.Add($"{b.Name}: uses {excluded} (excluded)");
            return;
        }
        if (build.Class == null && build.Weapon == null && build.Helm == null && build.Cape == null)
            return;
        var signature = build.Signature();
        var same = bc.Builds.FirstOrDefault(x => x.Signature() == signature);
        if (same != null)
        {
            if (!same.AlsoNamed.Contains(b.Name) && same.Name != b.Name)
                same.AlsoNamed.Add(b.Name);
            return;
        }
        bc.Builds.Add(build);
    }

    /// <summary>Class name key: letters and digits only, lowercase ("King's Echo" = "Kings Echo").</summary>
    public static string NameKey(string name) =>
        new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ClassBenchPlan FromJson(string json) =>
        JsonSerializer.Deserialize<ClassBenchPlan>(json, Json) ?? new ClassBenchPlan();
}

public sealed class BenchClass
{
    public string Name { get; set; } = "";
    /// <summary>Other names of the class in the guide (sheet name when it differs from the title).</summary>
    public List<string> Names { get; set; } = new();
    public string Sheet { get; set; } = "";
    public string Role { get; set; } = "";
    public Dictionary<string, int> Ratings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<BenchBuild> Builds { get; set; } = new();
    public List<List<string>> ConsumableSets { get; set; } = new();
    /// <summary>Skua skill strings from the guide's explicit combos.</summary>
    public List<string> Combos { get; set; } = new();
    /// <summary>Guide builds left out, with the reason.</summary>
    public List<string> Skipped { get; set; } = new();
}

public sealed class BenchBuild
{
    public string Name { get; set; } = "";
    public List<string> AlsoNamed { get; set; } = new();
    public BenchEnhancement? Class { get; set; }
    public BenchEnhancement? Weapon { get; set; }
    public BenchEnhancement? Helm { get; set; }
    public BenchEnhancement? Cape { get; set; }
    public List<string> Consumables { get; set; } = new();

    public IEnumerable<string> Specials() =>
        new[] { Weapon?.Special, Helm?.Special, Cape?.Special }.Where(s => s != null).Select(s => s!);

    public string Signature() => $"{Class}|{Weapon}|{Helm}|{Cape}";
}

public sealed class BenchEnhancement
{
    /// <summary>CoreAdvanced EnhancementType name, or null (Forge-family special).</summary>
    public string? Pattern { get; set; }
    /// <summary>CoreAdvanced WeaponSpecial / HelmSpecial / CapeSpecial name, or null.</summary>
    public string? Special { get; set; }

    public override string ToString() => $"{Pattern}{(Pattern != null && Special != null ? " " : "")}{Special}";
}
