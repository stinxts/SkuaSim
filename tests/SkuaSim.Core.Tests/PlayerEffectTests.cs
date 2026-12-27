using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 128. The effects players have on each other (Data/GameDataCatalog.SharedAuras.cs, World/SimWorld.PlayerEffects.cs). The skill texts and stat changes are rows of the collected data
/// (2026-12-26: Depravity, Shielded, Bruised, Clarity, Hymn of Light); the classes that bring them are fixtures with round numbers. <c>SKUASIM_CORE_ONLY=playereffects</c> runs it.
/// </summary>
internal static class PlayerEffectTests
{
    public const string ChildArg = "--player-effects-fingerprint";

    private const string Giver = "Share Giver", Taker = "Share Taker", Plain = "Zz Share Class";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("128. Testing the effects between players...");
        var dir = Path.Combine(tempDir, "playereffects");
        Directory.CreateDirectory(dir);
        TestRule(dir);
        TestTexts();
        TestAuraState();
        var runner = new SimulationRunner(installation);
        TestBuff(runner, dir);
        TestOwnDamageBonus(runner, dir);
        TestWhoGetsIt(runner, dir);
        TestLimit(runner, dir);
        TestSameAura(runner, dir);
        TestDebuff(runner, dir);
        TestMonsterDebuffs(runner, dir);
        TestSlowEnds(runner, dir);
        TestSpecClass(runner, dir);
        TestHeal(runner, dir);
        TestOwnerAndRepeat(runner, dir);
        TestAlone(runner, dir);
        TestCrossProcess(dir);
        Console.WriteLine("   OK: read by one rule, buffs for the living in the cell up to the limit and for their time, the same one once, debuffs help the others once, heals, the caster's own fight unchanged, runs repeat, the same in two processes");
    }

    // ---------------------------------------------------------------- the rule

    private static string Text(SharedAura a) => FormattableString.Invariant($"{a.Slot} {(a.OnAllies ? "ally" : "monster")} {a.Name} {a.Chance:0.00} {a.DurationMs} x{a.MaxStacks} of {a.MaxPlayers} [") +
        string.Join(",", a.StatsAt(1).Select(m => FormattableString.Invariant($"{m.Stat}{m.Amount.Value:+0.##;-0.##}"))) + $"] {a.Source}" + (a.Unknown.Count > 0 ? "?" : "") + (a.Given ? "" : " never");

    private static void TestRule(string dir)
    {
        var file = Path.Combine(dir, "rule.json");
        IReadOnlyList<SharedAura> Read(Action<GameDatabase>? change = null)
        {
            var db = Database();
            change?.Invoke(db);
            File.WriteAllText(file, JsonConvert.SerializeObject(db));
            var catalog = GameDataCatalog.Load(file, null, includeContributions: false);
            return catalog.SharedAurasOf(catalog.FindClassProfile(Giver)!, null);
        }
        var read = Read().Select(Text).ToList();
        string[] expected =
        [
            "1 monster Bruised 1.00 8000 x5 of  [allResist-8] the skill's text",
            "2 ally Shielded 1.00 8000 x1 of 7 [damageIn-50] packets?", // "applying a small HoT": how small is not known
            "3 ally Depravity 1.00 12000 x1 of 3 [crit+30,damageOut+30,dodge+30] packets",
            "4 ally Hymn of Light 1.00 15000 x1 of 7 [damageIn-20,endurance+20] packets"
        ];
        Assert(read.SequenceEqual(expected), "The auras read from the data:\n  " + string.Join("\n  ", read));

        // Half as often as the other skills give theirs; a leftover of the class before; an aura no text names.
        var others = Read(db =>
        {
            var auras = db.Classes[Giver].Pairing!.SkillAuras;
            auras["a3>Immorality@self"] = new() { Applied = 200 }; // twice per use
            auras["a3>Depravity@self"] = new() { Applied = 50 };
            auras["a3>Clarity@ally"] = auras["a3>Clarity@self"] = new() { Applied = 1 };
            auras["a2>Clarity@ally"] = auras["a2>Clarity@self"] = new() { Applied = 80 };
            auras["a1>Cremate@monster"] = new() { Applied = 80 };
        }).Select(Text).ToList();
        Assert(others.Contains("3 ally Depravity 0.50 12000 x1 of 3 [crit+30,damageOut+30,dodge+30] packets") && !others.Any(o => o.Contains("Clarity")) &&
               others.Contains("1 monster Cremate 0.80 0 x1 of  [] ? never"), "Rare ones and leftovers:\n  " + string.Join("\n  ", others));

        // Seen often enough without any stat change: the text does not count (Empowerment: 8,316 times).
        var nothing = Read(db => db.CombatWorld!.Classes["Lord of Order"].StatChanges["Depravity@ally|apply|1"] = new() { Observed = 8316 }).First(a => a.Name == "Depravity");
        Assert(nothing is { Given: true, Source: "" } && nothing.StatsAt(1).Count == 0 && nothing.Unknown.Single().Contains("8,316"), $"Packets beat the text: {Text(nothing)} {string.Join(";", nothing.Unknown)}");
        // Never measured: the text counts, a stacking one per stack.
        var text = Read(db => db.CombatWorld!.Classes.Clear()).First(a => a.Name == "Depravity");
        Assert(Text(text) == "3 ally Depravity 1.00 12000 x1 of 3 [dodge+30,crit+30,damageOut+30] the skill's text", Text(text));
        // One target, but others were seen with it more often than the caster: the number is unknown. Less often: not given.
        SharedAura One(long ally) => Read(db =>
        {
            db.Classes[Giver].Skills.Find(s => s.Slot == 3)!.MaxTargets = 1;
            db.Classes[Giver].Pairing!.SkillAuras["a3>Depravity@ally"] = new() { Applied = ally };
        }).First(a => a.Name == "Depravity");
        Assert(One(150) is { MaxPlayers: null, Given: true } && One(5) is { MaxPlayers: 1, Given: false }, "A skill with one target");
    }

    /// <summary>The sentences of real skill texts, read for the aura a packet showed.</summary>
    private static void TestTexts()
    {
        static string Read(string text) => string.Join(" ", ClassMechanicsParser.StatChangesIn(ClassMechanicsParser.PlainText(text)).Select(c => FormattableString.Invariant($"{c.Stat}{c.Percent:+0.##;-0.##}{(c.PerStack ? "s" : "")}{(c.More ? "+" : "")}")));
        foreach (var (text, expected) in new[]
        {
            ("Your foes are commanded by the light, reducing their outgoing damage, Crit Chance, and Hit Chance by 5%, and Dodge and Defense by 10% per stack.", "damageOut-5 crit-5 hit-5 dodge-10s allResist-10s"),
            ("Applies Eminent, reducing enemy Hit Chance, outgoing damage, and Crit Chance all by 5%, stacks up to 6 and lasts 10 seconds.", "hit-5 damageOut-5 crit-5"),
            ("Applies Madness to your target, reducing Crit Chance and Dodge by 10% + 0.8% per stack for 10 seconds, stacks to 50.", "crit-10+ dodge-10+"),
            ("Applies Righteous Seal, reducing opponent's outgoing damage by 90% and lasts for 7 seconds.", "damageOut-90"),
            ("Applies Healing Reel to you and your allies, an HoT for 10 seconds.", "")
        })
            Assert(Read(text) == expected, $"\"{text}\" reads as {Read(text)}");
    }

    /// <summary>Whose aura is whose: the copy for the others is not the caster's, and both see one.</summary>
    private static void TestAuraState()
    {
        var auras = new AuraState();
        StatMod[] mods = [new() { Stat = SpecStat.DamageIn, Amount = new() { Value = 10 }, PerStack = true }];
        auras.Apply("Bruised", 0, 8000, 5, 1, mods, "own", caster: 1, share: AuraShare.OwnOnly);
        auras.Apply("Bruised", 0, 8000, 5, 1, mods, "copy", caster: 1, share: AuraShare.ForOthers);
        auras.Apply("Bruised", 1000, 8000, 5, 1, mods, "copy", caster: 1, share: AuraShare.ForOthers);
        Assert(auras.Find("bruised", 1000, 1)!.Source == "own" && auras.StatPercent(SpecStat.DamageIn, 1000, caster: 1) == 10, "The caster's own one");
        Assert(auras.SeenBy(1, 1000).Single() is { Source: "own", Stacks: 1 } && auras.SeenBy(2, 1000).Single() is { Source: "copy", Stacks: 2 }, "Each account sees one");
        Assert(auras.AnyOfOthers(2, 1000) && !auras.AnyOfOthers(1, 1000) && !auras.AnyOfOthers(2, 9000), "For the others, until its time ends");
        auras.Apply("Bruised", 1000, 8000, 5, 1, mods, "copy", caster: 1, share: AuraShare.ForOthers);
        Assert(auras.Remove("Bruised", 1000, 1), "Its caster takes it off");
        Assert(auras.SeenBy(2, 1000).Count == 0, "Taken off, for all");
    }

    // ---------------------------------------------------------------- fights

    private sealed record Seen(long T, string Kind, int Actor, string Source, string Target, int Skill, string Name, long Amount, long Left, long Quantity, string Reason);

    private static ItemSetup Worn(string item, string category, int? id = null) => new() { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };

    private static List<ItemSetup> Gear(string cls) => [Worn(cls, "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")];

    /// <summary>The main account is "Aaone"; <paramref name="classes"/> are the classes of all. They stand in r1 of /share-1 with a monster that never dies.</summary>
    private static List<SimulationReport> Fight(SimulationRunner runner, string dir, string name, string[] classes, string body, out List<Seen> events, Action<Scenario>? change = null, Action<GameDatabase>? data = null, ClassSpecsFile? specs = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using System;
            using System.Linq;
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                private IScriptInterface Bot;
                private void Hit(int seconds, params int[] skills)
                {
                    for (var i = 0; i < seconds * 10; i++)
                    {
                        if (Bot.Player.Alive && !Bot.Player.HasTarget) Bot.Combat.Attack(1);
                        foreach (var s in skills) Bot.Skills.UseSkill(s);
                        Bot.Sleep(100);
                    }
                }

                public void ScriptMain(IScriptInterface bot)
                {
                    Bot = bot;
                    var me = bot.Player.Username;
                    {{body}}
                }
            }
            """);
        var file = Path.Combine(dir, name + ".json");
        var db = Database();
        data?.Invoke(db);
        File.WriteAllText(file, JsonConvert.SerializeObject(db));
        if (specs != null)
            File.WriteAllText(Path.Combine(dir, name + ".specs.json"), System.Text.Json.JsonSerializer.Serialize(specs, ClassSpecsFile.JsonOptions));
        string[] names = ["Aaone", "Bbtwo", "Cc3", "Ddfour", "Eefive"];
        var scenario = new Scenario
        {
            Name = "Player effects",
            Player = new PlayerSetup { Username = names[0], Level = 100, Class = classes[0], ClassRank = 10, MaxHealth = 100_000_000 },
            Location = new LocationSetup { Map = "share-1", Cell = "r1", Pad = "Left" },
            Inventory = Gear(classes[0]),
            Maps = new(StringComparer.OrdinalIgnoreCase) { ["share"] = new MapSetup { Cells = ["Enter", "r1", "r2"], Monsters = [new() { Name = "Quiet Slime", Cell = "r1", MaxHP = 2_000_000_000, Level = 1 }] }, ["aside"] = new MapSetup { Cells = ["Enter"] } },
            World = new WorldSetup { SynthesizeDrops = false, MonsterRespawnSeconds = 2 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 },
            Accounts = classes.Length == 1 ? null : classes.Skip(1).Select((c, i) => new AccountSetup { Name = names[i + 1], Class = c, ClassRank = 10, Inventory = Gear(c) }).ToList()
        };
        change?.Invoke(scenario);
        var timeline = Path.Combine(dir, name + ".jsonl");
        var r = runner.Run(new SimulationRunOptions { ScriptPath = script, GameDataPath = file, SeedOverride = 5, ClassSpecsPath = Path.Combine(dir, name + ".specs.json"), TimelineOutputPath = timeline, Scenario = scenario });
        var all = r.Accounts == null ? [r] : ArmyTests.All(r);
        Assert(all.All(a => a.Outcome == SimulationOutcome.Completed), $"{name} must complete: {ArmyTests.Logs(r)}");
        events = File.ReadAllLines(timeline).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")).Select(l => JsonNode.Parse(l)!).Select(n => new Seen((long)n["t"]!, (string)n["kind"]!, (int?)n["actor"] ?? 1,
            (string?)n["source"] ?? "", (string?)n["target"] ?? "", (int?)n["skill"] ?? -9, (string?)n["skillName"] ?? "", (long?)n["amount"] ?? 0, (long?)n["hpLeft"] ?? 0, (long?)n["quantity"] ?? 0, (string?)n["reason"] ?? "")).ToList();
        return all;
    }

    private static List<Seen> Hits(List<Seen> events, int actor, int skill = 0) => events.Where(e => e is { Kind: "hit", Source: "player" } && e.Actor == actor && e.Skill == skill).ToList();
    private static List<Seen> On(List<Seen> events, int actor, string aura) => events.Where(e => e.Kind == "auraOn" && e.Actor == actor && e.Name == aura && e.Target == "player").ToList();
    private static double Mean(IEnumerable<Seen> hits) => hits.Average(h => (double)h.Amount);
    private static bool Near(double value, double expected, double within = 0.03) => Math.Abs(value / expected - 1) < within;

    /// <summary>One cast: the ally has it for its 12 s, deals 30 % more in them, sees it in Bot.Self, and the report says who gave it. For a captured and for an uncaptured class.</summary>
    private static void TestBuff(SimulationRunner runner, string dir)
    {
        foreach (var cls in new[] { Taker, Plain })
        {
            var all = Fight(runner, dir, cls == Taker ? "Buff" : "PlainBuff", [Giver, cls], """
                if (me == "Aaone") { bot.Sleep(20_000); bot.Combat.Attack(1); bot.Skills.UseSkill(3); bot.Sleep(30_000); }
                else { var seen = 0; for (var i = 0; i < 50; i++) { Hit(1); if (bot.Self.HasActiveAura("Depravity")) seen++; } bot.Log("seen=" + seen); }
                """, out var events);
            var on = On(events, 2, "Depravity").Single();
            var off = events.Single(e => e.Kind == "auraOff" && e.Actor == 2 && e.Name == "Depravity");
            Assert(off.T - on.T == 12_000 && on.Reason.Contains("account 1 (Share Giver)"), $"On for 12 s, from the giver: {on} {off}");
            var hits = Hits(events, 2);
            var (with, without) = (hits.Where(h => h.T > on.T && h.T < off.T).ToList(), hits.Where(h => h.T <= on.T || h.T >= off.T).ToList());
            var normal = Mean(without.Where(h => h.Amount < 1.4 * without.Min(x => x.Amount)));
            var buffed = Mean(with.Where(h => h.Amount < 1.4 * with.Min(x => x.Amount)));
            Assert(Near(buffed / normal, 1.3, cls == Taker ? 0.02 : 0.12), $"{cls}: +30 % damage, got x{buffed / normal:0.000}");
            Assert(int.Parse(ArmyTests.Said(all[1], "seen")) is >= 11 and <= 13, $"The script sees it: {ArmyTests.Said(all[1], "seen")}");
            Assert(all[1].FinalState.PlayerEffects.Single() is { From: "account 1 (Share Giver)", Effect: "Depravity", On: "the player", Times: 1 } use && use.Does.Contains("damageOut +30 %") && use.Does.Contains("packets"), "The report's row");
            Assert(all[1].ToMarkdown().Contains("## Effects Between Players"), "The report's table");
        }
    }

    /// <summary>
    /// The game adds damage bonuses: with a captured $cao of 1.2 at rest, 30 % more is 1.5 / 1.2. The snapshots of a timed buff and of the cape do not count as the class's own, a worn Vainglory does.
    /// </summary>
    private static void TestOwnDamageBonus(SimulationRunner runner, string dir)
    {
        static void Shows(GameDatabase db)
        {
            var stats = db.Classes[Taker].StatsByProfile;
            var plain = stats.Values.Single();
            plain.Modifiers = new() { ["cao"] = 1.2, ["cmo"] = 1.4 };
            CapturedLevelStatSnapshot With(double cao, double cape) => new()
            {
                Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300, Modifiers = new() { ["cao"] = cao },
                ItemStats = new() { ["ba"] = new() { ["$cao"] = cape } }
            };
            stats["100|R10|W9:100|C9:100|H9:100|K24:100"] = With(1.35, 0.15);
            stats["100|R10|W9:100|C9:100|H9:100|K10:100"] = With(1.5, 0);
            stats["100|R2|W9:100|C9:100|H9:100|K9:100"] = With(1, 0);
        }
        var db = Database();
        Shows(db);
        Assert(MeasuredClassDamage.RestingDamageDone(db.Classes[Taker], 10) == 1.2 && MeasuredClassDamage.RestingDamageDone(db.Classes[Taker], 1) == 1 && MeasuredClassDamage.RestingDamageDone(db.Classes[Giver], 10) == null,
            "The most common state without the gear, by rank");
        foreach (var (cape, own) in new[] { (9, 1.2), (24, 1.35) })
        {
            var all = Fight(runner, dir, "OwnBonus" + cape, [Giver, Taker], """
                if (me == "Aaone") { bot.Sleep(20_000); bot.Combat.Attack(1); bot.Skills.UseSkill(3); bot.Sleep(30_000); }
                else Hit(50, 1);
                """, out var events, s => s.Accounts![0].Inventory!.Find(i => i.Name == "Cloak")!.EnhancementPatternID = cape, Shows);
            var on = On(events, 2, "Depravity").Single().T;
            var hits = Hits(events, 2);
            double Level(IEnumerable<Seen> some) { var l = some.ToList(); return Mean(l.Where(h => h.Amount < 1.4 * l.Min(x => x.Amount))); }
            var more = Level(hits.Where(h => h.T > on && h.T < on + 12_000)) / Level(hits.Where(h => h.T < on || h.T > on + 12_000));
            Assert(Near(more, (own + 0.3) / own, 0.015), $"Own bonus {own}: +30 % of all damage is x{(own + 0.3) / own:0.000}, got x{more:0.000}");
            Assert(all[0].RoomAssumptions!.Any(a => a.Contains("at rest")) && !all[0].RoomAssumptions!.Any(a => a.Contains("was not captured")), "The report says what it counts with");
        }
    }

    /// <summary>Not in another cell or room, not the dead.</summary>
    private static void TestWhoGetsIt(SimulationRunner runner, string dir)
    {
        var all = Fight(runner, dir, "Where", [Giver, Taker, Taker, Taker], """
            if (me == "Bbtwo") bot.Map.Jump("r2", "Left");
            if (me == "Cc3") { bot.Map.Join("aside-1", "Enter", "Spawn"); bot.Map.Join("share-2", "r1", "Left"); bot.Log($"at={bot.Map.Name} {bot.Map.RoomNumber} {bot.Player.Cell}"); }
            if (me == "Aaone") { bot.Sleep(10_000); bot.Combat.Attack(1); bot.Skills.UseSkill(3); }
            bot.Sleep(20_000);
            """, out var events);
        Assert(ArmyTests.Said(all[2], "at") == "share 2 r1", "In another room of the same map: " + ArmyTests.Said(all[2], "at"));
        Assert(On(events, 4, "Depravity").Count == 1 && On(events, 2, "Depravity").Count == 0 && On(events, 3, "Depravity").Count == 0, "Only the one in the cell of the room");

        // Account 2 fights with 1 HP and dies; he respawns long after the cast.
        Fight(runner, dir, "Dead", [Giver, Taker], """
            if (me == "Bbtwo") Hit(40);
            else { bot.Sleep(15_000); bot.Combat.Attack(1); bot.Skills.UseSkill(3); bot.Sleep(20_000); }
            """, out events, s => { s.Player.MaxHealth = 20; s.World.PlayerRespawnSeconds = 60; });
        var died = events.First(e => e.Kind == "playerDeath" && e.Actor == 2).T;
        Assert(died < events.First(e => e.Kind == "skill" && e.Actor == 1 && e.Skill == 3).T && On(events, 2, "Depravity").Count == 0, $"A dead player gets nothing: died at {died}, {string.Join(" ", On(events, 2, "Depravity").Select(e => e.T))}");
    }

    /// <summary>Three targets are the caster and two others: the lowest account numbers, every time, and the report says it is assumed.</summary>
    private static void TestLimit(SimulationRunner runner, string dir)
    {
        var all = Fight(runner, dir, "Limit", [Giver, Taker, Taker, Taker, Taker], """
            if (me == "Aaone") { bot.Sleep(5000); bot.Combat.Attack(1); for (var i = 0; i < 3; i++) { bot.Skills.UseSkill(3); bot.Sleep(13_000); } }
            else bot.Sleep(45_000);
            """, out var events);
        Assert(Enumerable.Range(2, 4).Select(a => On(events, a, "Depravity").Count).SequenceEqual([3, 3, 0, 0]), "Two of the four: " + string.Join(" ", Enumerable.Range(2, 4).Select(a => On(events, a, "Depravity").Count)));
        Assert(all[0].RoomAssumptions!.Any(a => a.Contains("lowest account numbers")), "Booked as assumed");
    }

    /// <summary>Two casters: the ally has the aura once, its time starts again. A class that gives itself the aura gets nothing more from another's.</summary>
    private static void TestSameAura(SimulationRunner runner, string dir)
    {
        Fight(runner, dir, "Twice", [Giver, Giver, Taker], """
            if (me == "Cc3") Hit(45);
            else { bot.Sleep(me == "Aaone" ? 10_000 : 16_000); bot.Combat.Attack(1); bot.Skills.UseSkill(3); bot.Sleep(20_000); }
            """, out var events);
        var on = On(events, 3, "Depravity").Single();
        var off = events.Single(e => e.Kind == "auraOff" && e.Actor == 3 && e.Name == "Depravity");
        var casts = events.Where(e => e.Kind == "skill" && e.Skill == 3).Select(e => e.T).Order().ToList();
        Assert(on.T == casts[0] && off.T == casts[1] + 12_000, $"Once, until 12 s after the second: {on.T} {off.T}, cast at {string.Join(" ", casts)}");
        var hits = Hits(events, 3);
        Assert(Near(Mean(hits.Where(h => h.T > casts[1] && h.T < casts[0] + 12_000)) / Mean(hits.Where(h => h.T < on.T)), 1.3), "Both together: +30 %, not +60 %");
        // Account 1 has it in its own averages: the other's changes nothing.
        var own = Hits(events, 1);
        Assert(Near(Mean(own.Where(h => h.T > casts[1])) / Mean(own.Where(h => h.T <= casts[1])), 1, 0.02), "The class's own aura counts once");
    }

    /// <summary>Bruised: 8 % more damage taken per stack, five at most, for the other account; the caster's own hits hold it already.</summary>
    private static void TestDebuff(SimulationRunner runner, string dir)
    {
        foreach (var cls in new[] { Taker, Plain })
        {
            var all = Fight(runner, dir, cls == Taker ? "Debuff" : "PlainDebuff", [Giver, cls], """
                if (me == "Aaone") { bot.Sleep(20_000); Hit(60, 1); }
                else { Hit(20); var least = 99; for (var i = 0; i < 40; i++) { Hit(1); var n = bot.Target.GetAuraStacks("Bruised"); if (i > 20 && n < least) least = n; } bot.Log($"stacks={least} {bot.Target.Auras.Count(a => a.Name == "Bruised")}"); }
                """, out var events);
            var first = events.First(e => e.Kind == "auraOn" && e.Name == "Bruised").T;
            var hits = Hits(events, 2);
            double Level(IEnumerable<Seen> some) { var l = some.ToList(); return Mean(l.Where(h => h.Amount < 1.4 * l.Min(x => x.Amount))); }
            var more = Level(hits.Where(h => h.T > first + 16_000)) / Level(hits.Where(h => h.T < first));
            Assert(Near(more, 1.4, cls == Taker ? 0.02 : 0.12), $"{cls}: five stacks of 8 %: x{more:0.000}");
            Assert(ArmyTests.Said(all[1], "stacks") == "5 1", $"{cls}'s script sees one aura with its stacks: {ArmyTests.Said(all[1], "stacks")}");
            var own = Hits(events, 1);
            Assert(Near(Mean(own.Where(h => h.T > first + 16_000)) / Mean(own.Where(h => h.T <= first + 3000)), 1, 0.02), "The caster's own hits are measured with it");
            Assert(all[0].FinalState.PlayerEffects.Single() is { From: "the player", Effect: "Bruised", On: "monsters, for the others" }, "The report's row");
            Assert(all[0].RoomAssumptions!.Any(a => a.Contains("10 % stronger")), "The reading of \"Damage Resistance\" on a monster is booked as assumed");
        }
    }

    /// <summary>A monster that deals less, misses more and attacks slower does so to the others; two casters of one debuff count once.</summary>
    private static void TestMonsterDebuffs(SimulationRunner runner, string dir)
    {
        void Says(GameDatabase db, string text) => db.Classes[Giver].Skills.Find(s => s.Slot == 1)!.Description = $"Applies Bruised to the target, reducing {text} for 8 seconds.";
        (double Hit, double Missed, double Pace) Taken(string name, string text, string[] classes)
        {
            Fight(runner, dir, name, classes, """
                if (me == "Bbtwo") Hit(300);
                else if (me == "Aaone") { bot.Sleep(3000); Hit(297, 1); }
                else { bot.Sleep(3000); Hit(297, 1); }
                """, out var events, s => s.World.AreaAttackMonsters = ["Quiet Slime"], db => Says(db, text));
            var taken = events.Where(e => e.Actor == 2 && e.T > 20_000 && e.Target == "player" && e.Kind is "hit" or "miss").ToList();
            return (taken.Where(e => e.Kind == "hit").Average(e => (double)e.Amount), taken.Count(e => e.Kind == "miss") / (double)taken.Count, (taken[^1].T - taken[0].T) / (double)(taken.Count - 1));
        }
        var plain = Taken("Unweakened", "nothing", [Giver, Taker]);
        var weak = Taken("Weakened", "outgoing damage by 50%", [Giver, Taker]);
        Assert(Near(weak.Hit / plain.Hit, 0.5, 0.06), $"Half the damage: {weak.Hit:0} against {plain.Hit:0}");
        var twice = Taken("WeakenedTwice", "outgoing damage by 50%", [Giver, Taker, Giver]);
        Assert(Near(twice.Hit / plain.Hit, 0.5, 0.06), $"The same debuff of two counts once: {twice.Hit:0} against {plain.Hit:0}");
        var blind = Taken("Blinded", "Hit Chance by 40%", [Giver, Taker]);
        Assert(blind.Missed > plain.Missed + 0.25, $"40 % less hit: {blind.Missed:P0} misses against {plain.Missed:P0}");
        var slow = Taken("SlowedDown", "Haste by 50%", [Taker, Taker]);
        Assert(slow.Pace == plain.Pace, "Nobody casts it: the same pace");
        // An area attack also hits its caster, whose measured data hold his own debuff: the target slowed least sets the pace.
        slow = Taken("SlowedArea", "Haste by 50%", [Giver, Taker]);
        Assert(Near(slow.Pace, plain.Pace, 0.01), $"Never slower than for the caster himself: {slow.Pace:0} ms against {plain.Pace:0} ms");
    }

    /// <summary>
    /// A slowed monster is slow as long as the debuff lasts by the time of its attack. Its target sleeps through the fight, so his own clock is behind; casts and attacks are on whole seconds, so some
    /// attacks come in the very ms the debuff ends.
    /// </summary>
    private static void TestSlowEnds(SimulationRunner runner, string dir)
    {
        var all = Fight(runner, dir, "SlowEnds", [Giver, Taker], """
            bot.Sleep(1000);
            bot.Combat.Attack(1);
            if (me == "Bbtwo") bot.Sleep(600_000);
            else for (var i = 0; i < 40; i++) { bot.Skills.UseSkill(1); bot.Sleep(15_000); }
            """, out var events, data: db => db.Classes[Giver].Skills.Find(s => s.Slot == 1)!.Description = "Applies Bruised to the target, reducing Haste by 50% for 8 seconds.");
        var casts = events.Where(e => e is { Kind: "skill", Actor: 1, Skill: 1 }).Select(e => e.T).ToList();
        var attacks = events.Where(e => e.Target == "player" && e.Kind is "hit" or "miss").Where(e => e.Target == "player").OrderBy(e => e.T).ToList();
        var gaps = attacks.Zip(attacks.Skip(1), (a, b) => (a.T, a.Actor, Gap: b.T - a.T)).ToList();
        var normal = gaps.Min(g => g.Gap);
        // At the very ms of a cast either may come first; the caster's own attacks are never slowed by him.
        var others = gaps.Where(g => g.Actor == 2 && !casts.Contains(g.T)).ToList();
        Assert(casts.Count == 40 && others.Count(g => g.Gap > normal) > 20 && others.Count(g => g.Gap == normal) > 20, $"{casts.Count} casts, slowed and not: {string.Join(" ", others.Select(g => g.Gap).Distinct())}");
        var wrong = others.Where(g => casts.Any(c => g.T > c && g.T < c + 8000) != g.Gap > normal).ToList();
        Assert(wrong.Count == 0, $"Slow only while it is on: {string.Join("; ", wrong.Select(g => $"{g.T} ({g.T - casts.Last(c => c < g.T)} ms after the cast) {g.Gap}"))}");
        Assert(all.All(a => a.FinalState.TotalDamageDealt > 0), "Both fight");
    }

    /// <summary>A class nobody captured gives what its wiki spec says: a buff for the party and a debuff on the target, each once.</summary>
    private static void TestSpecClass(SimulationRunner runner, string dir)
    {
        static Magnitude Of(double value, string unit) => new() { Value = value, Unit = unit, Source = SpecSource.Wiki };
        ApplyAura Aura(string name, string target, string stat, double percent) => new() { Name = name, Target = target, Duration = Of(10, "s"), StatMods = [new() { Stat = stat, Amount = Of(percent, "%") }] };
        var specs = new ClassSpecsFile
        {
            Specs = [new() { Id = "zz", Name = Plain, Skills = [new() { Name = "Rally", Slot = 1, Kind = "active", Effects = [Aura("Rally", SpecTarget.Party, SpecStat.DamageOut, 50), Aura("Weak", SpecTarget.Target, SpecStat.AllResist, -20)] }] }]
        };
        var all = Fight(runner, dir, "Spec", [Plain, Taker], """
            if (me == "Aaone") { bot.Sleep(20_000); bot.Combat.Attack(1); bot.Skills.UseSkill(1); bot.Sleep(30_000); }
            else Hit(45);
            """, out var events, specs: specs);
        var on = On(events, 2, "Rally").Single().T;
        var hits = Hits(events, 2);
        var more = Mean(hits.Where(h => h.T > on && h.T < on + 10_000)) / Mean(hits.Where(h => h.T < on || h.T > on + 10_000));
        Assert(Near(more, 1.5 * 1.2, 0.02), $"+50 % damage and 20 % less resistance: x{more:0.000}");
        Assert(all[1].FinalState.PlayerEffects.Single().Does.Contains("AQW Wiki") && events.Count(e => e.Kind == "auraOn" && e.Name == "Weak") == 1, "From the wiki, and the debuff is there once");
    }

    /// <summary>The captured heal goes to everybody it reaches, never above the maximum.</summary>
    private static void TestHeal(SimulationRunner runner, string dir)
    {
        var all = Fight(runner, dir, "Heal", [Giver, Taker], """
            if (me == "Aaone") { bot.Sleep(20_000); bot.Combat.Attack(1); bot.Skills.UseSkill(4); bot.Sleep(5000); }
            else { Hit(30); }
            """, out var events, s => s.Player.MaxHealth = 20_000);
        var heals = events.Where(e => e.Kind == "heal" && e.Actor == 2 && e.Reason.Contains("Hymn of Light")).ToList();
        Assert(heals.Count == 1 && heals[0].Amount is > 0 and <= 3000 * 3 && heals[0].Left <= 20_000 && heals[0].Reason.Contains("account 1"), $"One heal: {string.Join(" ", heals)}");
        Assert(all[1].FinalState.PlayerEffects.Any(e => e.Effect == "Hymn of Light" && e.Does.StartsWith("heals about", StringComparison.Ordinal)), "The report's row");
        // 20 % endurance for its time.
        Assert(On(events, 2, "Hymn of Light").Count == 1, "Its aura comes with it");
    }

    /// <summary>What a caster gives changes nothing in his own fight, and the same run comes out the same twice.</summary>
    private static void TestOwnerAndRepeat(SimulationRunner runner, string dir)
    {
        const string Body = """
            if (me == "Aaone") { bot.Sleep(5000); Hit(60, 1, 2, 3, 4); }
            else if (me == "Bbtwo") { bot.Sleep(5000); Hit(60, 1); }
            """;
        string Lines(string name, Action<GameDatabase>? data, int? actor, Action<Scenario>? change = null)
        {
            Fight(runner, dir, name, [Giver, Taker], Body, out var events, s => { s.World.PingMs = 200; change?.Invoke(s); }, data);
            return string.Join("\n", events.Where(e => (actor == null || e.Actor == actor) && !(actor != null && (e.Reason.Contains("other players") || e.Kind.StartsWith("aura", StringComparison.Ordinal))) && (actor == null || e.Source == "player")).Select(e => e with { Left = 0 }));
        }
        var shared = Lines("Owner", null, 1);
        // The same class whose packets never showed whom its auras reach.
        var unshared = Lines("Owner", db => db.Classes[Giver].Pairing = new(), 1);
        Assert(shared.Length > 1000 && shared == unshared, "The owner's fight does not depend on what he gives");
        Assert(Lines("Owner", null, null) == Lines("Owner", null, null), "Two runs are the same");
    }

    /// <summary>With one account nothing of this runs: the timeline is the one of data without any aura.</summary>
    private static void TestAlone(SimulationRunner runner, string dir)
    {
        string Go(Action<GameDatabase>? data)
        {
            var r = Fight(runner, dir, "Alone", [Giver], "Hit(60, 1, 2, 3, 4);", out _, data: data).Single();
            Assert(r.FinalState.PlayerEffects.Count == 0 && !r.ToMarkdown().Contains("Effects Between") && !r.SynthesizedData.Any(s => s.Key.StartsWith("player-effect", StringComparison.Ordinal)), "Nothing about others in the report");
            return string.Join("\n", File.ReadAllLines(Path.Combine(dir, "Alone.jsonl")).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")));
        }
        Assert(Go(null) == Go(db => db.Classes[Giver].Pairing = new()), "One account fights as before");
    }

    // ---------------------------------------------------------------- two processes

    private static void TestCrossProcess(string dir)
    {
        string Child(string folder)
        {
            Directory.CreateDirectory(Path.Combine(dir, folder));
            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
            var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(typeof(PlayerEffectTests).Assembly.Location);
            psi.ArgumentList.Add(ChildArg);
            psi.ArgumentList.Add(Path.Combine(dir, folder));
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(120_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new Exception("Player effects child process timed out.");
            }
            var line = stdout.Result.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
            Assert(process.ExitCode == 0 && line != null, $"Player effects child failed (exit {process.ExitCode}): {stdout.Result}\n{stderr.Result}");
            return line!;
        }
        var (first, second) = (Child("one"), Child("two"));
        Assert(first == second, $"Cross-process results differ:\n  {first}\n  {second}");
        Console.WriteLine($"   OK: identical in 2 processes ({first})");
    }

    /// <summary>Four accounts with every kind of effect: buffs that reach only some, two casters, debuffs, a slowed area attacker and heals.</summary>
    public static int RunChild(SkuaInstallation installation, string dir)
    {
        var all = Fight(new SimulationRunner(installation), dir, "Twin", [Giver, Taker, Giver, Plain], """
            bot.Sleep(1000);
            if (me == "Aaone" || me == "Cc3") Hit(90, 1, 2, 3, 4); else Hit(90, 1);
            """, out var events, s => { s.World.PingMs = 200; s.World.AreaAttackMonsters = ["Quiet Slime"]; },
            db => db.Classes[Giver].Skills.Find(s => s.Slot == 1)!.Description += " Applies Bruised to the target, reducing Haste by 20% for 8 seconds.");
        var effects = all.SelectMany(a => a.FinalState.PlayerEffects).ToList();
        Assert(new[] { "Bruised", "Shielded", "Depravity", "Hymn of Light" }.All(n => effects.Any(e => e.Effect == n)), "Every effect ran");
        var text = string.Join("\n", events.Select(e => e.ToString())) + "\n" + string.Join("\n", effects.Select(e => e.ToString())) + "\n" + string.Join("\n", all[0].RoomAssumptions!);
        Console.WriteLine($"FINGERPRINT {string.Join("/", all.Select(a => a.FinalState.TotalDamageDealt))} {effects.Sum(e => e.Times)} {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16]}");
        return 0;
    }

    // ---------------------------------------------------------------- data

    private static GameDatabase Database()
    {
        var db = JsonConvert.DeserializeObject<GameDatabase>(Captured)!;
        db.SchemaVersion = GameDatabase.CurrentSchemaVersion;
        CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
        const string GearKey = "100|R10|W9:100|C9:100|H9:100|K9:100";
        foreach (var name in new[] { Giver, Taker })
        {
            var cls = new CapturedClassProfile
            {
                Name = name, ClassCategory = "M1",
                Skills =
                [
                    new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" },
                    new() { Slot = 1, SkillID = 2, Name = "Stalagmite", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" }
                ],
                Pairing = new()
            };
            cls.StatsByProfile[GearKey] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
            var combat = new CapturedSkillCombat
            {
                ByActRef = { ["aa"] = Uses(100, 10_000), ["a1"] = Uses(100, 20_000) },
                Weapon = new() { ItemID = 991, Range = 1 },
                Fights = new() { Windows = 18, WindowDamageSum = 6_600_000 }
            };
            if (name == Giver)
            {
                CapturedClassSkill Friendly(int slot, string skill, int targets, string text) =>
                    new() { Slot = slot, SkillID = slot + 1, Name = skill, Type = "p", Ref = "a" + slot, CooldownMs = 12_000, TargetType = "f", MaxTargets = targets, DamageSource = "AP2", Description = text };
                cls.Skills[1].Description = "Causes a stalagmite to erupt out of the ground at your opponents feet, dealing damage and crippling their defenses. Applies Bruised to the target, reducing Damage Resistance by 8% for 8 seconds, stacks to 5.";
                cls.Skills.Add(Friendly(2, "Land's Embrace", 7, "Applies Shielded to you and your allies, increasing Damage Resistance by 50% and applying a small HoT for 8 seconds."));
                cls.Skills.Add(Friendly(3, "Depraved Empowerment", 3, "Applies Depravity, increasing you and your allies' Dodge, Crit Chance, and Outgoing Damage by 30%."));
                cls.Skills.Add(Friendly(4, "Hymn of Light", 7, "A forgiving light encompasses you and up to 6 allies, recovering a great amount of health that always crits and granting you 20% defense and END for 15 seconds."));
                combat.ByActRef["a2"] = combat.ByActRef["a3"] = new() { Uses = 100, Results = 100, NoEffect = 100 };
                combat.ByActRef["a4"] = new() { Uses = 100, Results = 100, HealHits = 100, HealSum = 300_000 };
                foreach (var (key, stacks) in new[] { ("a1>Bruised@monster", 5), ("a2>Shielded@self", 0), ("a2>Shielded@ally", 0), ("a3>Depravity@self", 0), ("a3>Depravity@ally", 0), ("a4>Hymn of Light@self", 0), ("a4>Hymn of Light@ally", 0) })
                    cls.Pairing!.SkillAuras[key] = new() { Applied = 100, NewApplications = 100, MaxStacks = stacks };
                cls.SkillCombat = combat;
            }
            cls.SkillCombatByProfile[GearKey + "|I991"] = combat;
            db.Classes[cls.Name] = cls;
        }
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };
        return db;
    }

    /// <summary>Rows of gamedata.json (2026-12-26): how long the auras last and what they changed on the players who got them.</summary>
    private const string Captured = """
        {
          "CombatWorld": {
            "Auras": {
              "Bruised@self": { "Applied": { "aura+|new|monster": 41516, "aura+|renew|monster": 23549 }, "Seconds": { "8": 65065 } },
              "Shielded@ally": { "Applied": { "aura+|new|self": 105 }, "Seconds": { "8": 105 } },
              "Depravity@ally": { "Applied": { "aura+|new|self": 144 }, "Seconds": { "12": 144 } },
              "Hymn of Light@ally": { "Applied": { "aura+|new|self": 60 }, "Seconds": { "15": 60 } }
            },
            "Classes": {
              "StoneCrusher": { "StatChanges": { "Shielded@ally|apply|1": { "Observed": 105, "Stats": { "$cai": { "1>0.5": 105 } } } } },
              "Lord of Order": { "StatChanges": {
                "Depravity@ally|apply|1": { "Observed": 144, "Stats": { "$cao": { "1>1.3": 144 }, "$tcr": { "0.2>0.5": 144 }, "$tdo": { "0.1>0.4": 144 } } },
                "Hymn of Light@ally|apply|1": { "Observed": 60, "Stats": { "$cai": { "1>0.8": 60 }, "$END": { "274>329": 60 } } } } }
            }
          }
        }
        """;
}
