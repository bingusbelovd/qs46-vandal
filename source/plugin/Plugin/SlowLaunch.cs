using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>The quadcopter interceptors are light: above this speed the game's own weapon safety stays on for them, so HUD, trigger, AI and server agree without a rule of their own.</summary>
    internal static class SlowLaunch
    {
        /// <summary>m/s: 550 km/h, a little less than the interceptor flies itself; the lock lets go a little below it, so it does not flicker at the limit</summary>
        private const float Limit = 550f / 3.6f, Again = 535f / 3.6f;
        internal const string Round = "Interceptor Quadcopter";                                   // the unitName in aircraft/qs46_quad.json
        private static readonly ConditionalWeakTable<WeaponStation, object> locked = new ConditionalWeakTable<WeaponStation, object>();      // forgets stations of aircraft that are gone

        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.SafetyIsOn))]
        private static class Safety
        {
            private static void Postfix(WeaponStation __instance, Aircraft aircraft, ref bool __result)
            {
                if (__instance.WeaponInfo == null || aircraft == null || __instance.WeaponInfo.weaponName != Round) return;
                bool was = locked.TryGetValue(__instance, out _), now = aircraft.speed > (was ? Again : Limit);
                if (now != was) { if (now) locked.Add(__instance, null); else locked.Remove(__instance); }
                if (now) __result = true;
            }
        }

        /// <summary>A salvo asks the safety only once, at its start; the aircraft may be too fast for the later rounds. Only where the aircraft is flown: a client's launch passes through here on the server too.</summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.LaunchMount))]
        private static class Salvo
        {
            private static bool Prefix(WeaponStation __instance, Unit owner) =>
                !(owner is Aircraft a && a.LocalSim && __instance.WeaponInfo != null && __instance.WeaponInfo.weaponName == Round && __instance.SafetyIsOn(a));
        }

        /// <summary>The interceptor's motor has three stages. For one physics step between two of them the game counts the engine as off, and the seeker, which looks twice a second,
        /// would then destroy the round for being slower than its limit. So it only looks once the last stage is burnt out; from then on the game decides as for any missile.</summary>
        [HarmonyPatch(typeof(IRSeeker), "SlowChecks")]
        private static class Stages
        {
            private static readonly AccessTools.FieldRef<Missile, int> stage = AccessTools.FieldRefAccess<Missile, int>("motorStage");
            private static readonly System.Reflection.FieldInfo motors = AccessTools.Field(typeof(Missile), "motors");

            private static bool Prefix(Missile ___missile) =>
                ___missile == null || ___missile.GetWeaponInfo() == null || ___missile.GetWeaponInfo().weaponName != Round || stage(___missile) >= ((System.Array)motors.GetValue(___missile)).Length;
        }

        /// <summary>Without a lock the game's seeker aims far ahead of the round's own nose, which for an upright tube is straight up until the motor stops. When its guidance
        /// begins (it opens the fins then), such a round turns to where the target was last seen, or to where the aircraft points.</summary>
        [HarmonyPatch(typeof(Missile), nameof(Missile.DeployFins))]
        private static class NoLock
        {
            private static readonly AccessTools.FieldRef<IRSeeker, GlobalPosition> aim = AccessTools.FieldRefAccess<IRSeeker, GlobalPosition>("knownPos");
            private static readonly System.Reflection.FieldInfo source = AccessTools.Field(typeof(IRSeeker), "IRTarget"), wanted = AccessTools.Field(typeof(MissileSeeker), "targetUnit");

            private static void Postfix(Missile __instance)
            {
                if (__instance.GetWeaponInfo() == null || __instance.GetWeaponInfo().weaponName != Round || !__instance.TryGetComponent(out IRSeeker seeker) || source.GetValue(seeker) != null) return;
                Unit target = wanted.GetValue(seeker) as Unit;
                GlobalPosition from = __instance.GlobalPosition(), last = default;
                bool seen = target != null && __instance.NetworkHQ != null && __instance.NetworkHQ.TryGetKnownPosition(target, out last);
                Vector3 way = seen ? last - from : __instance.owner != null ? __instance.owner.transform.forward : __instance.transform.forward;
                aim(seeker) = from + way.normalized * 10000f;
                Log.Event("no_lock", "id", __instance.persistentID.Id, "to", seen ? "last_seen" : "ahead");
            }
        }
    }
}
