using System.Globalization;
using System.Text.Json;

namespace SkuaSim.Core.Scenarios;

/// <summary>
/// One more account of a run (<see cref="Scenario.Accounts"/>). What it does not set comes from the scenario itself, so from the main player:
/// a list or an object as a whole, <see cref="Options"/>, <see cref="BotOptions"/> and <see cref="Cbo"/> key by key.
/// </summary>
public sealed class AccountSetup
{
    /// <summary>Character name; without one the main player's with the account's number, e.g. "SimPlayer2".</summary>
    public string? Name { get; set; }
    public string? Class { get; set; }
    public int? ClassRank { get; set; }
    public int? ClassPoints { get; set; }
    public int? Level { get; set; }
    public int? Xp { get; set; }
    public long? Gold { get; set; }
    public int? Coins { get; set; }
    public bool? IsMember { get; set; }

    /// <summary>Items worn on top of <see cref="Inventory"/>: each one takes the place of the item worn in its slot.</summary>
    public List<ItemSetup>? Gear { get; set; }
    public List<ItemSetup>? Inventory { get; set; }
    public List<ItemSetup>? Bank { get; set; }
    public List<ItemSetup>? TempInventory { get; set; }
    public List<ItemSetup>? House { get; set; }
    public QuestSetup? Quests { get; set; }
    public List<FactionSetup>? Factions { get; set; }
    public LocationSetup? Location { get; set; }
    /// <summary>The account's own boosts; the server's boosts are the same for all and come from the scenario.</summary>
    public BoostsSetup? Boosts { get; set; }
    public EnhancementsSetup? Enhancements { get; set; }

    public Dictionary<string, JsonElement>? Options { get; set; }
    public Dictionary<string, JsonElement>? BotOptions { get; set; }
    public Dictionary<string, JsonElement>? Cbo { get; set; }
    /// <summary>With an own file, none of the scenario's <see cref="Scenario.Cbo"/> values are taken over.</summary>
    public string? CboFile { get; set; }

    /// <summary>Virtual seconds after the main account at which this one starts its script.</summary>
    public double StartDelaySeconds { get; set; }

    /// <summary>Accounts a run can have, the main one included (<c>player1</c>..<c>player20</c> of the army scripts).</summary>
    public const int MaxAccounts = 20;

    /// <summary>The character of <paramref name="end"/> (a scenario exported at the end of a run) as an account, with everything set.</summary>
    internal static AccountSetup From(Scenario end) => new()
    {
        Name = end.Player.Username, Class = end.Player.Class, ClassRank = end.Player.ClassRank, ClassPoints = end.Player.ClassPoints, Level = end.Player.Level,
        Xp = end.Player.Xp, Gold = end.Player.Gold, Coins = end.Player.Coins, IsMember = end.Player.IsMember, Inventory = end.Inventory, Bank = end.Bank,
        TempInventory = end.TempInventory, House = end.House, Quests = end.Quests, Factions = end.Factions, Location = end.Location, Boosts = end.Boosts,
        Enhancements = end.Enhancements, Options = end.Options, BotOptions = end.BotOptions, Cbo = end.Cbo
    };

    /// <summary>
    /// The scenario of each account of a run, the main one first; null when <paramref name="scenario"/> has one account. The options
    /// <c>player1</c>..<c>playerN</c> hold the accounts' names, unless the scenario sets them.
    /// </summary>
    internal static List<Scenario>? Expand(Scenario scenario)
    {
        if (scenario.Accounts is not { Count: > 0 } others)
            return null;
        if (others.Count >= MaxAccounts)
            throw new InvalidDataException($"The scenario has {others.Count + 1} accounts, the main one included; a run can have {MaxAccounts}.");

        var plain = Copy(scenario);
        plain.Accounts = null;
        var all = new List<Scenario> { plain };
        for (var i = 0; i < others.Count; i++)
        {
            var account = others[i] ?? new AccountSetup();
            if (!(account.StartDelaySeconds is >= 0 and <= 1e9))
                throw new InvalidDataException($"Account {i + 2} of the scenario: \"startDelaySeconds\" must be 0 or more.");
            all.Add(account.Over(plain, i + 2));
        }

        var names = all.Select(s => s.Player.Username).ToList();
        if (names.GroupBy(n => n.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
            throw new InvalidDataException($"Two accounts of the scenario have the name '{same.Key}'; scripts and their files tell accounts apart by name.");
        foreach (var s in all)
            for (var i = 0; i < names.Count; i++)
            {
                var key = "player" + (i + 1).ToString(CultureInfo.InvariantCulture);
                if (!s.Options.Keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase) || k.EndsWith(":" + key, StringComparison.OrdinalIgnoreCase)))
                    s.Options[key] = JsonSerializer.SerializeToElement(names[i]);
            }
        return all;
    }

