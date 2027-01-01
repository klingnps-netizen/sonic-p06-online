# Building from source

You need Windows and a P-06 v1.45 folder with the online pack installed. The scripts use the C# compiler that comes with Windows, so there is nothing else to download.

```powershell
powershell -ExecutionPolicy Bypass -File src\KnucklesTrial\build.ps1 -Game "D:\Games\P-06"
powershell -ExecutionPolicy Bypass -File src\Multiplayer\build.ps1 -Game "D:\Games\P-06"
```

Each DLL appears next to its script. Close the game and copy it to `BepInEx\plugins`. `Multiplayer.dll` needs `KnucklesTrial.dll` installed. Your game's own files are only read, never changed.

| File | What it does |
|---|---|
| `Multiplayer.cs` | Split-screen, modes, rules, menus |
| `Online.cs` | Keeping players, enemies and stage objects the same on every PC |
| `SteamPlay.cs` | Steam lobbies, room codes, invites, online menus |
| `Layout.cs`, `layouts.txt` | The two-player stage layouts |
| `NoOverlay.cs` | Source of `gameoverlayrenderer64.dll`, an empty library that keeps Steam's overlay out, because it hides controllers from the game |
| `KnucklesTrial.cs` | Knuckles and Metal Sonic |

If you change network messages or stage objects, also change `Net.Version` in `Online.cs`, so different builds can't join each other.
