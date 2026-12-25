using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using NuclearOption.UIStyleSystem;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

namespace QS46Vandal
{
    /// <summary>
    /// The cockpit screen is the game's own, made for another aircraft. For ours its stores panel gets our front view, our stations and their names,
    /// the engine gauges count rotor and jet together, and the start-up shows our wireframe. If a game update renames something, the panel stays as the game made it.
    /// </summary>
    internal static class CockpitScreen
    {
        /// <summary>One box of the panel and its squares on the front view (400 x 100 units, middle 0, our right wing on the left).</summary>
        private sealed class Station
        {
            public string Box, Title, Value;
            public string[] Squares;
            public Vector2[] At;
            /// <summary>Where the box goes on the panel; null = it stays.</summary>
            public Vector2? BoxAt;
        }

        /// <summary>Order = HardpointIndex of the sets in aircraft\qs46.json. The heavy racks have the numbers of the inner ones, never both at once; the wing pylons have none (StoresPanel draws them).</summary>
        private static readonly Station[] stations =
        {
            new Station { Box = "Box_Gun", Title = "VLS", Value = "ARMED", Squares = new[] { "hardpoint4" }, At = new[] { new Vector2(0f, -9f) }, BoxAt = new Vector2(-81.2f, 5.2f) },
            new Station { Box = "Box_PylonR", Title = "R.INNER", Value = "ARMED", Squares = new[] { "hardpoint2" }, At = new[] { new Vector2(-28f, -27f) } },
            new Station { Box = "Box_PylonL", Title = "L.INNER", Value = "ARMED", Squares = new[] { "hardpoint6" }, At = new[] { new Vector2(28f, -27f) } },
            new Station { Box = "Box_TipR", Title = "R.OUTER", Value = "ARMED", Squares = new[] { "hardpoint1" }, At = new[] { new Vector2(-45f, -27f) } },
            new Station { Box = "Box_TipL", Title = "L.OUTER", Value = "ARMED", Squares = new[] { "hardpoint7" }, At = new[] { new Vector2(45f, -27f) } },
            new Station { Squares = new[] { "hardpoint5" }, At = new[] { new Vector2(9f, -28f) } },              // left bay: a square of its own, the box is shared
            new Station { Box = "Box_RBay", Title = "SLING", Value = "HOOK", Squares = new[] { "hardpoint8" }, At = new[] { new Vector2(0f, -46f) } },
            new Station { Squares = new[] { "hardpoint3" }, At = new[] { new Vector2(-9f, -28f) } },             // right bay
            new Station { Box = "Box_FBay", Title = "CARGO", Value = "CRATES", Squares = new string[0], At = new Vector2[0] },
        };
        /// <summary>The shared box. With crates no hardpoint has its number: the game greys it at the start, then it follows both bays together. A load of the Combined bay has this number itself; StoresPanel writes its name into the box.</summary>
        private const int LeftBay = 5, RightBay = 7, CargoBox = 8;
        private static readonly string[] unused = { "hardpoint0" };

        private static T Ours<T>(string name) where T : UnityEngine.Object
        {
            string path = ModAssets.Files().FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
            return path != null ? ModAssets.Load<T>(path) : null;
        }

        private static bool InOurs() => GameManager.GetLocalAircraft(out Aircraft a) && Airframe.DriverOf(a) != null;

        [HarmonyPatch(typeof(PylonIndicator), "Start")]
        private static class Stores
        {
            private static void Prefix(PylonIndicator __instance) => Guard.Run("stores_panel", () => { if (InOurs()) Arrange(__instance); });
        }

