# SkuaSim Collector — Guide for Testers

Thanks for helping. The SkuaSim Collector is a Skua/VibeSkua plugin that writes down game facts while you play or bot: maps, monsters, drops, shops, quests and class stats. SkuaSim uses those facts to test bot scripts offline, so they can be checked before they are released. The more maps, monsters and classes testers cover, the more scripts can be tested.

## What it does and does not do

- It only **reads** what your client already receives. It never sends anything to the AQW server, never clicks, moves or plays for you, and does not change your scripts.
- It never collects your account or character name, other players' names, your bank or house, chat, friends, or IP addresses. Since 1.7.0 it reads the items in your inventory as game data (item IDs, names and weapon stats such as the damage range), never the per-character item IDs or how many of an item you own; since 1.7.1 it reads them from the game client itself (like Skua's own inventory list) at login and when you equip a new weapon. A few trimmed inventory samples (the first 3 items plus the equipped weapon) go into `packet_schemas.json` so the format can be checked.
- What it writes is game data, for example "Frost Spirit, level 255, respawns in about 2.4 s, dropped Item X in 12 of 400 kills", plus counts of your class's hits, crits and dodges grouped by level band and enhancements. Since 1.8.0 it also records how your class's mana changes (what a skill costs, what an auto attack, a hit taken or waiting gives back), because mana regeneration differs per class. It also notes how your own HP and mana go up and down (hits, heals, resting), how many targets each skill hits, and how many players were in the room (only the number).
- Since 1.15.0 it also measures your ping: the time between a skill you use and the server's answer to it, in milliseconds. It sends nothing for this, and keeps no server name, address or time of day. The **SkuaSim Collector** window shows the current value.
- Since 1.11.0 it also keeps an anonymized copy of the quest, item, shop and drop packets in the folder `archive` next to the data (256 MB at most; the oldest files are deleted first), so a later version can read them again. **This folder never leaves your PC**: it is not part of the export. You can turn it off in the options.

- Since 1.18.0 it also records whole fights in the folder `fights` next to the data: a monster's attacks, warnings, animations, auras, health and mana in the order they came, with the map, the cell and the monsters. Every fight with a boss is recorded (100,000 HP or more, or ten times what is usual for its level; the 10 newest per party size and player), and the first 3 fights with any other monster; 512 MB at most. Players are only numbers (`p1` is you) with class, level and rank, and the numbers start over in every fight. Names, IDs, guilds, chat and positions are left out. **This folder never leaves your PC** and is not part of the export. You can turn it off in the options.

## Install

