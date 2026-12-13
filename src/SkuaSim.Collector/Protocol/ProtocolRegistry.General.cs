namespace SkuaSim.Collector.Protocol;

/// <summary>
/// Everything that is neither combat nor the item/quest economy: dialogs, looks, social commands, system messages, the
/// SmartFox layer and what the client sends. Fields come from a real sample, from the client's response handler
/// (Game4000r9.swf, the closure of Game.&lt;init&gt;) or from CoreBots; the note says which when it is not a sample. An account
/// command is count-only: its name is counted and its payload never looked at.
/// </summary>
public static partial class ProtocolRegistry
{
    private const string GeneralOwner = "general";

    /// <summary>Equipment slots of <c>data.eqp</c> (the <c>sES</c>/<c>strES</c> values of item packets).</summary>
    private static readonly string[] EquipSlots = { "Weapon", "ar", "co", "he", "ba", "pe", "am", "mi" };

    static partial void RegisterGeneral()
    {
        void In(string command, string note, params string[] game) => Open(PacketDirection.Inbound, command, note, game);
        void Account(string command, params string[] paths) => Fields(PacketDirection.Inbound, command, DataVerdict.Account, paths);
        void CountOnly(PacketDirection direction, string note, params string[] commands)
        {
            foreach (var command in commands)
                Command(direction, command, GeneralOwner, note, countOnly: true);
        }
        static void Open(PacketDirection direction, string command, string note, string[] game)
        {
            Command(direction, command, GeneralOwner, note);
            Fields(direction, command, DataVerdict.Game, game);
        }
        static string[] Items(string prefix) => ItemDefinitionKeys.Select(f => prefix + "." + f).ToArray();

        RegisterInboundWorld(In, Account, Items);

        // ---- people: never read ----
        CountOnly(PacketDirection.Inbound, "Other people or the character's social state.",
            "addFriend", "deleteFriend", "requestFriend", "updateFriend", "friends", "loadFriendsList",
            "gi", "ga", "gc", "gd", "gr", "gMOTD", "guildDelete", "updateGuild", "guildhall", "guildinv",
            "pa", "pc", "pd", "pi", "pp", "pr", "ps", "di", "DuelEX", "PVPI", "who", "al", "isModerator",
            "str:chatm", "str:whisper", "str:em", "str:cc", "str:emotea", "str:exitArea", "str:moderator", "str:mute", "str:unmute",
            "str:gMOTD", "str:gRename", "str:buyGSlots", "str:fbRes", "str:mvna", "str:mvnb");
        CountOnly(PacketDirection.Inbound, "Account, bank contents, house, looks or preferences.",
            "loadBank", "loadHouseInventory", "house", "interior", "bankSwapInv", "loadPrefs", "savePrefs", "addLoadout", "removeLoadout",
            "wearLoadout", "genderSwap", "changeColor", "changeArmorColor", "getAdData", "getAdReward", "getinfo",
            "str:loginResponse", "str:loginIterator", "str:loginMulti", "str:iterator");
        CountOnly(PacketDirection.Inbound, "Connection ping; carries no data.", "str:hi");
        CountOnly(PacketDirection.Inbound, "The client ignores it.", "getQuest", "dailylogin", "str:");

        RegisterSystemMessages(CountOnly);
        RegisterOutbound(CountOnly);
    }

