# Sonic P-06 Online

Play **Sonic P-06** with friends over the internet. Host a room, send the code, pick a character each and go. 2 to 5 players, each on their own PC and full screen. Two-player split-screen is included too.

**[Download the latest version](../../releases/latest)** (get `P06-Online.zip`)

> **Early version.** Give it a try with your friends, then [tell us how it went](../../issues).

This is a mod. It does **not** include the game: everyone needs their own copy of **Sonic P-06 v1.45**.

## What you get

- **Online rooms** for 2 to 5 players, with a 7-character room code. You don't have to be Steam friends.
- **Tag Story, Tag Trial and Battle** on the original game's two-player routes: Wave Ocean, Dusty Desert, White Acropolis, Crisis City, Flame Core, Kingdom Valley and Aquatic Base.
- **Ten picks:** Sonic, Shadow, Silver, Tails, Amy, Knuckles, Blaze, Rouge, Omega and Metal Sonic (a skin for Sonic). Nobody can take a character someone else has.
- **Split-screen** for two people on one PC.
- **Knuckles and Metal Sonic in Trial Select** for single player.
- **Your save stays safe.** Multiplayer never writes to it.

## What everyone needs

| | |
|---|---|
| **PC** | Windows, able to run Sonic P-06 well |
| **Game** | Sonic P-06 **version 1.45**, exactly. It's a free fan game; the creator, ChaosX, links it from their YouTube channel |
| **Steam** | Installed, open and signed in. Free, and each player needs **their own** account |
| **This mod** | The **same version** for everyone |
| **Controller** | Recommended. Keyboard works too |

You don't need to open router ports: the connection goes through Steam.

## Install (every player does this)

1. **Download** `P06-Online.zip` from the [latest release](../../releases/latest).
2. **Close the game** if it's open.
3. **Open your P-06 folder**, the one with `Sonic the Hedgehog.exe` in it.
4. **Extract everything** from the zip into that folder. Say yes if Windows asks to replace files.
5. **Check it looks like this:**

   ```
   Sonic the Hedgehog (P-06)\
   ├── Sonic the Hedgehog.exe
   ├── Sonic the Hedgehog_Data\
   ├── winhttp.dll              <- from the zip
   ├── doorstop_config.ini      <- from the zip
   └── BepInEx\                 <- from the zip
       ├── core\
       └── plugins\
           ├── Multiplayer.dll
           ├── KnucklesTrial.dll
           └── P06Online\
   ```

   If you see a `P06-Online` folder there instead, open it and move what's inside up one level.
6. **Start the game.** The first start can take a little longer.

It worked if **Multiplayer** on the main menu opens a page with **PLAY ONLINE** at the top.

## Play online

### If you're hosting

1. Open **Steam** and sign in, then start the game.
2. Go to **Multiplayer > Play Online > Host a Game**.
3. Your lobby shows a **ROOM CODE**. Select it to copy it, then send it to your friends.
   You can also use **Invite Friends** for Steam friends who already have the Play Online page open.
4. Pick your character, then set the **Mode** and **Stage**.
5. When everyone has picked, choose **Start**.

The host's PC and internet matter most, so let whoever has the best ones host.

### If you're joining

1. Open **Steam** and sign in, then start the game.
2. Go to **Multiplayer > Play Online > Join with a Room Code**.
3. Enter the code with the controller, type it, or paste it with **Ctrl+V**.
4. Pick a character and wait for the host to start.

Nobody can join in the middle of a match, so get everyone into the lobby first.

Steam will show you as playing **"Spacewar"**. That's normal: it's Valve's free test entry, used because P-06 has no Steam page.

## Modes

| Mode | How it works |
|---|---|
| **Tag Story** | All seven stages in a row, one Chaos Emerald each. Everyone has to reach the goal. Lives are shared |
| **Tag Trial** | The same rules on one stage you choose |
| **Battle** | First to the Goal Ring wins. You can hit each other: a hit costs your rings, and a hit with no rings sends you back to a checkpoint |

- A checkpoint one player reaches counts for everyone, in all modes.
- Everyone has all gems and upgrades while playing online.
- Rings and item boxes are your own. Nobody can take yours.
- Pausing doesn't stop the others.

**Stuck?** Hold **Back** and let go after a second to warp to a partner (Tag) or your last checkpoint (Battle). Keep holding for 3 seconds to skip to the next checkpoint (8-second penalty in Battle).

Split-screen, keyboard controls and more: **[Player guide](docs/PLAYER_GUIDE.md)**

## Something not working?

| What you see | What to do |
|---|---|
| The main menu looks unchanged | The files are in the wrong place. `winhttp.dll` must be right next to `Sonic the Hedgehog.exe` |
| "Steam isn't running" | Open Steam, sign in, then choose **Try Again** |
| "The Steam files are missing" | Extract the whole zip again. Check your antivirus didn't remove a file |
| "Different versions of the online mod" | Everyone downloads the same release again |
| "Different versions of Sonic P-06" | Everyone needs v1.45 |
| "That code isn't right" | Ask the host to read the code from their lobby again |
| "That game is closed, full or already started" | Ask the host to go back to the lobby, or to host again |
| "Hosted by your own Steam account" | Each player needs their own Steam account |
| A friend can't be invited | They have to open **Multiplayer > Play Online** first, or just use the room code |

Still stuck? [Open an issue](../../issues/new/choose) and attach `BepInEx\LogOutput.log` from your P-06 folder. Copy it before starting the game again, because each start replaces it. It can contain Steam names and folder paths, so look through it first.

## Update or remove

- **Update:** close the game and extract the new zip over the old one. Everyone has to update together.
- **Remove:** delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version` and the `BepInEx` folder. The game is then back to normal.

## Build it yourself

See **[docs/BUILDING.md](docs/BUILDING.md)**.

## Credits

- **Sonic P-06** by ChaosX.
- [BepInEx](https://github.com/BepInEx/BepInEx) (LGPL-2.1), with HarmonyX, MonoMod and Mono.Cecil.
- [Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET) (MIT). `steam_api64.dll` is by Valve.
- The two-player stage layouts are object placements from the original *Sonic the Hedgehog* (2006) by SEGA.

Unofficial fan mod, free, and not connected with or endorsed by SEGA, Valve or ChaosX. Sonic and all related characters belong to SEGA. The [MIT license](LICENSE) covers this mod's own code only, not the stage layouts or other people's work.
