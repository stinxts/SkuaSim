using System.Collections.Immutable;
using System.Dynamic;
using CommunityToolkit.Mvvm.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Auras;
using Skua.Core.Models.Items;
using Skua.Core.Models.Servers;
using SkuaSim.Core.Proxies;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Api;

public sealed class OptionsApi : ApiBase, IPropertyDefaults, IProxyAware
{
    private static readonly Dictionary<string, object?> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ReloginTryDelay"] = 800, // Skua.Core ScriptOption: "_reloginTryDelay = 800"
        ["LoginTimeout"] = 30,
        ["AcceptACDrops"] = true,
        ["AcceptAllDrops"] = false,
        ["RejectAllDrops"] = false,
        ["AggroAllMonsters"] = false,
        ["AggroMonsters"] = false,
        ["AttackWithoutTarget"] = false,
        ["AutoRelogin"] = true,
        ["AutoReloginAny"] = false,
        ["RetryRelogin"] = true,
        ["CustomGuild"] = "",
        ["CustomName"] = "",
        ["DisableCollisions"] = true,
        ["DisableDeathAds"] = true,
        ["DisableFX"] = true,
        ["MaximumTries"] = 10, // Skua.Core ScriptOption: "_maximumTries = 10"
        ["ActionDelay"] = 800, // Skua.Core ScriptOption: "_actionDelay = 800"
        ["GuildColor"] = 0,
        ["HidePlayers"] = false,
        ["HuntBuffer"] = 1,
        ["HuntDelay"] = 1000,
        ["InfiniteRange"] = true,
        ["LagKiller"] = true,
        ["HeadlessMode"] = false,
        ["StreamerMode"] = false,
        ["OptimizePlayers"] = false,
        ["UseFunctionBasedSkills"] = false,
        ["LoadTimeout"] = 15,
        ["ReloginServer"] = "Twilly",
        ["Magnetise"] = true,
        ["NameColor"] = 0,
        ["PrivateRooms"] = true,
        ["PrivateNumber"] = 100000,
        ["RestPackets"] = false, // Skua.Core ScriptOption: "private bool _restPackets;" (a PC's saved options may turn it on)
        ["SafeRelogin"] = false, // Skua.Core ScriptOption: "private bool _safeRelogin;"
        ["SafeTimings"] = true,
        ["SetFPS"] = 30,
        ["ShowFPS"] = false,
        ["SkipCutscenes"] = true,
        ["WalkSpeed"] = 8,
        ["JoinMapTries"] = 3,
        ["QuestAcceptAndCompleteTries"] = 30, // Skua.Core ScriptOption: "_questAcceptAndCompleteTries = 30"
        ["ReloginTries"] = 5, // Skua.Core ScriptOption: "_reloginTries = 5" (a login never fails here, so it has no effect)
        ["HuntPriority"] = HuntPriorities.None,
        ["EnableScriptWatchdog"] = false,
        ["ScriptWatchdogTimeout"] = 120,
        ["WatchdogAutoRestart"] = false,
        ["WatchdogDiscordAlerts"] = false
    };

    private ProxyState? _state;

    /// <summary>Whether a scenario client option has Skua's default value (unknown options never do).</summary>
    public static bool IsDefaultValue(string name, System.Text.Json.JsonElement value) =>
        Defaults.TryGetValue(name, out var d) && d != null &&
        string.Equals(d.ToString(), value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.ToString(), StringComparison.OrdinalIgnoreCase);

    public OptionsApi(SimContext ctx) : base(ctx) { }

    public void Attach(object proxy, ProxyState state)
    {
        _state = state;
        Ctx.OptionsState = state;
        foreach (var (k, v) in Ctx.Scenario.BotOptions)
        {
            var name = Defaults.Keys.FirstOrDefault(n => string.Equals(n, k, StringComparison.OrdinalIgnoreCase)) ?? k;
            var targetType = Defaults.TryGetValue(name, out var d) && d != null ? d.GetType() : typeof(string);
            state.Values[name] = SimContext.ConvertJson(v, targetType);
        }
        if (Value("AggroMonsters") || Value("AggroAllMonsters"))
            World.StartAggroOptions();
    }

    private bool Value(string name) => _state?.Values.TryGetValue(name, out var v) == true ? v is true : Defaults[name] is true;

    private void Store(string name, object value)
    {
        if (_state != null)
            _state.Values[name] = value;
    }

    // Skua.Core ScriptOption: turning one of the two on turns the other off.
    public bool AcceptAllDrops
    {
        get => Value("AcceptAllDrops");
        set { Store("AcceptAllDrops", value); if (value) Store("RejectAllDrops", false); }
    }

    public bool RejectAllDrops
    {
        get => Value("RejectAllDrops");
        set { Store("RejectAllDrops", value); if (value) Store("AcceptAllDrops", false); }
    }

    public bool AggroMonsters
    {
        get => Value("AggroMonsters");
        set { Store("AggroMonsters", value); if (value) World.StartAggroOptions(); }
    }

    public bool AggroAllMonsters
    {
        get => Value("AggroAllMonsters");
        set { Store("AggroAllMonsters", value); if (value) World.StartAggroOptions(); }
    }

    public ImmutableDictionary<string, Func<object>> OptionDictionary => ImmutableDictionary<string, Func<object>>.Empty;

    public bool TryGetDefault(string propertyName, out object? value) => Defaults.TryGetValue(propertyName, out value);

    public void Reset() => _state?.Values.Clear();
    public void ResetToDefault() => _state?.Values.Clear();
    public void Save() { }
}

public sealed class ConfigApi : ApiBase
{
    public ConfigApi(SimContext ctx) : base(ctx) { }

    public Dictionary<string, List<IOption>> MultipleOptions { get; } = new();
    public List<IOption> Options { get; } = new();
    public string OptionsFile { get; set; } = "skuasim_options.json";
    public string Storage { get; set; } = "skuasim_options";
    public Dictionary<IOption, string> OptionValues { get; } = new();
    public IReadOnlyList<string> ResetNotices { get; } = Array.Empty<string>();

    public T Get<T>(IOption option) => option == null ? default! : Get<T>(option.Name)!;

