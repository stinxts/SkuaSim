namespace SkuaSim.Collector.Protocol;

/// <summary>
/// Combat, characters and the world. Field names come from the anonymized samples of packet_schemas.json (2026-12-12); a
/// command or field known only from the client code (docs/research/2026-12-11/r1_moonlord.md, r2_moonlord.md) says so.
/// Values that can hold a player's name, entity ID or free text are left without a Game rule even when the engine reads
/// them in RAM: <c>msg</c>/<c>msgOn</c> are stored only after masking, <c>tInf</c>/<c>cInf</c> only as "player"/"monster".
/// </summary>
public static partial class ProtocolRegistry
{
    private const string CombatOwner = "combat";

    private static readonly string[] StatNames = { "STR", "INT", "END", "DEX", "WIS", "LCK" };

    /// <summary>The "$" totals of <c>stu.sta</c> besides the primaries, as sampled.</summary>
    private static readonly string[] StatTotals =
    {
        "$ap", "$sp", "$tha", "$thi", "$tcr", "$scm", "$tdo", "$cai", "$cao", "$cpi", "$cpo", "$cmi", "$cmo", "$cdi", "$cdo",
        "$chi", "$cho", "$cmc", "$dsh", "$shb", "$smb"
    };

    private static readonly string[] AuraFields =
    {
        "nam", "dur", "val", "stk", "stacks", "icon", "cat", "catTinted", "passive", "isNew", "casterType", "t", "s", "ts",
        "spellOn", "animOn", "e.#.sta", "e.#.typ", "e.#.val", "e.#.id"
    };

    private static readonly string[] ActionResultFields = { "type", "typ", "hp", "mp", "ct", "actRef" };

    private static readonly string[] ActiveSkillFields =
    {
        "id", "nam", "desc", "icon", "ref", "typ", "tgt", "tgtMin", "tgtMax", "cd", "mp", "range", "fx", "anim", "strl", "dsrc",
        "damage", "auto", "actID", "isOK", "lock", "ts", "sArg1", "sArg2", "forceResult", "randomAura", "randomLength", "Apply",
        "hasPassives", "xDmg", "DmgFct", "auraCheck", "addCrit", "toggleAoe", "toggleAoeLimit", "pet", "auraName", "funcRace",
        "auraID", "pRule"
    };

