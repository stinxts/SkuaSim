# SkuaSim Collector — Guide for Testers

Thanks for helping. The SkuaSim Collector is a Skua/VibeSkua plugin that writes down game facts while you play or bot: maps, monsters, drops, shops, quests and class stats. SkuaSim uses those facts to test bot scripts offline, so they can be checked before they are released. The more maps, monsters and classes testers cover, the more scripts can be tested.

## What it does and does not do

- It only **reads** what your client already receives. It never sends anything to the AQW server, never clicks, moves or plays for you, and does not change your scripts.
- It never collects your account or character name, other players' names, your bank or house, chat, friends, or IP addresses. Since 1.7.0 it reads the items in your inventory as game data (item IDs, names and weapon stats such as the damage range), never the per-character item IDs or how many of an item you own; since 1.7.1 it reads them from the game client itself (like Skua's own inventory list) at login and when you equip a new weapon. A few trimmed inventory samples (the first 3 items plus the equipped weapon) go into `packet_schemas.json` so the format can be checked.
- What it writes is game data, for example "Frost Spirit, level 255, respawns in about 2.4 s, dropped Item X in 12 of 400 kills", plus counts of your class's hits, crits and dodges grouped by level band and enhancements. Since 1.8.0 it also records how your class's mana changes (what a skill costs, what an auto attack, a hit taken or waiting gives back), because mana regeneration differs per class.

## Install

