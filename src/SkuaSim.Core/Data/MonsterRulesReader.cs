using System.Globalization;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Storage;

namespace SkuaSim.Core.Data;

/// <summary>
/// Reads the rules of monsters (<see cref="MonsterRule"/>) out of fight recordings, for every monster by the same tests and without a name in them.
/// <list type="bullet">
/// <item><b>One fight, several views.</b> Every client of the PC records its own view. Views of one cell that overlap in time and saw the same monster HP
/// (<see cref="SameHp"/> times) are one fight; one that saw too few to tell counts as the same. A hit is counted only in the view of the player who made it,
/// a cast only in the fullest view.</item>
/// <item><b>Shield:</b> the server sends what is left of it (<c>m.&lt;slot&gt;.intSG</c>). An aura with a <c>val</c> is one when that gauge starts at or below <c>val</c>, the monster's HP
/// stands still meanwhile and the aura goes with the gauge at 0.</item>
/// <item><b>Invulnerable:</b> hits do 0 while the aura is on, with no gauge and no protector, and do damage without it.</item>
/// <item><b>Returns:</b> with every landed hit the player takes a damage of exactly the aura's <c>val</c> from the monster (<c>typ</c> "d").</item>
/// <item><b>Protected:</b> while a monster of another name lives alone beside it, hits do 0 (or one fixed damage), and more once it is dead.</item>
/// <item>Any other aura a monster puts on itself is listed as unknown.</item>
/// </list>
/// Hits in a packet that also changes the state they are judged by (an aura comes or goes, the gauge reaches 0, a monster dies) are left out: their order is not visible.
/// </summary>
public static class MonsterRulesReader
{
    // Limits of evidence. SkuaSim's own choice; what they drop is listed in MonsterRulesFile.Dropped.
    /// <summary>Fewest hits that show a protection, an invulnerability or a shield; they come from one player each, so this is never one lucky skill.</summary>
    public const int MinHits = 10;
    /// <summary>Fewest landed hits that show returned damage.</summary>
    public const int MinReturns = 20;
    /// <summary>Fewest hits, by at least two classes, that show a fixed damage.</summary>
    public const int MinFixedHits = 50;
    /// <summary>Fewest casts that show a shield or an invulnerability.</summary>
    public const int MinCasts = 2;
    /// <summary>Fewest hits with one protector alone alive: that one protects by itself.</summary>
    public const int MinAlone = 2;
    /// <summary>Share of the hits that have to fit. The rest: packets that came in another order.</summary>
    public const double MinShare = 0.95;
    /// <summary>With the aura off (or the protector dead), at most this share of the hits may look the same.</summary>
    public const double MaxShareWithout = 0.25;

    private const int SameHp = 3;
    /// <summary>A cast this soon belongs to the start of the fight.</summary>
    private const int AtStartMs = 2000;
    /// <summary>The intervals of a steady cast differ by at most this share of their median.</summary>
    private const double SteadySpread = 0.3;
    /// <summary>Share of the fights that were long enough in which a cast has to be there.</summary>
    private const double MinPresence = 0.8;

    // ---------------------------------------------------------------- one recording

    private enum Kind { Hit, Returned, Hp, Gauge, On, Off, Respawn }

    private sealed record Seen(string Name, int Value, int Seconds, int Stacks, string Text, string Category);
    private readonly record struct Ev(int Packet, long T, Kind Kind, int Slot, int Amount, Seen? Aura);

    private sealed class View
    {
        public required string File { get; init; }
        public required double Start { get; init; }
        public required double End { get; init; }
        public required string Map { get; init; }
        public required string Cell { get; init; }
        public required string Class { get; init; }
        public required SortedDictionary<int, FightMonster> Monsters { get; init; }
        public List<Ev> Events { get; } = [];
        public HashSet<(int Slot, int Hp)> Hp { get; } = [];
        public int Fight { get; set; }
    }

    private static int? Slot(string? target) => target != null && target.StartsWith("m:", StringComparison.Ordinal) && int.TryParse(target.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var slot) ? slot : null;

