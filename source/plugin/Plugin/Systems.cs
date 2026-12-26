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
        public static float Overspeed = 236f;                       // m/s, 850 km/h: a good third over level top speed, only a dive gets there

        [HarmonyPatch(typeof(SpeedGauge), nameof(SpeedGauge.Initialize))]
        private static class Flat
        {
            private static void Postfix(SpeedGauge __instance, Aircraft aircraft) => Guard.Run("overspeed_flat", () =>
            {
                if (Airframe.DriverOf(aircraft) != null) Game.SpeedLimit(__instance) = Overspeed;
            });
        }

        [HarmonyPatch(typeof(PhysicalSpeedGauge), nameof(PhysicalSpeedGauge.Initialize))]
        private static class Solid
        {
            private static void Postfix(PhysicalSpeedGauge __instance, Aircraft aircraft) => Guard.Run("overspeed_3d", () =>
            {
                if (Airframe.DriverOf(aircraft) != null) __instance.OverspeedThreshold = Overspeed;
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
                if (Airframe.DriverOf(aircraft) != null) Game.BrakeSign(__instance) = true;
            });
        }

        [HarmonyPatch(typeof(PhysicalThrottleGauge), nameof(PhysicalThrottleGauge.Initialize))]
        private static class Solid
        {
            private static void Prefix(PhysicalThrottleGauge __instance, Aircraft aircraft) => Guard.Run("airbrake_3d", () =>
            {
                if (Airframe.DriverOf(aircraft) != null) Game.BrakeSign3D(__instance) = true;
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

    /// <summary>No AI pilot of the game knows rotors that stop and fold: only players take off in it. The caller tests only Allowed and goes on.</summary>
    [HarmonyPatch(typeof(Airbase), nameof(Airbase.TrySpawnAircraft))]
    internal static class PlayersOnly
    {
        private static bool Prefix(Player player, AircraftDefinition definition, ref Airbase.TrySpawnResult __result)
        {
            if (player != null || definition == null || definition.unitPrefab == null || definition.unitPrefab.GetComponent<AircraftDriver>() == null) return true;
            __result = default;
            return false;
        }
    }
}