    private static void RegisterInboundWorld(Action<string, string, string[]> open, Action<string, string[]> account, Func<string, string[]> items)
    {
        void In(string command, string note, params string[] game) => open(command, note, game);

        // ---- texts ----
        In("umsg", "Update line on screen (client: addUpdate(s)). Stored as a masked template.");
        In("str:server", "Server line. Stored as a masked template.");
        In("str:warning", "Warning. Stored as a masked template.");
        In("str:notify", "Server line and pop-up (client: parts[2]). Stored as a masked template.");
        In("str:popup", "arg0 is the kind of box, arg1 the text (client); never seen.");
        In("str:serverf", "Filtered server line (client); never seen.");
        In("str:multiLoginWarning", "");
        In("str:logoutWarning", "arg0 is the text, arg1 the lockout in seconds (client).", "arg1");

        // ---- map scripts without a sample: the client hands them to the map file ----
        In("str:gsupdate", "Kill count for the map (client: map.killCount(parts[2])).", "arg0");
        In("str:dungeonMTC", "Dungeon cell move: arg0 ok, arg1 \"cell,pad\" (client); never seen.", "arg0", "arg1");
        In("str:gtc", "Cell move (client); never seen.", "arg0", "arg1");
        In("str:elmSwitch", "Map element switch (client); never seen.", "arg0");
        In("str:frostupdate", "Map war update (client); never seen.");
        In("str:Dragon Buff", "Map event without data (client); never seen.");
        In("str:trap door", "Map event without data (client); never seen.");
        In("str:mtls", "String form of mtls (client); never seen.");
        In("initMonData", "Monsters of the map again (client: mon.<n>.MonID/MonMapID); never seen.", "mon.#.MonID", "mon.#.MonMapID");
        In("reloadmap", "Another map file (client); never seen.", "sName", "sFileName");
        In("siau", "Interactive object state of a cell (client); never seen.");
        In("ia", "Interactive object used; unm/str name a player (client); never seen.", "iaPathMC", "oName", "oFrame", "typ");
        account("ia", new[] { "unm", "str" });
        In("callfct", "Map function call (client); never seen.", "fctNam");
        In("clockTick", "Map clock (client); never seen.");
        In("warvalues", "War values (client: wars); never seen.");
        In("modinfo", "Map modifier shown (client); never seen.");
        In("modinc", "Map modifier change (client); never seen.", "bSuccess", "mID");
        In("anim", "Animation (client); never seen.");
        In("aura--", "Aura change (client); never seen.");
        In("showAuraResult", "Aura effect on screen (client); never seen.");
        In("gettimes", "Boss times; s can name a player (client); never seen.");
        foreach (var minigame in new[] { "CatchResult", "alchOnStart", "alchComplete", "spellOnStart", "spellComplete", "spellWaitTimer", "afkGameResponse" })
            In(minigame, "Minigame of a map (client); never seen.");

        // ---- PvP without a sample ----
        In("PVPC", "End of a match (client: pvpScore, team); never seen.", "team", "pvpScore.#.k", "pvpScore.#.m", "pvpScore.#.r", "pvpScore.#.v");
        In("PVPQ", "Queue state (client); never seen.");
        In("pvpbreakdown", "Ignored by the client; never seen.");

        // ---- dialogs and quests without a sample ----
        In("getapop", "NPC dialog (client: apopData.apopID, arrScenes.#.qID/arrQuests); needs an NPC with a dialog.",
            "bQuests", "apopData.apopID", "apopData.arrScenes.#.qID", "apopData.arrScenes.#.arrQuests");
        In("getQuests2", "Quests of an NPC dialog, same form as getQuests (client); never seen.");
        In("loadQuestStringData", "Text progress of quests (client); never seen.");
        In("showQuestLink", "Quest link in chat (client); never seen.");
        In("getScrolls", "(client: scrolls); never seen.");
        In("turninscroll", "(client: IDs); never seen.", "IDs");

        // ---- items without a sample ----
        In("enhanceItemLocal", "Enhancement applied (client); never seen.", "ItemID", "EnhID", "EnhPID", "EnhLvl", "EnhDPS", "EnhRng", "EnhRty", "ProcID", "EnhName");
        In("loadEnhShop", "Enhancement shop (client: shopinfo); never seen.", items("shopinfo.items.#").Append("shopinfo.ShopID").ToArray());
        foreach (var gift in new[] { "forceAddItem", "powerGem", "referralReward" })
            In(gift, "Items given outside a drop (client: items); never seen.", items("items.#"));
        In("initInventory", "Own inventory after a character reload (client: items); never seen.", items("items.#"));
        In("addFaction", "Faction of a reputation gain; the rank and points are the character's.", "cmd", "faction.FactionID", "faction.sName");
        account("addFaction", new[] { "faction.CharFactionID", "faction.iRank", "faction.iRep", "faction.iRepToRank", "faction.iSpillRep", "faction.bitSuccess" });
        In("loadFactions", "Faction list (client: factions); never seen.", "factions.#.FactionID", "factions.#.sName");
        account("loadFactions", new[] { "factions.#.CharFactionID", "factions.#.iRank", "factions.#.iRep", "factions.#.iRepToRank", "factions.#.iSpillRep" });

        // ---- looks: the item is game data, who wears it is not ----
        In("loadHairShop", "Hair shop.", "HairShopID", "hair.#.HairID", "hair.#.sName", "hair.#.sFile", "hair.#.sGen");
        foreach (var command in new[] { "wearItem", "unwearItem" })
        {
            In(command, "Item catalog only, whoever wears it.", "ItemID", "sType", "sES", "sFile", "sLink", "success", "msg");
            account(command, new[] { "uid" });
        }
        foreach (var (command, root) in new[] { ("initUserData", "data"), ("initUserDatas", "a.#.data") })
        {
            In(command, "Characters of the room: only the items they wear, for the item catalog; no owner, room or count (client: data.eqp).",
                EquipSlots.SelectMany(slot => new[] { "ItemID", "sType", "sFile", "sLink", "sMeta" }.Select(f => $"{root}.eqp.{slot}.{f}")).ToArray());
            account(command, new[] { "strUsername", "strUserName", "UserID", "CharID", "ID", "uid", "guild", "guildRank", "strQuests", "sHouseInfo", "strHomeTown", "eqp.ho", "eqp.hi" }
                .Select(f => root + "." + f).Append(root == "data" ? "uid" : "a.#.uid").ToArray());
        }

        // ---- bank answers and slot purchases (200 coins a slot is a constant of the client, not a field) ----
        In("bankFromInv", "Answer only (client: bSuccess, msg); what is in the bank is the account's.", "bSuccess", "msg");
        account("bankFromInv", new[] { "ItemID", "CharItemID" });
        In("bankToInv", "Answer only.", "bSuccess", "msg");
        account("bankToInv", new[] { "ItemID", "CharItemID" });
        foreach (var slots in new[] { "buyBagSlots", "buyBankSlots", "buyHouseSlots", "buyLoadoutSlots" })
            In(slots, "Slots bought (client: bitSuccess, iSlots); never seen.", "bitSuccess", "iSlots");

        // ---- NPC friendship (user decision 2026-12-12: an NPC is not a friend of the account) ----
        In("friendshipStats", "NPC friendships; names from CoreDailies.cs FriendshipInfo.", "friendships.#.strName", "friendships.#.strLocation");
        account("friendshipStats", new[] { "friendships.#.iHearts", "friendships.#.bTalk", "friendships.#.iGifts" });
        foreach (var command in new[] { "friendshipInfo", "friendshipTalk", "friendshipChoice", "friendshipGift" })
            In(command, "NPC friendship step; fields never sampled.");

        // ---- system mail (same decision): attachments only, never text, id or sender ----
        foreach (var (command, mail) in new[] { ("mailList", "mails.#"), ("mailNew", "mail") })
        {
            In(command, "Letters of the AQW Team (client class MailHub): attachments only.",
                items("items.#").Concat(new[] { "t", "q", "iid" }.Select(f => $"{mail}.att.#.{f}")).ToArray());
            account(command, new[] { "id", "subj", "body", "from", "read" }.Select(f => $"{mail}.{f}").Append("next").Append("before").ToArray());
        }
        In("mailClaim", "Answer of a claim (client: ok, busy, msg).", "ok", "busy");
        account("mailClaim", new[] { "id", "claimed" });
        CountLetter();

        static void CountLetter() =>
            Command(PacketDirection.Inbound, "mailBody", GeneralOwner, "Text of a letter; never read.", countOnly: true);
    }