    private static View Digest(string file, FightRecording fight)
    {
        var start = (fight.StartedUtc - DateTime.UnixEpoch).TotalMilliseconds;
        var own = fight.Players.FirstOrDefault(p => p.Own);
        var view = new View
        {
            File = file, Start = start, End = start + fight.DurationMs, Map = fight.Map.Trim().ToLowerInvariant(), Cell = fight.Cell, Class = own?.Class ?? "",
            Monsters = new(fight.Monsters.GroupBy(m => m.Slot).ToDictionary(g => g.Key, g => g.First()))
        };
        for (var packet = 0; packet < fight.Events.Count; packet++)
        {
            var (at, command, p) = fight.Events[packet];
            void Add(Kind kind, int slot, int amount = 0, Seen? aura = null)
            {
                if (view.Monsters.ContainsKey(slot))
                    view.Events.Add(new(packet, at, kind, slot, amount, aura));
            }
            void Result(JObject? r, string? caster)
            {
                if (r == null || own == null || (int?)r["hp"] is not { } hp)
                    return;
                var type = (string?)(r["type"] ?? r["typ"]);
                var (from, to) = ((string?)r["cInf"] ?? caster, (string?)r["tInf"]);
                if (from == own.Player && Slot(to) is { } hit && type is "hit" or "crit" && hp >= 0)
                    Add(Kind.Hit, hit, hp);
                else if (to == own.Player && Slot(from) is { } by && type == "d" && hp > 0)
                    Add(Kind.Returned, by, hp);
            }
            switch (command)
            {
                case "ct" or "cb":
                    foreach (var use in (p["sarsa"] as JArray ?? []).OfType<JObject>())
                        foreach (var r in (use["a"] as JArray ?? []).OfType<JObject>())
                            Result(r, (string?)use["cInf"]);
                    foreach (var r in (p["sara"] as JArray ?? []).OfType<JObject>())
                        Result(r["actionResult"] as JObject, null);
                    if (p["m"] is JObject monsters)
                        foreach (var (id, state) in monsters)
                            if (int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var slot) && state is JObject s)
                            {
                                if ((int?)s["intSG"] is { } gauge)
                                    Add(Kind.Gauge, slot, gauge);
                                if ((int?)s["intHP"] is { } hp)
                                    Hp(slot, hp);
                            }
                    foreach (var a in (p["a"] as JArray ?? []).OfType<JObject>())
                        Aura((string?)a["cmd"] ?? "", a);
                    break;
                case "sar":
                    Result(p["actionResult"] as JObject, null);
                    break;
                case "mtls" when (int?)p["id"] is { } id && (int?)p.SelectToken("o.intHP") is { } hp:
                    Hp(id, hp);
                    break;
                case "respawnMon" when (int?)p["slot"] is { } slot:
                    Add(Kind.Respawn, slot);
                    break;
                default:
                    if (command.StartsWith("aura", StringComparison.Ordinal))
                        Aura(command, p);
                    break;
            }

            void Hp(int slot, int hp)
            {
                Add(Kind.Hp, slot, hp);
                if (view.Monsters.TryGetValue(slot, out var m) && hp > 0 && hp != m.MaxHp)
                    view.Hp.Add((slot, hp));
            }

            void Aura(string cmd, JObject a)
            {
                if (Slot((string?)a["tInf"]) is not { } slot)
                    return;
                var on = cmd.StartsWith("aura+", StringComparison.Ordinal);
                if (on && (string?)a["cInf"] != (string?)a["tInf"] || !on && !cmd.StartsWith("aura-", StringComparison.Ordinal))
                    return;
                foreach (var u in (a["auras"] as JArray ?? []).OfType<JObject>().Concat(a["aura"] is JObject one ? [one] : []))
                    if ((string?)u["nam"] is { Length: > 0 } name)
                        Add(on ? Kind.On : Kind.Off, slot, 0, new(name.Trim(), (int?)u["val"] ?? 0, (int?)u["dur"] ?? 0, (int?)u["stk"] ?? 1, (string?)u["msgOn"] ?? "", (string?)u["cat"] ?? ""));
            }
        }
        return view;
    }

    // ---------------------------------------------------------------- all recordings

    /// <summary>Reads every finished recording of the folders. <paramref name="problem"/> gets the files that could not be read.</summary>
    public static MonsterRulesFile Read(IEnumerable<string> folders, Action<string>? problem = null)
    {
        var views = new List<View>();
        foreach (var info in folders.SelectMany(f => FightRecordingReader.List(f, out _)).OrderBy(i => Path.GetFileName(i.Path), StringComparer.Ordinal))
            if (FightRecordingReader.TryRead(info.Path, out var recording, out var why))
            {
                if (recording!.Monsters.Count > 0)
                    views.Add(Digest(Path.GetFileName(info.Path), recording));
            }
            else
                problem?.Invoke(why);
        MergeViews(views);

        var file = new MonsterRulesFile();
        var fights = views.Select(v => v.Fight).Distinct().Count();
        var source = views.Count == 0 ? "no fight recordings" : string.Create(CultureInfo.InvariantCulture,
            $"fight recordings of SkuaSim.Collector, {Day(views.Min(v => v.Start))} to {Day(views.Max(v => v.Start))}: {views.Count} views of {fights} fights");
        file.Source = source;
        foreach (var place in views.SelectMany(v => v.Monsters.Values.Select(m => (v.Map, Monster: m.Name.Trim()))).Distinct().OrderBy(p => p.Map, StringComparer.Ordinal).ThenBy(p => p.Monster, StringComparer.Ordinal))
        {
            var here = views.Where(v => v.Map == place.Map && v.Monsters.Values.Any(m => m.Name.Trim() == place.Monster)).ToList();
            new Reading(place.Map, place.Monster, here, file).Run();
        }
        return file;
    }

    private static string Day(double unixMs) => DateTime.UnixEpoch.AddMilliseconds(unixMs).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void MergeViews(List<View> views)
    {
        var parent = Enumerable.Range(0, views.Count).ToArray();
        int Root(int i) => parent[i] == i ? i : parent[i] = Root(parent[i]);
        foreach (var cell in Enumerable.Range(0, views.Count).GroupBy(i => (views[i].Map, views[i].Cell)))
        {
            var order = cell.OrderBy(i => views[i].Start).ThenBy(i => i).ToList();
            for (var a = 0; a < order.Count; a++)
                for (var b = a + 1; b < order.Count && views[order[b]].Start <= views[order[a]].End + 1000; b++)
                {
                    var (x, y) = (views[order[a]], views[order[b]]);
                    if (Math.Min(x.Hp.Count, y.Hp.Count) < SameHp || x.Hp.Count(y.Hp.Contains) >= SameHp)
                        parent[Root(order[b])] = Root(order[a]);
                }
        }
        for (var i = 0; i < views.Count; i++)
            views[i].Fight = Root(i);
    }

    // ---------------------------------------------------------------- one monster

    private static int Median(List<int> values)
    {
        values.Sort();
        return values.Count % 2 == 1 ? values[values.Count / 2] : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
    }

    /// <summary>What the hits of one situation did.</summary>
    private sealed class Hits
    {
        public Dictionary<int, int> Amounts { get; } = [];
        public HashSet<int> Fights { get; } = [];
        public HashSet<string> Classes { get; } = [];
        public int Count => Amounts.Values.Sum();
        public int Of(int amount) => Amounts.GetValueOrDefault(amount);

        public void Add(int amount, View view)
        {
            Amounts[amount] = Amounts.GetValueOrDefault(amount) + 1;
            Fights.Add(view.Fight);
            Classes.Add(view.Class);
        }

        public Hits Merge(Hits other)
        {
            foreach (var (amount, n) in other.Amounts)
                Amounts[amount] = Amounts.GetValueOrDefault(amount) + n;
            Fights.UnionWith(other.Fights);
            Classes.UnionWith(other.Classes);
            return this;
        }

        /// <summary>The most frequent damage and whether enough hits did it.</summary>
        public (int Amount, bool Enough) Same()
        {
            var (amount, n) = Amounts.OrderByDescending(a => a.Value).ThenBy(a => a.Key).FirstOrDefault();
            return (amount, Count > 0 && n >= MinShare * Count);
        }
    }

    /// <summary>One aura of the monster on itself, over all fights.</summary>
    private sealed class AuraSeen
    {
        public Seen Last = null!;
        public HashSet<string> Texts { get; } = [];
        public HashSet<string> Categories { get; } = [];
        public HashSet<int> Values { get; } = [];
        public HashSet<int> Fights { get; } = [];
        public int MaxStacks = 1, Casts, Gauged, Landed, Returned;
        public HashSet<int> GaugedFights { get; } = [];
        public HashSet<int> ReturnedFights { get; } = [];
        public Hits On { get; } = new();
        public Hits Off { get; } = new();
        public Hits Behind { get; } = new();
        public List<int> Firsts { get; } = [];
        public List<int> FirstsAfter { get; } = [];
        public List<int> Intervals { get; } = [];
        public List<int> Lasted { get; } = [];
        public int CastsProtected, CastsFree, Ends;
        public SortedDictionary<string, List<int>> EndedBy { get; } = new(StringComparer.Ordinal);
        public List<int> Chances { get; } = []; // how long the fights without it were
    }

    private sealed class Reading(string map, string monster, List<View> views, MonsterRulesFile file)
    {
        private MonsterRule? _protection;
        private bool _fixed;
        private readonly SortedDictionary<string, AuraSeen> _auras = new(StringComparer.Ordinal);

        private IEnumerable<int> SlotsOf(View v) => v.Monsters.Where(m => m.Value.Name.Trim() == monster).Select(m => m.Key);
        private void Drop(string what) => file.Dropped.Add($"{map} / {monster}: {what}");

        private MonsterRule Rule(MonsterRuleKind kind, MonsterRuleEvidence evidence) => new() { Kind = kind, Map = map, Monster = monster, Evidence = evidence, Source = "fight recordings" };

        public void Run()
        {
            ReadProtection();
            ReadAuras();
        }

        // ------------------------------------------------ protected, fixed damage

        private void ReadProtection()
        {
            // What the hits did, by the names of the other monsters that lived; and the highest loss of HP in one packet that anybody caused.
            var byLiving = new SortedDictionary<string, (string[] Names, Hits Hits)>(StringComparer.Ordinal);
            var losses = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var view in views)
            {
                var hp = view.Monsters.ToDictionary(m => m.Key, m => m.Value.Hp);
                var gauge = new Dictionary<int, int>();
                foreach (var packet in view.Events.GroupBy(e => e.Packet))
                {
                    var names = view.Monsters.Where(m => hp[m.Key] > 0 && m.Value.Name.Trim() != monster).Select(m => m.Value.Name.Trim()).Distinct().Order(StringComparer.Ordinal).ToArray();
                    var key = string.Join('\n', names);
                    var died = packet.Any(e => e.Kind is Kind.Respawn || e.Kind == Kind.Hp && e.Amount <= 0 && hp[e.Slot] > 0);
                    foreach (var e in packet)
                        if (!died && view.Monsters[e.Slot].Name.Trim() == monster)
                        {
                            if (e.Kind == Kind.Hp && hp[e.Slot] - e.Amount is > 0 and var loss)
                                losses[key] = Math.Max(loss, losses.GetValueOrDefault(key));
                            if (e.Kind != Kind.Hit || hp[e.Slot] <= 0 || gauge.GetValueOrDefault(e.Slot) > 0 || packet.Any(a => a.Slot == e.Slot && a.Kind is Kind.On or Kind.Off or Kind.Gauge))
                                continue;
                            if (!byLiving.TryGetValue(key, out var hits))
                                byLiving[key] = hits = (names, new());
                            hits.Hits.Add(e.Amount, view);
                        }
                        else if (died && e.Kind == Kind.Hp && view.Monsters[e.Slot].Name.Trim() == monster && hp[e.Slot] > e.Amount)
                            losses[""] = Math.Max(hp[e.Slot] - e.Amount, losses.GetValueOrDefault("")); // the last protector and the loss in one packet
                    foreach (var e in packet)
                        if (e.Kind == Kind.Hp)
                            hp[e.Slot] = e.Amount;
                        else if (e.Kind == Kind.Gauge)
                            gauge[e.Slot] = e.Amount;
                        else if (e.Kind == Kind.Respawn)
                            hp[e.Slot] = Math.Max(1, view.Monsters[e.Slot].MaxHp);
                }
            }

            var all = new Hits();
            foreach (var (_, hits) in byLiving.Values)
                all.Merge(hits);
            if (all.Same() is { Enough: true, Amount: > 0 and var always } && all.Count >= MinFixedHits && all.Classes.Count >= 2)
            {
                _fixed = true;
                file.Rules.Add(Rule(MonsterRuleKind.FixedDamage, new(all.Fights.Count, 0, all.Of(always), all.Count - all.Of(always))) with { DamagePerHit = always });
                return;
            }

            var others = byLiving.Values.SelectMany(v => v.Names).Distinct().Order(StringComparer.Ordinal).ToList();
            Hits With(Func<string[], bool> which) => byLiving.Values.Where(v => which(v.Names)).Aggregate(new Hits(), (sum, v) => sum.Merge(v.Hits));
            var alone = others.Select(o => (Name: o, Hits: With(n => n.Length == 1 && n[0] == o))).Where(o => o.Hits.Count >= MinAlone && o.Hits.Same().Enough).ToList();
            foreach (var amount in alone.Select(a => a.Hits.Same().Amount).Distinct().Order())
            {
                var protectors = alone.Where(a => a.Hits.Same().Amount == amount).Select(a => a.Name).ToList();
                var inside = With(n => n.Any(protectors.Contains));
                var free = With(n => !n.Any(protectors.Contains));
                var most = Math.Max(free.Amounts.Keys.DefaultIfEmpty(0).Max(), losses.Where(l => !l.Key.Split('\n').Any(protectors.Contains)).Select(l => l.Value).DefaultIfEmpty(0).Max());
                var fits = inside.Count >= MinHits && inside.Of(amount) >= MinShare * inside.Count;
                if (fits && most > amount && free.Of(amount) <= MaxShareWithout * free.Count)
                {
                    // Seen alive only beside a protector.
                    var unclear = others.Where(o => !protectors.Contains(o) && byLiving.Values.Where(v => v.Names.Contains(o)).All(v => v.Names.Any(protectors.Contains))).ToList();
                    _protection = Rule(MonsterRuleKind.Protected, new(inside.Fights.Count, 0, inside.Of(amount), inside.Count - inside.Of(amount))) with
                        { Protectors = protectors, Unclear = unclear, DamagePerHit = amount };
                    file.Rules.Add(_protection);
                    return;
                }
                if (inside.Count >= MinAlone && (amount == 0 || inside.Count >= MinHits))
                    Drop($"hits did {amount} while {string.Join(", ", protectors)} lived ({inside.Of(amount)} of {inside.Count}), " +
                         (fits ? $"but nothing shows that they do more without it ({free.Count} hits)" : "too few or not steady enough"));
            }
            if (others.Count > 0 && With(n => n.Length > 0) is { Count: >= 3 } any && any.Of(0) > 0.5 * any.Count && alone.Count == 0)
                Drop($"{any.Of(0)} of {any.Count} hits did 0 while others lived, but no single one of them was alive alone ({string.Join(", ", others)})");
        }

        // ------------------------------------------------ auras

        private AuraSeen Of(string name) => _auras.TryGetValue(name, out var seen) ? seen : _auras[name] = new();

        private bool Protects(string name) => _protection != null && _protection.Protectors.Contains(name.Trim());

        private void ReadAuras()
        {
            foreach (var name in views.SelectMany(v => v.Events.Where(e => e.Kind == Kind.On && v.Monsters[e.Slot].Name.Trim() == monster).Select(e => e.Aura!.Name)).Distinct().Order(StringComparer.Ordinal))
                _auras[name] = new();
            if (_auras.Count == 0)
                return;
            foreach (var fight in views.GroupBy(v => v.Fight).OrderBy(g => g.Key))
            {
                var fullest = fight.OrderByDescending(v => v.Events.Count).ThenBy(v => v.File, StringComparer.Ordinal).First();
                var first = fight.OrderBy(v => v.Start).ThenBy(v => v.File, StringComparer.Ordinal).First();
                foreach (var view in fight)
                    foreach (var slot in SlotsOf(view))
                        Follow(view, slot, times: view == fullest, first);
            }
            foreach (var (name, seen) in _auras)
                if (seen.Last != null)
                    file.Rules.Add(RuleOf(name, seen));
        }

        private sealed class Instance
        {
            public required Seen Aura;
            public long T;
            public int Gauge = -1;
            public bool Broken, HpLost;
        }

        private void Follow(View view, int slot, bool times, View first)
        {
            var hp = view.Monsters.ToDictionary(m => m.Key, m => m.Value.Hp);
            var on = new SortedDictionary<string, Instance>(StringComparer.Ordinal);
            var waiting = new List<int>(); // returned damage since the last landed hit
            var last = new Dictionary<string, long>(StringComparer.Ordinal);
            var ended = new Dictionary<string, (string By, long T)>(StringComparer.Ordinal);
            var cast = new HashSet<string>(StringComparer.Ordinal);
            var gauge = 0;
            var life = 1;
            bool Guarded() => view.Monsters.Any(m => hp[m.Key] > 0 && Protects(m.Value.Name));
            var wasGuarded = Guarded();
            long? freeSince = null;
            // The start is only seen when the first view begins with the monster at full HP.
            var fresh = first.Monsters.TryGetValue(slot, out var before) && before.Hp >= before.MaxHp;
            var offset = view.Start - first.Start;
            long end = 0;

            foreach (var packet in view.Events.GroupBy(e => e.Packet))
            {
                var t = packet.First().T;
                if (life == 1)
                    end = t;
                var mine = packet.Where(e => e.Slot == slot).ToList();
                var changes = mine.Any(e => e.Kind is Kind.On or Kind.Off || e.Kind == Kind.Gauge && (e.Amount == 0 || gauge == 0)) || packet.Any(e => e.Kind == Kind.Hp && e.Amount <= 0 && hp[e.Slot] > 0);
                foreach (var e in mine)
                    switch (e.Kind)
                    {
                        case Kind.Returned:
                            waiting.Add(e.Amount);
                            break;
                        case Kind.Hit when hp[slot] > 0:
                            foreach (var (name, i) in on)
                                if (i.Aura.Value > 0 && gauge == 0)
                                {
                                    var seen = Of(name);
                                    seen.Landed++;
                                    if (waiting.Contains(i.Aura.Value))
                                    {
                                        seen.Returned++;
                                        seen.ReturnedFights.Add(view.Fight);
                                    }
                                }
                            waiting.Clear();
                            if (changes)
                                break;
                            if (gauge > 0)
                            {
                                if (on.Values.Where(i => i.Aura.Value > 0 && i.Gauge > 0).MaxBy(i => i.T) is { } shield)
                                    Of(shield.Aura.Name).Behind.Add(e.Amount, view);
                            }
                            else if (!wasGuarded && !_fixed)
                                foreach (var (name, seen) in _auras)
                                    (on.ContainsKey(name) ? seen.On : seen.Off).Add(e.Amount, view);
                            break;
                    }

                var came = mine.Where(e => e.Kind == Kind.On).Select(e => e.Aura!.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var e in mine.Where(e => e.Kind == Kind.Gauge))
                {
                    if (on.Values.Where(i => i.Aura.Value > 0 && !i.Broken).MaxBy(i => i.T) is { } shield && (shield.Gauge >= 0 || e.Amount <= shield.Aura.Value))
                    {
                        shield.Gauge = e.Amount;
                        shield.Broken = e.Amount == 0;
                    }
                    gauge = e.Amount;
                }
                foreach (var e in mine.Where(e => e.Kind == Kind.Hp))
                    if (e.Amount < hp[slot] && gauge > 0)
                        foreach (var i in on.Values.Where(i => i.Gauge > 0))
                            i.HpLost = true;

                foreach (var e in mine.Where(e => e.Kind == Kind.Off))
                    if (on.Remove(e.Aura!.Name, out var gone))
                    {
                        var seen = Of(gone.Aura.Name);
                        if (gone.Broken && !gone.HpLost)
                        {
                            seen.GaugedFights.Add(view.Fight);
                            if (times)
                                seen.Gauged++;
                        }
                        if (!times)
                            continue;
                        if (Math.Abs(t - gone.T - 1000L * gone.Aura.Seconds) <= 1000)
                            seen.Lasted.Add((int)(t - gone.T));
                        if (gone.Gauge < 0 && (wasGuarded || _protection == null || freeSince == null))
                        {
                            seen.Ends++;
                            foreach (var by in came.Where(c => c != gone.Aura.Name))
                                ended[gone.Aura.Name] = (by, t);
                        }
                    }
                foreach (var e in mine.Where(e => e.Kind == Kind.On).DistinctBy(e => e.Aura!.Name))
                {
                    var aura = e.Aura!;
                    var seen = Of(aura.Name);
                    seen.Last = aura;
                    seen.Texts.Add(aura.Text);
                    seen.Categories.Add(aura.Category);
                    seen.Values.Add(aura.Value);
                    seen.Fights.Add(view.Fight);
                    seen.MaxStacks = Math.Max(seen.MaxStacks, aura.Stacks);
                    on[aura.Name] = new() { Aura = aura, T = t };
                    if (!times)
                        continue;
                    seen.Casts++;
                    if (wasGuarded)
                        seen.CastsProtected++;
                    else
                        seen.CastsFree++;
                    if (ended.Remove(aura.Name, out var end2))
                        (seen.EndedBy.TryGetValue(end2.By, out var again) ? again : seen.EndedBy[end2.By] = []).Add((int)(t - end2.T));
                    if (last.TryGetValue(aura.Name, out var previous))
                        seen.Intervals.Add((int)(t - previous));
                    else if (life == 1 && cast.Add(aura.Name))
                    {
                        if (fresh)
                            seen.Firsts.Add((int)Math.Max(0, t + offset));
                        if (freeSince is { } free)
                            seen.FirstsAfter.Add((int)(t - free));
                    }
                    last[aura.Name] = t;
                }

                foreach (var e in packet)
                    if (e.Kind == Kind.Hp)
                    {
                        if (e.Slot == slot && e.Amount <= 0 && hp[slot] > 0)
                        {
                            life++;
                            on.Clear();
                            last.Clear();
                            ended.Clear();
                            gauge = 0;
                        }
                        hp[e.Slot] = e.Amount;
                    }
                    else if (e.Kind == Kind.Respawn)
                        hp[e.Slot] = Math.Max(1, view.Monsters[e.Slot].MaxHp);
                var guarded = Guarded();
                if (wasGuarded && !guarded)
                    freeSince = t;
                wasGuarded = guarded;
            }
            if (times && fresh)
                foreach (var (name, seen) in _auras)
                    if (!cast.Contains(name))
                        seen.Chances.Add((int)(end + offset));
        }

        private MonsterRule RuleOf(string name, AuraSeen seen)
        {
            var value = seen.Values.Count == 1 ? seen.Values.First() : 0;
            var rule = Rule(MonsterRuleKind.Unknown, new(seen.Fights.Count, seen.Casts, 0, 0)) with
            {
                Aura = name, Value = value, MaxStacks = seen.MaxStacks, DurationMs = seen.Lasted.Count > 0 ? Median(seen.Lasted) : seen.Last.Seconds * 1000,
                Text = seen.Texts.Count == 1 && seen.Texts.First().Length > 0 ? seen.Texts.First() : null,
                Category = seen.Categories.Count == 1 && seen.Categories.First().Length > 0 ? seen.Categories.First() : null
            };
            var zero = seen.On.Of(0);
            if (value > 0 && seen.Gauged >= MinCasts && seen.Behind.Count >= MinHits && seen.Behind.Of(0) >= MinShare * seen.Behind.Count)
                rule = rule with { Kind = MonsterRuleKind.Shield, Evidence = new(seen.GaugedFights.Count, seen.Gauged, seen.Behind.Of(0), seen.Behind.Count - seen.Behind.Of(0)) };
            else if (value > 0 && seen.Landed >= MinReturns && seen.Returned >= MinShare * seen.Landed)
                rule = rule with { Kind = MonsterRuleKind.Returns, Evidence = new(seen.ReturnedFights.Count, seen.Casts, seen.Returned, seen.Landed - seen.Returned) };
            else if (seen.Casts >= MinCasts && zero >= MinHits && zero >= MinShare * seen.On.Count && seen.Off.Count >= MinHits && seen.Off.Of(0) <= MaxShareWithout * seen.Off.Count)
                rule = rule with { Kind = MonsterRuleKind.Invulnerable, Evidence = new(seen.On.Fights.Count, seen.Casts, zero, seen.On.Count - zero) };
            else if (seen.Gauged > 0 || seen.Returned > 0 || seen.On.Count >= 3 && zero > 0.5 * seen.On.Count)
                Drop($"'{name}' (val {value}): {seen.Gauged} shields seen to break, {seen.Behind.Of(0)} of {seen.Behind.Count} hits on a shield did 0, {seen.Returned} of {seen.Landed} landed hits returned, " +
                     $"{zero} of {seen.On.Count} hits did 0 with it on and {seen.Off.Of(0)} of {seen.Off.Count} without: not enough for a rule");
            return Timed(rule, seen);
        }

        private MonsterRule Timed(MonsterRule rule, AuraSeen seen)
        {
            var phase = _protection == null || seen.Casts < MinCasts ? null : seen.CastsFree == 0 ? "protected" : seen.CastsProtected == 0 ? "unprotected" : null;
            var firsts = phase == "unprotected" ? seen.FirstsAfter : seen.Firsts;
            rule = rule with { Phase = phase };
            if (firsts.Count == 0)
                return rule;
            var first = Median(firsts);
            var missed = phase == "unprotected" ? 0 : seen.Chances.Count(c => c > first + AtStartMs);
            if (firsts.Count < MinPresence * (firsts.Count + missed))
                return rule;
            var atStart = first <= AtStartMs;
            if (seen.EndedBy.Count == 1 && seen.EndedBy.First() is { Value.Count: >= MinCasts } by && by.Value.Count >= MinShare * seen.Ends && atStart && Steady(by.Value))
                return rule with { FirstMs = first, EndedBy = by.Key, AgainMs = Median(by.Value) };
            if (seen.Intervals.Count >= 2 && Steady(seen.Intervals))
                return rule with { FirstMs = first, IntervalMs = Median(seen.Intervals) };
            if (seen.Intervals.Count == 0 && (atStart || firsts.Count >= 2 && firsts[^1] - firsts[0] <= AtStartMs))
                return rule with { FirstMs = first };
            return rule;
        }

        private static bool Steady(List<int> times)
        {
            var median = Median(times);
            return times[^1] - times[0] <= SteadySpread * median;
        }
    }
}