    private Scenario Over(Scenario main, int number)
    {
        var s = Copy(main);
        var own = Copy(this);
        foreach (var item in own.Gear ?? [])
            item.Equipped = true;
        var p = s.Player;
        p.Username = string.IsNullOrWhiteSpace(Name) ? p.Username + number.ToString(CultureInfo.InvariantCulture) : Name.Trim();

        // Rank and points belong to a class, XP to a level: they are not taken over by another one.
        var worn = own.Class ?? WornClass(own.Gear) ?? WornClass(own.Inventory);
        if (worn != null || ClassRank != null)
            p.ClassPoints = null;
        if (Level != null)
            p.Xp = null;
        p.Class = worn ?? p.Class;
        p.ClassRank = ClassRank ?? p.ClassRank;
        p.ClassPoints = ClassPoints ?? p.ClassPoints;
        p.Level = Level ?? p.Level;
        p.Xp = Xp ?? p.Xp;
        p.Gold = Gold ?? p.Gold;
        p.Coins = Coins ?? p.Coins;
        p.IsMember = IsMember ?? p.IsMember;

        s.Inventory = own.Inventory ?? s.Inventory;
        foreach (var item in own.Gear ?? [])
        {
            s.Inventory.RemoveAll(i => item.Id is > 0 && i.Id == item.Id || item.Name != null && string.Equals(i.Name, item.Name, StringComparison.OrdinalIgnoreCase));
            s.Inventory.Add(item); // worn in list order: the last one of a slot stays on
        }
        s.Bank = own.Bank ?? s.Bank;
        s.TempInventory = own.TempInventory ?? s.TempInventory;
        s.House = own.House ?? s.House;
        s.Quests = own.Quests ?? s.Quests;
        s.Factions = own.Factions ?? s.Factions;
        s.Location = own.Location ?? s.Location;
        s.Enhancements = own.Enhancements ?? s.Enhancements;
        if (own.Boosts is { } boosts)
        {
            (boosts.ServerBoost, boosts.AeCalendarServerBoosts) = (s.Boosts.ServerBoost, s.Boosts.AeCalendarServerBoosts);
            s.Boosts = boosts;
        }

        Merge(s.Options, own.Options);
        Merge(s.BotOptions, own.BotOptions);
        if (!string.IsNullOrWhiteSpace(own.CboFile))
            (s.CboFile, s.Cbo) = (own.CboFile, null);
        if (own.Cbo != null)
        {
            s.Cbo = new Dictionary<string, JsonElement>(s.Cbo ?? [], StringComparer.OrdinalIgnoreCase);
            Merge(s.Cbo, own.Cbo);
        }
        return s;
    }

    private static string? WornClass(List<ItemSetup>? items) =>
        items?.LastOrDefault(i => i.Equipped && string.Equals(i.Category, "Class", StringComparison.OrdinalIgnoreCase))?.Name;

    private static void Merge(Dictionary<string, JsonElement> into, Dictionary<string, JsonElement>? values)
    {
        foreach (var (key, value) in values ?? [])
            into[key] = value;
    }

    // The accounts share nothing they could change.
    private static Scenario Copy(Scenario scenario) => Scenario.FromJson(scenario.ToJson(), scenario.SourcePath);

    private static AccountSetup Copy(AccountSetup account) =>
        JsonSerializer.Deserialize<AccountSetup>(JsonSerializer.Serialize(account, Scenario.JsonOptions), Scenario.JsonOptions)!;
}
