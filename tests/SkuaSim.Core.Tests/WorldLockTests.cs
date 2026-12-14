using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>
/// 53. The fake Skua APIs change <c>SimWorld</c> only inside <c>lock (World.Sync)</c>: script threads, the simulator's events and
/// the UI's snapshots touch it at the same time. Scans the source of <c>src/SkuaSim.Core/Api</c> for assignments and collection
/// changes on the world's own members; <c>World.Method()</c> calls are fine (SimWorld locks inside).
/// </summary>
internal static class WorldLockTests
{
    private static readonly HashSet<string> Mutators =
    [
        "Add", "AddRange", "Clear", "Dequeue", "Enqueue", "ExceptWith", "Insert", "IntersectWith", "Pop", "Push", "Remove", "RemoveAll",
        "RemoveAt", "RemoveRange", "RemoveWhere", "Reverse", "Sort", "TryAdd", "UnionWith"
    ];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run()
    {
        Console.WriteLine("53. Testing that the fake Skua APIs change the world only under World.Sync...");

        // The scan itself: what it must report and what it must not.
        var found = UnlockedWrites("""
            class Sample
            {
                int A { set => World.Level = value; }
                void B() { World.PickupNames.Add("x"); }
                void C() { World.Kills++; Ctx.World.SlotProgress[1] = 2; }
                void D() { lock (_other) World.Level = 1; }
                void E() { lock (World.Sync) Later(() => World.Level = 1); }
                void Ok1() { lock (World.Sync) { World.Level = 1; World.PickupNames.Add("x"); } }
                void Ok2() { lock (_world.Sync) _world.PickupNames.Clear(); }
                void Ok3() { World.Pickup("x", null); var n = World.Level == 1; var list = World.Inventory.ToList(); list.Add(null); }
            }
            """);
        Check(found.Select(f => f.Line).SequenceEqual([3, 4, 5, 5, 6, 7]), "scan of the sample: lines " + string.Join(", ", found.Select(f => f.Line)));

        var files = Directory.GetFiles(CoreTests.RepoFile("src", "SkuaSim.Core", "Api"), "*.cs", SearchOption.AllDirectories);
        Check(files.Length > 0, "Api source files found");
        var bad = files.Order(StringComparer.Ordinal)
            .SelectMany(f => UnlockedWrites(File.ReadAllText(f)).Select(w => $"{Path.GetFileName(f)}:{w.Line} {w.Code}")).ToList();
        Check(bad.Count == 0, "world changed outside lock (World.Sync):\n  " + string.Join("\n  ", bad));

        Console.WriteLine($"   OK: {files.Length} Api files, no world write outside the lock");
    }

    private static List<(int Line, string Code)> UnlockedWrites(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        return tree.GetRoot().DescendantNodes()
            .Where(n => WrittenTarget(n) is { } target && IsWorldMember(target) && !UnderWorldLock(n))
            .Select(n => (tree.GetLineSpan(n.Span).StartLinePosition.Line + 1, n.ToString()))
            .ToList();
    }

    private static ExpressionSyntax? WrittenTarget(SyntaxNode node) => node switch
    {
        AssignmentExpressionSyntax a => a.Left,
        PrefixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.PreIncrementExpression) || p.IsKind(SyntaxKind.PreDecrementExpression) => p.Operand,
        PostfixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.PostIncrementExpression) || p.IsKind(SyntaxKind.PostDecrementExpression) => p.Operand,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax m } when Mutators.Contains(m.Name.Identifier.Text) => m.Expression,
        ArgumentSyntax a when a.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || a.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) => a.Expression,
        _ => null
    };

    /// <summary>"World.X", "World.X[i]", "World.X.Y"... but not "World" itself nor the result of a call such as "World.X.ToList()".</summary>
    private static bool IsWorldMember(ExpressionSyntax target)
    {
        for (var e = target; ;)
        {
            switch (e)
            {
                case ElementAccessExpressionSyntax i: e = i.Expression; continue;
                case PostfixUnaryExpressionSyntax p: e = p.Operand; continue;   // World.X!
                case ParenthesizedExpressionSyntax p: e = p.Expression; continue;
                case MemberAccessExpressionSyntax m when IsWorld(m.Expression): return true;
                case MemberAccessExpressionSyntax m: e = m.Expression; continue;
                default: return false;
            }
        }
    }

    private static bool IsWorld(ExpressionSyntax e) => e switch
    {
        IdentifierNameSyntax i => i.Identifier.Text is "World" or "_world" or "world",
        MemberAccessExpressionSyntax m => m.Name.Identifier.Text == "World",
        _ => false
    };

    private static bool UnderWorldLock(SyntaxNode node)
    {
        for (var n = node.Parent; n != null; n = n.Parent)
        {
            if (n is LockStatementSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Sync" } m } && IsWorld(m.Expression))
                return true;
            // A lambda or local function may run after the lock was released.
            if (n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax)
                return false;
        }
        return false;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