1. **Close Skua/VibeSkua.** The plugin file is locked while the client runs.
2. Copy `SkuaSim.Collector.dll` into the client's plugins folder:
   - VibeSkua: `%APPDATA%\VibeSkua\plugins\`
   - Skua: `%APPDATA%\Skua\plugins\`

   Paste the path into the File Explorer address bar to open it.
3. Start the client. When you update from an older version, the first save converts your data to the new format; a dated backup (e.g. `gamedata.v8-backup-...json`) is written first. The **SkuaSim Collector** button in the plugins menu shows the status and the collector version, which should be 1.15.0 or newer (1.15.0 records each skill and each DoT apart in the class sample rooms, and your ping; 1.14.0 keeps the mana and HP changes it used to drop (a full pool, a skill that changed nothing, potions, DoT ticks sent apart), records which skill applies which aura and how skills behave under auras, and moves the file to schema v10; 1.13.0 can update itself and no longer files a class's skills under the class you wore before; 1.12.0 saves correctly with any number of clients open, where older versions could lose the last data of a client that was closed while many were open, and moves the file to schema v9; 1.11.0 counts each quest turn-in once, records what each turn-in offered, how monsters attack and what auras do, and moves the file to schema v8; 1.10.0 records how your HP and mana come back and how many targets a skill hits, and the class sample script needs it; 1.9.0 moves the file to schema v7; 1.8.1 also notes, for each mana change after a skill or a hit taken, the damage relative to your max HP, your HP % and your Mana Consumption; 1.8.0 records your class's mana changes and no longer keeps other players' names that a monster's target list carried in `packet_schemas.json`; 1.7.1 reads the weapon stats of your items; 1.7.0 records damage per skill, DoT/HoT ticks and the equipped weapon, and moves the file to schema v6; 1.6.2 never replaces a database file that does not load, e.g. after a PC crash; it keeps a dated copy and tells you). If you run several clients, update all of them at the same time: an older collector refuses to write the file once a newer one has moved it to a newer schema, e.g. v10 by 1.14.0 (it asks you to update), and only 1.5.0 or newer counts a kill that several of your clients saw once.

The collector was built and tested on VibeSkua. It should also work on official Skua, but that has not been fully verified yet. If you use Skua, please report any errors you see.

## Updates

From 1.13.0 on, the collector can update itself; that version is the last one you copy by hand.

- Every 4 hours (one client for all of them) it looks at the project's GitHub page. When there is a new version it asks you once; later you find the **Update** button in the **SkuaSim Collector** window.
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

The zip also has `SkuaSim_ClassSample.cs` (version 6.0). It fights a few fixed targets with **every class you own**, always
with the same kind of weapon, so the collector records how each class really fights: against one target, against groups with
few and with many HP, against a hard-hitting boss, and how it gets HP and mana back.
Classes that only some players still have (rare, seasonal, removed) are the most valuable.

1. Copy `SkuaSim_ClassSample.cs` into `%APPDATA%\VibeSkua\Scripts\SkuaSim\` (create the `SkuaSim` folder; on Skua use
   `%APPDATA%\Skua\Scripts\SkuaSim\`). It needs the normal Skua scripts (`CoreBots.cs`, `CoreFarms.cs`, `CoreAdvanced.cs`) in that `Scripts` folder.
2. Make sure the collector (1.15.0 or newer) is installed and active, then load and start the script in the client. It does not matter
   where your character is (even in your house): it first goes to a private `/classhall` room.
3. Leave it running. With the default options it takes about **23 minutes per class**. The first lines of its log say how
   many classes are left and how long they will take. **You do not have to do it all at once**: stop it whenever you want.
   It saves after every part, and the next time you start it, it continues where it stopped.

**One weapon for everything.** All classes fight with one weapon that always deals the same damage (iRng 0 or 1) and has no
damage or race boost, from your inventory or your bank (unless you turn off "Use bank weapons"). Lore scrolls, temporary and
member-only weapons are never used. If you own no such weapon, the script **buys Genesis Sword** (5,000 gold, `/yulgar`) and says so in
the log; it stays in your inventory. Without the gold or a free inventory slot it stops and tells you. A weapon that cannot be worn
is noted and not tried again.

**The parts of each class, 3 minutes each** ("Minutes per phase" changes them all; each can be turned off):

| Part | What happens |
|---|---|
| Solo | The class's normal (Base) rotation against the Testing Dummy in `/classhall`. A class with a bonus against Dragonkin fights Chaos Lord Alteon in `/swordhavenfalls` instead |
| Farm, four rooms | The class's Farm rotation (its normal one if it has no Farm rotation) against the 15 Frost Spirits of `/icestormunder`, 3 Blood Eagles in `/trygve`, 3 Dreadrooms in `/towerofdoom10` and 4 Forgotten Souls in `/revenant`, 3 minutes each |
| Hard boss | The normal rotation against ULTRA Alteon in `/alteonbattle` (ULTRA Sepulchure in `/sepulchurebattle` for a class with a bonus against Humans). **Dying here is normal**: the part ends at the first death and the time is recorded |
| HP and mana return | 5 short steps at the Boss Dummy in `/classhall`: auto attack only, in combat without attacking, standing still, resting, and resting with Skua's "Rest packets" option |

In the last part the character fights a few seconds to spend mana: that is intended, mana has to be low before it can come back.

That makes 7 parts per class, about 23 minutes. The script knows by name which classes have a bonus
against Dragonkin or Humans (the Dragonslayers, ShadowFlame DragonLord, PaladinSlayer). The rotations are
the ones Skua has for the class (its skill file), started through CoreBots as any script does; the log says which one is
used. A screen your account cannot enter is logged and skipped. To enter `/revenant`, CoreBots shows your own
client an item "Revenant Map Bypass": it does not really exist, the script never uses it, and it is gone after a new login. Every part runs alone in a private room; if someone else
joins, the script moves to another room.

**A fight that stops.** If nothing loses HP for 20 seconds although a target is selected, the script says so in the log, attacks
again and does not count that time. After 3 times in a row it gives that part up and goes on; the next run does it again.

**No boosts, and your gear comes back.** At the start the script remembers everything you wear (class, weapon, armor, helm,
cape, pet and the rest). Gear with a damage, race or class boost (for example `dmgAll`, `Undead`, `Chaos`; gold, reputation,
class point and experience boosts are fine) is swapped for gear you own in the same slot without one, for the time being.
A slot with no such gear keeps its item and the log says so. Gear, weapons and classes are only changed in a private
`/classhall` room. When the script ends, when you stop it, or if it crashes, every slot and then your class are put back
as they were, and items it took out of your bank go back to the bank. If the client is closed or killed before that, the
next start puts your gear back first. **Classes it takes out of your bank stay in your inventory**: classes cannot be put
back in the bank at the moment (CoreBots). With many classes in the bank your inventory may fill up; free some space first.

**Several clients at once:** you can run the script in several clients on the same PC, each with its own account. They share
one progress file and split the work:

- A client takes one class at a time that is not done and that no other client is working on.
  It starts with the classes its own account already began, so one class is tested with the same gear. Two clients never sample the same class at the same time. When nothing free is left, it stops and the log says which
  classes others still have.
- A class that one of your accounts finished is skipped by your other accounts if they have it at the same rank. Turn on
  "Repeat classes other accounts already did" if you want every account to do all its classes.
- You can stop a client at any time. What it was working on is free again at once after a normal stop, and after about
  5 minutes if the client was closed or crashed.
- The time in the log is for that client working alone. Together it takes less.
- **Start over** is done once for the whole group: start all clients together with "Start over" on; the first one resets the
  progress and the others join it. Within 15 minutes of a reset it never resets again, so a restart with the option still on
  is safe. If you start a client with it on while others are running and nobody started over in the last 15 minutes, nothing
  is reset (the log says what to do). The old progress is kept in a copy next to the file.
- Use the same version of the script in all clients.

**Doing classes again.** Write class names, separated by commas, in "Redo classes" to do them again, for example after a balance
change. It happens once for all your clients, also if you leave the names there. To do the same class another time, start the
script once without its name.

**Coming from version 5:** the options are new (they start at their default values), the progress is kept. Solo, hard boss and HP and
mana return that were done with the fixed weapon are not done again; only the four farm rooms are, about 14 minutes per class.

What else to know:

- **It spends gold:** "Enhance for each class" (on by default) enhances the gear you wear and the weapon for each class
  with CoreAdvanced's SmartEnhance, and your items keep the new enhancements. Below 300,000 gold it stops and tells you; the
  progress is saved. Turn the option off if you do not want this (auto enhance off in your CBO also turns it off).
- **Bank weapons:** the first time, bank weapons whose damage range the client does not show are taken out one at a time to
  read it and put back (about 3 seconds each, only once; it needs 2 free inventory slots). The weapon is taken out
  for the run and goes back to the bank afterwards.
- Only fighting time counts: time dead, waiting for monsters or changing rooms does not. No step stands still for more than
  about a minute, so client watchdogs do not restart the script.
- Skua's "Rest packets" option is set back to what you had when the script ends or is stopped.
- Member-only classes are skipped on a free account.
- **Privacy:** the progress file (`VibeSkua\SkuaSim\class_sample_progress.json`) holds only class names, ranks, times, deaths,
  HP and mana values, item names and IDs, and a code for each account. The code is made with a random key that stays on your
  PC (`%LOCALAPPDATA%\SkuaSim\class_sample.key`; never send that file), so nobody can work out your name from it. Neither
  the file nor its copies ever contain your character or account name.
- If the progress file gets damaged, the script keeps a copy of it (`...unreadable-<date>`) and goes on with its last good
  backup (`...json.bak`).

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
| Fight Recordings | On | The local `fights` folder with recorded fights (512 MB at most, never shared) |
| Check for Updates | On | Looks for a new Collector on GitHub every 4 hours and tells you |
| Install Updates Automatically | Off | Installs a new Collector without asking; it is used from the next client start |

## Uninstall

Close the client and delete `SkuaSim.Collector.dll` from the plugins folder. The collected data stays in `%APPDATA%\VibeSkua\SkuaSim\` (or `%APPDATA%\Skua\SkuaSim\`) until you delete that folder.

## For the maintainer

Import the files testers send with `skuasim import-data <file.zip> [more files...]`. The command:

- checks each file;
- refuses your own export, files without a contributor ID, and exports older than the stored one from the same contributor;
- stores each contributor's newest export in `data\contrib\<contributor>.json`.

Every simulation adds the files in `data\contrib\` to `gamedata.json` in memory (`gamedata.json` itself never changes), and lists them in the trace and in `skuasim db-stats`. To stop using a contributor's data, delete their file.
