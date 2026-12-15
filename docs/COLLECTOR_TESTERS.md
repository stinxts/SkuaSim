# SkuaSim Collector — Guide for Testers

Thanks for helping. The SkuaSim Collector is a Skua/VibeSkua plugin that writes down game facts while you play or bot: maps, monsters, drops, shops, quests and class stats. SkuaSim uses those facts to test bot scripts offline, so they can be checked before they are released. The more maps, monsters and classes testers cover, the more scripts can be tested.

## What it does and does not do

- It only **reads** what your client already receives. It never sends anything to the AQW server, never clicks, moves or plays for you, and does not change your scripts.
- It never collects your account or character name, other players' names, your bank or house, chat, friends, or IP addresses. Since 1.7.0 it reads the items in your inventory as game data (item IDs, names and weapon stats such as the damage range), never the per-character item IDs or how many of an item you own; since 1.7.1 it reads them from the game client itself (like Skua's own inventory list) at login and when you equip a new weapon. A few trimmed inventory samples (the first 3 items plus the equipped weapon) go into `packet_schemas.json` so the format can be checked.
- What it writes is game data, for example "Frost Spirit, level 255, respawns in about 2.4 s, dropped Item X in 12 of 400 kills", plus counts of your class's hits, crits and dodges grouped by level band and enhancements. Since 1.8.0 it also records how your class's mana changes (what a skill costs, what an auto attack, a hit taken or waiting gives back), because mana regeneration differs per class. It also notes how your own HP and mana go up and down (hits, heals, resting), how many targets each skill hits, and how many players were in the room (only the number).
- Since 1.11.0 it also keeps an anonymized copy of the quest, item, shop and drop packets in the folder `archive` next to the data (256 MB at most; the oldest files are deleted first), so a later version can read them again. **This folder never leaves your PC**: it is not part of the export. You can turn it off in the options.

## Install

