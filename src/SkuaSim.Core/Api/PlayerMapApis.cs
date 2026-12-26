using System.Drawing;
using Skua.Core.Models.Items;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Players;
using Skua.Core.Models.Skills;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Api;

public sealed class PlayerApi : ApiBase
{
    private readonly SkillInfo[] _skills;

    public PlayerApi(SimContext ctx) : base(ctx)
    {
        _skills = Enumerable.Range(0, 6).Select(i => new SkillInfo
        {
            ID = i,
            Name = i == 0 ? "Auto Attack" : $"Skill {i}",
            Auto = i == 0,
            IsOk = true,
            Cooldown = i == 0 ? 2000 : 6000,
            Range = 301,
            Type = "aa",
            Description = "",
            Icon = "",
            _Anim = "Attack1"
        }).ToArray();
    }

    public string Guild => World.Guild;
    public int ID => 1;
    public int XP => World.XP;
    public int RequiredXP => World.RequiredXP;
    public int AccessLevel { get => World.AccessLevel; set { lock (World.Sync) World.AccessLevel = value; } }
    public string Cell => World.Cell;
    public string Pad => World.Pad;
    public string ServerIP => World.LoggedIn ? "twig.aq.com" : "";
    public int State => World.State;
    public bool InCombat => World.InCombat;
    public bool Alive => World.Alive;
    public bool LoggedIn => World.LoggedIn;
    public bool Playing => World.LoggedIn && World.MapLoaded && World.Alive;
    public string Username => World.Username;
    public string Password => "";
    public bool Kicked => World.Kicked;
    public bool IsMember => World.IsMember;
    public int Health => World.Health;
    public int MaxHealth => World.MaxHealth;
    public int Mana => World.Mana;
    public int MaxMana => World.MaxMana;
    public int Level => World.Level;
    public int Gold => (int)Math.Min(int.MaxValue, World.Gold);
    public int Coins => World.Coins;
    public InventoryItem? CurrentClass => World.CurrentClass;
    public int CurrentClassRank => World.ClassRank;
    public Monster? Target => World.Target?.ToModel();
    public bool HasTarget => World.Target is { Alive: true };
    public bool Loaded => World.LoggedIn && World.MapLoaded;
    public SkillInfo[] Skills => World.SkillsForScripts();
    public PlayerStats Stats => World.Stats;
    public bool AFK => false;
    public int X => World.PositionX;
    public int Y => World.PositionY;
    public Point Position => new(World.PositionX, World.PositionY);
    public int Scale { get; set; } = 3;
    public int WalkSpeed { get; set; } = 8;

    public void Goto(string name) => World.Goto(name);

    public void SetSpawnPoint() => World.SetSpawnPoint(null, null);

    public void SetSpawnPoint(string cell, string pad) => World.SetSpawnPoint(cell, pad);

    public void WalkTo(int x, int y, int speed)
    {
        lock (World.Sync)
        {
            World.PositionX = x;
            World.PositionY = y;
        }
    }

    /// <summary>
    /// Skua's <c>ScriptPlayer.Rest</c>: one rest request (out of combat only, at most one per 2 s, then HP comes back every second: <see cref="SimWorld.Rest"/>);
    /// with <paramref name="full"/> it then waits <c>Wait.ForTrue(full HP and MP, 20)</c> (Skua.Core ScriptPlayer.cs:791-799):
    /// 20 polls of WAIT_SLEEP, about 2 s.
    /// </summary>
    public void Rest(bool full)
    {
        World.Rest();
        if (full)
            Bot.Wait.ForTrue(() => World.FullyRested, 20);
    }
}

public sealed class MapApi : ApiBase
{
    public MapApi(SimContext ctx) : base(ctx) { }

