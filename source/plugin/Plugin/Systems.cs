using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>Feeds the game's own angle gauge ("WING 90°") with the nacelles: -20 = back, 0 = upright, 90 = forward. Sits on the prefab, because the gauge asks for it before the first physics step.</summary>
    public sealed class NacelleGauge : MonoBehaviour, IWingAngleGauge
    {
        private TiltDriver driver;
        private int left = -1, right = -1;
        /// <summary>The wished angle as the gauge reads it: 0 at the lower limit, 1 at the upper. Our own customAxis1 is 0 at upright and below 0 behind it.</summary>
        internal readonly ControlInputs Wish = new ControlInputs();
        private Aircraft craft;

        public float GetWingAngle()
        {
            if (driver == null)
            {
                driver = GetComponent<TiltDriver>();
                if (driver == null || driver.Count == 0) return 0f;
                left = driver.Find("engine_L"); right = driver.Find("engine_R");
            }
            Told();
            return left < 0 || right < 0 ? 0f : 0.5f * (driver.Angle(left) + driver.Angle(right));
        }

        /// <summary>The gauge asks for the angle in every picture, so its wish is at most one picture old.</summary>
        internal ControlInputs Told()
        {
            if (craft == null) craft = GetComponent<Aircraft>();
            Wish.customAxis1 = Mathf.InverseLerp(Nacelles.Back, Nacelles.Forward, craft.GetInputs().customAxis1 * Nacelles.Forward);
            return Wish;
        }

        public float GetLowerAngleLimit() => Nacelles.Back;
        public float GetUpperAngleLimit() => Nacelles.Forward;
    }

    /// <summary>The borrowed instruments warn of overspeed at the limit of a slow tiltwing; here the limit is this aircraft's own.</summary>
    internal static class SpeedLimits
    {
        private static SpeedGauge flat;
        private static PhysicalSpeedGauge solid;
        private static AircraftDriver of;

        /// <summary>The limit belongs to the engine, and the solid gauge is set up before the game has hung in the loadout: so the instruments are told again whenever the engine is known.</summary>
        public static void Tell(AircraftDriver d)
        {
            if (d == null || !ReferenceEquals(of, d)) return;
            float limit = EngineTuning.Of(d.Engine).Overspeed;
            if (flat != null) Game.SpeedLimit(flat) = limit;
            if (solid != null) solid.OverspeedThreshold = limit;
        }

        [HarmonyPatch(typeof(SpeedGauge), nameof(SpeedGauge.Initialize))]
        private static class Flat
        {
            private static void Postfix(SpeedGauge __instance, Aircraft aircraft) => Guard.Run("overspeed_flat", () =>
            {
                if (!(Airframe.DriverOf(aircraft) is AircraftDriver d)) return;
                flat = __instance; of = d;
                Tell(d);
            });
        }

        [HarmonyPatch(typeof(PhysicalSpeedGauge), nameof(PhysicalSpeedGauge.Initialize))]
        private static class Solid
        {
            private static void Postfix(PhysicalSpeedGauge __instance, Aircraft aircraft) => Guard.Run("overspeed_3d", () =>
            {
                if (!(Airframe.DriverOf(aircraft) is AircraftDriver d)) return;
                solid = __instance; of = d;
                Tell(d);
            });
        }
    }

    /// <summary>The borrowed throttle gauge comes from an aircraft without an air brake and shows "0%" there. Here the flaperons open at throttle 0, by the same rule as the gauge's own "AIRBRAKE".
    /// Before Initialize, because the 3D gauge writes its text in it.</summary>
    internal static class BrakeSign
    {
        [HarmonyPatch(typeof(ThrottleGauge), nameof(ThrottleGauge.Initialize))]
        private static class Flat
        {
            private static void Prefix(ThrottleGauge __instance, Aircraft aircraft) => Guard.Run("airbrake_flat", () =>
            {
                if (Airframe.DriverOf(aircraft) == null) return;
                Game.BrakeSign(__instance) = true;
                BurnerMarks.New(__instance);
            });
        }

        [HarmonyPatch(typeof(PhysicalThrottleGauge), nameof(PhysicalThrottleGauge.Initialize))]
        private static class Solid
        {
            private static void Prefix(PhysicalThrottleGauge __instance, Aircraft aircraft) => Guard.Run("airbrake_3d", () =>
            {
                if (Airframe.DriverOf(aircraft) == null) return;
                Game.BrakeSign3D(__instance) = true;
                BurnerMarks.New(__instance);
            });
        }
    }

    /// <summary>
    /// The marks of the game's own fighters on the throttle gauge: percent of dry thrust, "MIL", "AFTERBURNER" with its own percent, and a line where the burner begins.  "AB" because the long word runs into the angle gauge of the nacelles. Only while the burner can be lit. On rotors the same lever pulls the
    /// rotors, and the word would be a lie there; so the gauge changes with the aircraft, between two looks at the lever.
    /// </summary>
    internal static class BurnerMarks
    {
        // name, name shown, percent shown, from, to: as on the throttle gauge of the game's small fighter. Its colours need exactly four.
        private static readonly (string name, bool named, bool percent, float from, float to)[] regions =
        {
            ("AIRBRAKE", true, false, 0f, 0f), ("DRY", false, true, 0.01f, EngineTuning.DryEnd), ("MIL", true, false, EngineTuning.DryEnd, EngineTuning.BurnerFrom), ("AB ", true, true, EngineTuning.BurnerFrom, 1f),
        };
        private static readonly Vector3 lineTurn = new Vector3(0f, 0f, (EngineTuning.BurnerFrom + 0.01f) * 26f - 13f);         // degrees, the gauges' own rule

        private static class Stock
        {
            public static readonly System.Type Region = AccessTools.Inner(typeof(ThrottleGauge), "ThrottleRegion") ?? throw new System.MissingMemberException("ThrottleGauge", "ThrottleRegion");
            public static readonly System.Reflection.FieldInfo Regions = Game.Need(typeof(ThrottleGauge), "throttleRegions"), Current = Game.Need(typeof(ThrottleGauge), "currentRegion");
            public static readonly AccessTools.FieldRef<ThrottleGauge, bool> Burner = AccessTools.FieldRefAccess<ThrottleGauge, bool>(Game.Need(typeof(ThrottleGauge), "afterburner"));
            public static readonly AccessTools.FieldRef<ThrottleGauge, float> Drawn = AccessTools.FieldRefAccess<ThrottleGauge, float>(Game.Need(typeof(ThrottleGauge), "throttlePrev"));
            public static readonly AccessTools.FieldRef<ThrottleGauge, Transform> Line = AccessTools.FieldRefAccess<ThrottleGauge, Transform>(Game.Need(typeof(ThrottleGauge), "throttleBoundaryPivot")),
                Reading = AccessTools.FieldRefAccess<ThrottleGauge, Transform>(Game.Need(typeof(ThrottleGauge), "throttleReadingPivot"));
            public static readonly System.Reflection.MethodInfo Colours = AccessTools.Method(typeof(ThrottleGauge), "UpdateGradient") ?? throw new System.MissingMethodException("ThrottleGauge", "UpdateGradient");
        }

        private static class Stock3D
        {
            public static readonly AccessTools.FieldRef<PhysicalThrottleGauge, bool> Burner = AccessTools.FieldRefAccess<PhysicalThrottleGauge, bool>(Game.Need(typeof(PhysicalThrottleGauge), "afterburner"));
            public static readonly AccessTools.FieldRef<PhysicalThrottleGauge, PhysicalThrottleGauge.ThrottleRegion[]> Regions = AccessTools.FieldRefAccess<PhysicalThrottleGauge, PhysicalThrottleGauge.ThrottleRegion[]>(Game.Need(typeof(PhysicalThrottleGauge), "throttleRegions"));
            public static readonly AccessTools.FieldRef<PhysicalThrottleGauge, float> Drawn = AccessTools.FieldRefAccess<PhysicalThrottleGauge, float>(Game.Need(typeof(PhysicalThrottleGauge), "throttlePrev")),
                Written = AccessTools.FieldRefAccess<PhysicalThrottleGauge, float>(Game.Need(typeof(PhysicalThrottleGauge), "textThrottlePrev"));
            public static readonly AccessTools.FieldRef<PhysicalThrottleGauge, int> Mode = AccessTools.FieldRefAccess<PhysicalThrottleGauge, int>(Game.Need(typeof(PhysicalThrottleGauge), "lastTextMode"));
            public static readonly AccessTools.FieldRef<PhysicalThrottleGauge, Transform> Line = AccessTools.FieldRefAccess<PhysicalThrottleGauge, Transform>(Game.Need(typeof(PhysicalThrottleGauge), "throttleBoundaryPivot"));
            public static readonly System.Reflection.MethodInfo Colours = AccessTools.Method(typeof(PhysicalThrottleGauge), "UpdateGradient") ?? throw new System.MissingMethodException("PhysicalThrottleGauge", "UpdateGradient");
        }

        private static ThrottleGauge flat;
        private static PhysicalThrottleGauge solid;
        private static bool flatOn, solidOn;
        private static GameObject line;
        /// <summary>For the tests: the borrowed line of the flat gauge.</summary>
        internal static bool LineShown => line != null && line.activeSelf;

        /// <summary>The borrowed gauges come without marks.</summary>
        public static void New(ThrottleGauge g) { flat = g; flatOn = false; line = null; }
        public static void New(PhysicalThrottleGauge g) { solid = g; solidOn = false; }

        /// <summary>In every physics step, for the player's own aircraft. Does something only when the burner's readiness or the setting of the gauges changes.</summary>
        public static void Show(bool on)
        {
            if (flatOn != on && flat != null) Flat(on);
            if (solidOn != on && solid != null) Solid(on);
            bool drawn = flatOn && PlayerSettings.gauges;           // the player may switch the gauges on or off in flight; the game then takes care of its own parts of the flat gauge only, not of the borrowed line
            if (line != null && line.activeSelf != drawn) line.SetActive(drawn);
        }

        private static void Flat(bool on)
        {
            flatOn = on;                                            // first: a gauge that cannot be changed is not tried again in every step
            Guard.Run("burner_marks_flat", () =>
            {
                System.Array list = System.Array.CreateInstance(Stock.Region, on ? regions.Length : 0);
                for (int i = 0; i < list.Length; i++)
                {
                    object r = System.Activator.CreateInstance(Stock.Region, true);
                    void Set(string field, object value) => Game.Need(Stock.Region, field).SetValue(r, value);
                    Set("name", regions[i].name); Set("showName", regions[i].named); Set("showPercent", regions[i].percent); Set("start", regions[i].from); Set("end", regions[i].to);
                    list.SetValue(r, i);
                }
                Stock.Regions.SetValue(flat, list);
                Stock.Current.SetValue(flat, null);                 // it would go on showing the last one
                Stock.Burner(flat) = on;
                Stock.Colours.Invoke(flat, null);
                Stock.Drawn(flat) = -1f;                            // draws itself anew with the next picture
                if (on && line == null) line = Borrow(flat);        // shown or not: Show, right after this
            });
        }

        /// <summary>The flat gauge of an aircraft without a burner has no line. This is the one of the game's fighter, at the same place beside the reading.</summary>
        private static GameObject Borrow(ThrottleGauge ours)
        {
            foreach (ThrottleGauge g in Resources.FindObjectsOfTypeAll<ThrottleGauge>())
            {
                if (g == ours || !(Stock.Line(g) is RectTransform from) || from == null || !(Stock.Reading(g) is RectTransform beside) || beside == null || !(Stock.Reading(ours) is RectTransform own)) continue;
                GameObject copy = Object.Instantiate(from.gameObject, ours.transform, false);
                copy.name = "burner_line";
                ((RectTransform)copy.transform).anchoredPosition3D = own.anchoredPosition3D + (from.anchoredPosition3D - beside.anchoredPosition3D);
                copy.transform.localEulerAngles = lineTurn;
                return copy;
            }
            Log.Warn("burner_line_missing");
            return null;
        }

        private static void Solid(bool on)
        {
            solidOn = on;
            Guard.Run("burner_marks_3d", () =>
            {
                var list = new PhysicalThrottleGauge.ThrottleRegion[on ? regions.Length : 0];
                for (int i = 0; i < list.Length; i++) list[i] = new PhysicalThrottleGauge.ThrottleRegion { name = regions[i].name, showName = regions[i].named, showPercent = regions[i].percent, start = regions[i].from, end = regions[i].to };
                Stock3D.Regions(solid) = list;
                Stock3D.Burner(solid) = on;
                Transform pivot = Stock3D.Line(solid);              // a gauge made without a burner may have none; it then keeps the words alone
                if (pivot != null) pivot.localEulerAngles = lineTurn;
                Stock3D.Colours.Invoke(solid, null);
                solid.Show(PlayerSettings.gauges);                  // shows the line, or not
                Stock3D.Drawn(solid) = Stock3D.Written(solid) = -1f; Stock3D.Mode(solid) = int.MinValue;
            });
        }
    }

    /// <summary>The borrowed tilt gauge draws the nacelle of the aircraft it comes from; here it is this aircraft's own, and the wish comes from NacelleGauge. Same size and same hinge point in the picture, so nothing else changes.</summary>
    internal static class TiltIcon
    {
        private const string File = "Assets/Mod/Generated/hud/qs46_tilt_icon.png";
        private static Texture2D picture;
        private static Sprite sprite;

        private static bool Ready()
        {
            if (picture == null) picture = ModAssets.Load<Texture2D>(File);
            if (picture == null) { Log.Warn("tilt_icon_missing", "file", File); return false; }      // the borrowed one stays
            if (sprite == null) sprite = Sprite.Create(picture, new Rect(0f, 0f, picture.width, picture.height), new Vector2(.5f, .5f), 100f, 0, SpriteMeshType.FullRect);
            return true;
        }

        [HarmonyPatch(typeof(WingAngleGauge), nameof(WingAngleGauge.Initialize))]
        private static class Flat
        {
            private static void Postfix(WingAngleGauge __instance, Aircraft aircraft) => Guard.Run("tilt_icon_flat", () =>
            {
                if (Airframe.DriverOf(aircraft) == null) return;
                if (aircraft.TryGetComponent(out NacelleGauge g)) Game.TiltWish(__instance) = g.Told();
                if (!Ready()) return;
                Game.TiltIcon(__instance).GetComponent<UnityEngine.UI.Image>().sprite = sprite;
            });
        }

        [HarmonyPatch(typeof(PhysicalWingAngleGauge), nameof(PhysicalWingAngleGauge.Initialize))]
        private static class Solid
        {
            private static void Postfix(PhysicalWingAngleGauge __instance, Aircraft aircraft) => Guard.Run("tilt_icon_3d", () =>
            {
                if (Airframe.DriverOf(aircraft) == null) return;
                if (aircraft.TryGetComponent(out NacelleGauge g)) Game.TiltWish3D(__instance) = g.Told();
                if (!Ready()) return;
                Game.TiltIcon3D(__instance).GetComponentInChildren<MeshRenderer>(true).SetBaseMap(picture);
            });
        }
    }

    /// <summary>
    /// No AI pilot of the game knows rotors that stop and fold. DepartState flies the start for them; should its patch not be in place (a game update, another mod), such an aircraft would stand on the pad for ever, and then only players
    /// take off in it. The caller tests only Allowed and goes on.
    /// </summary>
    [HarmonyPatch(typeof(Airbase), nameof(Airbase.TrySpawnAircraft))]
    internal static class PlayersOnly
    {
        private static bool Prefix(Player player, AircraftDefinition definition, ref Airbase.TrySpawnResult __result)
        {
            if (player != null || definition == null || definition.unitPrefab == null || definition.unitPrefab.GetComponent<AircraftDriver>() == null) return true;
            if (DepartState.Installed) return true;
            __result = default;
            return false;
        }
    }
}
