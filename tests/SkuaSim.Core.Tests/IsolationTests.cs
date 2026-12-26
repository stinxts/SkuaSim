using System.Globalization;
using System.Net;
using System.Net.Sockets;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using Skua.Core.Models;

/// <summary>116. A simulated run never reaches the network and never changes the user's Skua files.</summary>
internal static class IsolationTests
{
    private const string Secret = "SecretName42";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("116. Testing that a run has no network and leaves the Skua folders alone...");
        var runner = new SimulationRunner(installation);
        var dir = Path.Combine(tempDir, "isolation");
        Directory.CreateDirectory(dir);

        // The script tests come first: CoreBots talks to real hosts, so it only runs once the refusals are proven locally.
        TestNetwork(runner, dir);
        TestFiles(runner, dir);
        TestCoreBots(runner, dir);
        TestProcessState(runner, dir);
    }

    private static SimulationReport RunScript(SimulationRunner runner, string script, Scenario? scenario = null, params string[] protectedDirectories)
    {
        var report = runner.Run(new SimulationRunOptions
        {
            ScriptPath = script,
            Scenario = scenario ?? new Scenario { Name = "isolation" },
            SeedOverride = 7,
            ProtectedDirectories = protectedDirectories
        });
        Assert(report.Outcome == SimulationOutcome.Completed,
            $"{Path.GetFileName(script)}: {report.Outcome} {report.ExceptionText ?? report.StopReason} " + string.Join(" | ", report.CompileErrors));
        return report;
    }

    private static string Logs(SimulationReport report) => string.Join("\n", report.ScriptLogs.Select(l => l.Text));

    private static void TestNetwork(SimulationRunner runner, string dir)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var marker = Path.Combine(dir, "started.txt");
            var script = Path.Combine(dir, "NetBot.cs");
            File.WriteAllText(script, """
            using System;
            using System.Diagnostics;
            using System.IO;
            using System.Net;
            using System.Net.Http;
            using System.Net.Sockets;
            using System.Net.NetworkInformation;
            using Web = System.Net.Http.HttpClient;
            using WebClient = System.Net.WebClient;
            using static System.Net.Dns;
            using Skua.Core.Interfaces;

            public class NetBot
            {
                private const string Url = "http://127.0.0.1:PORT/path?user=SECRET";
                private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(15) };
                private IScriptInterface _bot;

                class OwnClient : HttpClient { public OwnClient() : base(new HttpClientHandler()) { } }
                class OwnWebClient : WebClient { }

                private void Try(string name, Action call)
                {
                    try { call(); _bot.Log($"{name}: reached"); }
                    catch (Exception e) { _bot.Log($"{name}: {(e is AggregateException a ? a.InnerException : e).GetType().Name}"); }
                }

                public void ScriptMain(IScriptInterface bot)
                {
                    _bot = bot;
                    Try("static", () => Shared.GetStringAsync(Url).GetAwaiter().GetResult());
                    Try("new", () => new HttpClient().GetStringAsync(Url).Wait());
                    Try("handler", () => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }, true).PostAsync(Url, new StringContent("SECRET")).Wait());
                    Try("alias", () => new Web().GetByteArrayAsync(Url).Wait());
                    Try("subclass", () => new OwnClient().GetAsync(Url).Wait());
                    Try("send", () => new HttpClient().Send(new HttpRequestMessage(HttpMethod.Put, Url)));
                    Try("invoker", () => new HttpMessageInvoker(new SocketsHttpHandler()).SendAsync(new HttpRequestMessage(HttpMethod.Head, Url), default).Wait());
                    Try("skua-web", () => new Skua.Core.Utils.WebClient(true).GetStringAsync(Url).Wait());
                    Try("skua", () => Skua.Core.Utils.HttpClients.Default.GetStringAsync(Url).Wait());
                    Try("webclient", () => new WebClient().DownloadString(Url));
                    Try("webclient-target", () => { WebClient w = new(); w.DownloadData(Url); });
                    Try("webclient-sub", () => new OwnWebClient().UploadString(Url, "x"));
                    Try("webrequest", () => ((HttpWebRequest)WebRequest.Create(Url)).GetResponse());
                    Try("tcp-ctor", () => new TcpClient("127.0.0.1", PORT));
                    Try("tcp", () => new TcpClient().Connect("127.0.0.1", PORT));
                    Try("tcp-async", () => { using TcpClient c = new(); c.ConnectAsync(IPAddress.Loopback, PORT).Wait(); });
                    Try("tcp-conditional", () => { var c = new TcpClient(); c?.Connect("127.0.0.1", PORT); });
                    Try("socket", () => new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp).Connect(new IPEndPoint(IPAddress.Loopback, PORT)));
                    Try("udp", () => new UdpClient().Send(new byte[1], 1, "127.0.0.1", UDPPORT));
                    Try("dns", () => Dns.GetHostEntry(Dns.GetHostName()));
                    Try("dns-static", () => GetHostAddresses("example.invalid"));
                    Try("ping", () => new Ping().Send("127.0.0.1"));
                    var info = new ProcessStartInfo("cmd.exe", "/c echo x > \"MARKER\"") { CreateNoWindow = true };
                    var process = new Process { StartInfo = info };
                    Process none = null;
                    Func<string, Process> byName = Process.Start;
                    Func<ProcessStartInfo, Process> byInfo = Process.Start;
                    Func<bool> instance = process.Start;
                    bot.Log($"static={Process.Start("explorer", Url) == null} info={Process.Start(info) == null} named={Process.Start(fileName: "msiexec", arguments: Url) == null}");
                    bot.Log($"instance={process.Start()} conditional={process?.Start()} null={none?.Start() == null}");
                    bot.Log($"delegate={byName("notepad.exe") == null}/{byInfo(info) == null}/{instance()}");
                    Skua.Core.Interfaces.IProcessService service = new Skua.Core.Services.ProcessStartService(null, null);
                    Try("service", () => { service.OpenLink(Url); service?.OpenVSC(); Action<string> open = service.OpenLink; open(Url); });
                    Try("xml", () => System.Xml.Linq.XDocument.Load(Url));
                    bot.Log($"online={NetworkInterface.GetIsNetworkAvailable()}");
                }
            }
            """.Replace("UDPPORT", ((IPEndPoint)udp.Client.LocalEndPoint!).Port.ToString()).Replace("PORT", port.ToString())
               .Replace("SECRET", Secret).Replace("MARKER", marker.Replace("\\", "\\\\")));

            var started = DateTime.UtcNow;
            var report = RunScript(runner, script);
            var log = Logs(report);
            Thread.Sleep(300);
            Assert(!listener.Pending() && udp.Available == 0, "Nothing reached the local listeners:\n" + log);
            Assert(!File.Exists(marker), "No program was started");
            Assert(log.Replace("service: reached", "").IndexOf("reached", StringComparison.Ordinal) < 0, "Every network call is refused:\n" + log);
            foreach (var expected in new[] { "static=True info=True named=True", "instance=False conditional=False null=True", "delegate=True/True/False", "service: reached" })
                Assert(log.Contains(expected), $"Nothing is started and nothing is thrown ('{expected}'):\n{log}");
            foreach (var (name, type) in new[]
                     {
                         ("static", "HttpRequestException"), ("new", "HttpRequestException"), ("handler", "HttpRequestException"), ("alias", "HttpRequestException"),
                         ("subclass", "HttpRequestException"), ("send", "HttpRequestException"), ("invoker", "HttpRequestException"), ("skua", "HttpRequestException"), ("skua-web", "HttpRequestException"),
                         ("webclient", "WebException"), ("webclient-target", "WebException"), ("webclient-sub", "WebException"), ("webrequest", "WebException"),
                         ("tcp-ctor", "SocketException"), ("tcp", "SocketException"), ("tcp-async", "SocketException"), ("tcp-conditional", "SocketException"),
                         ("socket", "SocketException"), ("udp", "SocketException"), ("dns", "SocketException"), ("dns-static", "SocketException"),
                         ("ping", "PingException"),
                         ("xml", "WebException")
                     })
                Assert(log.Contains($"{name}: {type}"), $"{name} fails with {type}:\n{log}");
            Assert(log.Contains("online=False"), "The PC's network state is not visible:\n" + log);

            var calls = report.BlockedNetworkCalls;
            var listed = string.Join(" | ", calls);
            Assert(calls.Count == calls.Distinct().Count(), "Each call once: " + listed);
            foreach (var expected in new[]
                     {
                         "HttpClient GET 127.0.0.1", "HttpClient POST 127.0.0.1", "WebClient 127.0.0.1", "WebRequest.Create 127.0.0.1", "TcpClient.Connect 127.0.0.1",
                         "Dns.GetHostEntry this computer", "Dns.GetHostAddresses example.invalid", "Process.Start explorer", "Process.Start cmd.exe", "Process.Start msiexec", "Process.Start notepad.exe", "ProcessStartService.OpenLink 127.0.0.1",
                         "ProcessStartService.OpenVSC"
                     })
                Assert(calls.Contains(expected), $"Listed '{expected}': {listed}");
            foreach (var text in new[] { listed, report.ToMarkdown(), report.ToJson() })
                Assert(!text.Contains(Secret) && !text.Contains("path?user") && !text.Contains(Environment.MachineName + " ", StringComparison.OrdinalIgnoreCase),
                    "No query, body or name in the report");
            Assert(report.ToMarkdown().Contains("## Blocked network calls"), "Report section");

            var again = RunScript(runner, script);
            Assert(Logs(again) == log && again.BlockedNetworkCalls.SequenceEqual(calls) && again.VirtualDuration == report.VirtualDuration, "Two runs are identical");
            Console.WriteLine($"   OK: network paths refused with no connection, nothing started ({calls.Count} listed), two runs identical, {(DateTime.UtcNow - started).TotalSeconds:F0}s");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static string Fingerprint(string root) => string.Join("\n", Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .OrderBy(p => p, StringComparer.Ordinal)
        .Select(p => Directory.Exists(p) ? p : $"{p} {File.GetLastWriteTimeUtc(p).Ticks} {File.GetAttributes(p)} {File.ReadAllText(p)}"));

    private static void TestFiles(SimulationRunner runner, string dir)
    {
        var skua = Path.Combine(dir, "skua");
        Directory.CreateDirectory(Path.Combine(skua, "sub"));
        foreach (var name in new[] { "keep", "over", "append", "delete", "move", "info", "listed", "stream", "victim", "replaced", "source" })
            File.WriteAllText(Path.Combine(skua, name + ".txt"), name);
        File.WriteAllText(Path.Combine(skua, "sub", "a.txt"), "a");
        var free = Path.Combine(dir, "free");
        Directory.CreateDirectory(free);
        var before = Fingerprint(skua);

        var script = Path.Combine(dir, "FileBot.cs");
        File.WriteAllText(script, """
        using System;
        using System.IO;
        using System.Linq;
        using F = System.IO.File;
        using static System.IO.Directory;
        using Skua.Core.Interfaces;

        public class FileBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                string P(string name) => Path.Combine(@"SKUA", name);
                bot.Log($"read={File.ReadAllText(P("keep.txt"))}");
                File.WriteAllText(P("over.txt"), "new");
                F.AppendAllText(P("append.txt"), "+more");
                System.IO.File.Delete(P("delete.txt"));
                File.Move(P("move.txt"), P("moved.txt"));
                File.Copy(P("keep.txt"), P("copied.txt"));
                bot.Log($"over={File.ReadAllText(P("over.txt"))} append={F.ReadAllText(P("append.txt"))} delete={File.Exists(P("delete.txt"))} " +
                        $"move={File.Exists(P("move.txt"))}/{File.ReadAllText(P("moved.txt"))} copy={File.ReadAllText(P("copied.txt"))}");
                try { File.Copy(P("keep.txt"), P("over.txt")); } catch (IOException) { bot.Log("copy onto a file fails"); }
                try { File.WriteAllText(P("none/x.txt"), "x"); } catch (DirectoryNotFoundException) { bot.Log("write without folder fails"); }

                var info = new FileInfo(P("info.txt"));
                info.IsReadOnly = true;
                bot.Log($"readonly={new FileInfo(P("info.txt")).Length}");
                FileInfo listed = new DirectoryInfo(@"SKUA").GetFiles("listed.txt")[0];
                listed.Delete();
                bot.Log($"listed={File.Exists(P("listed.txt"))}");
                using (var writer = new StreamWriter(P("stream.txt"), append: true)) writer.Write("+w");
                using (StreamWriter w2 = new(P("target.txt"))) w2.Write("t");
                using (var fs = new FileStream(P("fs.bin"), FileMode.CreateNew)) fs.WriteByte(65);
                using (var reader = new StreamReader(P("stream.txt"))) bot.Log($"stream={reader.ReadToEnd()} target={File.ReadAllText(P("target.txt"))} fs={File.ReadAllText(P("fs.bin"))}");

                CreateDirectory(P("made"));
                File.WriteAllText(P("made/n.txt"), "n");
                File.WriteAllText(P("sub/b.txt"), "b");
                bot.Log("files=" + string.Join(",", GetFiles(@"SKUA").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)));
                bot.Log("all=" + Directory.EnumerateFiles(@"SKUA", "*.txt", SearchOption.AllDirectories).Count() + " dirs=" + string.Join(",", Directory.GetDirectories(@"SKUA").Select(Path.GetFileName)));
                bot.Log("group=" + string.Join(",", new[] { P("delete.txt"), P("keep.txt"), P("over.txt") }.Where(File.Exists).Select(File.ReadAllText)));
                try { Directory.Delete(P("sub"), true); } catch (IOException) { bot.Log("real folder kept"); }
                try { Directory.Move(P("sub"), P("sub2")); } catch (IOException) { bot.Log("real folder not moved"); }
                Directory.Delete(P("made"), true);
                bot.Log($"made={Directory.Exists(P("made"))}");

                // Members whose path argument changes a file too.
                File.WriteAllText(Path.Combine(@"FREE", "in.txt"), "in");
                new FileInfo(Path.Combine(@"FREE", "in.txt")).MoveTo(P("victim.txt"), true);
                File.Replace(P("source.txt"), P("replaced.txt"), null);
                bot.Log($"moved-in={File.ReadAllText(P("victim.txt"))} replaced={File.ReadAllText(P("replaced.txt"))} source={File.Exists(P("source.txt"))}");

                // Outside the protected folders nothing changes.
                File.WriteAllText(Path.Combine(@"FREE", "out.txt"), "out");
            }
        }
        """.Replace("SKUA", skua).Replace("FREE", free));

        var first = RunScript(runner, script, null, skua);
        var log = Logs(first);
        Assert(Fingerprint(skua) == before, "The protected folder is unchanged:\n" + log);
        Assert(File.ReadAllText(Path.Combine(free, "out.txt")) == "out", "Writes elsewhere happen");
        foreach (var expected in new[]
                 {
                     "read=keep", "over=new append=append+more delete=False move=False/move copy=keep", "copy onto a file fails", "write without folder fails",
                     "readonly=4", "listed=False", "stream=stream+w target=t fs=A",
                     "files=append.txt,copied.txt,fs.bin,info.txt,keep.txt,moved.txt,over.txt,replaced.txt,source.txt,stream.txt,target.txt,victim.txt", "all=14 dirs=made,sub", "group=keep,new",
                     "real folder kept", "real folder not moved", "made=False", "moved-in=in replaced=source source=False"
                 })
            Assert(log.Contains(expected), $"Expected '{expected}':\n{log}");
        var second = Logs(RunScript(runner, script, null, skua));
        Assert(second == log, "The second run sees none of the first run's writes:\n" + second);
        Assert(first.BlockedNetworkCalls.Count == 0, "No network section for a script without network");
        Console.WriteLine("   OK: writes, deletes, moves, streams and listings go to the run's overlay; the folder is unchanged; two runs identical");
    }

    /// <summary>What a script sets for its whole process stays in its run, and the PC's language changes no run (CoreBots sets the default culture).</summary>
    private static void TestProcessState(SimulationRunner runner, string dir)
    {
        string Write(string name, string body)
        {
            var path = Path.Combine(dir, name + ".cs");
            File.WriteAllText(path, $$"""
            using System;
            using System.Globalization;
            using System.Threading;
            using System.Threading.Tasks;
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    string Now() => $"{1234.5:N1} {double.Parse("1.5")} {CultureInfo.CurrentUICulture.Name}";
                    string InThread() { var text = ""; var t = new Thread(() => text = Now()); t.Start(); t.Join(); return text; }
                    void Tell(string when) => bot.Log($"{when}: {Now()} | thread {InThread()} | task {Task.Run(Now).Result} | " +
                        $"default {CultureInfo.DefaultThreadCurrentCulture?.Name ?? "none"} | SKUASIM_TEST={Environment.GetEnvironmentVariable("SKUASIM_TEST") ?? "none"}");
                    Tell("start");
                    {{body}}
                    Tell("end");
                }
            }
            """);
            return path;
        }
        var plain = Write("PlainBot", "bot.Sleep(1000);");
        // The assignments of CoreBots' EnforceInvariantCulture, with another culture.
        var changer = Write("ChangerBot", """
            var german = new CultureInfo("de-DE");
            (Thread.CurrentThread.CurrentCulture, Thread.CurrentThread.CurrentUICulture, CultureInfo.DefaultThreadCurrentCulture, CultureInfo.DefaultThreadCurrentUICulture) =
                (german, german, german, german);
            Environment.SetEnvironmentVariable("SKUASIM_TEST", "set");
            bot.Sleep(1000);
            """);
        var defaultOnly = Write("DefaultBot", """
            CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("de-DE");
            Environment.SetEnvironmentVariable("SKUASIM_TEST", "x", EnvironmentVariableTarget.Process);
            Tell("set");
            CultureInfo.DefaultThreadCurrentCulture = null;
            CultureInfo.DefaultThreadCurrentUICulture = null;
            Environment.SetEnvironmentVariable("SKUASIM_TEST", null);
            """);

        const string start = "1,234.5 1.5 ", german = "1.234,5 15 de-DE";
        string Line(string when, string culture, string name, string variable) => $"{when}: {culture} | thread {culture} | task {culture} | default {name} | SKUASIM_TEST={variable}";
        var (culture, uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            string? first = null;
            foreach (var pc in new[] { "pt-BR", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(pc);
                var before = RunScript(runner, plain);
                Assert(Logs(before) == Line("start", start, "none", "none") + "\n" + Line("end", start, "none", "none"), $"A run on a {pc} PC:\n" + Logs(before));
                Assert(Logs(RunScript(runner, changer)) == Line("start", start, "none", "none") + "\n" + Line("end", german, "de-DE", "set"), "What a script sets holds in its own run:\n" + Logs(RunScript(runner, changer)));
                var log = Logs(RunScript(runner, defaultOnly));
                Assert(log == Line("start", start, "none", "none") + "\n" + Line("set", german, "de-DE", "x") + "\n" + Line("end", start, "none", "none"), "The default alone, set and taken back:\n" + log);
                var after = RunScript(runner, plain);
                string Text(SimulationReport r) => string.Join("\n", r.ToMarkdown().Split('\n').Where(l => !l.Contains("Compil") && !l.Contains("real", StringComparison.OrdinalIgnoreCase)));
                Assert(Logs(after) == Logs(before) && Text(after) == Text(before), "The run after them is the run before them:\n" + Text(before) + "\n---\n" + Text(after));
                Assert(first == null || first == Text(before), "The PC's language changes no report:\n" + first + "\n---\n" + Text(before));
                first = Text(before);
                Assert(CultureInfo.CurrentCulture.Name == pc && CultureInfo.CurrentUICulture.Name == pc, "The caller keeps its culture");
            }

            // Side by side: the changer's run overlaps the plain ones.
            var together = Enumerable.Range(0, 8).AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(i => Logs(RunScript(runner, i % 2 == 0 ? changer : plain))).ToList();
            Assert(together.Where((_, i) => i % 2 == 1).All(l => l == together[1] && l.EndsWith(Line("end", start, "none", "none"))) &&
                   together.Where((_, i) => i % 2 == 0).All(l => l.EndsWith(Line("end", german, "de-DE", "set"))), "Runs side by side:\n" + string.Join("\n--\n", together));
            Assert(CultureInfo.DefaultThreadCurrentCulture == null && CultureInfo.DefaultThreadCurrentUICulture == null && Environment.GetEnvironmentVariable("SKUASIM_TEST") == null,
                "No script, CoreBots included, changed the process");
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, uiCulture);
        }
        Console.WriteLine("   OK: default culture and environment variables stay in the run that sets them, alone, in a row and side by side; the PC's language changes nothing");
    }

    private static void TestCoreBots(SimulationRunner runner, string dir)
    {
        var skua = ClientFileSources.SkuaDIR;
        var watched = new[] { "DataCollectionSettings.txt", "OneTimeMessages.txt", "ReadMeV1.txt", "QuestData.json" }.Select(n => Path.Combine(skua, n)).ToList();
        string State() => string.Join("\n", watched.Select(p => File.Exists(p) ? $"{Path.GetFileName(p)} {File.GetLastWriteTimeUtc(p).Ticks} {new FileInfo(p).Length}" : "missing"));
        var before = State();

        var script = Path.Combine(dir, "ConsentBot.cs");
        File.WriteAllText(script, """
        //cs_include Scripts/CoreBots.cs
        using System.IO;
        using Skua.Core.Interfaces;
        using Skua.Core.Models;

        public class ConsentBot
        {
            public CoreBots Core => CoreBots.Instance;

            public void ScriptMain(IScriptInterface bot)
            {
                var settings = Path.Combine(ClientFileSources.SkuaDIR, "DataCollectionSettings.txt");
                File.WriteAllText(settings, "UserID: 00000000-0000-0000-0000-000000000000\ngenericDataConsent: True\nscriptNameConsent: True\nstopTimeConsent: True\n");
                Core.SetOptions();
                bot.Sleep(5000);
                Core.SetOptions(false);
                bot.Sleep(5000);
                bot.Log("settings=" + File.ReadAllLines(settings).Length);
            }
        }
        """);
        var scenario = new Scenario { Name = "consent", Player = new PlayerSetup { Username = "ConsentTester", Level = 100 }, Limits = new LimitsSetup { MaxVirtualMinutes = 20 } };

        var first = RunScript(runner, script, scenario);
        var calls = string.Join(" | ", first.BlockedNetworkCalls);
        Assert(first.BlockedNetworkCalls.Contains("HttpClient POST docs.google.com"), "CoreBots' data form is refused: " + calls + "\n" + Logs(first));
        Assert(State() == before, "The real Skua files are unchanged:\n" + before + "\n---\n" + State());
        var second = RunScript(runner, script, scenario);
        Assert(Logs(second) == Logs(first) && second.BlockedNetworkCalls.SequenceEqual(first.BlockedNetworkCalls) && second.VirtualDuration == first.VirtualDuration,
            "Two runs are identical:\n" + Logs(first) + "\n---\n" + Logs(second));
        Console.WriteLine($"   OK: CoreBots with consent posts nothing ({calls}), real files unchanged, two runs identical");
    }
}
