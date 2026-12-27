namespace SkuaSim.Core.Runtime;

/// <summary>What happened (docs in README, "Timeline"). The JSON name is the member in camelCase; new kinds go to the end.</summary>
public enum RunEventKind
{
    Skill, Hit, Miss, Heal, HpCost, AuraOn, AuraOff,
    MonsterDeath, Respawn, PlayerDeath, PlayerRespawn, LevelUp,
    Drop, DropRejected, Item,
    QuestAccept, QuestComplete, QuestTurnIn,
    Map, MapLoaded, Cell, JoinRefused, Logout, Login,
    Shop, Buy, Sell, Bank, Unbank, Equip, Unequip,
    WaitBegin, WaitEnd, Failure, End
}

/// <summary>
/// One thing that happened in a run, in typed fields. A field that says nothing keeps its default and is left out of the file.
/// <see cref="Source"/> and <see cref="Target"/> are <see cref="Player"/> or a monster's name with its MapID.
/// </summary>
public struct RunEvent
{
    /// <summary>The character of the event's <see cref="Actor"/>; its name is never recorded.</summary>
    public const string Player = "player";

    /// <summary>The main account, and the only one of most runs. Every event names the account it belongs to (<see cref="SimContext.Account"/>).</summary>
    public const int FirstActor = 1;

    public RunEvent(RunEventKind kind)
    {
        Kind = kind;
        Actor = FirstActor;
        Skill = -1;
        HpLeft = UntilMs = -1;
    }

    public long T;
    public RunEventKind Kind;
    public int Actor;
    public string? Source;
    public int SourceId;
    public string? Target;
    public int TargetId;
    /// <summary>Slot 0-5, or -1.</summary>
    public int Skill;
    public string? SkillName;
    /// <summary>Damage, HP, gold or, for <see cref="RunEventKind.WaitEnd"/>, the ms waited.</summary>
    public long? Amount;
    public bool Crit;
    /// <summary>HP the target has left, or -1.</summary>
    public long HpLeft;
    public string? Item;
    public int ItemId;
    public int Quantity;
    public int QuestId;
    public string? Quest;
    public string? Map;
    public string? Cell;
    public string? Reason;
    /// <summary>When it ends by itself (an aura, a respawn), or -1.</summary>
    public long UntilMs;

    /// <summary>One readable line, for the report.</summary>
    public readonly string Describe()
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var skill = SkillName ?? (Skill >= 0 ? $"skill {Skill}" : Reason ?? "an effect");
        var left = HpLeft >= 0 ? string.Create(c, $", {HpLeft:N0} HP left") : "";
        var why = Reason is { Length: > 0 } ? $" ({Reason})" : "";
        var amount = string.Create(c, $"{Amount ?? 0:N0}");
        var place = Map is null ? Cell : $"{Map}, cell {Cell}";
        var quest = $"quest {QuestId}{(Quest is { Length: > 0 } ? $" ({Quest})" : "")}";
        return Kind switch
        {
            RunEventKind.Skill => $"{Source} uses {skill}{(Target != null ? $" on {Target}" : "")}",
            RunEventKind.Hit => $"{Source} hits {Target} for {amount}{(Crit ? " (crit)" : "")}{(SkillName != null || Reason != null ? $" with {skill}" : "")}{left}",
            RunEventKind.Miss => $"{Source} misses {Target}{(SkillName != null ? $" with {skill}" : "")}",
            RunEventKind.Heal => $"{Target} heals {amount}{why}{left}",
            RunEventKind.HpCost => $"{Source} pays {amount} HP for {skill}{left}",
            RunEventKind.AuraOn => $"aura '{SkillName}' on {Target}{(Quantity > 1 ? $" x{Quantity}" : "")}{why}",
            RunEventKind.AuraOff => $"aura '{SkillName}' off {Target}{why}",
            RunEventKind.MonsterDeath => $"{Target} dies{(Cell != null ? $" in {Cell}" : "")}",
            RunEventKind.Respawn => $"{Target} respawns{(Cell != null ? $" in {Cell}" : "")}",
            RunEventKind.PlayerDeath => $"player dies, killed by {Source} in {place}",
            RunEventKind.PlayerRespawn => $"player respawns in {place}",
            RunEventKind.LevelUp => $"level {Quantity} reached",
            RunEventKind.Drop => $"drop {Item} x{Quantity}{why}",
            RunEventKind.DropRejected => $"drop {Item} rejected",
            RunEventKind.Item => $"{(Quantity > 0 ? "+" : "")}{Quantity} {Item}{why}",
            RunEventKind.QuestAccept => $"{quest} accepted",
            RunEventKind.QuestComplete => $"{quest} has all its items",
            RunEventKind.QuestTurnIn => $"{quest} turned in{(Quantity > 1 ? $" x{Quantity}" : "")}",
            RunEventKind.Map => $"joins {place}",
            RunEventKind.MapLoaded => $"map {Map} is loaded",
            RunEventKind.Cell => $"moves to cell {Cell}",
            RunEventKind.JoinRefused => $"join of {Map} refused{why}",
            RunEventKind.Logout => "logged out",
            RunEventKind.Login => "logged in",
            RunEventKind.Shop => $"loads shop {ItemId} ({Item})",
            RunEventKind.Buy => $"buys {Item} x{Quantity}",
            RunEventKind.Sell => $"sells {Item} x{Quantity}",
            RunEventKind.Bank => $"banks {Item} x{Quantity}",
            RunEventKind.Unbank => $"takes {Item} x{Quantity} out of the bank",
            RunEventKind.Equip => $"equips {Item}",
            RunEventKind.Unequip => $"unequips {Item}",
            RunEventKind.Failure => $"failed: {Source}{(Item != null ? $" {Item}" : "")}{(QuestId > 0 ? $" {quest}" : "")}{why}",
            RunEventKind.End => $"the run ends: {Source}{why}",
            _ => $"{Kind} {Source}{why}"
        };
    }
}