    public T Get<T>(string name)
    {
        if (string.Equals(name, "SkipOptions", StringComparison.OrdinalIgnoreCase))
        {
            if (Ctx.Scenario.Options.TryGetValue(name, out var explicitVal))
                return (T)SimContext.ConvertJson(explicitVal, typeof(T))!;
            return (T)(object)true;
        }

        if (Ctx.Scenario.Options.TryGetValue(name, out var jsonVal))
            return (T)SimContext.ConvertJson(jsonVal, typeof(T))!;

        var opt = Options.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))
                  ?? MultipleOptions.Values.SelectMany(x => x).FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));
        if (opt != null)
        {
            if (OptionValues.TryGetValue(opt, out var raw))
                return ValueConverter.Convert<T>(raw)!;
            return ValueConverter.Convert<T>(opt.DefaultValue)!;
        }

        return default!;
    }

    public T Get<T>(string category, string name)
    {
        if (!string.IsNullOrWhiteSpace(category) &&
            Ctx.Scenario.Options.TryGetValue($"{category}:{name}", out var scopedVal))
        {
            return (T)SimContext.ConvertJson(scopedVal, typeof(T))!;
        }
        return Get<T>(name)!;
    }

    public string GetDirect(IOption option) =>
        option != null && OptionValues.TryGetValue(option, out var raw) ? raw : option?.DefaultValue?.ToString() ?? "";

    public void Load() { }
    public void Save() { }

    public void Set(string name, object value)
    {
        var opt = Options.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));
        if (opt != null)
            OptionValues[opt] = value?.ToString() ?? "";
    }

    public void Set(string category, string name, object value) => Set(name, value);
    public void Set<T>(IOption option, T value)
    {
        if (option != null)
            OptionValues[option] = value?.ToString() ?? "";
    }

    public void SetDefaults()
    {
        foreach (var opt in Options)
            OptionValues[opt] = opt.DefaultValue?.ToString() ?? "";
    }

    public void Configure() => Ctx.Trace.Info("Config.Configure() suppressed in headless simulation.");
}

public sealed class ManagerApi : ApiBase
{
    public ManagerApi(SimContext ctx) : base(ctx) { }

    public bool ShouldExit => Ctx.StopRequested;
    public bool ScriptRunning => !Ctx.StopRequested;
    public string LoadedScript => Ctx.LoadedScriptPath ?? "SimScript.cs";
    public string CompiledScript => LoadedScript;
    public IScriptOptionContainer Config { get => Bot.Config!; set { } }
    public IScriptOptionContainer RunningConfig => Bot.Config!;

    public Task RestartScriptAsync()
    {
        Ctx.RequestStop("script requested RestartScriptAsync()");
        return Task.CompletedTask;
    }

    public Task<Exception?> StartScript() => Task.FromResult<Exception?>(null);
    public void SetLoadedScript(string path) => Ctx.LoadedScriptPath = path;

    public ValueTask StopScript(bool runScriptStoppingEvent)
    {
        Ctx.RequestStop("script called Manager.StopScript()");
        return ValueTask.CompletedTask;
    }
}

public sealed class EventsApi : ApiBase, IProxyAware
{
    private ProxyState? _state;

    public EventsApi(SimContext ctx) : base(ctx) { }

    public void Attach(object proxy, ProxyState state)
    {
        _state = state;
        Ctx.EventsState = state;
    }

    public void ClearHandlers() => _state?.Events.Clear();
}

/// <summary>
/// Bot.Servers over the run's AQW server list (<see cref="SimContext.Servers"/>: scenario "servers", else the local
/// servers.json from <c>skuasim servers-update</c>, else a stand-in reported as synthesized). Logins that name a server
/// are checked against it: unknown, offline, member-only (for non-members) and full (for non-members) servers refuse
/// the login and leave the player logged out. Logins without a server go back to the current one.
/// </summary>
public sealed class ServersApi : ApiBase
{
    private List<Server>? _servers;

    public ServersApi(SimContext ctx) : base(ctx)
    {
        var first = ctx.Servers.FirstOrDefault(s => s.Online) ?? ctx.Servers.FirstOrDefault();
        LastName = first?.Name ?? "Twilly";
        LastIP = first?.Ip ?? "";
    }

    public string LastIP { get; set; }
    public string CachedUsername => World.Username;
    public string LastName { get; set; }
    public bool IsIntentionalLogout { get; set; }
    public bool IsReloginInProgress => false;
    public bool IsLogoutInProgress => false;
    public List<Server> ServerList => Servers();
    public List<Server> CachedServers => Servers();
    public bool IsConnected => World.LoggedIn;

    private List<Server> Servers()
    {
        Ctx.NoteServersUsed();
        return _servers ??= Ctx.Servers.Select(s => new Server
        {
            Name = s.Name,
            IP = s.Ip,
            Port = s.Port,
            Online = s.Online,
            PlayerCount = s.PlayerCount,
            MaxPlayers = s.MaxPlayers,
            Upgrade = s.MemberOnly,
            ChatLevel = s.ChatLevel,
            Lang = s.Lang,
            Level = s.Level
        }).ToList();
    }