1. **Close Skua/VibeSkua.** The plugin file is locked while the client runs.
2. Copy `SkuaSim.Collector.dll` into the client's plugins folder:
   - VibeSkua: `%APPDATA%\VibeSkua\plugins\`
   - Skua: `%APPDATA%\Skua\plugins\`

   Paste the path into the File Explorer address bar to open it.
3. Start the client. When you update from an older version, the first save converts your data to the new format; a dated backup (e.g. `gamedata.v8-backup-...json`) is written first. The **SkuaSim Collector** button in the plugins menu shows the status and the collector version, which should be 1.14.0 or newer (1.14.0 keeps the mana and HP changes it used to drop (a full pool, a skill that changed nothing, potions, DoT ticks sent apart), records which skill applies which aura and how skills behave under auras, and moves the file to schema v10; 1.13.0 can update itself and no longer files a class's skills under the class you wore before; 1.12.0 saves correctly with any number of clients open, where older versions could lose the last data of a client that was closed while many were open, and moves the file to schema v9; 1.11.0 counts each quest turn-in once, records what each turn-in offered, how monsters attack and what auras do, and moves the file to schema v8; 1.10.0 records how your HP and mana come back and how many targets a skill hits, and the class sample script needs it; 1.9.0 moves the file to schema v7; 1.8.1 also notes, for each mana change after a skill or a hit taken, the damage relative to your max HP, your HP % and your Mana Consumption; 1.8.0 records your class's mana changes and no longer keeps other players' names that a monster's target list carried in `packet_schemas.json`; 1.7.1 reads the weapon stats of your items; 1.7.0 records damage per skill, DoT/HoT ticks and the equipped weapon, and moves the file to schema v6; 1.6.2 never replaces a database file that does not load, e.g. after a PC crash; it keeps a dated copy and tells you). If you run several clients, update all of them at the same time: an older collector refuses to write the file once a newer one has moved it to a newer schema, e.g. v10 by 1.14.0 (it asks you to update), and only 1.5.0 or newer counts a kill that several of your clients saw once.

The collector was built and tested on VibeSkua. It should also work on official Skua, but that has not been fully verified yet. If you use Skua, please report any errors you see.

## Updates

From 1.13.0 on, the collector can update itself; that version is the last one you copy by hand.

- Once a day (one client for all of them) it looks at the project's GitHub page. When there is a new version it asks you once; later you find the **Update** button in the **SkuaSim Collector** window.
- You do not have to close the clients to install it, but the new version is only used after a restart. **Restart all clients**: an older one can stop saving once a newer one has moved the data to a new format.
- It installs only files signed with the SkuaSim key. Anything else is refused and nothing changes.
- It only downloads. Nothing about you, your character or the game is sent; like any website, GitHub sees your IP address. Turn "Check for Updates" off if you do not want this.
- To go back, close all clients, delete `SkuaSim.Collector.dll` in the plugins folder and rename `SkuaSim.Collector.dll.<version>.old` to `SkuaSim.Collector.dll`.

## Use

Play or run bots normally; the collector saves every 30 seconds, and about once a minute the saves go into `gamedata.json`. To help most:

- Visit maps and fight monsters that scripts use, especially maps nobody has covered yet.
- Turn in quests, buy and sell in shops, and rank up classes. Every class and level band counts.
- Running several clients at once is fine, as many as you want. Each client saves to its own small files in the folder `gamedata.inbox`, and one of them merges the files of all clients into `gamedata.json`. What a client saved just before closing is merged by the next client that runs. When several of them fight in the same room, each kill and its drops are counted once (drops are shared in a group), not once per client.

## Class sample script (optional, very helpful)

The zip also has `SkuaSim_ClassSample.cs` (version 4). It fights a few fixed targets with **every class you own**, three
times, each time with a different weapon, so the collector records how each class really fights: against one target,
against a group, against a hard-hitting boss, and how it gets HP and mana back.
Classes that only some players still have (rare, seasonal, removed) are the most valuable.

1. Copy `SkuaSim_ClassSample.cs` into `%APPDATA%\VibeSkua\Scripts\SkuaSim\` (create the `SkuaSim` folder; on Skua use
   `%APPDATA%\Skua\Scripts\SkuaSim\`). It needs the normal Skua scripts (`CoreBots.cs`, `CoreFarms.cs`, `CoreAdvanced.cs`) in that `Scripts` folder.
2. Make sure the collector is installed and active, then load and start the script in the client.
3. Leave it running. With the default options it takes about **30 minutes per class**. The first lines of its log say how
   many classes are left and how long they will take. **You do not have to do it all at once**: stop it whenever you want.
   It saves after every part, and the next time you start it, it continues where it stopped.

Each class goes through three **weapon tests** in a row, 3 minutes per part, each with a different weapon of yours:

- **Fixed:** the weapon with the smallest damage range (iRng 5 or less, for example "All That Glitters...").
- **Medium:** a weapon with iRng 20 to 60 (the nearest to 35).
- **High:** your weapon with the highest damage range (iRng 80 or more).

The script prefers weapons without a combat boost. A test is skipped (and the log says so) if you have no weapon in its range.
Results are stored apart for each test.

Every weapon test has these parts:

| Part | What happens | Default |
|---|---|---|
| Solo target | The class's normal rotation against the Testing Dummy in `/classhall` (a class with a bonus against Dragonkin fights Chaos Lord Alteon in `/swordhavenfalls` instead) | On |
| Farm | The class's farm rotation against the 15 Frost Spirits of `/icestormunder` | On |
| Hard boss | The normal rotation against ULTRA Alteon in `/alteonbattle` (ULTRA Sepulchure in `/sepulchurebattle` for a class with a bonus against Humans). **Dying here is normal**: the part ends at the first death | On |

Once per class (in the fixed-weapon test only) there is also a **HP and mana return** part with 5 short steps: auto attack
only, in combat without attacking, standing still, resting, and resting with Skua's "Rest packets" option.

The script reads the class bonus from the class item's description. A target that cannot be reached (a screen that is closed
to your account) is logged and skipped.

Every part can be turned on or off in the script options, and "Minutes per phase" changes the length of all of them.
In the "HP and mana return" part the character sometimes stands still or fights a few seconds in another room first, until
about half its HP is gone: that is intended, HP and mana have to be low before they can come back.

**Several clients at once:** you can run the script in several clients on the same PC, each with its own account. They share
one progress file and split the classes between them:

- A client takes the next class that is not done and that no other client is working on. When no free class is left, it helps
  with the missing parts of a class another client has, and then it stops. The log says what it takes, skips or leaves.
- A class that one account finished is skipped by your other accounts if they have it at the same rank. Turn on "Repeat
  classes other accounts already did" if you want every account to do all its classes.
- You can close or stop a client at any time. What it was working on is free again at once after a normal stop, and after
  about 5 minutes if the client was closed or crashed.
- The time in the log is for that client working alone. Together it takes less.
- "Start over" is done once for the whole group: start all clients together with "Start over" on; the first one resets the
  progress and the others see that and join it. If you start a client with it on while others are running and nobody has
  started over in the last 15 minutes, nothing is reset (the log says how to fix it). Within 15 minutes of a reset it never
  resets again, so a restart with the option still on is safe. The old progress is kept in a copy next to the file.
- Use the same version of the script in all clients: stop the script in every client, copy the new file, then start again.

If you used an older version of this script, keep its progress file: classes already finished only do the new parts. The
options start at their new default values.

**Weapons:** the first time, the script takes bank weapons out one at a time to read their damage range and puts each one back
(about 2 minutes, only once; it needs 2 free inventory slots). The weapon of a weapon test is taken out of the bank for that
test and goes back to the bank at the end. If you stop the script while it uses a bank weapon, that weapon stays in your inventory until the next run **on the same
account** finishes. An older version did not note which account a weapon belonged to. If the list still has such a weapon and
your account has it in the inventory (not worn), the script puts it in the bank once at the end and says so in the log; if you
want it in the inventory, take it out again and it stays there.
You can keep the script away from your bank weapons ("Weapons: use the bank"); then only the weapons in your inventory can be used for the weapon tests.

What it does and does not do:

- It equips each class through CoreBots with the skill rotation Skua has for it. A class without a farm rotation uses its
  normal one. It wears your own gear (other than the weapons above; your own is put back afterwards) and never uses
  potions or other consumables.
- **It spends gold:** it enhances the gear you wear and the weapons it uses for each class, with CoreAdvanced's SmartEnhance,
  and your items keep the new enhancements. With less than 300,000 gold left it stops and tells you; the progress is saved.
  Turn off "Enhance for each class" in the options if you do not want this (auto enhance off in your CBO also turns it off).
- It fights alone in a private room. If someone else joins, it moves to another room.
- Only fighting time counts: time dead, waiting for dummies or changing rooms does not.
- Skua's "Rest packets" option is set back to what you had when the script ends or is stopped.
- Its progress file (`VibeSkua\SkuaSim\class_sample_progress.json`) holds only class names, ranks, times, HP and mana
  values, weapon names and IDs, and a code for each account, so that each one gets its own weapons back. The code is made with
  a random key that stays on your PC (`%LOCALAPPDATA%\SkuaSim\class_sample.key`; never send that file), so nobody can work out
  your name from it. The file never contains your character name.
- If the progress file gets damaged, the script keeps a copy of it (`...unreadable-<date>`) and goes on with its last good
  backup (`...json.bak`).
- **Classes it takes out of your bank stay in your inventory.** Classes cannot be put back in the bank at the moment. With
  many classes in the bank your inventory may fill up; the classes after that are skipped and listed as
  "inventory full". Free some inventory space first if you can.
- Member-only classes are skipped on a free account.

When it finishes (or whenever you like), send your data as described below.

## Send your data

1. Open the **SkuaSim Collector** button and press **Export for Sharing**.
2. A message shows the file it created, `skuasim_share_<date>.zip`, inside the `exports` folder next to the data. **Open Folder** takes you there.
3. Send that `.zip` file to the SkuaSim maintainer: **stinxts** on Discord.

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
| Raw Packet Archive | On | The local `archive` folder (256 MB at most, never shared) |
| Check for Updates | On | Looks for a new Collector on GitHub once a day and tells you |
| Install Updates Automatically | Off | Installs a new Collector without asking; it is used from the next client start |

## Uninstall

Close the client and delete `SkuaSim.Collector.dll` from the plugins folder. The collected data stays in `%APPDATA%\VibeSkua\SkuaSim\` (or `%APPDATA%\Skua\SkuaSim\`) until you delete that folder.

## For the maintainer

Import the files testers send with `skuasim import-data <file.zip> [more files...]`. The command:

- checks each file;
- refuses your own export, files without a contributor ID, and exports older than the stored one from the same contributor;
- stores each contributor's newest export in `data\contrib\<contributor>.json`.

Every simulation adds the files in `data\contrib\` to `gamedata.json` in memory (`gamedata.json` itself never changes), and lists them in the trace and in `skuasim db-stats`. To stop using a contributor's data, delete their file.