1. **Close Skua/VibeSkua.** The plugin file is locked while the client runs.
2. Copy `SkuaSim.Collector.dll` into the client's plugins folder:
   - VibeSkua: `%APPDATA%\VibeSkua\plugins\`
   - Skua: `%APPDATA%\Skua\plugins\`

   Paste the path into the File Explorer address bar to open it.
3. Start the client. The **SkuaSim Collector** button in the plugins menu shows the status and the collector version, which should be 1.8.1 or newer (1.8.1 also notes, for each mana change after a skill or a hit taken, the damage relative to your max HP, your HP % and your Mana Consumption; 1.8.0 records your class's mana changes and no longer keeps other players' names that a monster's target list carried in `packet_schemas.json`; 1.7.1 reads the weapon stats of your items; 1.7.0 records damage per skill, DoT/HoT ticks and the equipped weapon, and moves the file to schema v6; 1.6.2 never replaces a database file that does not load, e.g. after a PC crash; it keeps a dated copy and tells you). If you run several clients, update all of them at the same time: an older collector refuses to write the file once a newer one has moved it to a newer schema, e.g. v6 by 1.7.0 (it asks you to update), and only 1.5.0 or newer counts a kill that several of your clients saw once.

The collector was built and tested on VibeSkua. It should also work on official Skua, but that has not been fully verified yet. If you use Skua, please report any errors you see.

## Use

Play or run bots normally; the collector saves every 30 seconds. To help most:

- Visit maps and fight monsters that scripts use, especially maps nobody has covered yet.
- Turn in quests, buy and sell in shops, and rank up classes. Every class and level band counts.
- Running several clients at once is fine. Each client merges its data into the same file safely, and when several of them fight in the same room, each kill and its drops are counted once (drops are shared in a group), not once per client.

## Class sample script (optional, very helpful)

The zip also has `SkuaSim_ClassSample.cs`. It fights the **Testing Dummy** in `/classhall` with **every class you own**
for 5 minutes each, so the collector records how each class really fights. Classes that only some players still have
(rare, seasonal, removed) are the most valuable.

1. Copy `SkuaSim_ClassSample.cs` into `%APPDATA%\VibeSkua\Scripts\SkuaSim\` (create the `SkuaSim` folder; on Skua use
   `%APPDATA%\Skua\Scripts\SkuaSim\`). It needs the normal Skua scripts (`CoreBots.cs`) in that `Scripts` folder.
2. Make sure the collector is installed and active, then load and start the script in the client.
3. Leave it running. It takes about 8 minutes per class, plus 2 minutes per extra weapon (see below). You can stop it
   at any time: it saves after every step and continues where it stopped the next time you start it.

After the 5 minutes, each class gets two short extras (both can be turned off in the script options):

- **Mana phase** (about 1.5 minutes): 30 seconds of auto attack only, the skill rotation until the mana is below 60 %,
  then 30 seconds of waiting in the room's entrance, away from the dummy. The collector (1.8.0 or newer) uses it to
  measure how the class gets its mana back.
- **Weapon pass**: the class fights again for 2 minutes with each of up to 5 weapons from your inventory or bank that have a
  different damage range than the one you wear, to measure how weapon ranges spread the damage. Your own weapon is put
  back on afterwards. If the script reports that your items carry no damage range, you can list weapon names in the
  option "Weapons to use" (for example `Iron Spear, Battle Baton`). With "Weapons from the bank" on (default), bank
  weapons are taken out one at a time (up to "Bank weapons to check", 20; needs 2 free inventory slots) to read their
  range; one with a new range is kept for the pass, the others go straight back, and all are banked again at the end.

What it does and does not do:

- It equips each class through CoreBots with the class's normal skill rotation (Skua's AdvancedSkills.json, mode Base).
  It never changes your gear (other than the weapons of the weapon pass, put back afterwards) and never uses potions
  or other consumables.
- Each class fights in a new private room, alone. If someone else joins, it moves to another room.
- Only active fighting time counts: time dead or changing rooms does not.
- Its progress file (`VibeSkua\SkuaSim\class_sample_progress.json`) holds only class names, ranks and times. It never
  contains your character name.
- **Classes it takes out of your bank stay in your inventory.** CoreBots does not put classes back in the bank. With
  many classes in the bank your inventory may fill up; the classes after that are skipped and listed as
  "inventory full". Free some inventory space first if you can.
- Member-only classes are skipped on a free account.

When it finishes (or whenever you like), send your data as described below.

## Send your data

1. Open the **SkuaSim Collector** button and press **Export for Sharing**.
2. A message shows the file it created, `skuasim_share_<date>.zip`, inside the `exports` folder next to the data. **Open Folder** takes you there.
3. Send that `.zip` file to the SkuaSim maintainer.

The `.zip` contains:

- the game data, with every date cut to the day, so it does not show when you played;
- the anonymized packet samples (`packet_schemas.json`);
- a short summary.

It also contains a **random contributor ID** created the first time you export (stored in `contributor_id.txt`). The ID only lets SkuaSim replace your previous file when you send a newer one. Each export holds everything collected so far, so this keeps the same kills from being counted twice. The ID is not taken from your account, your name or your PC.

Send a new export whenever you like. The newest one always replaces the previous one.

## Options (plugin options window)

| Option | Default | What it does |
|---|---|---|
| Active Collection | On | Pause or resume collecting |
| Combat Details | On | Damage, intervals, boss cues, auras and procs |
| Save Interval (s) | 30 | How often data is saved |
| Mirror File Path | empty | An extra copy of the data file. Testers leave it empty |
| Packet Schema Sampler | On | Anonymized packet samples that help verify new game data |

## Uninstall

Close the client and delete `SkuaSim.Collector.dll` from the plugins folder. The collected data stays in `%APPDATA%\VibeSkua\SkuaSim\` (or `%APPDATA%\Skua\SkuaSim\`) until you delete that folder.

## For the maintainer

Import the files testers send with `skuasim import-data <file.zip> [more files...]`. The command:

- checks each file;
- refuses your own export, files without a contributor ID, and exports older than the stored one from the same contributor;
- stores each contributor's newest export in `data\contrib\<contributor>.json`.

Every simulation adds the files in `data\contrib\` to `gamedata.json` in memory (`gamedata.json` itself never changes), and lists them in the trace and in `skuasim db-stats`. To stop using a contributor's data, delete their file.
