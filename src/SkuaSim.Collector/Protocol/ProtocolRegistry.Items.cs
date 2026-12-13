namespace SkuaSim.Collector.Protocol;

/// <summary>
/// Items, quests, drops, shops and crafting. Keys come from real samples (packet_schemas.json) unless the note says
/// otherwise. String and outbound packets use "arg0", "arg1"… as path segments, arg0 being the first argument after the
/// room ID.
/// </summary>
public static partial class ProtocolRegistry
{
    private const string ItemsOwner = "Items";

    /// <summary>Keys that describe an item itself (the same for every character).</summary>
    internal static readonly string[] ItemDefinitionKeys =
    {
        "ItemID", "sName", "sDesc", "sType", "sIcon", "sES", "sFile", "sLink", "sMeta", "sElmt", "sReqQuests",
        "iStk", "iLvl", "iDPS", "iRng", "iRty", "iCost", "iQSIndex", "iQSValue",
        "bTemp", "bCoins", "bUpg", "bHouse", "bStaff", "bPTR", "bQuest", "EnhPatternID", "ProcID",
        // Game flags of an item seen in samples; a new one shows up as an unknown field and is then added here.
        "metaValues.autoadd", "metaValues.necromancer", "metaValues.ref", "metaValues.nosell"
    };

    /// <summary>
    /// Per-character state of an owned item. "_aqk" is a client sort key ending in a per-item number (the CharItemID by its
    /// position), "tPurchase"/"iHrs" say when the player got it.
    /// </summary>
    private static readonly string[] OwnedItemStateKeys =
    {
        "CharItemID", "iQtyNow", "bBank", "bWear", "bEquip", "tPurchase", "iHrs", "_aqk", "bExtra1", "bExtra2",
        "iEnh", "EnhID", "EnhLvl", "EnhRty", "EnhDPS", "EnhRng"
    };

    private static readonly string[] ProcKeys = { "nam", "ref", "cd", "damage", "typ", "range", "desc", "tgt", "pct" };

    private static string[] Under(string prefix, params string[] keys) => keys.Select(k => prefix + "." + k).ToArray();