        private static void Arrange(PylonIndicator panel)
        {
            Transform view = panel.transform.Find("frontProfile");
            Image picture = view != null ? view.GetComponent<Image>() : null;
            Sprite front = Ours<Sprite>("qs46_front");
            var field = AccessTools.Field(typeof(PylonIndicator), "pylonElementSets");
            Type set = field?.FieldType.GetElementType();
            var images = set != null ? AccessTools.Field(set, "pylonImages") : null;
            var texts = set != null ? AccessTools.Field(set, "pylonTexts") : null;
            Transform[] boxes = stations.Select(s => s.Box != null ? panel.transform.Find(s.Box) : null).ToArray();
            Transform[] squares = view != null ? stations.SelectMany(s => s.Squares).Select(n => view.Find(n)).ToArray() : new Transform[0];
            if (picture == null || front == null || images == null || texts == null || stations.Where((s, i) => s.Box != null && boxes[i] == null).Any() || squares.Length == 0 || squares.Any(s => s == null))
            {
                Log.Warn("stores_panel_unknown", "picture", picture != null, "front", front != null, "boxes", boxes.Count(b => b != null), "squares", squares.Count(s => s != null));
                return;
            }
            // everything is there: only now change anything
            Array sets = Array.CreateInstance(set, stations.Length);
            for (int i = 0; i < stations.Length; i++)
            {
                Station s = stations[i];
                var parts = new List<Image>();
                for (int k = 0; k < s.Squares.Length; k++)
                {
                    var square = (RectTransform)view.Find(s.Squares[k]);
                    square.anchoredPosition = s.At[k];
                    square.sizeDelta = new Vector2(13f, 13f);
                    parts.Add(square.GetComponent<Image>());
                }
                var words = new TextMeshProUGUI[0];
                if (boxes[i] != null)
                {
                    if (s.BoxAt is Vector2 place) ((RectTransform)boxes[i]).anchoredPosition = place;
                    parts.Add(boxes[i].GetComponent<Image>());
                    Transform border = boxes[i].Find("Border");
                    if (border != null) parts.Add(border.GetComponent<Image>());
                    words = boxes[i].GetComponentsInChildren<TextMeshProUGUI>(true);
                    foreach (TextMeshProUGUI w in words)
                        if (w.name == "Title") w.text = s.Title;
                        else if (w.name == "Value") w.text = s.Value;
                }
                object made = Activator.CreateInstance(set, true);
                images.SetValue(made, parts.Where(p => p != null).ToArray());
                texts.SetValue(made, words);
                sets.SetValue(made, i);
            }
            foreach (string name in unused) view.Find(name)?.gameObject.SetActive(false);
            picture.sprite = front;
            field.SetValue(panel, sets);
            Log.Event("stores_panel", "stations", sets.Length, "picture", front.name);
            Guard.Run("stores_attach", () => { if (GameManager.GetLocalAircraft(out Aircraft a)) StoresPanel.Attach(panel, view, a); });
        }

        /// <summary>After a change of the loadout: grey what is no longer there, as the game does once at the start, and colour the rest.</summary>
        internal static void Repaint(PylonIndicator panel, Aircraft craft)
        {
            if (!(AccessTools.Field(typeof(PylonIndicator), "pylonElementSets")?.GetValue(panel) is Array sets) || sets.Length != stations.Length) return;
            for (int i = 0; i < sets.Length; i++)
                if (!craft.weaponManager.HardpointsIndexes.ContainsKey(i)) AccessTools.Method(sets.GetValue(i).GetType(), "Update").Invoke(sets.GetValue(i), new object[] { Color.gray, false });
            AccessTools.Method(typeof(PylonIndicator), "UpdateImages").Invoke(panel, null);
        }

        /// <summary>The game never empties its list of what hangs at which number: after a change of the loadout the old stores would still count. It fills the list again right after this.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.SpawnWeapons))]
        private static class Recount
        {
            private static void Prefix(WeaponManager __instance, Aircraft ___aircraft) => Guard.Run("stores_recount", () => { if (Airframe.DriverOf(___aircraft) != null) __instance.HardpointsIndexes.Clear(); });
        }

        [HarmonyPatch(typeof(PylonIndicator), "UpdateImages")]
        private static class Cargo
        {
            private static void Postfix(PylonIndicator __instance, Aircraft ___attachedAircraft) => Guard.Run("stores_cargo", () =>
            {
                if (Airframe.DriverOf(___attachedAircraft) == null || !(AccessTools.Field(typeof(PylonIndicator), "pylonElementSets")?.GetValue(__instance) is Array sets) || sets.Length != stations.Length) return;
                bool any = false; int left = 0;
                foreach (int bay in new[] { LeftBay, RightBay })
                    if (___attachedAircraft.weaponManager.HardpointsIndexes.TryGetValue(bay, out List<Weapon> crates)) { any |= crates.Any(c => c != null); left += crates.Where(c => c != null).Sum(c => c.ammo); }
                if (!any) return;                       // with the Combined bay loaded box 8 is that load's, and the game has coloured it already
                object box = sets.GetValue(CargoBox);
                AccessTools.Method(box.GetType(), "Update").Invoke(box, new object[] { left > 0 ? ThemeManager.Active.ColorTheme.AllClear : ThemeManager.Active.ColorTheme.Alert, true });
            });
        }

