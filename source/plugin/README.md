# Plugin of QS-46 Vandal

| Project | DLL | What goes in |
|---|---|---|
| `Plugin\` | `QS46Vandal.dll` | BepInEx plugin: Harmony patches, run-time logic. May use all game code. |
| `Runtime\` | `QS46Vandal.Runtime.dll` | Component classes that sit on prefabs in the bundle: serialized data only. Unity engine references only, because the Unity project loads the same DLL and the game code has another name there. |

Build: see `source/README.md`. Name, GUID, version,
bundle name and game folder come from `mod.json`; the class `ModInfo` is generated from it. Do not write them into the sources.

## Start-up

1. `Plugin.Awake`: loads the component DLL (before Blueprinter loads the bundle, otherwise its scripts are missing), applies each
   `[HarmonyPatch]` class on its own.
2. Blueprinter loads the bundle while the main menu loads and reports `Ready` or `Failed`.
3. `Plugin.OnBundleReady`, one frame later: compares the game build, finds the bundle, checks that its definitions are registered, adds
   `AircraftDriver` to every aircraft prefab of the bundle, logs `[QS46Vandal] ready ... problems=0`.

## Files

- `Log.cs`: `Log.Event("fired", "unit", id)` writes `[QS46Vandal] fired unit=7 t=12.345 f=678`. Test scenarios wait for and count these events.
  `Guard.Run(site, action)`: use it around everything the game calls.
- `ModAssets.cs`: the bundle, its definitions, `Load<T>(path)`.
- `SkinMemory.cs`: a livery's texture is in memory only while somebody wears it; Blueprinter alone loads all of them at the start. Log events `skins_waiting`, `skin_loaded`,
  `skin_let_go`. Proven in game 0.34.6 with six liveries. After a build `NOKit.Editor.SkinFiles.Check` shows in Unity that each one can be freed and loaded again.
- `LiverySurface.cs`: puts a livery's own metal, smoothness and normal maps (`"metallic"`, `"normal"` in the aircraft's JSON) on the skin, and the aircraft's own maps back for the next livery.
  `SkinMemory.cs` loads and frees them with the livery. Log event `skin_surface own=...`. Proven in the game with one aircraft project.
- `AircraftDriver.cs`: one per aircraft: sockets, `IsLocalPlayer`, `IsDisplayCopy`, `All<T>()`. The place for animation, effects, sound.
- `Airframe.cs`: fixes for many-part aircraft, with the reason for each. `AirframeSettings` on the prefab root switches them.
- `Unmanned.cs`: for aircraft whose `AirframeSettings.unmanned` is set: no g damage, no blackout, no hurt flash. A root part at 0 hit points
  ends the aircraft and pays the attacker (`endWithRoot`, log event `root_lost`). "Eject", which is also how AI pilots end a
  sortie, recovers the aircraft when it stands at a friendly airbase and destroys it anywhere else. Log event `sortie_end recovered=...`.
- `SideDoors.cs`, `StripLauncher.cs`, `GunBay.cs`, `GunFuze.cs` (1.1): the two loads of the Combined bay. Each opens the doors it names itself (`Runtime\BaySettings.cs`, on the root of its mount).
  Log events `strip_shot`, `strip_late`, `strip_drop`, `gun_bay ready=...`; faults in the mounts' data: `strip_order`, `gun_mount`, `gun_missing`, `bay_doors_missing`.
- `RackFit.cs` (1.1): the game's mounts on our racks: offsets, sloped rails, lower leaf straight down for bombs. Log event `rack_fit`.
- `LoadoutLength.cs` (1.1): missions saved with fewer weapon sets keep their loadout. Log event `loadout_longer`.
- `ConversionSounds.cs`, `ConversionCues.cs`: rotor brake, hub, blade fold, spin-up and nacelle drives, played from the stages and hinge angles it watches; nothing depends on it. The clips are `art\sound\conv_*.wav`
  put into the bundle by `unity\Assets\Mod\Editor\SoundBuilder.cs`. Log events `conversion_sound clip=...`, `sound_missing`.
- `CockpitScreen.cs`, `StoresPanel.cs`: the cockpit's stores panel; the second one follows what is loaded. Log events `stores_panel`, `stores_shown`.

## Rules learned in game

- At spawn the game un-parents every jointed part. `GetComponentsInChildren` on the aircraft then finds only the root part: use `All<T>()`.
- A component added to a prefab of the loaded bundle reaches every later instance (tested in game 0.34.6). It also sits on the asset itself:
  `gameObject.scene.IsValid()` is false there.
- Unity fills a `[Serializable]` class or struct inside a component only for assemblies the game was built with. Fields of such types defined in
  `Runtime\` are empty in game: use simple fields, arrays and Unity references, or a JSON `TextAsset` parsed by the plugin. (Measured in a Unity
  2022.3.62f2 player: the same data loads once the DLL is in `ScriptingAssemblies.json`, which is part of the game and stays untouched.)
- Hangar preview and encyclopedia create the prefab without a mission: `networked` is false or the game state is `Encyclopedia`, and
  `onInitialize` does not come. No sound, timers or weapons there.
- Aircraft more than 10 km from the camera are merged into one body (`simplePhysics`): joints are gone and come back later.
- Private game members: `AccessTools.FieldRefAccess`, `Traverse`, or `___field` parameters in patches. A renamed one throws at run time, not at compile
  time: keep the number small and run the `load` scenario after every game update.
- All players need the same definitions and prefabs. Do not change registered data (encyclopedia, loadouts, hardpoints) by a config option.
- A mod-only test switch can be offered as `static string TestCall(string name, string argsJson)` on `Plugin`; the scenario step `mod_call` calls it.
