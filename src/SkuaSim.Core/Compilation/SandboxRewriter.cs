using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SkuaSim.Core.Compilation;

/// <summary>
/// Redirects the network and file APIs of a script to SkuaSim.Runtime.SimNet / SimFiles / SimDirectory. It works on the
/// compiler's symbols, so aliases, "using static", full names and target-typed "new()" are all seen. Calls are changed by
/// wrapping one operand or argument, which keeps types and line numbers. Not seen: reflection, "dynamic" receivers,
/// native code and referenced third-party assemblies.
/// </summary>
public sealed class SandboxRewriter : CSharpSyntaxRewriter
{
    private const string Net = "global::SkuaSim.Runtime.SimNet";
    private const string Files = "global::SkuaSim.Runtime.SimFiles";
    private const string Listing = "global::SkuaSim.Runtime.SimDirectory";
    private const string Sync = "global::SkuaSim.Runtime.SimSync";
    private const string Processes = "global::SkuaSim.Runtime.SimProcess";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat;

    private static readonly HashSet<string> FileTypes = new(StringComparer.Ordinal)
    {
        "System.IO.File", "System.IO.Directory", "System.IO.StreamReader", "System.IO.StreamWriter", "System.IO.FileStream",
        "System.IO.FileInfo", "System.IO.DirectoryInfo", "System.IO.Compression.ZipFile", "System.IO.Compression.ZipFileExtensions",
        "System.Xml.Linq.XDocument", "System.Xml.Linq.XElement", "System.Xml.XmlDocument", "System.Xml.XmlReader", "System.Xml.XmlWriter",
        "System.Net.WebClient", "Skua.Core.Utils.StatusFileWriter"
    };

    private static readonly HashSet<string> FileReads = new(StringComparer.Ordinal)
    {
        "Exists", "ReadAllText", "ReadAllTextAsync", "ReadAllLines", "ReadAllLinesAsync", "ReadAllBytes", "ReadAllBytesAsync",
        "ReadLines", "ReadLinesAsync", "OpenRead", "OpenText", "GetLastWriteTime", "GetLastWriteTimeUtc", "GetCreationTime",
        "GetCreationTimeUtc", "GetLastAccessTime", "GetLastAccessTimeUtc", "GetAttributes", "ResolveLinkTarget", "Load", "UploadFile",
        "UploadFileAsync", "UploadFileTaskAsync"
    };

    private static readonly HashSet<string> Listings = new(StringComparer.Ordinal)
        { "GetFiles", "EnumerateFiles", "GetDirectories", "EnumerateDirectories", "GetFileSystemEntries", "EnumerateFileSystemEntries" };

    // Done by SimFiles itself, which knows the run's own file times.
    private static readonly HashSet<string> TimedFiles = new(StringComparer.Ordinal)
    {
        "Move", "Copy", "Replace", "GetLastWriteTime", "GetLastWriteTimeUtc", "GetLastAccessTime", "GetLastAccessTimeUtc", "GetCreationTime", "GetCreationTimeUtc",
        "SetLastWriteTime", "SetLastWriteTimeUtc", "SetCreationTime", "SetCreationTimeUtc"
    };

    private static readonly HashSet<string> InfoTimes = new(StringComparer.Ordinal)
        { "LastWriteTime", "LastWriteTimeUtc", "LastAccessTime", "LastAccessTimeUtc", "CreationTime", "CreationTimeUtc" };

    // Changes of a file that leave its content, and so the time of its last write, alone.
    private static readonly HashSet<string> OutsideChanges = new(StringComparer.Ordinal)
        { "Delete", "SetAttributes", "SetUnixFileMode", "SetLastAccessTime", "SetLastAccessTimeUtc", "Encrypt", "Decrypt" };

    private static readonly HashSet<string> InfoWrites = new(StringComparer.Ordinal) { "Open", "OpenWrite", "Create", "CreateText", "AppendText" };