        /// <summary>The panel knows one engine a side, the jet. On rotors that one idles: show what lifts the aircraft, and say so when a rotor drive is lost.</summary>
        [HarmonyPatch(typeof(EngineTelemetry), "Update")]
        private static class Gauges
        {
            private const float FullN = 70000f;          // a loaded hover needs about 55 kN a side, the jet gives 36.5
            private static readonly Type gauge = AccessTools.Inner(typeof(EngineTelemetry), "Gauge"), state = AccessTools.Inner(typeof(EngineTelemetry), "EngineState");
            private static readonly System.Reflection.FieldInfo thrust = AccessTools.Field(typeof(EngineTelemetry), "thrustGauge"), rpm = AccessTools.Field(typeof(EngineTelemetry), "rpmGauge"),
                full = AccessTools.Field(gauge, "maxValue"), stage = AccessTools.Field(typeof(EngineTelemetry), "engineState");
            private static readonly System.Reflection.MethodInfo showThrust = AccessTools.Method(gauge, "UpdateThrust"), showRpm = AccessTools.Method(gauge, "UpdateRPM"), paint = AccessTools.Method(typeof(EngineTelemetry), "ApplyColor");

            private static void Postfix(EngineTelemetry __instance, Aircraft ___aircraft, IEngine ___engineInterface, float ___lastUpdate, TextMeshProUGUI ___statusDisplay)
            {
                if (___lastUpdate != Time.timeSinceLevelLoad || !(___engineInterface is Turbofan jet)) return;           // only when the game has just written its own numbers
                Conversion c = Conversion.Of(___aircraft);
                if (c == null) return;
                Guard.Run("engine_gauges", () =>
                {
                    int side = Array.FindIndex(c.Jets, j => j.Jet == jet);
                    if (side < 0) return;
                    RotorUnit rotor = c.Rotors[side];
                    object t = thrust.GetValue(__instance);
                    full.SetValue(t, FullN);
                    showThrust.Invoke(t, new object[] { Mathf.Max(rotor.Thrust, 0f) + c.Jets[side].Thrust });
                    showRpm.Invoke(rpm.GetValue(__instance), new object[] { Mathf.Max(rotor.Ratio, jet.GetRPMRatio()) });
                    bool lost = rotor.Broken || (c.Jets[side].Motor != null && Game.MotorHealth(c.Jets[side].Motor) <= 0f);
                    if (!lost || (int)stage.GetValue(__instance) == 2) return;
                    stage.SetValue(__instance, Enum.ToObject(state, 2));
                    paint.Invoke(__instance, new object[] { ThemeManager.Active.ColorTheme.Alert });
                    ___statusDisplay.text = "ROTOR FAIL";
                    Log.Event("rotor_lost_shown", "right", rotor.Right);
                });
            }
        }

        [HarmonyPatch(typeof(BootHandler), "Start")]
        private static class Boot
        {
            private static readonly AccessTools.FieldRef<BootHandler, VideoPlayer> player = AccessTools.FieldRefAccess<BootHandler, VideoPlayer>("bootVideoPlayer");

            private static void Prefix(BootHandler __instance) => Guard.Run("boot_video", () =>
            {
                if (!InOurs()) return;
                VideoClip film = Ours<VideoClip>("qs46_boot");
                if (film == null || film.length <= 0.0) { Log.Warn("boot_video_missing", "clip", film != null); return; }
                player(__instance).clip = film;           // the game sets the pace from the length of the clip
            });

            private static void Postfix(BootHandler __instance) => Guard.Run("boot_video_said", () =>
            {
                if (InOurs()) Log.Event("boot_screen", "waits", BootHandler.IsBooting, "clip", player(__instance).clip != null ? player(__instance).clip.name : "none");
            });
        }
    }
}
