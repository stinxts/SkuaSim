using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Compilation;

/// <summary>A monster the script fights. <see cref="Monster"/> null: only the map is named; <see cref="MapId"/>: the monster is named by its place in the map.</summary>
public sealed record MonsterUse(string Map, string? Monster, int? MapId, string? Item);

/// <summary>A shop the script loads; <see cref="Item"/> null: more than one of its items (a merge script).</summary>
public sealed record ShopUse(int ShopId, string? Map, string? Item);

/// <summary>A call whose map, monster or shop is only known when the script runs.</summary>
public sealed record UnresolvedUse(string Call, string File, int Line);

/// <summary>What a script uses, read from its text.</summary>
public sealed class ScriptUses
{
    public required string ScriptPath { get; init; }
    public bool HasScriptMain { get; init; }
    public IReadOnlyList<MonsterUse> Monsters { get; init; } = [];
    public IReadOnlyList<ShopUse> Shops { get; init; } = [];
    public IReadOnlyList<UnresolvedUse> Unresolved { get; init; } = [];
    /// <summary>Included files that do not exist.</summary>
    public IReadOnlyList<string> MissingIncludes { get; init; } = [];
    /// <summary>The method of the script that waits for other accounts; null when it needs none.</summary>
    public string? WaitsForOthers { get; init; }
    /// <summary>Changes when the script or a file it includes changes; the same in every process.</summary>
    public int SourceHash { get; init; }
}

/// <summary>
/// Reads what scripts use without running or compiling them: the literals of the CoreBots, CoreStory and CoreAdvanced calls that name a map, a
/// monster or a shop, in the methods the script can reach from ScriptMain. A library holds the farms of hundreds of scripts, so only reached
/// methods count; a call is followed by the declared type of what it is called on and by the method's name (all overloads together), so a
/// little more than the script really runs can be in it. Files are read once. Thread-safe.
/// </summary>
public sealed class ScriptUseReader
{
    private const string Init = "<init>";

    private readonly IncludeResolver _resolver;
    private readonly ConcurrentDictionary<string, Lazy<FileUses>> _files = new(StringComparer.OrdinalIgnoreCase);

    public ScriptUseReader(SkuaInstallation installation, IEnumerable<string>? includeRoots = null) =>
        _resolver = new IncludeResolver(installation.UserDataDirectory, installation.ScriptsDirectory, includeRoots);

    private sealed record FileUses(string Path, int Hash, IReadOnlyList<string> Includes, IReadOnlyList<string> Missing, IReadOnlyList<ClassUses> Classes);

    private sealed class ClassUses
    {
        public required string Name { get; init; }
        public required string File { get; init; }
        public List<string> Bases { get; } = [];
        /// <summary>Fields, properties: their type.</summary>
        public Dictionary<string, string> Types { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, MemberUses> Members { get; } = new(StringComparer.Ordinal);

        public MemberUses Member(string name) => Members.TryGetValue(name, out var member) ? member : Members[name] = new MemberUses();
    }

    private sealed class MemberUses
    {
        /// <summary>What it refers to: a type or a variable (null: this class), and a name.</summary>
        public HashSet<(string? On, string Name)> Calls { get; } = [];
        public Dictionary<string, string> Locals { get; } = new(StringComparer.Ordinal);
        public List<MonsterUse> Monsters { get; } = [];
        public List<ShopUse> Shops { get; } = [];
        public List<UnresolvedUse> Unresolved { get; } = [];
    }

    // ---------------------------------------------------------------- what the script reaches

