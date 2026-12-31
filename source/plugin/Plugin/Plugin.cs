using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Start-up order: Awake (config, component DLL, patches) -> Blueprinter loads the bundle during the main menu's preload ->
    /// <see cref="OnBundleReady"/> one frame after Blueprinter reports Ready. Identity constants are generated from mod.json.
    /// </summary>
    [BepInPlugin(ModInfo.Guid, ModInfo.Name, ModInfo.Version)]
    [BepInDependency("com.nikkorap.blueprinter", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public static Plugin Instance { get; private set; }
        internal static Harmony Harmony { get; private set; }
        /// <summary>BepInEx\config\&lt;id of the mod&gt;.cfg: false = the pilot's view of 1.3.0, from the nose tip and without the airframe. Read when an aircraft spawns.</summary>
        internal static BepInEx.Configuration.ConfigEntry<bool> ShowAirframe { get; private set; }

        private void Awake()
        {
            Instance = this;
            Log.Source = Logger;
            ShowAirframe = Config.Bind("View", "ShowAirframe", true, "Pilot's view: true = from the spine, with the nose and the wing roots in the picture. false = from the nose tip, without the airframe. After a change in this file restart the game.");
            try { Log.Info("loaded", "components", ComponentAssembly().GetName().Name); }
            catch (Exception e) { Logger.LogError($"QS46Vandal.Runtime.dll could not be loaded, so components on the bundle's prefabs will be missing: {e.Message}"); }

            Guard.Run("plain_version", PlainVersion.Restore);
            Harmony = new Harmony(ModInfo.Guid);
            Guard.Run("patches", () => Patches.Apply(Harmony, Assembly.GetExecutingAssembly()));
            StartCoroutine(WaitForBlueprinter());
        }

        /// <summary>
        /// Unity binds a bundle's components to classes among the assemblies loaded at that moment, and Blueprinter loads the bundle
        /// later. Naming a Runtime type here makes Mono load the DLL now. In its own method, so that a missing DLL throws
        /// where it is caught instead of stopping Awake from being compiled.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Assembly ComponentAssembly() => typeof(Runtime.ProbeMarker).Assembly;

        private IEnumerator WaitForBlueprinter()
        {
            // Blueprinter.Api.CurrentState: NotStarted .. ApplyingOps, then Ready or Failed (one bad bundle fails all mods)
            PropertyInfo state = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Blueprinter.Api", false)).FirstOrDefault(t => t != null)?.GetProperty("CurrentState");
            if (state == null) { Logger.LogError("Blueprinter.Api.CurrentState not found (unsupported Blueprinter version)"); yield break; }
            string now;
            while ((now = state.GetValue(null).ToString()) != "Ready" && now != "Failed") yield return null;
            yield return null;
            if (now == "Failed") { Logger.LogError("Blueprinter failed; the mod's content is not available (see the Blueprinter lines above)"); yield break; }
            Guard.Run("ready", OnBundleReady);
        }

        /// <summary>For the test harness only (scenario step mod_call): acts on the local player's aircraft.</summary>
        public static string TestCall(string name, string argsJson)
        {
            if (name == "rearm") return TestHooks.Rearm();
            if (name == "c75") return TestHooks.Power();
            if (name == "engine") return TestHooks.Engine(argsJson, false);
            if (name == "engine set") return TestHooks.Engine(argsJson, true);
            if (name == "triton event") return TritonGate.Event(argsJson);
            if (name == "depart") return DepartState.Describe();
            if (name == "stock") return DepartState.Stock(string.IsNullOrEmpty(argsJson) ? 1 : (int?)Newtonsoft.Json.Linq.JObject.Parse(argsJson)["n"] ?? 1);
            Conversion c = Conversion.Live.FirstOrDefault(x => GameManager.IsLocalAircraft(x.Craft)) ?? Conversion.Live.FirstOrDefault();
            if (c == null) return "no aircraft with a conversion";
            if (name == "convert_state") return c.Progress.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
            if (name == "convert") return c.Ask(argsJson.Trim().Trim('"') == "jet") ? argsJson : "refused";
            Newtonsoft.Json.Linq.JObject a = string.IsNullOrEmpty(argsJson) ? new Newtonsoft.Json.Linq.JObject() : Newtonsoft.Json.Linq.JObject.Parse(argsJson);
            switch (name)
            {
                case "tap": return c.Tap((int?)a["n"] ?? 1);
                case "key": return c.Key((float?)a["x"] ?? 1f, (float?)a["s"] ?? 1f, (float?)a["stall"] ?? 0f);
                case "status": return c.Describe();
                case "home": return HomeState.Describe(AircraftDriver.Live.FirstOrDefault(d => d.AiFlown)?.Aircraft);
                case "go home": { Aircraft h = AircraftDriver.Live.FirstOrDefault(d => d.AiFlown)?.Aircraft; if (h == null) return "none"; h.pilots[0].SwitchState(h.pilots[0].AILandingState); return HomeState.Describe(h); }
                case "ai": return string.Join("\n", AircraftDriver.Live.Where(d => d.AiFlown).Select(d => AiWeapons.Describe(d.Aircraft)));
                case "track": return TestHooks.Track((float?)a["seconds"] ?? 30f);
                case "disc": return TestHooks.Disc(c, (int?)a["mode"] ?? 0);
                case "strip": return StripLauncher.Test(c.Craft, null);
                case "strip out": return StripLauncher.Test(c.Craft, true);
                case "strip in": return StripLauncher.Test(c.Craft, false);
                case "gun": return GunBay.Test(c.Craft, null);
                case "gun out": return GunBay.Test(c.Craft, true);
                case "gun in": return GunBay.Test(c.Craft, false);
                case "gun target gone": return GunBay.TestGone(c.Craft);
                case "helion": case "helion out": case "helion in": case "helion set": case "helion lose": case "helion pulse": return HelionBay.Test(c.Craft, name, a);
                case "triton": case "triton out": case "triton in": case "triton set": case "triton lose": case "triton bolt": case "triton colour": return TritonBay.Test(c.Craft, name, a);
                case "triton draw": return TritonGate.Test(c.Craft, (int?)a["n"] ?? 300);
                case "shade": return TestHooks.Shade(c.Craft, (string)a["cast"], (string)a["receive"], (bool?)a["on"] ?? false, (int?)a["size"] ?? 0);
                case "rack": return RackFit.Test(c.Craft);
                case "fx": return TestHooks.Fx(c.Craft, (string)a["off"], (string)a["on"]);
                case "hud": return TestHooks.Hud((bool?)a["flat"], (bool?)a["gauges"]);
                case "lamps": if (a["info"] != null) return LampBars.Info(); foreach (var p in a) LampBars.T[p.Key] = (float)p.Value; if (a["nvg"] != null) TestHooks.NightVisionOff(); return "lamps " + string.Join(" ", LampBars.T.Select(x => x.Key + "=" + x.Value));
                default: return "unknown call '" + name + "'";
            }
        }

        private static void OnBundleReady()
        {
            string game = typeof(Aircraft).Module.ModuleVersionId.ToString();
            if (ModInfo.GameMvid.Length > 0 && ModInfo.GameMvid != game) Log.Info("other_game_build", "id", game);            // for reading logs only: another build of the game is no fault, what no longer fits reports itself
            if (!ModAssets.Find()) { Log.Error("bundle_missing", "bundle", ModInfo.Bundle); return; }
            int problems = ModAssets.CheckRegistry();

            // Run-time behaviour goes onto the prefabs in the loaded bundle: every later spawn, preview and encyclopedia copy has it.
            foreach (AircraftDefinition aircraft in ModAssets.Aircraft)
            {
                aircraft.unitPrefab.AddComponent<AircraftDriver>();
                if (aircraft.jsonKey == "qs46") aircraft.aircraftInfo.maxSpeed = JetUnit.TopSpeed;
                if (aircraft.unitPrefab.GetComponent<Runtime.TiltSettings>() != null) { aircraft.unitPrefab.AddComponent<TiltDriver>(); aircraft.unitPrefab.AddComponent<NacelleGauge>(); }
                aircraft.unitPrefab.AddComponent<ConvertNet>();             // the same place on every machine, before the first aircraft exists
            }
            Guard.Run("strip_ready", StripLauncher.Install);
            Guard.Run("carry_ready", CarriedVandal.Install);
            Guard.Run("front_bays_ready", FrontBays.Install);
            Guard.Run("gun_ready", GunFuze.OnBundleReady);
            Guard.Run("helion_ready", HelionBay.Install);
            Guard.Run("triton_ready", TritonBay.Install);
            Guard.Run("skins_ready", SkinMemory.OnBundleReady);
            Guard.Run("lamp_pictures", LampBars.Pictures);
            Guard.Run("nozzles_ready", NozzleRig.Preload);
            Guard.Run("housings_ready", Housings.Preload);
            Guard.Run("see_through", () =>
            {
                // Putting the game's shader on a material sets its render queue back to that of solid things. A see-through rotor disc would then be drawn before the clouds and cut a hole into them.
                foreach (Material m in Resources.FindObjectsOfTypeAll<Material>().Where(m => m.name.StartsWith("qs46_") && m.HasProperty("_Surface") && m.GetFloat("_Surface") > 0.5f))
                { m.renderQueue = 3000; m.SetOverrideTag("RenderType", "Transparent"); }
            });

            Log.Event("ready", "version", ModInfo.Version, "aircraft", string.Join(";", ModAssets.Aircraft.Select(a => a.jsonKey)), "mounts", ModAssets.Mounts.Count, "problems", problems);
        }
    }
}