    private static void RegisterSystemMessages(Action<PacketDirection, string, string[]> countOnly)
    {
        // The room-cap samples (PacketCollectorEngine.SysXml): numbers of a room, never its users.
        foreach (var action in new[] { "rmList", "roomAdd", "roomDel", "joinOK", "joinKO", "uCount", "userGone", "uER", "createRmKO" })
        {
            Command(PacketDirection.System, action, GeneralOwner, "SmartFox room message: counts and caps only.");
            Fields(PacketDirection.System, action, DataVerdict.Game, "action", "users", "elements", "rooms.#.name", "rooms.#.vars",
                "rooms.#.maxu", "rooms.#.maxs", "rooms.#.ucnt", "rooms.#.scnt", "rooms.#.priv", "rooms.#.temp", "rooms.#.game", "rooms.#.lmb");
        }
        // SysHandler.<init> of the client's SmartFox library.
        countOnly(PacketDirection.System, "SmartFox session, messages, variables or buddies.", new[]
        {
            "apiOK", "apiKO", "logOK", "logKO", "logout", "pubMsg", "prvMsg", "dmnMsg", "modMsg", "dataObj", "rVarsUpdate", "rndK",
            "roundTripRes", "uVarsUpdate", "bList", "bUpd", "bAdd", "roomB", "leaveRoom", "swSpec", "bPrm", "remB",
            // sent by the client (SmartFoxClient.send); "login" carries the credentials
            "verChk", "login", "getRmList", "autoJoin", "joinRoom", "createRoom", "setRvars", "setUvars", "setBvars", "loadB", "addB",
            "clearB", "setB", "asObj", "asObjG", "roundTrip", "xtReq"
        });
        // Not packets: objects of the client's memory read by the Collector.
        Command(PacketDirection.Inbound, "world.myAvatar.items", GeneralOwner, "Own items in the client's memory.");
        Fields(PacketDirection.Inbound, "world.myAvatar.items", DataVerdict.Game,
            ItemDefinitionKeys.Select(f => "items.#." + f).Append("source").Append("equippedWeaponIndex").ToArray());
        Fields(PacketDirection.Inbound, "world.myAvatar.items", DataVerdict.Account, Under("items.#", OwnedItemStateKeys).Concat(new[] { "items.#._aqn", "items.#.iQty", "items.#.dPurchase", "items.#.CharID" }).ToArray());
        foreach (var probe in ClientMemoryObjects)
            Command(PacketDirection.Inbound, ClientObjectPrefix + probe, GeneralOwner, "Client memory probe: key names and types only, once per session.");
    }

