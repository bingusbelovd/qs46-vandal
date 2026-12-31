# Source of QS-46 Vandal 1.7.0

| Folder | What |
|---|---|
| `plugin/` | C# source of both DLLs: `QS46Vandal.dll` and `QS46Vandal.Runtime.dll`. See `plugin/README.md`. `plugin/Data` holds the nozzles, flames, burner sounds, Helion sounds and Triton sounds that are built into the first one, except the eight clips of the Helion's shot (see Not included). |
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

To get the same code as the released 1.7.0 DLL, also add `-p:GameMvid=1b96e795-8bb8-4ae2-a019-be1a2d0cad41`. That is the ID of the game build it was made against (0.35.4); the plugin uses it only for a line in the log. The released DLL was also compiled against a BepInEx.dll with the assembly number 5.4.20 (`-p:BepInExRef=path`), because BepInEx warns players whose version is older than the one a mod was compiled against.

## Not included

- The Helion, a second laser for the Combined Bay, is in the source but switched off in this release: `"disabled": true` in `mounts/qs46_helion.json`, its AI loadout in `aircraft/qs46.json` (`StandardLoadouts[9].disabled`). The C-75 load `qs46_c75_laser` follows the first one. The Triton uses parts of its code.
- The eight clips of the Helion's shot, `plugin/Data/helion_pulse_near_1..3.wav`, `_int_1..3.wav`, `_far_1..2.wav`. They are made from sounds of the Krotos Sci-Fi Weapons SFX library, whose licence allows them in the finished mod but not as loose files. Put your own WAV files (mono, 48 kHz, 16 bit) there under these names, or the build stops and names what is missing.
- Game files. The plugin compiles against the DLLs of your own installation.
- The other models, textures and sounds, and the general toolkit that turns the data above into the asset bundle `qs46.nobp`. The finished bundle is in the release zip, so the bundle cannot be rebuilt from this folder alone.