    private static readonly HashSet<string> NamedHandles = new(StringComparer.Ordinal)
        { "System.Threading.Mutex", "System.Threading.EventWaitHandle", "System.Threading.Semaphore" };

    private static readonly HashSet<string> InfoChanges = new(StringComparer.Ordinal)
        { "Delete", "MoveTo", "Open", "OpenWrite", "Create", "CreateText", "AppendText", "CreateSubdirectory", "Replace", "Encrypt", "Decrypt", "CreateAsSymbolicLink" };

    // Containing type → the members that reach out. An empty set means every method of the type.
    private static readonly Dictionary<string, HashSet<string>> NetworkCalls = new(StringComparer.Ordinal)
    {
        ["System.Net.WebRequest"] = new() { "Create", "CreateHttp", "CreateDefault" },
        ["System.Net.Dns"] = new()
        {
            "GetHostEntry", "GetHostEntryAsync", "GetHostAddresses", "GetHostAddressesAsync", "GetHostByName", "GetHostByAddress", "Resolve",
            "BeginGetHostEntry", "BeginGetHostAddresses", "BeginGetHostByName", "BeginResolve"
        },
        ["System.Net.Sockets.TcpClient"] = new() { "Connect", "ConnectAsync", "BeginConnect" },
        ["System.Net.Sockets.TcpListener"] = new() { "Start" },
        ["System.Net.Sockets.Socket"] = new() { "Connect", "ConnectAsync", "BeginConnect", "SendTo", "SendToAsync", "BeginSendTo", "Listen" },
        ["System.Net.Sockets.UdpClient"] = new() { "Connect", "Send", "SendAsync", "BeginSend" },
        ["System.Net.NetworkInformation.Ping"] = new() { "Send", "SendAsync", "SendPingAsync" },
        ["System.Net.Mail.SmtpClient"] = new() { "Send", "SendAsync", "SendMailAsync" },
        ["System.Net.WebSockets.ClientWebSocket"] = new() { "ConnectAsync" },
        ["Skua.Core.Utils.HttpClients"] = new(),
        ["Skua.Core.Models.Servers.ServerLatencyTester"] = new(),
        ["Skua.Core.Utils.ValidatedHttpExtensions"] = new()
    };

    private static readonly HashSet<string> HostParameters = new(StringComparer.OrdinalIgnoreCase)
        { "host", "hostname", "hostNameOrAddress", "address", "addresses", "remoteEP", "endPoint", "uri", "requestUri", "requestUriString", "url" };

    private readonly SemanticModel _model;
    private int _rewrites;

    private SandboxRewriter(SemanticModel model) => _model = model;

    public static SyntaxTree Rewrite(CSharpCompilation compilation, SyntaxTree tree)
    {
        var rewriter = new SandboxRewriter(compilation.GetSemanticModel(tree));
        var root = rewriter.Visit(tree.GetRoot());
        return rewriter._rewrites == 0 ? tree : tree.WithRootAndOptions(root, tree.Options);
    }