    public const string ClientObjectPrefix = "client:";

    /// <summary>Plain data objects of the client probed for their keys (names from Game4000r9.swf, class World and Game).</summary>
    public static readonly IReadOnlyList<string> ClientMemoryObjects = new[]
    {
        "world.mapEvents", "world.cellMap", "world.mondef", "world.monTree", "world.PVPMaps", "world.PVPFactions", "world.enhPatternTree",
        "world.auraDescs", "world.objExtra", "apopTree"
    };

    private static void RegisterOutbound(Action<PacketDirection, string, string[]> countOnly)
    {
        static void Out(string note, int gameArguments, params string[] commands)
        {
            foreach (var command in commands)
            {
                Command(PacketDirection.Outbound, command, GeneralOwner, note);
                Fields(PacketDirection.Outbound, command, DataVerdict.Game, Enumerable.Range(0, gameArguments).Select(i => "arg" + i).ToArray());
            }
        }

        Out("Asks for game data by ID.", 1, "getApop", "getMonsterDrops", "loadShop", "reloadShop", "loadEnhShop", "loadHairShop", "geia", "removeTempItem");
        Out("Asks for quests by ID.", 12, "getQuests", "getQuests2");
        Out("Cell moves.", 2, "moveToCell", "mtcid");
        Out("Progress field and value of the own character: only the field.", 1, "updateQuest", "setAchievement");
        Out("Item by ID; the rest can be a character's item record.", 1, "equipItem", "unequipItem", "forceEquipItem", "wearItem", "unwearItem",
            "summonPet", "changeClass", "removeItem", "enhanceItem", "enhanceItemLocal", "enhanceItemShop");
        Out("Skill use: action only, targets can be players.", 1, "gar");
        Out("World state and activities; arguments not classified.", 0, "aggroMon", "castt", "ia", "retrieveMonData", "loadWarVars", "loadFactions",
            "loadQuestStringData", "PVPQr", "restRequest", "resPlayerTimed", "dungeonQueue", "dungeonRejoin", "crafting", "getFish", "FishCast", "powergem");
        Out("NPC friendship; arg0 of friendshipInfo is the NPC.", 1, "friendshipInfo");
        Out("NPC friendship.", 0, "friendshipStats", "friendshipTalk", "friendshipChoice", "friendshipGift");
        Out("Letters of the AQW Team.", 0, "mailList", "mailClaim", "mailBody", "mailRead");
        // "cmd" is the slash-command channel; only map joins are read (see NoteClientCommandLocked).
        countOnly(PacketDirection.Outbound, "Slash command: only its word is counted.", new[]
        {
            "cmd", "cmd:tfer", "cmd:goto", "cmd:guildrefresh", "cmd:ignoreList", "cmd:km", "cmd:logout", "cmd:mute", "cmd:pull", "cmd:uopref", "cmd:who"
        });
        countOnly(PacketDirection.Outbound, "Account, people, bank, house or looks.", new[]
        {
            "message", "whisper", "em", "emotea", "cc", "gp", "guild", "dynamic", "addFriend", "declineFriend", "deleteFriend", "requestFriend",
            "getfriendlist", "loadFriendsList", "duel", "da", "dd", "PVPIr", "bankFromInv", "bankToInv", "bankSwapInv", "loadBank",
            "buyBagSlots", "buyBankSlots", "buyHouseSlots", "buyLoadoutSlots", "house", "housesave", "loadHouseInventory", "retrieveInventory",
            "retrieveUserData", "retrieveUserDatas", "changeColor", "changeArmorColor", "genderSwap", "fbCmd", "isModerator", "getAdData", "getAdReward",
            "rewardReferral", "setHomeTown", "afk", "mv", "hi", "firstJoin", "logout", "loadPrefs", "savePrefs"
        });
    }
}