    private ServerSetup? Find(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : Ctx.Servers.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    private ServerSetup? FindIp(string? ip, int? port = null) =>
        string.IsNullOrWhiteSpace(ip) ? null
            : Ctx.Servers.FirstOrDefault(s => string.Equals(s.Ip, ip.Trim(), StringComparison.OrdinalIgnoreCase) && (port == null || s.Port == port));

    /// <summary>Logs in to a named server, or refuses (player logged out) when the list says the login would fail.</summary>
    private bool LoginTo(ServerSetup? server, string requested)
    {
        Ctx.NoteServersUsed();
        var refusal = server == null ? $"no server '{requested}' in the server list" : server.RefusalFor(World.IsMember);
        if (refusal != null)
        {
            Ctx.Trace.World($"Login to {server?.Name ?? requested} refused: {refusal}.");
            if (World.LoggedIn)
                World.Logout(autoRelogin: false, reloginDelayMs: 0);
            return false;
        }
        LastName = server!.Name;
        LastIP = server.Ip;
        return World.Relogin();
    }

    public void SetLoginInfo(string username, string password) { }
    public ValueTask<List<Server>> GetServers(bool forceUpdate) => new(Servers());
    public bool Connect(Server server) => LoginTo(Find(server?.Name), server?.Name ?? "");
    public bool Connect(string serverName) => LoginTo(Find(serverName), serverName);
    public bool ConnectIP(string serverIp) => LoginTo(FindIp(serverIp), serverIp);
    public bool ConnectIP(string serverIp, int port) => LoginTo(FindIp(serverIp, port), $"{serverIp}:{port}");
    public void Login(string username, string password) => World.Relogin();
    public void Login() => World.Relogin();
    public void Logout() => World.Logout(Ctx.GetBotOption("AutoRelogin", true), World.ReloginDelayMs);
    public bool Reconnect(string serverName, int loginDelay) => LoginTo(Find(serverName), serverName);
    public bool Reconnect(Server server, int loginDelay) => LoginTo(Find(server?.Name), server?.Name ?? "");
    public bool Relogin(Server? server) => server is null ? World.Relogin() : LoginTo(Find(server.Name), server.Name);
    public bool Relogin(string serverName) => LoginTo(Find(serverName), serverName);
    public bool ReloginIP(string ip) => LoginTo(FindIp(ip), ip);
    public bool EnsureRelogin(string serverName) => LoginTo(Find(serverName), serverName);
    public Task<bool> EnsureRelogin(CancellationToken token) => Task.FromResult(World.Relogin());
    public Task<bool> EnsureRelogin(string serverName, CancellationToken token) => Task.FromResult(LoginTo(Find(serverName), serverName));
}

public sealed class SendApi : ApiBase
{
    public SendApi(SimContext ctx) : base(ctx) { }

    public void Packet(string packet, string type)
    {
        if (string.IsNullOrWhiteSpace(packet))
            return;
        var parts = packet.Split('%', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
            return;

        var cmd = parts[2];
        switch (cmd)
        {
            case "getMapItem":
                if (parts.Length >= 5 && int.TryParse(parts[4], out var mapItemId))
                    World.AnswerLater("getMapItem", () => World.GetMapItem(mapItemId, 1));
                break;

            case "moveToCell":
                if (parts.Length >= 6)
                    World.Jump(parts[4], parts[5], autoCorrect: true);
                break;

            case "cmd":
                // %xt%zm%cmd%<room>%tfer%<name>%<map-room>%<cell>%<pad>% and %goto%<name>%, as the client sends them.
                if (parts.Length >= 6 && parts[4] == "goto")
                    World.RequestGoto(parts[5]);
                // CoreBots.SetOptions sends every script to /whitemap this way. With one account it still does nothing: all results so far rest on that.
                else if (parts.Length >= 7 && parts[4] == "tfer" && Ctx.Rooms.Several)
                    World.RequestJoin(parts[6], parts.ElementAtOrDefault(7), parts.ElementAtOrDefault(8));
                break;

            case "gp":
                // %xt%zm%gp%1%<verb>%<name or party number>%
                if (parts.Length >= 5)
                    World.SendPartyPacket(parts[4], parts.ElementAtOrDefault(5));
                break;

            case "aggroMon":
                // %xt%zm%aggroMon%<room>%<MonMapID>%<MonMapID>%...
                World.DrawAggro([.. parts.Skip(4).Select(p => int.TryParse(p, out var id) ? id : -1)]);
                break;

            case "sellItem":
                // %xt%zm%sellItem%<room>%<ItemID>%<qty>%<CharItemID>% — CoreBots.SellItem.
                if (parts.Length >= 6 && int.TryParse(parts[4], out var sellItemId) && int.TryParse(parts[5], out var sellQty))
                    World.AnswerLater("sellItem", () => World.Sell(null, sellItemId, Math.Max(1, sellQty)));
                break;

            case "restRequest":
                // %xt%zm%restRequest%1%% — the rest packet of the client and of Skua's RestPackets option.
                World.ReceiveRestRequest();
                break;

            case "house":
                // %xt%zm%house%1%<player name>% — go to a house (CoreBots sends the character to its own after a relogin).
                // One player per run: every house request joins the "house" map.
                if (!SimWorld.Eq(World.MapName, "house"))
                    World.RequestJoin("house", null, null);
                break;

            case "mtcid":
                // %xt%zm%mtcid%<room>%<cell number>% — PvP door move (CoreBots.PvPMove).
                if (parts.Length >= 5 && int.TryParse(parts[4], out var cellNumber))
                    World.MoveToCellNumber(cellNumber);
                break;

            case "unequipItem":
                // %xt%zm%unequipItem%<room>%<ItemID>% — scripts take a potion out of slot 5 with it.
                if (parts.Length >= 5 && int.TryParse(parts[4], out var unequipId))
                    World.UnequipUsable(unequipId);
                break;

            case "acceptQuest":
                if (parts.Length >= 5 && int.TryParse(parts[4], out var acceptQuestId))
                    World.AcceptQuest(acceptQuestId);
                break;

            case "tryQuestComplete":
                if (parts.Length >= 5 && int.TryParse(parts[4], out var questId))
                {
                    var rewardId = parts.Length >= 6 && int.TryParse(parts[5], out var rId) ? rId : -1;
                    var turnIns = parts.Length >= 8 && int.TryParse(parts[7], out var qty) ? Math.Max(1, qty) : 1;
                    World.AnswerLater("tryQuestComplete", () => World.CompleteQuest(questId, rewardId, turnIns: turnIns));
                }
                break;

            case "enhanceItemShop":
                if (parts.Length >= 7 &&
                    int.TryParse(parts[4], out var targetItemId) &&
                    int.TryParse(parts[5], out var enhShopItemId) &&
                    int.TryParse(parts[6], out var enhShopId))
                {
                    World.AnswerLater("enhanceItemShop", () => World.EnhanceItem(targetItemId, enhShopItemId, enhShopId));
                }
                break;
        }
    }

    public void ClientPacket(string packet, string type) { }
    public void ClientEvent(string message, string sentBy) => Ctx.Trace.Info($"[ClientEvent] {message}");
    public void ClientGuild(string message, string sentBy) { }
    public void ClientModerator(string message, string sentBy) => Ctx.Trace.Info($"[ClientModerator] {message}");
    public void ClientServer(string message, string sentBy) => Ctx.Trace.Info($"[ClientServer] {message}");
    public void ClientWarning(string message, string sentBy) => Ctx.Trace.Info($"[ClientWarning] {message}");
    public void ClientWhisper(string message, string sentBy) { }
    public void ClientZone(string message, string sentBy) { }
    public void Whisper(string name, string message) { }
    public Task ClientPacketSpam(string packet, string type, int delay, CancellationToken token) => Task.CompletedTask;
    public Task PacketSpam(string packet, string type, int delay, CancellationToken token) => Task.CompletedTask;
}

public sealed class HandlersApi : ApiBase
{
    private readonly List<SimHandler> _handlers = new();