    // ---------------------------------------------------------------- calls

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        var method = SymbolOf(node) as IMethodSymbol;
        var visited = (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!;
        if (method == null)
            return visited;

        var type = NameOf(method.ContainingType);
        var definition = method.ReducedFrom ?? method;

        if (IsExternal(method) && IsHttpClient(method.ReturnType))
            return Changed(Call($"{Net}.Client", method.Parameters.Length == 0 && method.IsStatic ? [] : [visited]).WithTriviaFrom(visited));

        if (type == "System.Net.NetworkInformation.NetworkInterface" && method.Name == "GetIsNetworkAvailable")
            return Changed(SyntaxFactory.LiteralExpression(SyntaxKind.FalseLiteralExpression).WithTriviaFrom(visited));

        if (IsProcessStart(method))
            return Changed(visited.WithExpression(SyntaxFactory.ParseExpression($"{Processes}.Start").WithTriviaFrom(visited.Expression)));

        if (StandIn(method) is { } standIn)
            return GuardReceiver(node, visited, method, standIn);

        if (Api(method) is { } api)
            return GuardCall(node, visited, method, api);

        if (IsInfoChange(method))
        {
            // "MoveTo(dest)" and "Replace(dest, backup)" change both the object and the paths given.
            if (method.Name != "CreateSubdirectory")
                visited = visited.WithArgumentList(PathArguments(visited.ArgumentList, node.ArgumentList, definition));
            return GuardReceiver(node, visited, method, InfoGuard(method));
        }

        if (NamedHandles.Contains(type) && method.IsStatic)
            return visited.WithArgumentList(NamedArguments(visited.ArgumentList, node.ArgumentList, method));

        if (type == "System.Threading.WaitHandle" && method.Name is "WaitAny" or "WaitAll")
            return Changed(visited.WithExpression(SyntaxFactory.ParseExpression($"{Sync}.{method.Name}").WithTriviaFrom(visited.Expression)));

        if (IsTimed(method))
            return Changed(visited.WithExpression(SyntaxFactory.ParseExpression($"{Files}.{method.Name}").WithTriviaFrom(visited.Expression)));

        if (!FileTypes.Contains(type))
            return visited;

        if (type == "System.IO.Directory" && Listings.Contains(method.Name))
        {
            var target = SyntaxFactory.ParseExpression($"{Listing}.{method.Name}").WithTriviaFrom(visited.Expression);
            return Changed(visited.WithExpression(target));
        }

        return visited.WithArgumentList(PathArguments(visited.ArgumentList, node.ArgumentList, definition));
    }

    public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
    {
        var constructor = SymbolOf(node) as IMethodSymbol;
        var visited = (ObjectCreationExpressionSyntax)base.VisitObjectCreationExpression(node)!;
        return constructor == null ? visited : Creation(visited, node.ArgumentList, constructor, a => visited.WithArgumentList(a), visited.ArgumentList);
    }