    static partial void RegisterItems()
    {
        const PacketDirection In = PacketDirection.Inbound;
        const PacketDirection Out = PacketDirection.Outbound;
        const DataVerdict Game = DataVerdict.Game;
        const DataVerdict Account = DataVerdict.Account;

        // ---- Quests ----
        Command(In, "ccqr", ItemsOwner, "quest turn-in result; rewardObj is the base reward times the batch size");
        // "msg" and "strMessage" of these answers are free server text, which can name a player: they stay unregistered (type
        // and size only). Their reasons are counted as masked templates (AnonymizeServerMessage).
        Fields(In, "ccqr", Game, "cmd", "QuestID", "bSuccess", "sName", "rewardObj.typ", "rewardObj.intExp",
            "rewardObj.intGold", "rewardObj.intCoins", "rewardObj.iCP", "rewardObj.iRep", "rewardObj.FactionID");

        Command(In, "turnIn", ItemsOwner, "items taken by a turn-in (only the key is sampled; format of sItems not seen yet)");
        Fields(In, "turnIn", Game, "cmd", "sItems");

        Command(In, "acceptQuest", ItemsOwner);
        Fields(In, "acceptQuest", Game, "cmd", "QuestID", "bSuccess");

        Command(In, "updateQuest", ItemsOwner, "story progress of the account", countOnly: true);

        Command(In, "getQuests", ItemsOwner);
        const string quest = "quests.#";
        Fields(In, "getQuests", Game, "cmd");
        Fields(In, "getQuests", Game, Under(quest, "QuestID", "sName", "sDesc", "sEndText", "sField", "sFaction", "FactionID",
            "iLvl", "iSlot", "iValue", "iIndex", "iDaily", "iGold", "iExp", "iRep", "iClass", "iReqCP", "iReqRep", "iWar",
            "bOnce", "bUpg", "bGuild", "bStaff", "turnin.#.ItemID", "turnin.#.iQty",
            "reward.#.ItemID", "reward.#.iQty", "reward.#.iType", "reward.#.iRate", "metaValues.autoadd"));
        Fields(In, "getQuests", Game, Under(quest + ".oItems.#", ItemDefinitionKeys));
        // 0 in all 20 sampled items, whatever amount the quest needs: the slot of the owned amount, not the needed one.
        Fields(In, "getQuests", Account, quest + ".oItems.#.iQty");
        // "oReqd" is read by Skua's Quest model (items needed to accept); no sample yet.
        Fields(In, "getQuests", Game, Under(quest + ".oReqd.#", ItemDefinitionKeys));
        foreach (var group in new[] { "itemsS", "itemsR" })
        {
            Fields(In, "getQuests", Game, Under($"{quest}.oRewards.{group}.#", ItemDefinitionKeys));
            Fields(In, "getQuests", Game, $"{quest}.oRewards.{group}.#.iQty"); // equal to the "reward" row in every sample
        }

        // ---- Drops ----
        foreach (var cmd in new[] { "dropItem", "addItems" })
        {
            Command(In, cmd, ItemsOwner);
            Fields(In, cmd, Game, "cmd", "items.#.iQty");
            Fields(In, cmd, Game, Under("items.#", ItemDefinitionKeys));
            Fields(In, cmd, Account, Under("items.#", OwnedItemStateKeys));
        }
        Fields(In, "dropItem", Game, "items.#.dQty", "items.#.dID");

        Command(In, "getDrop", ItemsOwner, "answer to a pickup: never an offer, so never a drop or a reward");
        Fields(In, "getDrop", Game, "cmd", "ItemID", "bSuccess", "iQty", "showDrop");
        Fields(In, "getDrop", Account, OwnedItemStateKeys);
        Fields(In, "getDrop", Account, "EnhPatternID"); // like EnhID and EnhLvl: the enhancement on the character's own copy

        Command(In, "monsterDrops", ItemsOwner);
        Fields(In, "monsterDrops", Game, "cmd", "MonMapID", "items.#.iQty", "items.#.bVaryQty", "items.#.bEventDrop",
            "items.#.bQuestGated", "items.#.questGated.#", "items.#.questObjective.#");
        Fields(In, "monsterDrops", Game, Under("items.#", ItemDefinitionKeys));

        Command(In, "addGoldExp", ItemsOwner);
        Fields(In, "addGoldExp", Game, "cmd", "typ", "id", "intExp", "bonusExp", "intGold", "bonusGold", "iRep", "bonusRep",
            "iCP", "bonusCP", "FactionID");

        // ---- Shops and inventory ----
        Command(In, "loadShop", ItemsOwner, "no sample yet: keys read by Skua's ShopInfo/ShopItem models");
        Fields(In, "loadShop", Game, "cmd", "shopinfo.ShopID", "shopinfo.sName", "shopinfo.strName", "shopinfo.items.#.iQty",
            "shopinfo.items.#.ShopItemID", "shopinfo.items.#.sFaction", "shopinfo.items.#.iReqRep",
            "shopinfo.items.#.TokID", "shopinfo.items.#.TokQty", "shopinfo.items.#.TokName",
            "shopinfo.items.#.turnin.#.ItemID", "shopinfo.items.#.turnin.#.iQty", "shopinfo.items.#.turnin.#.sName");
        Fields(In, "loadShop", Game, Under("shopinfo.items.#", ItemDefinitionKeys));
        Fields(In, "loadShop", Account, Under("shopinfo.items.#", "CharItemID", "iQtyNow", "bBank"));

        Command(In, "buyItem", ItemsOwner);
        Fields(In, "buyItem", Game, "cmd", "ItemID", "iQty", "bitSuccess");
        Fields(In, "buyItem", Account, OwnedItemStateKeys);

        Command(In, "sellItem", ItemsOwner);
        Fields(In, "sellItem", Game, "cmd", "intAmount", "bCoins", "iQty");
        Fields(In, "sellItem", Account, OwnedItemStateKeys);

        Command(In, "removeItem", ItemsOwner, "identifies the item only by CharItemID (personal)", countOnly: true);
        Command(In, "balance", ItemsOwner, "the account's gold, coins and XP", countOnly: true);

        Command(In, "loadInventoryBig", ItemsOwner, "item definitions and weapon procs only");
        Fields(In, "loadInventoryBig", Game, "cmd");
        Fields(In, "loadInventoryBig", Game, Under("items.#", ItemDefinitionKeys));
        Fields(In, "loadInventoryBig", Game, Under("procs.#", ProcKeys));
        Fields(In, "loadInventoryBig", Account, "hitems", "items#count", "bankCount", "factions", "factions#count", "items.#.iQty");
        Fields(In, "loadInventoryBig", Account, Under("items.#", OwnedItemStateKeys));

        Command(In, "enhanceItemShop", ItemsOwner);
        Fields(In, "enhanceItemShop", Game, "cmd", "bSuccess", "EnhID", "EnhPID", "EnhName", "EnhLvl", "EnhDPS", "EnhRng",
            "EnhRty", "ProcID", "iCost", "ItemIDs.#");
        Fields(In, "enhanceItemShop", Game, Under("procs.#", ProcKeys));

        // ---- Wheel and alchemy (value-free samples only so far) ----
        Command(In, "Wheel", ItemsOwner);
        Fields(In, "Wheel", Game, "cmd", "dropQty");
        Fields(In, "Wheel", Game, Under("Item", ItemDefinitionKeys));
        Fields(In, "Wheel", Game, Under("dropItems.#", ItemDefinitionKeys));
        Fields(In, "Wheel", Account, "CharItemID", "charItem1", "charItem2", "iQty1", "iQty2");
        Command(In, "str:wheel", ItemsOwner, "never sampled; may announce a player by name", countOnly: true);

        Command(In, "alchStart", ItemsOwner);
        Fields(In, "alchStart", Game, "cmd", "ok");
        Command(In, "alchDone", ItemsOwner, "no sample with values yet");
        Fields(In, "alchDone", Game, "cmd", "ok", "stat", "derp", "derpNew", "q");
        Fields(In, "alchDone", Account, "rep"); // either the reputation gained or the account's total: not told apart yet

        // ---- Requests of the client (formats from Skua's scripts; arg0 = first argument after the room) ----
        Command(Out, "tryQuestComplete", ItemsOwner, "quest, chosen item (-1 none), special, batch size, wvz");
        Fields(Out, "tryQuestComplete", Game, "arg0", "arg1", "arg2", "arg3", "arg4");
        Command(Out, "acceptQuest", ItemsOwner);
        Fields(Out, "acceptQuest", Game, "arg0");
        Command(Out, "getDrop", ItemsOwner);
        Fields(Out, "getDrop", Game, "arg0");
        Command(Out, "getMapItem", ItemsOwner);
        Fields(Out, "getMapItem", Game, "arg0");
        Command(Out, "sellItem", ItemsOwner, "item, quantity, CharItemID");
        Fields(Out, "sellItem", Game, "arg0", "arg1");
        Fields(Out, "sellItem", Account, "arg2");
        Command(Out, "buyItem", ItemsOwner, "argument order not sampled yet: shape only");
        Command(Out, "serverUseItem", ItemsOwner, "argument order not sampled yet: shape only");
    }
}
