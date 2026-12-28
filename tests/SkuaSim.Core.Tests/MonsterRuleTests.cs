using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;
using Seen = MonsterEffectTests.Seen;

/// <summary>
/// 130. What monsters do for themselves and for each other (Data/MonsterRules.cs, Data/MonsterRulesReader.cs, World/SimWorld.MonsterRules.cs): shields,
/// invulnerability, returned damage, protection while another monster lives. The recordings are written here in the form of the Collector's real ones, with
/// round numbers. <c>SKUASIM_CORE_ONLY=monsterrules</c> runs it.
/// </summary>
internal static class MonsterRuleTests
{
    public const string ChildArg = "--monster-rules-fingerprint";
    private const string Map = "zzeffects";
    private const int Hp = 500_000_000;

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("130. Testing what monsters do for themselves...");
        var dir = Path.Combine(tempDir, "monsterrules");
        Directory.CreateDirectory(dir);
        TestReader(dir);
        TestFile(dir);
        Rules().Save(Path.Combine(dir, MonsterRulesFile.DefaultFileName));
        var bare = Path.Combine(dir, "bare");
        Directory.CreateDirectory(bare);
        var runner = new SimulationRunner(installation);
        TestShield(runner, dir);
        TestInvulnerable(runner, dir);
        TestReturned(runner, dir);
        TestProtected(runner, dir);
        TestEscherion(runner, dir, bare);
        TestRoom(runner, dir);
        TestNothingWithout(runner, dir, bare);
        TestCrossProcess(dir);
        Console.WriteLine("   OK: read from recordings with their evidence, shields absorb and break, invulnerable for its time, damage returned to who hits, protected while another lives, one shield per room, the same in two processes");
    }

    // ---------------------------------------------------------------- the reader

    /// <summary>One fight as the server sent it, written as the views of two players: the second begins 40 ms later and has its own names for the players.</summary>
    private sealed class Recorded(string cell, int minute, params (int Slot, string Name, int Hp)[] monsters)
    {
        private readonly List<(int T, string Json)> _events = [];
        private readonly Dictionary<int, int> _hp = monsters.ToDictionary(m => m.Slot, m => m.Hp);
        private int _loss = 1000;

        private static string Hit(int who, int slot, int hp) => $$"""{"iRes":1,"cInf":"P{{who}}","a":[{"hp":{{hp}},"actRef":"aa","type":"hit","tInf":"m:{{slot}}"}],"actID":{{who}} }""";

        /// <summary>A hit; the HP falls by a little more each time, as no two fights are the same.</summary>
        public Recorded Hits(int t, int who, int slot, int? damage = null)
        {
            var amount = damage ?? ++_loss;
            _hp[slot] -= amount;
            _events.Add((t, $$"""{"c":"ct","p":{"m":{"{{slot}}":{"intHP":{{_hp[slot]}} } },"sarsa":[{{Hit(who, slot, amount)}}]} }"""));
            return this;
        }

        public Recorded OnShield(int t, int who, int slot, int left)
        {
            _events.Add((t, $$"""{"c":"ct","p":{"m":{"{{slot}}":{"intSG":{{left}} } },"sarsa":[{{Hit(who, slot, 0)}}]} }"""));
            return this;
        }

        public Recorded Breaks(int t, int who, int slot, string aura, int rest)
        {
            _hp[slot] -= rest;
            _events.Add((t, $$"""{"c":"ct","p":{"m":{"{{slot}}":{"intSG":0,"intHP":{{_hp[slot]}} } },"a":[{"aura":{"nam":"{{aura}}"},"cmd":"aura--","tInf":"m:{{slot}}"}],"sarsa":[{{Hit(who, slot, rest)}}]} }"""));
            return this;
        }

        public Recorded On(int t, int slot, string aura, int seconds, int val = 0, string? text = null)
        {
            _events.Add((t, $$"""{"c":"ct","p":{"a":[{"auras":[{"passive":false,"isNew":true,"nam":"{{aura}}","casterId":{{slot}},"dur":{{seconds}},"casterType":"m","t":"s"{{(val > 0 ? $",\"val\":{val}" : "")}}{{(text != null ? $",\"msgOn\":\"{text}\"" : "")}} }],"cInf":"m:{{slot}}","cmd":"aura++","tInf":"m:{{slot}}"}]} }"""));
            return this;
        }

        public Recorded Off(int t, int slot, string aura)
        {
            _events.Add((t, $$"""{"c":"ct","p":{"a":[{"aura":{"nam":"{{aura}}"},"cmd":"aura--","tInf":"m:{{slot}}"}]} }"""));
            return this;
        }

        public Recorded Returns(int t, int who, int slot, int damage)
        {
            _events.Add((t, $$"""{"c":"sar","p":{"actionResult":{"hp":{{damage}},"cInf":"m:{{slot}}","typ":"d","tInf":"P{{who}}"},"iRes":1} }"""));
            return this;
        }

        public Recorded Dies(int t, int who, int slot) => Hits(t, who, slot, _hp[slot]);

        public void Save(string folder, string[] classes, bool bothViews = true)
        {
            var start = new DateTime(2026, 12, 25, 20, 0, 0, DateTimeKind.Utc).AddMinutes(minute);
            for (var view = 0; view < (bothViews ? 2 : 1); view++)
            {
                var began = start.AddMilliseconds(40 * view);
                string Names(string json) => json.Replace("P1", view == 0 ? "p1" : "p2").Replace("P2", view == 0 ? "p2" : "p1");
                var lines = new List<string>
                {
                    new JObject
                    {
                        ["format"] = 1, ["collector"] = "1.18.0", ["startedUtc"] = began.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture), ["map"] = Map, ["cell"] = cell, ["roomPlayers"] = 2,
                        ["monsters"] = new JArray(monsters.Select(m => new JObject { ["Slot"] = m.Slot, ["Id"] = 6000 + m.Slot, ["Name"] = m.Name, ["Level"] = 60, ["MaxHp"] = m.Hp, ["Hp"] = m.Hp }))
                    }.ToString(Newtonsoft.Json.Formatting.None)
                };
                lines.AddRange(_events.OrderBy(e => e.T).Select(e => $"{{\"t\":{Math.Max(0, e.T - 40 * view)},{Names(e.Json)[1..]}"));
                lines.Add(new JObject
                {
                    ["end"] = "killed", ["t"] = _events.Max(e => e.T), ["monsterId"] = 6000 + monsters[0].Slot, ["partySize"] = 2, ["pingMs"] = 300,
                    ["players"] = new JArray(new[] { view, 1 - view }.Select((p, i) => new JObject { ["Player"] = "p" + (i + 1), ["Own"] = i == 0, ["Class"] = classes[p], ["Level"] = 100, ["Rank"] = 10 })),
                    ["dropped"] = new JObject()
                }.ToString(Newtonsoft.Json.Formatting.None));
                var name = $"fight_{began.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture)}_{6000 + monsters[0].Slot}_b_2_{minute * 2 + view:x8}.jsonl.gz";
                using var file = new GZipStream(File.Create(Path.Combine(folder, name)), CompressionLevel.Fastest);
                file.Write(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));
            }
        }
    }

    private static string Text(MonsterRule r) => string.Create(CultureInfo.InvariantCulture, $"{r.Monster}: {r.Kind} {r.Aura}{(r.Value > 0 ? " val " + r.Value : "")}{(r.DurationMs > 0 ? $" for {r.DurationMs}" : "")}") +
        (r.FirstMs is { } first ? $" at {first}" : "") + (r.IntervalMs is { } every ? $" every {every}" : "") + (r.Phase != null ? " " + r.Phase : "") + (r.EndedBy != null ? $" until {r.EndedBy} again {r.AgainMs}" : "") +
        (r.Protectors.Count > 0 ? $" by {string.Join(",", r.Protectors)}" : "") + (r.Unclear.Count > 0 ? $" unclear {string.Join(",", r.Unclear)}" : "") + (r.DamagePerHit is { } hit ? $" takes {hit}" : "") +
        (r.Evidence is { } e ? $" ({e.Fights} fights, {e.Casts} casts, {e.Hits} for, {e.Against} against)" : "");

    private static void TestReader(string dir)
    {
        var folder = Path.Combine(dir, "fights");
        Directory.CreateDirectory(folder);
        string[] two = ["Aa Class", "Bb Class"];
        for (var i = 0; i < 3; i++)
        {
            // A shield of 50,000 twice: six hits each only use it up, the next one breaks it.
            var shield = new Recorded("r1", i, (1, "Shielder", 200_000)).Hits(0, 1, 1);
            foreach (var at in new[] { 200, 18_200 })
            {
                shield.On(at, 1, "Bulwark", 30, 50_000, "It hides behind a wall!");
                for (var h = 1; h <= 6; h++)
                    shield.OnShield(at + h * 300, 1 + h % 2, 1, 50_000 - h * (8000 + i));
                shield.Breaks(at + 2100, 1, 1, "Bulwark", 700 + i).Hits(at + 2500, 1, 1).Hits(at + 2700, 2, 1).Hits(at + 2900, 1, 1);
            }
            shield.Dies(22_000, 2, 1).Save(folder, two);

            // 100 damage back for each of eight hits. Its look-alike below gives it back five times only.
            foreach (var (name, minute, hits) in new[] { ("Warder", 10, 8), ("Few", 20, 2) })
            {
                var ward = new Recorded("r2", minute + i, (2, name, 100_000)).On(150, 2, "Thorns", 60, 100);
                for (var h = 1; h <= hits; h++)
                    ward.Returns(h * 500, 1 + h % 2, 2, 100).Hits(h * 500 + 1, 1 + h % 2, 2);
                ward.Save(folder, two);
            }

            // No damage for 5 s, damage before and after.
            var phase = new Recorded("r3", 30 + i, (3, "Phaser", 100_000));
            for (var h = 0; h < 6; h++)
                phase.Hits(h * 500, 1 + h % 2, 3).Hits(5200 + h * 500, 1 + h % 2, 3, 0).Hits(11_000 + h * 500, 1 + h % 2, 3);
            phase.On(5000, 3, "Untouchable", 5).Off(10_010, 3, "Untouchable").Save(folder, two);

            // The king is only hurt after the guard died; the bowman died before it. A sign on the king that nobody can explain.
            var king = new Recorded("r4", 40 + i, (4, "King", 100_000), (5, "Guard", 50_000), (6, "Bowman", 50_000)).On(2500, 4, "Crown", 60, 0, "The king is not amused.");
            for (var h = 0; h < 4; h++)
                king.Hits(1000 + h * 1000, 1 + h % 2, 4, 0);
            king.Dies(2700, 1, 6).Dies(5000, 2, 5).Hits(5300, 1, 4).Hits(5600, 2, 4).Dies(6000, 1, 4).Save(folder, two);

            // Every hit does 1.
            var crystal = new Recorded("r5", 50 + i, (7, "Crystal", 400));
            for (var h = 0; h < 18; h++)
                crystal.Hits(h * 100, 1 + h % 2, 7, 1);
            crystal.Save(folder, two);
        }
        File.WriteAllText(Path.Combine(folder, "fight_20261225-235900000_6001_b_2_0000ffff.jsonl.gz"), "broken");

        var problems = new List<string>();
        var read = MonsterRulesReader.Read([folder], problems.Add);
        string[] expected =
        [
            "Crystal: FixedDamage  takes 1 (3 fights, 0 casts, 54 for, 0 against)",
            "Few: Unknown Thorns val 100 for 60000 at 150 (3 fights, 3 casts, 0 for, 0 against)",
            "King: Protected  by Guard unclear Bowman takes 0 (3 fights, 0 casts, 12 for, 0 against)",
            "King: Unknown Crown for 60000 at 2500 protected (3 fights, 3 casts, 0 for, 0 against)",
            "Phaser: Invulnerable Untouchable for 5010 at 5000 (3 fights, 3 casts, 18 for, 0 against)",
            // The hit that brings the first gauge is left out: whether it came before the shield is not visible.
            "Shielder: Shield Bulwark val 50000 for 30000 at 200 every 18000 (3 fights, 6 casts, 30 for, 0 against)",
            "Warder: Returns Thorns val 100 for 60000 at 150 (3 fights, 3 casts, 24 for, 0 against)"
        ];
        var got = read.Rules.Select(Text).ToList();
        Assert(got.SequenceEqual(expected), "The rules read from the recordings:\n  " + string.Join("\n  ", got) + "\n  dropped: " + string.Join("; ", read.Dropped));
        Assert(read.Dropped.Count == 1 && read.Dropped[0].Contains("Few") && read.Dropped[0].Contains("6 of 6 landed hits returned"), $"Dropped: {string.Join("; ", read.Dropped)}");
        Assert(read.Source.Contains("36 views of 18 fights"), $"Two views are one fight: {read.Source}");
        Assert(problems.Count == 1, $"The broken file is named: {string.Join("; ", problems)}");
        var json = read.ToJson();
        Assert(json == MonsterRulesReader.Read([folder]).ToJson() && !json.Contains('\r') && !Regex.IsMatch(json, "\"p[12]\"|Aa Class"), "The same bytes twice, and nothing about the players");

        // One view of each fight: every count of that player's own hits falls below the limits or is halved, never invented.
        foreach (var second in Directory.GetFiles(folder, "*040_*"))
            File.Delete(second);
        var half = MonsterRulesReader.Read([folder]);
        Assert(half.Rules.Select(Text).Contains("Shielder: Shield Bulwark val 50000 for 30000 at 200 every 18000 (3 fights, 6 casts, 18 for, 0 against)"), "A view counts its own player's hits");
        Assert(!half.Rules.Any(r => r.Kind is MonsterRuleKind.FixedDamage or MonsterRuleKind.Returns), "27 hits of one class show no fixed damage, 12 hits no returned damage");
    }

    private static void TestFile(string dir)
    {
        var path = Path.Combine(dir, "file.json");
        var file = Rules();
        file.Save(path);
        Assert(MonsterRulesFile.TryLoad(path)!.ToJson() == file.ToJson() && MonsterRulesFile.TryLoad(path + "x") == null, "Written and read again; no file is no error");
        File.WriteAllText(path, "{ \"format\": 99 }");
        try
        {
            MonsterRulesFile.TryLoad(path);
            Assert(false, "An unknown format must be refused");
        }
        catch (GameDataUnavailableException) { }
        // Escherion's rule needs no file, stays beside one, and gives way to a measured one.
        Assert(new MonsterRuleCatalog(file).Of("Escherion", "escherion").Protection is { Evidence: null, Source.Length: > 0 }, "The known rule stays");
        file.Rules.Add(new() { Kind = MonsterRuleKind.Protected, Map = "escherion", Monster = "Escherion", Protectors = ["Staff of Inversion"], DamagePerHit = 0, Evidence = new(9, 0, 90, 0) });
        Assert(new MonsterRuleCatalog(file).Of("escherion", "Escherion").Protection!.Evidence!.Fights == 9, "A measured rule takes its place");

        // A new snapshot keeps the rules it was made with.
        var data = Path.Combine(dir, "snap");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "gamedata.json"), "{\"SchemaVersion\":12}");
        file.Save(Path.Combine(data, MonsterRulesFile.DefaultFileName));
        var snapshot = DataSnapshot.Create("rules", Path.Combine(data, "gamedata.json"), null, null, Path.Combine(data, "snapshots"), new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc));
        Assert(File.ReadAllText(Path.Combine(snapshot.Directory, MonsterRulesFile.DefaultFileName)) == file.ToJson(), "The snapshot holds the rules");
    }

    // ---------------------------------------------------------------- fights

    private static MonsterRulesFile Rules()
    {
        MonsterRule Of(MonsterRuleKind kind, string monster, string? aura = null) => new() { Kind = kind, Map = Map, Monster = monster, Aura = aura, Evidence = new(5, 9, 99, 0), Source = "test" };
        return new()
        {
            Source = "test",
            Rules =
            [
                Of(MonsterRuleKind.Shield, "Shielder", "Bulwark") with { Value = 200_000, DurationMs = 30_000, FirstMs = 200, IntervalMs = 28_000 },
                Of(MonsterRuleKind.Shield, "Slow Shielder", "Bulwark") with { Value = 400_000_000, DurationMs = 6000, FirstMs = 200, IntervalMs = 20_000 },
                Of(MonsterRuleKind.Invulnerable, "Phaser", "Untouchable") with { DurationMs = 5000, FirstMs = 6000, IntervalMs = 20_000 },
                Of(MonsterRuleKind.Returns, "Warder", "Thorns") with { Value = 500, DurationMs = 3_600_000, FirstMs = 310 },
                Of(MonsterRuleKind.Returns, "Chaos Lord You", "Thorns") with { Value = 500, DurationMs = 3_600_000, FirstMs = 310 },
                Of(MonsterRuleKind.Protected, "King") with { Protectors = ["Guard"], Unclear = ["Bowman"], DamagePerHit = 0 },
                Of(MonsterRuleKind.Unknown, "King", "Crown") with { DurationMs = 60_000, FirstMs = 1000, Phase = "protected", Text = "The king is not amused." },
                Of(MonsterRuleKind.Invulnerable, "King", "Last Stand") with { DurationMs = 4000, FirstMs = 3000, Phase = "unprotected" },
                Of(MonsterRuleKind.Unknown, "King", "Rare Sign") with { DurationMs = 4000, Evidence = new(1, 1, 0, 0) },
                Of(MonsterRuleKind.FixedDamage, "Crystal") with { DamagePerHit = 1 },
                Of(MonsterRuleKind.Returns, "Duelist", "Thorns") with { Value = 300, DurationMs = 3_600_000, FirstMs = 100, EndedBy = "Bulwark", AgainMs = 6000 },
                Of(MonsterRuleKind.Shield, "Duelist", "Bulwark") with { Value = 100_000, DurationMs = 30_000, FirstMs = 15_000, IntervalMs = 25_000 }
            ]
        };
    }

    private static List<Seen> HitsOn(List<Seen> events, string monster) => events.Where(e => e.Kind == "hit" && e.Target == monster).ToList();

    private static long Absorbed(IEnumerable<Seen> hits) => hits.Sum(h => Regex.Match(h.Reason, "absorbs ([0-9,]+),") is { Success: true } m ? long.Parse(m.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture) : 0);

    /// <summary>The shield takes exactly its value and the breaking hit does its rest; an unbroken one ends by itself.</summary>
    private static void TestShield(SimulationRunner runner, string dir)
    {
        var r = MonsterEffectTests.Fight(runner, dir, "Shield", "Shielder", "Hit(1, 80, 1, 2);", out var events);
        var fight = events.First(e => e.Kind == "skill").T;
        var (on, off) = (MonsterEffectTests.On(events, "Bulwark"), MonsterEffectTests.Off(events, "Bulwark"));
        Assert(on.Select(t => t - fight).SequenceEqual([200, 28_200, 56_200]) && off.Count == 3, $"Bulwark on at {string.Join(" ", on.Select(t => t - fight))}, {off.Count} ends");
        for (var i = 0; i < 3; i++)
        {
            var under = HitsOn(events, "Shielder").Where(h => h.T > on[i] && h.T <= off[i] && h.Reason.Contains("absorbs")).ToList();
            Assert(under.Count > 1 && under.SkipLast(1).All(h => h.Amount == 0) && under[^1] is { Amount: > 0 } last && last.Reason.Contains("breaks") && last.T == off[i], $"Cast {i}: {string.Join(" | ", under.Select(h => $"{h.T} {h.Amount} {h.Reason}"))}");
            Assert(Absorbed(under) == 200_000 && under.SkipLast(1).Select(h => h.Left).Distinct().Count() == 1 && under[^2].Left - under[^1].Left == under[^1].Amount, $"Cast {i} takes {Absorbed(under)}, the rest goes through");
        }
        Assert(HitsOn(events, "Shielder").Where(h => h.Reason.Length == 0 || !h.Reason.Contains("absorbs")).All(h => h.Amount > 0), "Without it every hit does damage");
        Assert(r.FinalState.MonsterRuleUses.Single() is { Casts: 3, Amount: 600_000, Unknown: "" } && r.ToMarkdown().Contains("absorbs 200,000 damage, then breaks"), "The report's table");

        MonsterEffectTests.Fight(runner, dir, "Unbroken", "Slow Shielder", "Hit(1, 30, 1, 2);", out events);
        (on, off) = (MonsterEffectTests.On(events, "Bulwark"), MonsterEffectTests.Off(events, "Bulwark"));
        Assert(off.SequenceEqual(on.Select(t => t + 6000)) && HitsOn(events, "Slow Shielder").All(h => h.Amount == 0 == on.Any(t => h.T > t && h.T < t + 6000)), "An unbroken shield holds until its time is over");
    }

    private static void TestInvulnerable(SimulationRunner runner, string dir)
    {
        var r = MonsterEffectTests.Fight(runner, dir, "Phase", "Phaser", """
            var seen = 0; for (var i = 0; i < 500; i++) { Hit(1, 0); if (!bot.Player.HasTarget) bot.Combat.Attack(1); bot.Skills.UseSkill(1); if (bot.Target.HasActiveAura("Untouchable")) seen++; bot.Sleep(100); }
            bot.Log($"seen={seen}");
            """, out var events);
        var fight = events.First(e => e.Kind == "skill").T;
        var on = MonsterEffectTests.On(events, "Untouchable");
        Assert(on.Select(t => t - fight).SequenceEqual([6000, 26_000, 46_000]) && MonsterEffectTests.Off(events, "Untouchable").Take(2).SequenceEqual(on.Take(2).Select(t => t + 5000)), "On at its times, off by itself");
        var hits = HitsOn(events, "Phaser");
        bool Under(Seen h) => on.Any(t => h.T > t && h.T < t + 5000);
        Assert(hits.Count(Under) > 3 && hits.All(h => h.Amount == 0 == Under(h)), $"No damage only while it is on: {hits.Count(Under)} hits");
        Assert(r.ScriptLogs.Any(l => Regex.IsMatch(l.Text, "seen=1[2-5][0-9]")), $"The script sees the aura: {string.Join(" ", r.ScriptLogs.Select(l => l.Text).Where(t => t.Contains("seen=")))}");
    }

    /// <summary>Each landed hit costs its maker 500, nobody else; a miss costs nothing; it can kill.</summary>
    private static void TestReturned(SimulationRunner runner, string dir)
    {
        MonsterEffectTests.Fight(runner, dir, "Returned", "Warder", "if (bot.Player.Username == \"Aaone\") Hit(1, 40, 1, 2); else bot.Sleep(40000);", out var events, change: s =>
        {
            s.Player.Username = "Aaone";
            s.Player.MaxHealth = 10_000_000;
            s.Accounts = [new() { Name = "Bbtwo" }];
        });
        var back = events.Where(e => e is { Kind: "hit", Target: "player" } && e.Reason == "returned by 'Thorns'").ToList();
        var hits = HitsOn(events, "Warder").Where(h => h.T > MonsterEffectTests.On(events, "Thorns")[0]).ToList();
        Assert(hits.Count > 10 && back.All(b => b is { Actor: 1, Amount: 500, Source: "Warder" }) && back.Select(b => b.T).SequenceEqual(hits.Select(h => h.T)), $"{hits.Count} hits, {back.Count} returned: {string.Join(" ", back.Select(b => b.Amount).Distinct())}");

        // A monster whose own effect takes 20 % hit from the player (test 127): only what lands comes back.
        MonsterEffectTests.Fight(runner, dir, "Missed", "Chaos Lord You", "Hit(1, 300, 1, 2);", out events, "Zz Effect Class", change: s => s.Player.MaxHealth = 10_000_000);
        Assert(events.Any(e => e is { Kind: "miss", Source: "player" }) && events.Where(e => e.Reason == "returned by 'Thorns'").Select(b => b.T)
            .SequenceEqual(HitsOn(events, "Chaos Lord You").Where(h => h.T > MonsterEffectTests.On(events, "Thorns")[0]).Select(h => h.T)), "A miss returns nothing");

        MonsterEffectTests.Fight(runner, dir, "Fatal", "Warder", "Hit(1, 40, 1, 2);", out events, change: s => { s.Player.MaxHealth = 900; s.World.PlayerRespawnSeconds = 10; });
        var killed = events.Where(e => e.Kind == "playerDeath").Select(d => events.Last(e => e is { Kind: "hit", Target: "player" } && e.T <= d.T)).ToList();
        Assert(killed.Any(k => k is { Left: 0, Reason: "returned by 'Thorns'" }), "Returned damage kills");

        // Another own aura takes it off, and it comes back after its time.
        MonsterEffectTests.Fight(runner, dir, "Duel", "Duelist", "Hit(1, 60, 1, 2);", out events, change: s => s.Player.MaxHealth = 10_000_000);
        var fight = events.First(e => e.Kind == "skill").T;
        Assert(MonsterEffectTests.On(events, "Thorns").Select(t => t - fight).SequenceEqual([100, 21_000, 46_000]) && MonsterEffectTests.Off(events, "Thorns").Take(2).Select(t => t - fight).SequenceEqual([15_000, 40_000]),
            $"Thorns on {string.Join(" ", MonsterEffectTests.On(events, "Thorns").Select(t => t - fight))}, off {string.Join(" ", MonsterEffectTests.Off(events, "Thorns").Select(t => t - fight))}");
        Assert(!events.Any(e => e.Reason == "returned by 'Thorns'" && e.T - fight is > 15_000 and < 21_000), "Nothing comes back while it is off");
    }

    /// <summary>No damage while the guard lives; the auras of the protected part end with it, those of the other part begin.</summary>
    private static void TestProtected(SimulationRunner runner, string dir)
    {
        const string Body = "bot.Combat.Attack(1); Hit(1, 20, 1, 2); bot.Combat.Attack(2); while (bot.Monsters.CurrentMonsters.Any(m => m.MapID == 2 && m.Alive)) Hit(2, 1, 1, 2); bot.Combat.Attack(1); Hit(1, 30, 1, 2);";
        var r = MonsterEffectTests.Fight(runner, dir, "Protect", "King", Body, out var events, change: s =>
        {
            s.World.MonsterRespawnSeconds = 500;
            s.Maps[Map].Monsters.AddRange([new() { Name = "Guard", Cell = "r1", MaxHP = 300_000, Level = 1 }, new() { Name = "Bowman", Cell = "r1", MaxHP = 300_000, Level = 1 }]);
        });
        var dead = events.Single(e => e is { Kind: "monsterDeath" }).T;
        var (before, after) = (HitsOn(events, "King").Where(h => h.T <= dead).ToList(), HitsOn(events, "King").Where(h => h.T > dead).ToList());
        var stand = MonsterEffectTests.On(events, "Last Stand").Single();
        Assert(before.Count > 5 && before.All(h => h.Amount == 0) && after.Count > 5 && after.All(h => h.T == stand || h.Amount == 0 == (h.T > stand && h.T < stand + 4000)), $"Protected while the guard lives (dead at {dead}, last stand at {stand}) and not after: {string.Join(" ", HitsOn(events, "King").Select(h => $"{h.T}:{h.Amount}"))}");
        Assert(stand == dead + 3000 && MonsterEffectTests.Off(events, "Crown").Contains(dead), "Its auras change with the end of the protection");
        Assert(r.SynthesizedData.Count(s => s.Key == "monster-aura:king:crown" && s.Description.Contains("The king is not amused.")) == 1, "An unknown aura is reported once, with its text");
        Assert(r.SynthesizedData.Any(s => s.Key == "monster-protector:king:bowman") && r.SynthesizedData.Any(s => s.Key == "monster-aura-time:king:rare sign") && MonsterEffectTests.On(events, "Rare Sign").Count == 0,
            "Whether the bowman protects, and when the rare sign comes, is not known");

        MonsterEffectTests.Fight(runner, dir, "One", "Crystal", "Hit(1, 20, 1, 2);", out events, hp: 400);
        Assert(HitsOn(events, "Crystal") is { Count: > 5 } ones && ones.All(h => h.Amount == 1), "A fixed damage per hit");
    }

    /// <summary>Escherion needs no file, and a file about other monsters changes no byte of it.</summary>
    private static void TestEscherion(SimulationRunner runner, string dir, string bare)
    {
        string Run(string folder)
        {
            MonsterEffectTests.Fight(runner, folder, "Staff", "Quiet Slime", "bot.Combat.Attack(2); Hit(2, 10, 1); bot.Combat.Attack(1); Hit(1, 10, 1); bot.Combat.Attack(2); Hit(2, 10, 1);", out var events, change: s =>
            {
                s.World.MonsterRespawnSeconds = 500;
                s.Location = new() { Map = "escherion-1", Cell = "Boss", Pad = "Left" };
                s.Maps["escherion"] = new()
                {
                    Cells = ["Enter", "Boss"],
                    Monsters = [new() { Name = "Staff of Inversion", Cell = "Boss", MaxHP = 100_000, Level = 1 }, new() { Name = "Escherion", Cell = "Boss", MaxHP = 50_000_000, Level = 1 }]
                };
            });
            var dead = events.First(e => e is { Kind: "monsterDeath" }).T;
            var hits = HitsOn(events, "Escherion");
            Assert(hits.Any(h => h.T < dead) && hits.Any(h => h.T > dead) && hits.All(h => h.Amount == 0 == h.T < dead), "Escherion takes damage only without the staff");
            return Lines(folder, "Staff");
        }
        Assert(Run(bare) == Run(dir), "Escherion with and without a file");
    }

    /// <summary>Two characters hit one shield: together they use up its value once.</summary>
    private static void TestRoom(SimulationRunner runner, string dir)
    {
        var r = MonsterEffectTests.Fight(runner, dir, "Pair", "Shielder", "bot.Sleep(1000); Hit(1, 80, 1, 2);", out var events, change: s =>
        {
            s.Player.Username = "Aaone";
            s.Accounts = [new() { Name = "Bbtwo" }];
        });
        var on = MonsterEffectTests.On(events, "Bulwark").Distinct().ToList();
        Assert(on.Count == 3 && MonsterEffectTests.Off(events, "Bulwark").Distinct().Count() == 3, $"{on.Count} casts for the room");
        foreach (var t in on)
        {
            var under = HitsOn(events, "Shielder").Where(h => h.T > t && h.T < t + 28_000 && h.Reason.Contains("absorbs")).ToList();
            Assert(Absorbed(under) == 200_000 && under.Select(h => h.Actor).Distinct().Count() == 2, $"One shield for both: {Absorbed(under)} by {under.Select(h => h.Actor).Distinct().Count()}");
        }
        Assert(new[] { r }.Concat(r.Accounts!.Select(a => a.Report)).Sum(a => a.FinalState.MonsterRuleUses.Sum(u => u.Amount)) == 600_000, "Each account's report counts what its own hits lost");

        // Whoever kills it: an aura still on it ends with it, once in the record, also when another account wrote its beginning.
        MonsterEffectTests.Fight(runner, dir, "Kills", "Warder", "bot.Sleep(1000); Hit(1, 90, 1, 2);", out events, hp: 600_000, change: s =>
        {
            s.Player.Username = "Aaone";
            s.Player.MaxHealth = 10_000_000;
            s.Accounts = [new() { Name = "Bbtwo" }];
        });
        var (begun, ended) = (MonsterEffectTests.On(events, "Thorns"), MonsterEffectTests.Off(events, "Thorns"));
        var deaths = events.Where(e => e.Kind == "monsterDeath").Select(e => (e.T, e.Actor)).ToList();
        Assert(ended.Count > 4 && deaths.Select(d => d.Actor).Distinct().Count() == 2 && begun.Count - ended.Count is 0 or 1 && ended.SequenceEqual(deaths.Select(d => d.T).Distinct()),
            $"On {string.Join(" ", begun)}, off {string.Join(" ", ended)}, deaths {string.Join(" ", deaths)}");
    }

    private static void TestNothingWithout(SimulationRunner runner, string dir, string bare)
    {
        string Run(string folder)
        {
            var r = MonsterEffectTests.Fight(runner, folder, "Without", "Quiet Slime", "Hit(1, 60, 1, 2);", out _, hp: 400_000);
            Assert(r.FinalState.MonsterRuleUses.Count == 0 && !r.ToMarkdown().Contains("Auras Monsters Put on Themselves") && !r.SynthesizedData.Any(s => s.Key.StartsWith("monster-aura", StringComparison.Ordinal)), "Nothing about rules in the report");
            return Lines(folder, "Without");
        }
        Assert(Run(bare) == Run(dir), "A monster without a rule must fight as before");
    }

    private static string Lines(string dir, string name) => string.Join("\n", File.ReadAllLines(Path.Combine(dir, name + ".jsonl")).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")));

    private static void TestCrossProcess(string dir)
    {
        string Child()
        {
            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
            var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(typeof(MonsterRuleTests).Assembly.Location);
            psi.ArgumentList.Add(ChildArg);
            psi.ArgumentList.Add(dir);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(120_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new Exception("Monster rules child process timed out.");
            }
            var line = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
            Assert(process.ExitCode == 0 && line != null, $"Monster rules child failed (exit {process.ExitCode}): {stdout}\n{stderr.Result}");
            return line!;
        }
        var (first, second) = (Child(), Child());
        Assert(first == second, $"Cross-process results differ:\n  {first}\n  {second}");
        Console.WriteLine($"   OK: identical in 2 processes ({first})");
    }

    public static int RunChild(SkuaInstallation installation, string dir)
    {
        var r = MonsterEffectTests.Fight(new SimulationRunner(installation), dir, "Twin", "Duelist", """
            foreach (var id in new[] { 1, 2, 3 }) { bot.Combat.Attack(id); Hit(id, 40, 1, 2); }
            """, out _, change: s =>
        {
            s.World.PingMs = 200;
            s.Player.Username = "Aaone";
            s.Accounts = [new() { Name = "Bbtwo" }];
            s.Maps[Map].Monsters.AddRange([new() { Name = "Phaser", Cell = "r1", MaxHP = Hp, Level = 1 }, new() { Name = "Shielder", Cell = "r1", MaxHP = Hp, Level = 1 }]);
        });
        Console.WriteLine($"FINGERPRINT {r.FinalState.TotalDamageDealt} {string.Join("/", r.FinalState.MonsterRuleUses.Select(e => $"{e.Aura} {e.Casts} {e.Amount}"))} {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Lines(dir, "Twin"))))[..16]}");
        return 0;
    }
}
