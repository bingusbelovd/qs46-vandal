# Source of QS-46 Vandal 1.5.1

| Folder | What |
|---|---|
| `plugin/` | C# source of both DLLs: `QS46Vandal.dll` and `QS46Vandal.Runtime.dll`. See `plugin/README.md`. |
| `aircraft/`, `mounts/` | Data the aircraft, the interceptor, the crate and the Combined Bay weapons are built from |
| `art/c75/packages.json` | The eight loads the C-75 can carry |
| `unity/Assets/Mod/Editor/` | The mod's own Unity editor scripts, for its sounds, HUD icon and the C-75 loads |
| `mod.json` | Name, version, GUID and game folder; the plugin build reads it |

## Building the DLLs

Needs the .NET SDK 8 or newer, and Nuclear Option with BepInEx 5 and Blueprinter installed. In this folder:

```
dotnet build plugin/Plugin/Plugin.csproj -c Release
```

If the game is not in the default Steam folder, change `gameDir` in `mod.json` or add `-p:GameDir="D:\path\to\Nuclear Option"`.

To get the same code as the released 1.5.1 DLL, also add `-p:GameMvid=1b96e795-8bb8-4ae2-a019-be1a2d0cad41`. That is the ID of the game build it was made against (0.35.4); the plugin uses it only to log a warning when the game's code has changed.

## Not included

- Game files. The plugin compiles against the DLLs of your own installation.
- Models, textures, sounds, and the general toolkit that turns the data above into the asset bundle `qs46.nobp`. The finished bundle is in the release zip, so the bundle cannot be rebuilt from this folder alone.