    public ScriptUses Read(string scriptPath)
    {
        var main = Path.GetFullPath(scriptPath);
        var files = new List<FileUses>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { main };
        var open = new Queue<string>([main]);
        while (open.TryDequeue(out var path))
        {
            var file = _files.GetOrAdd(path, p => new Lazy<FileUses>(() => ReadFile(p))).Value;
            files.Add(file);
            foreach (var include in file.Includes)
                if (seen.Add(include))
                    open.Enqueue(include);
        }

        var classes = new Dictionary<string, ClassUses>(StringComparer.Ordinal);
        foreach (var cls in files.SelectMany(f => f.Classes))
            classes.TryAdd(cls.Name, cls);

        var start = files[0].Classes.FirstOrDefault(c => c.Members.ContainsKey("ScriptMain"));
        var monsters = new HashSet<MonsterUse>();
        var shops = new HashSet<ShopUse>();
        var unresolved = new HashSet<UnresolvedUse>();
        string? others = null;
        var done = new HashSet<(ClassUses, string)>();
        var work = new Stack<(ClassUses Class, string Member)>();

        void Reach(ClassUses cls, string member)
        {
            for (ClassUses? at = cls; at != null; at = at.Bases.Select(b => classes.GetValueOrDefault(b)).FirstOrDefault(b => b != null && b != at))
                if (at.Members.ContainsKey(member))
                {
                    if (done.Add((at, member)))
                        work.Push((at, member));
                    if (done.Add((at, Init)) && at.Members.ContainsKey(Init))
                        work.Push((at, Init));
                    return;
                }
        }

        if (start != null)
            Reach(start, "ScriptMain");
        while (work.TryPop(out var next))
        {
            var member = next.Class.Members[next.Member];
            monsters.UnionWith(member.Monsters);
            shops.UnionWith(member.Shops);
            unresolved.UnionWith(member.Unresolved);
            foreach (var (on, name) in member.Calls)
            {
                var target = on == null ? next.Class
                    : classes.GetValueOrDefault(member.Locals.GetValueOrDefault(on) ?? TypeOf(next.Class, on, classes) ?? on);
                if (target == null)
                    continue;
                if (target.Members.ContainsKey(name) && WaitsForAccounts(name) && (others == null || string.CompareOrdinal($"{target.Name}.{name}", others) < 0))
                    others = $"{target.Name}.{name}";
                Reach(target, name);
            }
        }

        return new ScriptUses
        {
            ScriptPath = main,
            HasScriptMain = start != null,
            Monsters = [.. monsters.OrderBy(m => m.Map, StringComparer.Ordinal).ThenBy(m => m.Monster, StringComparer.Ordinal).ThenBy(m => m.MapId).ThenBy(m => m.Item, StringComparer.Ordinal)],
            Shops = [.. shops.OrderBy(s => s.ShopId).ThenBy(s => s.Item, StringComparer.Ordinal).ThenBy(s => s.Map, StringComparer.Ordinal)],
            Unresolved = [.. unresolved.OrderBy(u => u.File, StringComparer.Ordinal).ThenBy(u => u.Line).ThenBy(u => u.Call, StringComparer.Ordinal)],
            MissingIncludes = [.. files.SelectMany(f => f.Missing).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
            WaitsForOthers = others,
            SourceHash = StableHash.Of(string.Join('|', files.Select(f => f.Hash).Order()))
        };
    }

    private static string? TypeOf(ClassUses cls, string variable, Dictionary<string, ClassUses> classes)
    {
        for (ClassUses? at = cls; at != null; at = at.Bases.Select(b => classes.GetValueOrDefault(b)).FirstOrDefault(b => b != null && b != at))
            if (at.Types.TryGetValue(variable, out var type))
                return type;
        return null;
    }

    /// <summary>
    /// The names under which the army libraries wait for other accounts (CoreArmyLite, CoreUltra, UltraWaitForArmy): a script that reaches one
    /// goes on only when the others are there.
    /// </summary>
    private static bool WaitsForAccounts(string method) =>
        method.Contains("WaitForArmy", StringComparison.OrdinalIgnoreCase) || method.Contains("WaitForParty", StringComparison.OrdinalIgnoreCase) ||
        method.EndsWith("ClassSync", StringComparison.OrdinalIgnoreCase) ||
        method.Equals("waitForSignal", StringComparison.OrdinalIgnoreCase) || method.Equals("doForAll", StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- one file

    private FileUses ReadFile(string path)
    {
        var source = File.ReadAllText(path);
        var includes = new List<string>();
        var missing = new List<string>();
        foreach (var directive in ScriptDirectiveParser.Parse(source).Where(d => d.Kind == "include"))
            if (_resolver.Resolve(path, directive.Value) is { } resolved)
                includes.Add(resolved);
            else
                missing.Add(directive.Value);

        var root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.None)).GetRoot();
        var classes = new List<ClassUses>();
        foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            var cls = new ClassUses { Name = declaration.Identifier.ValueText, File = Path.GetFileName(path) };
            if (declaration.BaseList != null)
                cls.Bases.AddRange(declaration.BaseList.Types.Select(t => SimpleName(t.Type)));
            foreach (var member in declaration.Members)
                switch (member)
                {
                    case FieldDeclarationSyntax field:
                        foreach (var variable in field.Declaration.Variables)
                            cls.Types[variable.Identifier.ValueText] = SimpleName(field.Declaration.Type);
                        ReadBody(cls, cls.Member(Init), field, null);
                        break;
                    case PropertyDeclarationSyntax property:
                        cls.Types[property.Identifier.ValueText] = SimpleName(property.Type);
                        ReadBody(cls, cls.Member(property.Identifier.ValueText), property, null);
                        break;
                    case MethodDeclarationSyntax method:
                        ReadBody(cls, cls.Member(method.Identifier.ValueText), method, method.Identifier.ValueText);
                        break;
                    case ConstructorDeclarationSyntax constructor:
                        ReadBody(cls, cls.Member(Init), constructor, null);
                        break;
                }
            classes.Add(cls);
        }
        return new FileUses(path, StableHash.Of(source), includes, missing, classes);
    }