    public override SyntaxNode? VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node)
    {
        var constructor = SymbolOf(node) as IMethodSymbol;
        var visited = (ImplicitObjectCreationExpressionSyntax)base.VisitImplicitObjectCreationExpression(node)!;
        return constructor == null ? visited : Creation(visited, node.ArgumentList, constructor, a => visited.WithArgumentList(a), visited.ArgumentList);
    }

    private SyntaxNode Creation(ExpressionSyntax visited, ArgumentListSyntax? original, IMethodSymbol constructor,
        Func<ArgumentListSyntax, ExpressionSyntax> with, ArgumentListSyntax? arguments)
    {
        var type = NameOf(constructor.ContainingType);
        arguments ??= SyntaxFactory.ArgumentList();

        if (type is "System.Net.Http.HttpClient" or "System.Net.Http.HttpMessageInvoker")
        {
            var list = arguments.Arguments;
            if (list.Count == 0)
                list = list.Add(SyntaxFactory.Argument(Call($"{Net}.Handler", [])));
            else
            {
                var index = IndexOf(arguments, constructor, "handler");
                list = list.Replace(list[index], list[index].WithExpression(Call($"{Net}.Handler", [list[index].Expression])));
            }
            return Changed(with(arguments.WithArguments(list)));
        }

        if (type == "System.Net.WebClient")
        {
            var replacement = (ObjectCreationExpressionSyntax)SyntaxFactory.ParseExpression("new global::SkuaSim.Runtime.SimWebClient()");
            if (visited is BaseObjectCreationExpressionSyntax { Initializer: { } initializer })
                replacement = replacement.WithInitializer(initializer);
            var cast = SyntaxFactory.ParseExpression("((global::System.Net.WebClient)null)") as ParenthesizedExpressionSyntax;
            var inner = ((CastExpressionSyntax)cast!.Expression).WithExpression(replacement);
            return Changed(cast.WithExpression(inner).WithTriviaFrom(visited));
        }

        // Skua's own clients that reach out cannot be handed an offline handler: not built.
        if (type is "Skua.Core.Utils.WebClient" or "Skua.Core.Services.DiscordWebhookService")
            return Changed(Call($"{Net}.Blocked<{constructor.ContainingType.ToDisplayString(TypeFormat)}>", [Text($"HttpClient ({constructor.ContainingType.Name})")])
                .WithTriviaFrom(visited));

        // new TcpClient(host, port) / new UdpClient(host, port) connect at once.
        if (type is "System.Net.Sockets.TcpClient" or "System.Net.Sockets.UdpClient" &&
            constructor.Parameters.Length == 2 && constructor.Parameters[0].Type.SpecialType == SpecialType.System_String)
        {
            var index = IndexOf(arguments, constructor, constructor.Parameters[0].Name);
            return Changed(with(Guarded(arguments, index, constructor.Parameters[0].Type, constructor.ContainingType.Name)));
        }

        if (NamedHandles.Contains(type) && original != null && constructor.Parameters.Any(p => p.Name == "name"))
        {
            var named = with(NamedArguments(arguments, original, constructor)).WithoutTrivia();
            return Changed(Call($"{Sync}.Keep<{constructor.ContainingType.ToDisplayString(TypeFormat)}>", [named]).WithTriviaFrom(visited));
        }

        if (FileTypes.Contains(type) && original != null)
            return with(PathArguments(arguments, original, constructor));
        return visited;
    }

    // "File.Create(path);": a stream nobody keeps.
    public override SyntaxNode? VisitExpressionStatement(ExpressionStatementSyntax node)
    {
        var method = node.Expression is InvocationExpressionSyntax call ? SymbolOf(call) as IMethodSymbol : null;
        var visited = (ExpressionStatementSyntax)base.VisitExpressionStatement(node)!;
        return method != null && NameOf(method.ContainingType) is "System.IO.File" or "System.IO.FileInfo" &&
               NameOf(method!.ReturnType) is "System.IO.FileStream" or "System.IO.StreamWriter" or "System.IO.StreamReader"
            ? Changed(visited.WithExpression(Call($"{Files}.Close", [visited.Expression.WithoutTrivia()]).WithTriviaFrom(visited.Expression)))
            : visited;
    }

    // "x?.Connect()" / "info?.Delete()": the operand to guard is left of the "?".
    public override SyntaxNode? VisitConditionalAccessExpression(ConditionalAccessExpressionSyntax node)
    {
        var call = node.WhenNotNull as InvocationExpressionSyntax;
        var method = call != null ? SymbolOf(call) as IMethodSymbol : null;
        var first = node.WhenNotNull.DescendantNodesAndSelf().OfType<MemberBindingExpressionSyntax>().FirstOrDefault();
        var timed = first != null && _model.GetSymbolInfo(first).Symbol is IPropertySymbol property && IsInfoTime(property);
        var visited = (ConditionalAccessExpressionSyntax)base.VisitConditionalAccessExpression(node)!;
        if (timed)
            return Changed(visited.WithExpression(Call($"{Files}.Times", [visited.Expression])));
        if (call?.Expression is not MemberBindingExpressionSyntax || method == null)
            return visited;
        if (IsInfoChange(method))
            return Changed(visited.WithExpression(Call(InfoGuard(method), [visited.Expression])));
        if (StandIn(method) is { } standIn)
            return Changed(visited.WithExpression(Call(standIn, [visited.Expression])));
        if (Api(method) is { } api && HostArgument(call.ArgumentList, method) < 0)
            return Changed(visited.WithExpression(Call($"{Net}.Guard<{method.ContainingType.ToDisplayString(TypeFormat)}>", [Text(api), visited.Expression])));
        return visited;
    }

    public override SyntaxNode? VisitAssignmentExpression(AssignmentExpressionSyntax node)
    {
        var property = node.Left is MemberAccessExpressionSyntax ? SymbolOf(node.Left) as IPropertySymbol : null;
        var visited = (AssignmentExpressionSyntax)base.VisitAssignmentExpression(node)!;
        if (property == null || visited.Left is not MemberAccessExpressionSyntax left ||
            NameOf(property.ContainingType) is not ("System.IO.FileInfo" or "System.IO.DirectoryInfo" or "System.IO.FileSystemInfo"))
            return visited;
        var guarded = Call($"{Files}.Writable<{property.ContainingType.ToDisplayString(TypeFormat)}>", [left.Expression]);
        return Changed(visited.WithLeft(left.WithExpression(guarded)));
    }

    // ---------------------------------------------------------------- member uses that are not calls

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        var symbol = IsCallTarget(node) ? null : SymbolOf(node);
        var visited = (ExpressionSyntax)base.VisitMemberAccessExpression(node)!;
        return symbol == null ? visited : Reference(node, visited, symbol);
    }

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
    {
        // Only members brought in by "using static" or inherited; names inside "a.b" are handled with the whole access.
        if (IsCallTarget(node) || node.Parent is MemberAccessExpressionSyntax access && access.Name == node ||
            node.Parent is MemberBindingExpressionSyntax or QualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax)
            return node;
        return _model.GetSymbolInfo(node).Symbol is { } symbol and (IPropertySymbol or IFieldSymbol or IMethodSymbol)
            ? Reference(node, node, symbol)
            : node;
    }

    private SyntaxNode Reference(ExpressionSyntax original, ExpressionSyntax visited, ISymbol symbol)
    {
        var memberType = symbol switch { IPropertySymbol p => p.Type, IFieldSymbol f => f.Type, _ => null };
        if (memberType != null)
        {
            var written = original.Parent is AssignmentExpressionSyntax assignment && assignment.Left == original;
            if (!written && symbol is IPropertySymbol property && IsInfoTime(property) && visited is MemberAccessExpressionSyntax time)
                return Changed(time.WithExpression(Call($"{Files}.Times", [time.Expression.WithoutTrivia()]).WithTriviaFrom(time.Expression)));
            return !written && IsExternal(symbol) && IsHttpClient(memberType)
                ? Changed(Call($"{Net}.Client", [visited.WithoutTrivia()]).WithTriviaFrom(visited))
                : visited;
        }

        // A method used as a delegate: "paths.Where(File.Exists)".
        if (symbol is not IMethodSymbol method || IsInNameof(original) || _model.GetTypeInfo(original).ConvertedType is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } target)
            return visited;
        if (IsProcessStart(method))
            return Changed(SyntaxFactory.ParseExpression($"{Processes}.Start").WithTriviaFrom(visited));
        if (StandIn(method) is { } standIn)
        {
            var receiver = visited is MemberAccessExpressionSyntax member ? member.Expression : SyntaxFactory.ThisExpression();
            var call = SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, Call(standIn, [receiver.WithoutTrivia()]),
                SyntaxFactory.IdentifierName(method.Name));
            return Changed(call.WithTriviaFrom(visited));
        }
        if (Api(method) is { } api)
            return Changed(Call($"{Net}.Blocked<{target.ToDisplayString(TypeFormat)}>", [Text(api)]).WithTriviaFrom(visited));
        var type = NameOf(method.ContainingType);
        if (!method.IsStatic || type is not ("System.IO.File" or "System.IO.Directory") || method.Parameters.Any(p => p.RefKind != RefKind.None))
            return visited;
        if (type == "System.IO.Directory" && Listings.Contains(method.Name))
            return Changed(SyntaxFactory.ParseExpression($"{Listing}.{method.Name}").WithTriviaFrom(visited));
        if (IsTimed(method))
            return Changed(SyntaxFactory.ParseExpression($"{Files}.{method.Name}").WithTriviaFrom(visited));

        var parameters = string.Join(", ", method.Parameters.Select((p, i) => $"{p.Type.ToDisplayString(TypeFormat)} __p{i}"));
        var values = string.Join(", ", method.Parameters.Select((p, i) => IsPath(p) ? $"{Redirect(method, p)}(__p{i})" : $"__p{i}"));
        return Changed(SyntaxFactory.ParseExpression($"(({parameters}) => global::{type}.{method.Name}({values}))").WithTriviaFrom(visited));
    }

    // ---------------------------------------------------------------- classes with their own client

    public override SyntaxNode? VisitSimpleBaseType(SimpleBaseTypeSyntax node)
    {
        var type = _model.GetTypeInfo(node.Type).Type;
        var replacement = type == null ? null : NameOf(type) switch
        {
            "System.Net.Http.HttpClient" => "global::SkuaSim.Runtime.SimHttpClient",
            "System.Net.WebClient" => "global::SkuaSim.Runtime.SimWebClient",
            _ => null
        };
        return replacement == null
            ? base.VisitSimpleBaseType(node)
            : Changed(node.WithType(SyntaxFactory.ParseTypeName(replacement).WithTriviaFrom(node.Type)));
    }

    // ---------------------------------------------------------------- helpers

    private ISymbol? SymbolOf(SyntaxNode node)
    {
        var info = _model.GetSymbolInfo(node);
        return info.Symbol ?? (info.CandidateSymbols.Length > 0 ? info.CandidateSymbols[0] : null);
    }

    private static string NameOf(ITypeSymbol type) => $"{type.ContainingNamespace?.ToDisplayString()}.{type.Name}";

    private static bool IsExternal(ISymbol symbol) =>
        symbol.ContainingAssembly?.Name is { } name && name.StartsWith("Skua.", StringComparison.Ordinal);

    private static bool IsHttpClient(ITypeSymbol? type)
    {
        for (; type != null; type = type.BaseType)
            if (NameOf(type) == "System.Net.Http.HttpClient")
                return true;
        return false;
    }

    private static string? Api(IMethodSymbol method)
    {
        var type = NameOf(method.ContainingType);
        return NetworkCalls.TryGetValue(type, out var members) && (members.Count == 0 || members.Contains(method.Name))
            ? $"{method.ContainingType.Name}.{method.Name}"
            : null;
    }

    private static bool IsProcessStart(IMethodSymbol method) =>
        method is { IsStatic: true, Name: "Start" } && NameOf(method.ContainingType) == "System.Diagnostics.Process";

    // Instance calls that would start a program or block the thread: the receiver is replaced by one that does not.
    private static string? StandIn(IMethodSymbol method) => NameOf(method.ContainingType) switch
    {
        "System.Diagnostics.Process" when !method.IsStatic && method.Name == "Start" => $"{Processes}.Instance",
        "System.Threading.WaitHandle" when !method.IsStatic && method.Name == "WaitOne" => $"{Sync}.On",
        "Skua.Core.Services.ProcessStartService" or "Skua.Core.Interfaces.IProcessService" when method.Name is "OpenLink" or "OpenVSC" => $"{Processes}.Service",
        _ => null
    };

    private static bool IsInfoChange(IMethodSymbol method) =>
        !method.IsStatic && NameOf(method.ContainingType) is "System.IO.FileInfo" or "System.IO.DirectoryInfo" or "System.IO.FileSystemInfo" &&
        InfoChanges.Contains(method.Name);

    private static int HostArgument(ArgumentListSyntax arguments, IMethodSymbol method)
    {
        for (var i = 0; i < arguments.Arguments.Count; i++)
            if (ParameterOf(arguments.Arguments[i], i, method) is { RefKind: RefKind.None } parameter && HostParameters.Contains(parameter.Name))
                return i;
        return -1;
    }

    private SyntaxNode GuardCall(InvocationExpressionSyntax original, InvocationExpressionSyntax visited, IMethodSymbol method, string api)
    {
        var index = HostArgument(original.ArgumentList, method);
        if (index < 0 && !method.IsStatic && original.Expression is MemberBindingExpressionSyntax)
            return visited; // guarded by the conditional access
        if (index >= 0 || (method.IsStatic && method.ReducedFrom == null))
        {
            index = Math.Max(0, index);
            if (visited.ArgumentList.Arguments.Count > index && ParameterOf(original.ArgumentList.Arguments[index], index, method) is { } parameter)
                return Changed(visited.WithArgumentList(Guarded(visited.ArgumentList, index, parameter.Type, api)));
            // A static call with no argument to guard: replaced as a whole.
            return Changed(Call($"{Net}.Blocked<{method.ReturnType.ToDisplayString(TypeFormat)}>", [Text(api)]).WithTriviaFrom(visited));
        }
        var receiverType = method.ReducedFrom != null ? method.ReceiverType! : method.ContainingType;
        return GuardReceiver(original, visited, method, $"{Net}.Guard<{receiverType.ToDisplayString(TypeFormat)}>", Text(api));
    }

    private SyntaxNode GuardReceiver(InvocationExpressionSyntax original, InvocationExpressionSyntax visited, IMethodSymbol method, string wrapper,
        params ExpressionSyntax[] leading)
    {
        switch (visited.Expression)
        {
            case MemberAccessExpressionSyntax { Expression: not BaseExpressionSyntax } access:
                var guarded = Call(wrapper, [.. leading, access.Expression.WithoutTrivia()]).WithTriviaFrom(access.Expression);
                return Changed(visited.WithExpression(access.WithExpression(guarded)));
            case SimpleNameSyntax name when !method.IsStatic:
                var self = Call(wrapper, [.. leading, SyntaxFactory.ThisExpression()]);
                var member = SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, self, name.WithoutTrivia());
                return Changed(visited.WithExpression(member.WithTriviaFrom(name)));
            default:
                return visited;
        }
    }

    private static ArgumentListSyntax Guarded(ArgumentListSyntax arguments, int index, ITypeSymbol type, string api)
    {
        var argument = arguments.Arguments[index];
        var guarded = Call($"{Net}.Guard<{type.ToDisplayString(TypeFormat)}>", [Text(api), argument.Expression]);
        return arguments.WithArguments(arguments.Arguments.Replace(argument, argument.WithExpression(guarded)));
    }

    private ArgumentListSyntax PathArguments(ArgumentListSyntax visited, ArgumentListSyntax original, IMethodSymbol method)
    {
        var list = visited.Arguments;
        var stream = StreamRedirect(original, method);
        for (var i = 0; i < list.Count && i < original.Arguments.Count; i++)
        {
            if (ParameterOf(original.Arguments[i], i, method) is not { } parameter || !IsPath(parameter))
                continue;
            var argument = list[i];
            list = list.Replace(argument, argument.WithExpression(Call(stream ?? Redirect(method, parameter), [argument.Expression])));
            _rewrites++;
        }
        return visited.WithArguments(list);
    }

    private ArgumentListSyntax NamedArguments(ArgumentListSyntax visited, ArgumentListSyntax original, IMethodSymbol method)
    {
        var list = visited.Arguments;
        for (var i = 0; i < list.Count; i++)
            if (ParameterOf(original.Arguments[i], i, method) is { Name: "name", Type.SpecialType: SpecialType.System_String })
                list = list.Replace(list[i], list[i].WithExpression(Changed(Call($"{Sync}.Name", [list[i].Expression]))));
        return visited.WithArguments(list);
    }

    /// <summary>What a FileStream opened with these arguments does with the file, as far as the script writes it down as constants.</summary>
    private string? StreamRedirect(ArgumentListSyntax original, IMethodSymbol method)
    {
        int? Constant(string type)
        {
            for (var i = 0; i < original.Arguments.Count; i++)
                if (ParameterOf(original.Arguments[i], i, method) is { } parameter && NameOf(parameter.Type) == type && _model.GetConstantValue(original.Arguments[i].Expression) is { HasValue: true, Value: int value })
                    return value;
            return null;
        }
        if (Constant("System.IO.FileAccess") != (int)FileAccess.Read)
            return null;
        return Constant("System.IO.FileMode") == (int)FileMode.Open ? $"{Files}.Read" : $"{Files}.OpenToRead";
    }

    private static bool IsTimed(IMethodSymbol method) =>
        method.IsStatic && NameOf(method.ContainingType) == "System.IO.File" && TimedFiles.Contains(method.Name) && method.Parameters[0].Type.SpecialType == SpecialType.System_String;

    private static bool IsInfoTime(IPropertySymbol property) => NameOf(property.ContainingType) == "System.IO.FileSystemInfo" && InfoTimes.Contains(property.Name);

    private static string InfoGuard(IMethodSymbol method) =>
        $"{Files}.{(InfoWrites.Contains(method.Name) ? "Written" : "Writable")}<{method.ContainingType.ToDisplayString(TypeFormat)}>";

    private static bool IsPath(IParameterSymbol parameter) =>
        parameter.Type.SpecialType == SpecialType.System_String &&
        (parameter.Name.EndsWith("path", StringComparison.OrdinalIgnoreCase) || parameter.Name.EndsWith("FileName", StringComparison.OrdinalIgnoreCase) ||
         parameter.Name.EndsWith("DirName", StringComparison.OrdinalIgnoreCase) || parameter.Name.EndsWith("DirectoryName", StringComparison.OrdinalIgnoreCase) ||
         parameter.Name is "inputUri" or "uri");

    private static string Redirect(IMethodSymbol method, IParameterSymbol parameter)
    {
        var type = NameOf(method.ContainingType);
        if (type == "System.IO.Directory")
            return method.Name switch
            {
                "CreateDirectory" => $"{Files}.CreateDirectory",
                "Delete" => $"{Files}.DeleteDirectory",
                "Move" or "CreateSymbolicLink" => $"{Files}.MoveDirectory",
                _ when method.Name.StartsWith("Set", StringComparison.Ordinal) && method.Name != "SetCurrentDirectory" => $"{Files}.MoveDirectory",
                _ => $"{Files}.Read"
            };
        // A FileInfo or DirectoryInfo only reads until one of its changing members is used (Writable).
        var info = type is "System.IO.FileInfo" or "System.IO.DirectoryInfo";
        if (info && method.MethodKind == MethodKind.Constructor)
            return $"{Files}.Read";
        if (type == "System.IO.DirectoryInfo")
            return $"{Files}.MoveDirectory";
        if (type == "System.IO.File" && OutsideChanges.Contains(method.Name))
            return $"{Files}.Change";
        // A copy only reads its source; a move or a replace takes it away.
        var reads = type == "System.IO.StreamReader" || FileReads.Contains(method.Name) ||
                    (parameter.Name.StartsWith("source", StringComparison.OrdinalIgnoreCase) && method.Name is not ("Move" or "Replace"));
        return reads ? $"{Files}.Read" : $"{Files}.Write";
    }

    private static IParameterSymbol? ParameterOf(ArgumentSyntax argument, int position, IMethodSymbol method)
    {
        if (argument.NameColon is { } named)
            return method.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.ValueText);
        return position < method.Parameters.Length ? method.Parameters[position] : null;
    }

    private static int IndexOf(ArgumentListSyntax arguments, IMethodSymbol method, string parameter)
    {
        for (var i = 0; i < arguments.Arguments.Count; i++)
            if (ParameterOf(arguments.Arguments[i], i, method)?.Name == parameter)
                return i;
        return 0;
    }

    private static bool IsCallTarget(ExpressionSyntax node) =>
        node.Parent is InvocationExpressionSyntax invocation && invocation.Expression == node;

    private static bool IsInNameof(SyntaxNode node) =>
        node.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

    private static ExpressionSyntax Text(string value) =>
        SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(value));

    private static InvocationExpressionSyntax Call(string method, ExpressionSyntax[] arguments) =>
        SyntaxFactory.InvocationExpression(SyntaxFactory.ParseExpression(method),
            SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments.Select(SyntaxFactory.Argument))));

    private T Changed<T>(T node) where T : SyntaxNode
    {
        _rewrites++;
        return node;
    }
}