    public HandlersApi(SimContext ctx) : base(ctx) { }

    public IEnumerable<IHandler> CurrentHandlers => _handlers.ToList();

    public IHandler RegisterHandler(int ticks, Func<IScriptInterface, bool> function, string? name)
    {
        var h = new SimHandler { Name = name ?? $"Handler_{_handlers.Count + 1}", Ticks = Math.Max(1, ticks), Function = function };
        _handlers.RemoveAll(x => x.Name == h.Name);
        _handlers.Add(h);
        var intervalMs = Math.Max(200, ticks * 500L);
        Ctx.Clock.Scheduler.ScheduleRecurring(Ctx.Clock.NowMs + intervalMs, intervalMs, "handler:" + h.Name, () =>
        {
            if (!_handlers.Contains(h) || Ctx.StopRequested)
                return false;
            var keep = h.Function(Bot);
            if (!keep)
                _handlers.Remove(h);
            return keep;
        });
        return h;
    }

    public bool Remove(string name) => _handlers.RemoveAll(h => h.Name == name) > 0;
    public bool Remove(IHandler handler) => handler is SimHandler sh && _handlers.Remove(sh);
    public bool Remove(List<IHandler> handlers)
    {
        if (handlers == null) return false;
        var removed = false;
        foreach (var h in handlers)
            removed |= Remove(h);
        return removed;
    }
    public void Clear() => _handlers.Clear();

    private sealed class SimHandler : IHandler
    {
        public required Func<IScriptInterface, bool> Function { get; init; }
        public required string Name { get; init; }
        public required int Ticks { get; init; }
    }
}

public sealed class FlashApi : ApiBase
{
    public FlashApi(SimContext ctx) : base(ctx) { }

    public bool IsWorldLoaded => World.LoggedIn && World.MapLoaded;

    public void InitializeFlash() { }
    public string Call(string function, object[] args) => "";
    public T Call<T>(string function, object[] args) => DefaultValues.For(typeof(T)) is T v ? v : default!;
    public object? Call(string function, Type type, object[] args) => DefaultValues.For(type);
    public bool IsNull(string path) => false;

    /// <summary>
    /// Numeric avatar fields read through Flash (CoreBots.CanBuy checks ACs with
    /// <c>GetGameObject&lt;int&gt;("world.myAvatar.objData.intCoins")</c>).
    /// </summary>
    private long? AvatarNumber(string path) => path.ToLowerInvariant() switch
    {
        "world.myavatar.objdata.intcoins" => World.Coins,
        "world.myavatar.objdata.intgold" => World.Gold,
        "world.myavatar.objdata.intlevel" => World.Level,
        "world.myavatar.objdata.intexp" => World.XP,
        // Total CP of the equipped class (the updateClass packet's iCP, e.g. 302500 at rank 10).
        "world.myavatar.objdata.icp" => World.TotalClassPoints,
        _ => null
    };

    /// <summary>The client's group fields as JSON (CoreArmyLite reads them); null for any other path.</summary>
    private JToken? PartyField(string path) => path.ToLowerInvariant() switch
    {
        "world.partyid" => World.Party.Id,
        "world.partyowner" => World.Party.Owner,
        "world.partymembers" => new JArray(World.Party.Members),
        _ => null
    };

    /// <summary>"world.getAchievement(field, index)" for daily/weekly/monthly quest fields, null for any other call.</summary>
    private bool? QuestAchievement(string path, object[] args) =>
        string.Equals(path, "world.getAchievement", StringComparison.OrdinalIgnoreCase) && args is { Length: >= 2 } &&
        int.TryParse(args[1]?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var index)
            ? World.QuestPeriodAchievement(args[0]?.ToString(), index)
            : null;

    public string GetGameObject(string path)
    {
        if (AvatarNumber(path) is { } number)
            return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (PartyField(path) is { } party)
            return party.ToString(Formatting.None);
        if (string.Equals(path, "sfc.myUserName", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "world.myAvatar.objData.strUsername", StringComparison.OrdinalIgnoreCase))
            return JsonConvert.SerializeObject(World.Username ?? "SimPlayer");
        if (string.Equals(path, "world.myAvatar.objData.guild.Name", StringComparison.OrdinalIgnoreCase))
            return "null";
        if (string.Equals(path, "ui.monsterIcon.redX.visible", StringComparison.OrdinalIgnoreCase))
            return "false";
        if (string.Equals(path, "world.shopinfo.items", StringComparison.OrdinalIgnoreCase))
            return BuildShopItemsJArray().ToString(Formatting.None);
        if (string.Equals(path, "world.myAvatar.items", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "world.bankinfo.items", StringComparison.OrdinalIgnoreCase))
            return BuildInventoryJArray().ToString(Formatting.None);
        return "true";
    }