    private static string SimpleName(TypeSyntax type) => type switch
    {
        NullableTypeSyntax nullable => SimpleName(nullable.ElementType),
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString()
    };

    private static void ReadBody(ClassUses cls, MemberUses member, SyntaxNode body, string? method)
    {
        foreach (var node in body.DescendantNodes())
            switch (node)
            {
                case VariableDeclarationSyntax { Parent: not FieldDeclarationSyntax } local:
                    foreach (var variable in local.Variables)
                        member.Locals[variable.Identifier.ValueText] = !local.Type.IsVar ? SimpleName(local.Type)
                            : variable.Initializer?.Value is ObjectCreationExpressionSyntax made ? SimpleName(made.Type) : "";
                    break;
                case MemberAccessExpressionSyntax access:
                    // Name.Member, Type.Instance.Member (the libraries' singletons) and new Type().Member; anything longer is Skua's own API.
                    var on = access.Expression switch
                    {
                        IdentifierNameSyntax id => id.Identifier.ValueText,
                        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Instance", Expression: IdentifierNameSyntax type } => type.Identifier.ValueText,
                        ObjectCreationExpressionSyntax made => SimpleName(made.Type),
                        _ => null
                    };
                    if (on != null || access.Expression is ThisExpressionSyntax or BaseExpressionSyntax)
                        member.Calls.Add((on, access.Name.Identifier.ValueText));
                    break;
                case SimpleNameSyntax { Parent: not MemberAccessExpressionSyntax } name:
                    member.Calls.Add((null, name.Identifier.ValueText));
                    break;
                case MemberBindingExpressionSyntax { Parent.Parent: ConditionalAccessExpressionSyntax { Expression: IdentifierNameSyntax target } } binding:
                    member.Calls.Add((target.Identifier.ValueText, binding.Name.Identifier.ValueText));
                    break;
                case InvocationExpressionSyntax call:
                    ReadCall(cls, member, call, method);
                    break;
            }
    }

    // ---------------------------------------------------------------- the calls that name something

    /// <summary>Where the arguments of a library call stand (CoreBots.cs, CoreStory.cs, CoreAdvanced.cs of 2026-12-25); -1 = it has none.</summary>
    private sealed record Shape(int Map, int Monster = -1, int Item = -1, int Shop = -1, bool MapMayBeLeftOut = false);

    private static readonly Dictionary<string, Shape> Shapes = new(StringComparer.Ordinal)
    {
        ["KillMonster"] = new(0, Monster: 3, Item: 4), ["BoostKillMonster"] = new(0, Monster: 3, Item: 4), ["KillUltra"] = new(0, Monster: 3, Item: 4),
        ["HuntMonster"] = new(0, Monster: 1, Item: 2), ["BoostHuntMonster"] = new(0, Monster: 1, Item: 2), ["HuntMonsterMapID"] = new(0, Monster: 1, Item: 2),
        ["KillQuest"] = new(1, Monster: 2), ["MapItemQuest"] = new(1), ["GetMapItem"] = new(2, MapMayBeLeftOut: true), ["Join"] = new(0, MapMayBeLeftOut: true),
        ["BuyItem"] = new(0, Item: 2, Shop: 1), ["BuyQuest"] = new(1, Item: 3, Shop: 2), ["StartBuyAllMerge"] = new(0, Shop: 1)
    };

    private static readonly string[] MapNames = ["map", "MapName"], MonsterNames = ["monster", "MonsterName", "MonsterNames", "MonsterMapID", "monsterMapID", "monsterID"],
        ItemNames = ["item", "itemName", "itemID", "ItemID"], ShopNames = ["shopID"];