    public string LastMap { get => World.LastMap; set { lock (World.Sync) World.LastMap = value; } }
    public bool Loading => World.LoggedIn && !World.MapLoaded;
    public string FilePath { get; set; } = "";
    public string FileName => World.Map?.FileName ?? "";
    public string Name => World.MapName;
    public string FullName => $"{World.MapName}-{World.RoomNumber}";
    public bool Loaded => World.MapLoaded;
    public int RoomID => World.RoomNumber;
    public int RoomNumber => World.RoomNumber;
    public int PlayerCount => Players.Count;
    public List<string> Cells => World.Map?.Cells.ToList() ?? new List<string>();
    /// <summary>
    /// The client's <c>world.areaUsers</c>, which holds every name in lower case (World.as manageAreaUser): Butler looks for the lower-case name with an
    /// exact comparison. The own name stays as <c>Bot.Player.Username</c> gives it, as for a login typed in lower case; else CoreBots, which
    /// asks for any other name in the list, would think somebody else is here even in a run of one account.
    /// </summary>
    public List<string> PlayerNames => Players.Select(p => SimWorld.Eq(p.Name, World.Username) ? p.Name : p.Name.ToLowerInvariant()).ToList();
    public List<PlayerInfo> Players => World.PlayersHere();
    public List<PlayerInfo> CellPlayers => Players.Where(p => SimWorld.Eq(p.Cell, World.Cell)).ToList();

    public void Reload() => World.ReloadMap();

    /// <summary>
    /// ScriptMap._Join: nothing on the map it already is on; else up to JoinMapTries - 1 attempts, each the packet, Wait.ForMapLoad (20 polls
    /// for the map, 20 until it is loaded), a cell jump with its own waits and ActionDelay. A name without a room gets the private room number.
    /// In real Skua a join to the same map with another cell does nothing either; the simulator still changes the cell.
    /// </summary>
    public void Join(string map, string cell, string pad, bool ignoreCheck, bool autoCorrect)
    {
        var name = SimWorld.ParseMapRequest(map).Name;
        if (string.IsNullOrEmpty(name) || NotPlaying || !World.MapLoaded)
            return;
        if (SimWorld.Eq(World.MapName, name))
        {
            if (!string.IsNullOrWhiteSpace(cell) && !SimWorld.Eq(World.Cell, cell))
                World.Jump(cell, pad, autoCorrect);
            return;
        }
        var request = map;
        if (Ctx.GetBotOption("PrivateRooms", true) && (!request.Contains('-') || request.Contains("-1e9", StringComparison.OrdinalIgnoreCase)))
        {
            var number = Ctx.GetBotOption("PrivateNumber", 100_000);
            request = $"{map.Split('-')[0]}-{(number > 0 ? number : 100_000)}";
        }
        var tries = Ctx.GetBotOption("JoinMapTries", 3);
        for (var i = 1; i < tries && !SimWorld.Eq(World.MapName, name) && !Ctx.StopRequested; i++)
        {
            World.RequestJoin(request, cell, pad);
            if (!MayWait)
                return;
            Waits.ForMapLoad(name, 20);
            // The join already put the character on the cell; a refused one leaves it where it was.
            JumpAndWait(World.Cell, World.Pad, autoCorrect);
            SleepActionDelay();
        }
    }

    public void JoinIgnore(string map) => Join(map, "Enter", "Spawn", ignoreCheck: true, autoCorrect: true);

    // Only the packet; Skua waits for nothing here.
    public void JoinPacket(string map, string cell, string pad) => World.RequestJoin(map, cell, pad);

    public void Jump(string cell, string pad, bool autoCorrect, bool clientOnly) => JumpAndWait(cell, pad, autoCorrect);

    // ScriptMap._getMapItem: the client's lock (1 s after the last one) and ActionDelay before the request, no wait for the answer.
    public void GetMapItem(int id)
    {
        AwaitClientLock("getMapItem");
        SleepActionDelay();
        if (World.TakeClientLock("getMapItem") || !MayWait)
            World.AnswerLater("getMapItem", () => World.GetMapItem(id, 1));
    }

    public void GetMapItem(int id, int quantity)
    {
        for (var i = 0; i < quantity && !Ctx.StopRequested; i++)
            GetMapItem(id);
    }

    public bool PlayerExists(string name) => GetPlayer(name) != null;

    public bool TryGetPlayer(string username, out PlayerInfo? player)
    {
        player = GetPlayer(username);
        return player != null;
    }