    static partial void RegisterCombat()
    {
        void In(string command, string note, params string[] game)
        {
            Command(PacketDirection.Inbound, command, CombatOwner, note);
            Fields(PacketDirection.Inbound, command, DataVerdict.Game, game);
        }
        void Personal(string command, params string[] paths) => Fields(PacketDirection.Inbound, command, DataVerdict.Account, paths);
        static string[] Under(string prefix, IEnumerable<string> names) => names.Select(n => prefix + "." + n).ToArray();

        // ---- combat ----
        In("ct", "Combat tick: results, auras, animations, player and monster state.",
            "cmd", "anims.#.animStr", "anims.#.fx", "anims.#.strFrame", "anims.#.strl",
            "a.#.cmd", "sarsa.#.iRes", "sarsa.#.actID", "sara.#.iRes",
            "p.*.intHP", "p.*.intMP", "p.*.intSP", "p.*.intState", "p.*.dLeaf",
            "m.#.intHP", "m.#.intMP", "m.#.intState");
        Fields(PacketDirection.Inbound, "ct", DataVerdict.Game, Under("a.#.auras.#", AuraFields));
        Fields(PacketDirection.Inbound, "ct", DataVerdict.Game, Under("a.#.aura", AuraFields));
        Fields(PacketDirection.Inbound, "ct", DataVerdict.Game, Under("sarsa.#.a.#", ActionResultFields));
        Fields(PacketDirection.Inbound, "ct", DataVerdict.Game, Under("sara.#.actionResult", ActionResultFields));
        // Player names; only their number is read.
        Personal("ct", "m.#.targets", "a.#.auras.#.casterId", "a.#.aura.casterId");

        In("cb", "Combat state broadcast (one skeleton sample: p and m with intState).", "cmd", "p.*.intState", "m.#.intState");
        In("sar", "One action result outside ct (skeleton sample only).", "cmd", "iRes");
        Fields(PacketDirection.Inbound, "sar", DataVerdict.Game, Under("actionResult", ActionResultFields));
        In("sars", "Skill results outside ct (skeleton sample with an empty list only).", "cmd", "iRes", "actID");
        Fields(PacketDirection.Inbound, "sars", DataVerdict.Game, Under("a.#", ActionResultFields));

        // ---- auras ----
        foreach (var command in new[] { "aura+", "aura++", "aura+p", "aura-", "aura=" })
        {
            In(command, command == "aura+p" ? "Passive auras with their numeric effects e[] (skeleton samples)." : "Aura change outside ct.", "cmd");
            Fields(PacketDirection.Inbound, command, DataVerdict.Game, Under("auras.#", AuraFields));
            Fields(PacketDirection.Inbound, command, DataVerdict.Game, Under("aura", AuraFields));
            Personal(command, "auras.#.casterId", "aura.casterId");
        }
        In("aura*", "Only tInf was ever seen (skeleton sample).", "cmd");
        In("clearAuras", "The own auras are reset; carries only cmd.", "cmd");
        In("auSnap", "Auras of another player entering view; aggregate only, never the player.", "cmd");
        Personal("auSnap", "unm");

        // ---- own character ----
        In("sAct", "Skill bar of the own class.", "cmd", "sClass");
        Fields(PacketDirection.Inbound, "sAct", DataVerdict.Game, Under("actions.active.#", ActiveSkillFields));
        Fields(PacketDirection.Inbound, "sAct", DataVerdict.Game, Under("actions.passive.#", ActiveSkillFields));
        In("seia", "Action of the consumable put in the potion slot (Game.as:4309-4361).", "cmd", "iRes");
        Fields(PacketDirection.Inbound, "seia", DataVerdict.Game, Under("o", ActiveSkillFields));
        In("stu", "Own stats; the server sends only what changed.", "cmd", "wDPS");
        Fields(PacketDirection.Inbound, "stu", DataVerdict.Game, Under("sta", StatTotals));
        Fields(PacketDirection.Inbound, "stu", DataVerdict.Game, Under("sta", StatNames.SelectMany(s => new[] { "$" + s, "_" + s })));
        foreach (var slot in new[] { "Weapon", "ar", "he", "ba" })
            Fields(PacketDirection.Inbound, "stu", DataVerdict.Game, Under("tempSta." + slot, StatNames.Concat(StatTotals)));
        Personal("stu", "uid");
        In("updateClass", "Class of a player: name, category and texts.", "cmd", "sClassName", "strClassName", "sClassCat", "sDesc", "aMRM.#");
        Personal("updateClass", "uid", "iCP"); // iCP: the character's class points, read in RAM for the rank only
        In("equipItem", "", "cmd", "strES", "sES", "sType", "sFile", "sLink", "sMeta", "ItemID", "sName", "EnhPatternID", "iLvl", "ProcID");
        Personal("equipItem", "uid");
        In("unequipItem", "", "cmd", "strES", "ItemID", "bUnload");
        Personal("unequipItem", "uid");
        In("levelUp", "XP table: level and XP to the next one.", "cmd", "intLevel", "intExpToLevel");
        Personal("levelUp", "xp");
        In("uotls", "State of a player; only the own one is read.", "cmd", "o.intHP", "o.intHPMax", "o.intMP", "o.intMPMax", "o.intSP",
            "o.intSPMax", "o.intState", "o.intLevel", "o.strFrame", "o.strPad", "o.entType");
        Personal("uotls", "unm", "o.strUsername", "o.uoName", "o.ID", "o.entID", "o.afk", "o.tx", "o.ty", "o.showCloak", "o.showHelm");
        In("str:uotls", "arg0 is the player's name; the second argument was never sampled.");
        Personal("str:uotls", "arg0");
        In("playerDeath", "did/kid/monPad can be entity IDs: only their relation (own character, monster of the room, other) is kept.",
            "cmd", "entType");
        Personal("playerDeath", "userID");
        In("str:resTimed", "The character is back after its death; sampled with no argument.");

        // ---- monsters and maps ----
        In("mtls", "State of a monster.", "cmd", "id", "o.intHP", "o.intMP", "o.intState", "o.intSG", "o.intAct");
        In("str:respawnMon", "A monster is back.", "arg0");
        // Game.as:1539-1583: slot MonMapID becomes another monster of its cluster, dead, with its HP and level.
        In("str:spcs", "Monster swap in a map slot (client code; never sampled).", "arg0", "arg1", "arg2", "arg3", "arg4", "arg5");
        In("str:mtcid", "The server moves the character to a cell by number.", "arg0", "arg1");
        In("str:dungeonCompleted", "End of a dungeon; arguments never sampled.");
        In("moveToArea", "Room joined: map, monsters, requirements.",
            "cmd", "areaName", "strMapName", "strMapFileName", "intType", "sExtra", "pvpTeam", "event.zoneSet",
            "monmap.#.MonID", "monmap.#.MonMapID", "monmap.#.strFrame", "monmap.#.intRSS", "monmap.#.bRed",
            "monBranch.#.MonID", "monBranch.#.MonMapID", "monBranch.#.intHP", "monBranch.#.intHPMax", "monBranch.#.intMP",
            "monBranch.#.intMPMax", "monBranch.#.intState", "monBranch.#.iLvl", "monBranch.#.wDPS", "monBranch.#.bRed", "monBranch.#.react.#",
            "mondef.#.MonID", "mondef.#.strMonName", "mondef.#.strMonFileName", "mondef.#.strLinkage", "mondef.#.strBehave",
            "mondef.#.sRace", "mondef.#.intLevel", "pvpScore.#.k", "pvpScore.#.m", "pvpScore.#.r", "pvpScore.#.v",
            "PVPFactions.#.id", "PVPFactions.#.sName");
        Personal("moveToArea", "uoBranch", "uoBranchs", "players", "houseData");
        In("event", "Map event; zoneSet is the only argument seen.", "cmd", "args.zoneSet");
        In("loadWarVars", "War counters of the map.", "cmd", "intWar1", "intWar2", "intWar3", "intWar4", "intWar5", "intWarTotal");
        In("castWait", "Fishing minigame wait (Game.as:4952).", "cmd", "wait", "derp");
        In("setAchievement", "Which progress field changed; its value is the account's.", "cmd", "field", "index");
        Personal("setAchievement", "value");

        // ---- boosts ----
        foreach (var boost in new[] { "xpboost", "gboost", "repboost", "cpboost" })
        {
            In(boost, "Timed boost of the own rewards: context of the bonus* reward fields.", "cmd", "op", "bShowShop");
            Personal(boost, "iSecsLeft");
        }

        // ---- PvP ----
        In("PVPE", "Match event; val is stored only when it names a monster or a known role.", "cmd", "team", "typ");
        Personal("PVPE", "unm");
        In("PVPS", "Team scores.", "cmd", "pvpScore.#.k", "pvpScore.#.m", "pvpScore.#.r", "pvpScore.#.v");
        In("PVPA", "Carries only cmd (skeleton sample).", "cmd");
    }
}