    private static void ReadCall(ClassUses cls, MemberUses member, InvocationExpressionSyntax call, string? method)
    {
        var name = call.Expression switch
        {
            MemberAccessExpressionSyntax { Expression: PredefinedTypeSyntax or IdentifierNameSyntax { Identifier.ValueText: "String" } } => null, // string.Join
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            IdentifierNameSyntax id => id.Identifier.ValueText,
            _ => null
        };
        if (name == null)
            return;
        var args = call.ArgumentList.Arguments;
        if (name is "HuntMonsterQuest" or "HuntMonsterQuestChoose")
        {
            foreach (var pair in args.Select(a => a.Expression).OfType<TupleExpressionSyntax>().Where(t => t.Arguments.Count >= 2))
                if (Text(pair.Arguments[0].Expression) is { } pairMap && Text(pair.Arguments[1].Expression) is { } pairMonster)
                    AddMonsters(member, pairMap, [pairMonster], null, null);
                else
                    Unresolved();
            return;
        }
        // The wrappers pass their own parameters on: the call that gave them is the one that counts.
        if (!Shapes.TryGetValue(name, out var shape) || method != null && (Shapes.ContainsKey(method) || method.StartsWith("HuntMonster", StringComparison.Ordinal)))
            return;

        var mapArg = Argument(args, shape.Map, MapNames);
        var map = mapArg == null ? null : Text(mapArg);
        if (shape.Shop >= 0)
        {
            if (Argument(args, shape.Shop, ShopNames) is { } shopArg && Number(shopArg) is { } shop and > 0)
                member.Shops.Add(new(shop, map, shape.Item >= 0 && Argument(args, shape.Item, ItemNames) is { } bought ? Text(bought) : null));
            else if (args.Count > shape.Shop) // Bot.Shops.BuyItem(name) buys from the shop that is open
                Unresolved();
            return;
        }
        if (map == null)
        {
            if (mapArg != null || !shape.MapMayBeLeftOut)
                Unresolved();
            return;
        }
        if (shape.Monster < 0)
        {
            AddMonsters(member, map, [], null, null);
            return;
        }
        var monsterArg = Argument(args, shape.Monster, MonsterNames);
        var itemArg = shape.Item < 0 ? null : Argument(args, shape.Item, ItemNames);
        var item = itemArg == null ? null : Text(itemArg);
        var names = monsterArg == null ? [] : Texts(monsterArg);
        if (names.Count == 0 && monsterArg != null && Number(monsterArg) is { } place)
            AddMonsters(member, map, [], place, item);
        else if (names.Count > 0)
            AddMonsters(member, map, names, null, item);
        else
        {
            AddMonsters(member, map, [], null, null);
            Unresolved();
        }

        void Unresolved()
        {
            var text = call.ToString().ReplaceLineEndings(" ");
            while (text.Contains("  "))
                text = text.Replace("  ", " ");
            member.Unresolved.Add(new(text.Length > 120 ? text[..117] + "..." : text, cls.File, call.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
        }
    }

    private static void AddMonsters(MemberUses member, string map, IReadOnlyList<string> monsters, int? mapId, string? item)
    {
        var (name, _) = SimWorld.ParseMapRequest(map);
        if (string.IsNullOrEmpty(name))
            return;
        var each = monsters.SelectMany(m => m.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Where(m => m != "*").ToList();
        if (each.Count == 0)
            member.Monsters.Add(new(name, null, mapId, item));
        foreach (var monster in each)
            member.Monsters.Add(new(name, monster, null, item));
    }

    private static ExpressionSyntax? Argument(SeparatedSyntaxList<ArgumentSyntax> args, int index, string[] names)
    {
        var named = args.FirstOrDefault(a => a.NameColon != null && names.Contains(a.NameColon.Name.Identifier.ValueText, StringComparer.Ordinal));
        return named?.Expression ?? (index < args.Count && args[index].NameColon == null ? args[index].Expression : null);
    }

    private static string? Text(ExpressionSyntax expression) =>
        ScriptCompiler.GetStringLiteral(expression) is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static List<string> Texts(ExpressionSyntax expression) => [.. ScriptCompiler.GetStringLiterals(expression).Select(t => t.Trim())];

    private static int? Number(ExpressionSyntax expression) => ScriptCompiler.GetIntLiteral(expression);
}