    public PlayerInfo? GetPlayer(string username) => Players.Find(p => SimWorld.Eq(p.Name, username));

    public List<MapItem> FindMapItems(bool forceRefresh) =>
        World.Map?.Data?.MapItems.Keys.Select(id => new MapItem(id, 0, FilePath, World.MapName)).ToList() ?? new List<MapItem>();

    public void ClearMapItemsCache(string specificMap) { }
}

public sealed class MonstersApi : ApiBase
{
    public MonstersApi(SimContext ctx) : base(ctx) { }

    public List<Monster> CurrentMonsters => World.MonstersInCell().Select(m => m.ToModel()).ToList();
    public List<Monster> MapMonsters => World.AllMonsters().Select(m => m.ToModel()).ToList();
    /// <summary>Dead monsters are in it, as in the game: skua.swf's <c>Monster.availableMonstersInCell</c> only asks for a movie clip, which a corpse keeps until it respawns.</summary>
    public List<Monster> CurrentAvailableMonsters => CurrentMonsters;

    /// <summary>IScriptMonster.Exists looks through CurrentAvailableMonsters, so a corpse counts too.</summary>
    public bool Exists(string name)
    {
        World.EnsureRequestedMonster(name);
        World.NoteNameCase(name);
        return World.MonstersInCell().Any(m => SimWorld.SkuaFinds(m, name));
    }

    public bool Exists(int id) => World.MonstersInCell().Any(m => m.MonID == id || m.MapID == id);

    /// <summary>Every cell of the map, as in Skua: one without monsters has an empty list.</summary>
    public Dictionary<string, List<Monster>> GetCellMonsters()
    {
        var monsters = World.AllMonsters();
        var cells = (World.Map?.Cells ?? []).Concat(monsters.Select(m => m.Cell)).Distinct(StringComparer.OrdinalIgnoreCase);
        return cells.ToDictionary(c => c, c => monsters.Where(m => SimWorld.Eq(m.Cell, c)).Select(m => m.ToModel()).ToList(), StringComparer.OrdinalIgnoreCase);
    }

    // IScriptMonster's defaults: names are compared exactly, IDs are the monster's own (MonID), and Find takes the first of the map's list,
    // living or not. An invented monster has no real ID, so its place in the map counts too.
    public List<string> GetLivingMonsterCells(string name)
    {
        World.NoteNameCase(name);
        return Cells(m => m.Alive && SimWorld.SkuaFinds(m, name));
    }
    public List<string> GetLivingMonsterCells(int id) => Cells(m => m.Alive && m.MonID == id);
    public List<string> GetLivingMonsterDataLeafCells(string name) =>
        name == "*" ? Cells(m => m.Alive) : TryGetMonster(name, out var first) ? Cells(m => m.Alive && (m.MonID == first!.ID || m.Synthesized && SimWorld.SkuaFinds(m, name))) : [];
    public List<string> GetLivingMonsterDataLeafCells(int id) => GetLivingMonsterCells(id);
    public List<string> GetMonsterCells(string name)
    {
        World.NoteNameCase(name);
        return name == "*" ? [] : Cells(m => SimWorld.SkuaFinds(m, name)); // the only one without a wildcard
    }
    public List<string> GetMonsterCells(int id) => Cells(m => m.MonID == id);

    public List<Monster> GetMonstersByCell(string cell) => World.MonstersInCell(cell).Select(m => m.ToModel()).ToList();

    public bool TryGetMonster(string name, out Monster? monster)
    {
        World.NoteNameCase(name);
        monster = World.AllMonsters().FirstOrDefault(m => SimWorld.SkuaFinds(m, name))?.ToModel();
        return monster != null;
    }

    public bool TryGetMonster(int id, out Monster? monster)
    {
        monster = World.AllMonsters().FirstOrDefault(m => m.MonID == id || m.Synthesized && m.MapID == id)?.ToModel();
        return monster != null;
    }

    private List<string> Cells(Func<SimMonster, bool> predicate) =>
        World.AllMonsters().Where(predicate).Select(m => m.Cell).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