    public T GetGameObject<T>(string path, T def)
    {
        try
        {
            if (AvatarNumber(path) is { } number)
                return (T)Convert.ChangeType(number, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
            if (PartyField(path) is { } party)
                return party.ToObject<T>() ?? def;
            if (string.Equals(path, "sfc.myUserName", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "world.myAvatar.objData.strUsername", StringComparison.OrdinalIgnoreCase))
                return typeof(T) == typeof(string) ? (T)(object)(World.Username ?? "SimPlayer") : def;
            if (string.Equals(path, "world.myAvatar.objData.guild.Name", StringComparison.OrdinalIgnoreCase))
                return def;
            if (string.Equals(path, "ui.monsterIcon.redX.visible", StringComparison.OrdinalIgnoreCase))
                return typeof(T) == typeof(bool) ? (T)(object)false : def;
            if (string.Equals(path, "world.shopinfo.items", StringComparison.OrdinalIgnoreCase))
            {
                var arr = BuildShopItemsJArray();
                if (typeof(T) == typeof(JArray))
                    return (T)(object)arr;
                return JsonConvert.DeserializeObject<T>(arr.ToString(Formatting.None)) ?? def;
            }
            if (string.Equals(path, "world.myAvatar.items", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "world.bankinfo.items", StringComparison.OrdinalIgnoreCase))
            {
                var arr = BuildInventoryJArray();
                if (typeof(T) == typeof(JArray))
                    return (T)(object)arr;
                return JsonConvert.DeserializeObject<T>(arr.ToString(Formatting.None)) ?? def;
            }
        }
        catch { }
        return def;
    }

    /// <summary>
    /// "world.actions.active" slot 5 (CoreBots.UsePotion): the client's action object exists even while the slot is empty. Every other array
    /// stays unknown.
    /// </summary>
    private JObject? ArrayObject(string path, int index)
    {
        if (!string.Equals(path, "world.actions.active", StringComparison.OrdinalIgnoreCase) || index != SkuaSim.Core.World.SimWorld.ItemSlot)
            return null;
        lock (World.Sync)
        {
            if (World.Skills.Length <= index)
                return null;
            var (slot, item) = (World.Skills[index], World.ItemInSlot);
            return new JObject
            {
                ["ref"] = "i1", ["nam"] = slot.Name, ["typ"] = slot.Type, ["cd"] = slot.Cooldown, ["mp"] = slot.MP, ["isOK"] = true, ["auto"] = false,
                ["sArg1"] = item is { } used ? used.Owned.ID.ToString(System.Globalization.CultureInfo.InvariantCulture) : "",
                ["tgt"] = item is { Usable.NeedsTarget: true } ? "h" : "s"
            };
        }
    }

    public string? GetArrayObject(string path, int index) => ArrayObject(path, index)?.ToString(Formatting.None);
    public T? GetArrayObject<T>(string path, int index, T? def) => ArrayObject(path, index) is { } found ? found.ToObject<T>() : def;

    public string GetGameObjectStatic(string path) => "true";
    public T GetGameObjectStatic<T>(string path, T def) => def;
    public void SetGameObject(string path, object value) { }

    public string CallGameFunction(string path, object[] args)
    {
        if (string.Equals(path, "loaderInfo.applicationDomain.hasDefinition", StringComparison.OrdinalIgnoreCase) &&
            args is { Length: > 0 } && string.Equals(args[0]?.ToString(), "InvCat", StringComparison.OrdinalIgnoreCase))
        {
            return "false";
        }

        if (string.Equals(path, "loaderInfo.applicationDomain.getDefinition", StringComparison.OrdinalIgnoreCase) &&
            args is { Length: > 0 } && string.Equals(args[0]?.ToString(), "InvCat", StringComparison.OrdinalIgnoreCase))
        {
            return """{"MISC_SLOTS":300,"MISC_TYPES":["Resource","Item","Quest Item","Note","Misc","ServerUse"]}""";
        }

        if (string.Equals(path, "world.sendBuyItemRequestWithQuantity", StringComparison.OrdinalIgnoreCase) &&
            args is { Length: > 0 } && args[0] != null)
        {
            try
            {
                var jObj = JObject.FromObject(args[0]);
                var itemId = jObj.Value<int?>("ItemID") ?? 0;
                var shopItemId = jObj.Value<int?>("ShopItemID") ?? -1;
                var qty = jObj.Value<int?>("iQty") ?? 1;
                if (itemId > 0)
                {
                    World.TakeClientLock("buyItem");
                    World.AnswerLater("buyItem", () => World.Buy(null, itemId, shopItemId, qty));
                }
            }
            catch { }
            return "true";
        }

        // CoreBots.UsePotion passes a copy of the slot's action. In the client a copy starts the cooldown of the copy, not of the slot;
        // the server still refuses an early use, so the simulator keeps the one cooldown.
        if (string.Equals(path, "world.testAction", StringComparison.OrdinalIgnoreCase) && args is { Length: > 0 } && args[0] is { } action)
        {
            try
            {
                if (JObject.FromObject(action).Value<string>("ref") == "i1")
                    World.UseItemSlot();
            }
            catch (Exception e) when (e is JsonException or ArgumentException) { }
            return "true";
        }

        if (string.Equals(path, "world.getQuestValue", StringComparison.OrdinalIgnoreCase))
            return QuestSlotValue(args).ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (QuestAchievement(path, args) is { } achieved)
            return achieved ? "1" : "0";

        // CoreBots.EnsureCompleteMulti: tryQuestComplete(questID, itemID, special, turnIns). The client asks only when the quest can be turned in.
        if (string.Equals(path, "world.tryQuestComplete", StringComparison.OrdinalIgnoreCase) &&
            args is { Length: > 0 } && int.TryParse(args[0]?.ToString(), out var done))
        {
            var reward = args.Length > 1 && int.TryParse(args[1]?.ToString(), out var chosen) ? chosen : -1;
            var turnIns = args.Length > 3 && int.TryParse(args[3]?.ToString(), out var times) ? Math.Max(1, times) : 1;
            if (World.CanComplete(done))
                World.AnswerLater("tryQuestComplete", () => World.CompleteQuest(done, reward, turnIns: turnIns));
            else
                World.CompleteQuest(done, reward); // only the reason in the log
            return "true";
        }

        if (string.Equals(path, "world.abandonQuest", StringComparison.OrdinalIgnoreCase) &&
            args is { Length: > 0 } && int.TryParse(args[0]?.ToString(), out var qid))
        {
            lock (World.Sync)
            {
                World.ActiveQuests.Remove(qid);
                World.QuestsChanged(qid);
            }
        }
        return "true";
    }

    /// <summary>
    /// "world.getQuestValue(slot)": the character's progress in a quest-chain slot (AQW stores story progress per slot;
    /// a quest is done when the slot value reaches its "Value"). CoreBots.isCompletedBefore relies on it.
    /// </summary>
    private int QuestSlotValue(object[] args)
    {
        if (args is not { Length: > 0 } || !int.TryParse(args[0]?.ToString(), out var slot) || slot < 0)
            return 0;
        lock (World.Sync)
            return World.SlotProgress.GetValueOrDefault(slot);
    }

    public T CallGameFunction<T>(string path, object[] args)
    {
        if (string.Equals(path, "world.maximumQuestTurnIns", StringComparison.OrdinalIgnoreCase) &&
            typeof(T) == typeof(int))
        {
            return (T)(object)(args is { Length: > 0 } && int.TryParse(args[0]?.ToString(), out var turnInQuest) ? World.MaxTurnIns(turnInQuest, least: 0) : 0);
        }
        if (string.Equals(path, "world.getQuestValue", StringComparison.OrdinalIgnoreCase))
        {
            var value = QuestSlotValue(args);
            if (typeof(T) == typeof(int)) return (T)(object)value;
            if (typeof(T) == typeof(long)) return (T)(object)(long)value;
            if (typeof(T) == typeof(string)) return (T)(object)value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (QuestAchievement(path, args) is { } achieved)
        {
            if (typeof(T) == typeof(bool)) return (T)(object)achieved;
            if (typeof(T) == typeof(int)) return (T)(object)(achieved ? 1 : 0);
            if (typeof(T) == typeof(long)) return (T)(object)(achieved ? 1L : 0L);
            if (typeof(T) == typeof(string)) return (T)(object)(achieved ? "1" : "0");
        }
        return typeof(T) == typeof(bool) ? (T)(object)true : default!;
    }

    public void Dispose() { }

    private JArray BuildShopItemsJArray()
    {
        var arr = new JArray();
        var items = World.CurrentShop?.Items;
        if (items == null)
            return arr;

        foreach (var it in items)
        {
            arr.Add(new JObject
            {
                ["ItemID"] = it.ID,
                ["ShopItemID"] = it.ShopItemID,
                ["sName"] = it.Name,
                ["sType"] = it.CategoryString ?? "Item",
                ["iCost"] = it.Cost,
                ["iLvl"] = it.Level,
                ["EnhPatternID"] = it.EnhancementPatternID,
                ["ProcID"] = it.ProcID,
                ["sMeta"] = it.Meta ?? "",
                ["sES"] = it.ItemGroup ?? "None",
                ["bCoins"] = it.Coins ? 1 : 0,
                ["bUpg"] = it.Upgrade ? 1 : 0,
                ["iStk"] = Math.Max(1, it.MaxStack),
                ["iQty"] = Math.Max(1, it.Quantity)
            });
        }
        return arr;
    }

    private JArray BuildInventoryJArray()
    {
        var arr = new JArray();
        lock (World.Sync)
        {
            foreach (var it in World.Inventory)
            {
                var obj = new JObject
                {
                    ["ItemID"] = it.ID,
                    ["CharItemID"] = it.CharItemID,
                    ["sName"] = it.Name,
                    ["sType"] = it.CategoryString ?? "Item",
                    ["iLvl"] = it.Level,
                    ["EnhLvl"] = it.EnhancementLevel,
                    ["EnhPatternID"] = it.EnhancementPatternID,
                    ["ProcID"] = it.ProcID,
                    ["sES"] = it.ItemGroup ?? "None",
                    ["sMeta"] = it.Meta ?? "",
                    ["iStk"] = Math.Max(1, it.MaxStack),
                    ["iQty"] = it.Quantity,
                    ["bCoins"] = it.Coins ? 1 : 0,
                    ["bUpg"] = it.Upgrade ? 1 : 0,
                    ["bEquip"] = it.Equipped ? 1 : 0
                };
                // The weapon's damage range, as the client's item object carries it; left out when it was never captured.
                if (Ctx.Catalog.Captured.Items.TryGetValue(it.ID, out var captured) && captured.ItemRange is { } range)
                    obj["iRng"] = range;
                arr.Add(obj);
            }
        }
        return arr;
    }
}

public sealed class StatsApi : ApiBase
{
    public StatsApi(SimContext ctx) : base(ctx) { }

    public int Deaths { get => World.Deaths; set { lock (World.Sync) World.Deaths = value; } }
    public int Drops { get => World.DropsPicked; set { lock (World.Sync) World.DropsPicked = value; } }
    public int Kills { get => World.Kills; set { lock (World.Sync) World.Kills = value; } }
    public int QuestsAccepted { get => World.QuestsAcceptedCount; set { lock (World.Sync) World.QuestsAcceptedCount = value; } }
    public int QuestsCompleted { get => World.QuestsCompletedCount; set { lock (World.Sync) World.QuestsCompletedCount = value; } }
    public int Relogins { get => World.Relogins; set { lock (World.Sync) World.Relogins = value; } }
    public int InventorySpace => Ctx.Scenario.Player.InventorySlots;
    public int InventoryFilledSpace => World.Inventory.Count;
    public int InventoryFreeSpace => Math.Max(0, InventorySpace - InventoryFilledSpace);
    public int BankSpace => Ctx.Scenario.Player.BankSlots;
    public int BankFilledSpace => World.BankUsedSlots;
    public int BankFreeSpace => Math.Max(0, BankSpace - BankFilledSpace);
    public TimeSpan Time => TimeSpan.FromMilliseconds(Ctx.Clock.NowMs);
    public TimeSpan SessionTime => Time;

    public void RecordItemPickup(int quantity) { }
    public void UpdateGameplaySnapshot(int experience, int requiredExperience, int level, int gold, int classId, int classPoints, int classPointsToRank, int classRank, bool connected) { }
    public void Reset() { }
    public void GetSpace() { }
}

/// <summary>
/// Bot.Self / Bot.Target (Skua's ScriptSelfAuras / ScriptTargetAuras) over the simulator's auras (B3): the player's own
/// auras, or the current target's. Only auras a class mechanics spec applies exist. Names compare case-insensitively
/// like Skua's; <c>GetAuraStacks</c> is the snapshot's stack count (0 when absent), as in Skua.Core.
/// </summary>
public sealed class AurasApi : ApiBase
{
    private readonly bool _self;

    public AurasApi(SimContext ctx, bool self) : base(ctx) => _self = self;

    private IReadOnlyList<SkuaSim.Core.World.AuraInstance> Active()
    {
        lock (World.Sync)
        {
            var now = Ctx.Clock.NowMs;
            return _self ? World.SelfAuras.Active(now) : World.Target?.Auras.SeenBy(Ctx.Account, now) ?? [];
        }
    }

    private Aura ToAura(SkuaSim.Core.World.AuraInstance a) => new()
    {
        Name = a.Name,
        Value = a.Stacks,
        Duration = a.ExpiresMs is { } end ? (int)Math.Max(0, (end - a.AppliedMs) / 1000) : 0,
        UnixTimeStamp = new DateTimeOffset(DateTime.SpecifyKind(Ctx.Clock.Epoch.AddMilliseconds(a.AppliedMs), DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
        Passive = a.Permanent,
        IsNew = false
    };

    private AuraSnapshot ToSnapshot(SkuaSim.Core.World.AuraInstance a) => new()
    {
        Name = a.Name,
        Stacks = a.Stacks,
        Duration = a.ExpiresMs is { } end ? (end - a.AppliedMs) / 1000.0 : 0,
        RemainingTime = a.ExpiresMs is { } e ? Math.Max(0, (e - Ctx.Clock.NowMs) / 1000.0) : 0,
        Persistent = a.Permanent || a.Persist
    };

    public List<Aura> Auras => Active().Select(ToAura).ToList();
    public List<AuraSnapshot> Snapshots => Active().Select(ToSnapshot).ToList();

    private SkuaSim.Core.World.AuraInstance? Find(string auraName) =>
        Active().FirstOrDefault(a => a.Name.Equals(auraName?.Trim(), StringComparison.OrdinalIgnoreCase));

    public AuraSnapshot? GetAuraSnapshot(string auraName) => Find(auraName) is { } a ? ToSnapshot(a) : null;
    public int GetAuraStacks(string auraName) => Find(auraName)?.Stacks ?? 0;
    public bool HasActiveAura(string auraName) => Find(auraName) != null;
    public Aura? GetAura(string auraName) => Find(auraName) is { } a ? ToAura(a) : null;
    /// <summary>The aura's <c>val</c>; the simulator holds only stacks, so it returns them (reported).</summary>
    public float GetAuraValue(string auraName)
    {
        if (Find(auraName) is not { } a)
            return 0f;
        Ctx.Trace.Synthesize("aura-value", "Bot.Self/Target.GetAuraValue: the simulator keeps no aura 'val', so it returns the aura's stacks.");
        return a.Stacks;
    }
    public bool HasAnyActiveAura(string[] auraNames) => auraNames.Any(HasActiveAura);
    public bool TryGetAura(string auraName, out Aura? aura) { aura = GetAura(auraName); return aura != null; }
    public string? GetPlayerAura(string playerName) => null;
    public string GetMonsterAura(string monsterName)
    {
        lock (World.Sync)
            return JsonConvert.SerializeObject(World.FindMonster(monsterName, currentCellOnly: false)?.Auras.SeenBy(Ctx.Account, Ctx.Clock.NowMs).Select(ToAura).ToList() ?? []);
    }
    public string GetMonsterAura(int monID)
    {
        lock (World.Sync)
            return JsonConvert.SerializeObject(World.FindMonster(null, monID, currentCellOnly: false)?.Auras.SeenBy(Ctx.Account, Ctx.Clock.NowMs).Select(ToAura).ToList() ?? []);
    }
}

public sealed class UltraBossHelperApi : ApiBase
{
    public UltraBossHelperApi(SimContext ctx) : base(ctx) { }

    public bool IsCounterAttackEnabled { get; private set; }
    public bool IsCounterAttackActive => false;
    public void EnableCounterAttack() => IsCounterAttackEnabled = true;
    public void DisableCounterAttack() => IsCounterAttackEnabled = false;
    public void SetAttacksStopped(bool shouldStop) { }
    public (bool, bool, bool) AnalyzeChargeMechanics(IScriptSelfAuras auras, string positiveChargeName, string negativeChargeName, string reversedSuffix) => (false, false, false);
    public bool CheckAuraThreshold(IScriptSelfAuras auras, string auraName, int threshold, string comparison) => false;
    public List<Aura> GetAurasMatchingPattern(List<Aura> auras, string namePattern) => new();
    public bool ShouldUseSkill(IScriptSelfAuras selfAuras, Dictionary<string, Func<float, bool>> conditions) => true;
    public bool ShouldUseSkill(IScriptTargetAuras targetAuras, Dictionary<string, Func<float, bool>> conditions) => true;
}

public sealed class LiteApi : ApiBase, IPropertyDefaults, IProxyAware
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.OrdinalIgnoreCase);

    public LiteApi(SimContext ctx) : base(ctx) { }

    public void Attach(object proxy, ProxyState state) => Ctx.LiteState = state;

    /// <summary>Values set through <see cref="Set"/> (property sets are kept by the proxy).</summary>
    public IReadOnlyDictionary<string, object?> SetValues => _values;

    public bool TryGetDefault(string propertyName, out object? value)
    {
        value = _values.TryGetValue(propertyName, out var v) ? v : false;
        return true;
    }

    public T Get<T>(string optionName) =>
        _values.TryGetValue(optionName, out var v) && v is T typed ? typed : default!;

    public void Set<T>(string optionName, T value) =>
        _values[optionName] = value;
}

public sealed class AccountsApi : ApiBase
{
    private readonly Dictionary<string, HashSet<string>> _tags = new(StringComparer.OrdinalIgnoreCase);

    public AccountsApi(SimContext ctx) : base(ctx) { }

    public List<string> GetTags() => GetTags(World.Username);
    public List<string> GetTags(string username) =>
        _tags.TryGetValue(username ?? World.Username, out var set) ? set.ToList() : new List<string>();
    public bool HasTag(string tag) => HasTag(World.Username, tag);
    public bool HasTag(string username, string tag) =>
        _tags.TryGetValue(username ?? World.Username, out var set) && set.Contains(tag);
    public bool AddTag(string tag) => AddTag(World.Username, tag);
    public bool AddTag(string username, string tag)
    {
        var key = username ?? World.Username;
        if (!_tags.TryGetValue(key, out var set))
            _tags[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return set.Add(tag);
    }
    public bool RemoveTag(string tag) => RemoveTag(World.Username, tag);
    public bool RemoveTag(string username, string tag) =>
        _tags.TryGetValue(username ?? World.Username, out var set) && set.Remove(tag);
    public void AddTags(string[] tags) => AddTags(World.Username, tags);
    public bool AddTags(string username, string[] tags)
    {
        if (tags == null) return false;
        foreach (var t in tags) AddTag(username, t);
        return true;
    }
    public void RemoveTags(string[] tags) => RemoveTags(World.Username, tags);
    public bool RemoveTags(string username, string[] tags)
    {
        if (tags == null) return false;
        foreach (var t in tags) RemoveTag(username, t);
        return true;
    }
    public void SetTags(string[] tags) => SetTags(World.Username, tags);
    public bool SetTags(string username, string[] tags)
    {
        ClearTags(username);
        return AddTags(username, tags);
    }
    public void ClearTags() => ClearTags(World.Username);
    public bool ClearTags(string username) => _tags.Remove(username ?? World.Username);
    public List<ManagedAccount> GetAllAccounts() => new();
}

public sealed class BoostsApi : ApiBase
{
    public BoostsApi(SimContext ctx) : base(ctx) { }

    public bool Enabled { get; set; }
    public bool UsingBoosts => Enabled && (UseExperienceBoost || UseClassBoost || UseGoldBoost || UseReputationBoost);

    public bool UseExperienceBoost { get => World.XpBoostActive; set { lock (World.Sync) World.XpBoostActive = value; } }
    public bool UseClassBoost { get => World.ClassBoostActive; set { lock (World.Sync) World.ClassBoostActive = value; } }
    public bool UseGoldBoost { get => World.GoldBoostActive; set { lock (World.Sync) World.GoldBoostActive = value; } }
    public bool UseReputationBoost { get => World.RepBoostActive; set { lock (World.Sync) World.RepBoostActive = value; } }

    public int ExperienceBoostID { get; set; } = 1;
    public int ClassBoostID { get; set; } = 2;
    public int GoldBoostID { get; set; } = 3;
    public int ReputationBoostID { get; set; } = 4;

    public void SetExperienceBoostID(int id = 1) => ExperienceBoostID = id > 0 ? id : 1;
    public void SetClassBoostID(int id = 2) => ClassBoostID = id > 0 ? id : 2;
    public void SetGoldBoostID(int id = 3) => GoldBoostID = id > 0 ? id : 3;
    public void SetReputationBoostID(int id = 4) => ReputationBoostID = id > 0 ? id : 4;

    public void Start() => Enabled = true;
    public void Stop() => Enabled = false;
    public Task StartAsync() { Enabled = true; return Task.CompletedTask; }
    public Task StopAsync() { Enabled = false; return Task.CompletedTask; }
    public void SetAllBoostsIDs() { }

    /// <summary>Whether a consumable boost of this type is running (scenario <c>boosts</c>, or started by the script).</summary>
    public bool IsBoostActive(BoostType type) => type switch
    {
        BoostType.Experience => World.XpBoostActive,
        BoostType.Class => World.ClassBoostActive,
        BoostType.Gold => World.GoldBoostActive,
        BoostType.Reputation => World.RepBoostActive,
        _ => false
    };
}

/// <summary>
/// Registers a minimal IServiceProvider in CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default
/// so scripts calling Ioc.Default.GetRequiredService&lt;ILogService&gt;() (like CoreBots) succeed.
/// </summary>
public sealed class SimServiceProvider : IServiceProvider
{
    private static readonly object Gate = new();
    private static SimLogService? _logService;

    /// <summary>Puts the simulator's services into Skua's process-wide container, once; the log service finds the run of its caller.</summary>
    public static void Install()
    {
        lock (Gate)
        {
            if (_logService != null)
                return;
            _logService = new SimLogService();
            try
            {
                Ioc.Default.ConfigureServices(new SimServiceProvider());
            }
            catch
            {
                // Ioc.Default may already be configured by something else in the same process.
            }
        }
    }

    private static readonly SimPluginManager Plugins = new();

    public object? GetService(Type serviceType) =>
        serviceType == typeof(ILogService) ? _logService
        : serviceType == typeof(IPluginManager) ? Plugins
        : null;
}

/// <summary>
/// No Skua plugin runs in a simulation: every lookup finds none (UltrasLW's CoreLoneWolf asks for "Function Based Skills"
/// before starting its skill engine; a missing plugin means it is off).
/// </summary>
public sealed class SimPluginManager : IPluginManager
{
    public List<IPluginContainer> Containers { get; } = new();
    public void Initialize() { }
    public Exception Load(string path) => new NotSupportedException("Skua plugins are not loaded in a simulation.");
    public void Unload(ISkuaPlugin plugin) { }
    public void Unload(string path) { }
    public IPluginContainer GetContainer(ISkuaPlugin plugin) => null!;
    public IPluginContainer GetContainer(string name) => null!;
    public IPluginContainer GetContainer<T>() where T : ISkuaPlugin => null!;
}

public sealed class SimLogService : ILogService
{
    private static SimulationTrace? _trace => SkuaSim.Runtime.SimHooks.Current?.Trace;

    public void DebugLog(string message) => _trace?.Log(message);
    public void ScriptLog(string message) => _trace?.Log(message);
    public void FlashLog(string message) { }
    public void ClearLog(LogType logType) { }
    public List<string> GetLogs(LogType logType) =>
        _trace?.ScriptLog.Select(e => $"[{e.Clock}] {e.Text}").ToList() ?? new List<string>();
}
