using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What the Helion does by itself, on the machine that flies the aircraft. It picks targets while no player holds it: missiles that come at us, at the C-75 that dropped us or at a friend close by; for the computer pilot also the nearest hostile aircraft.
    /// It tells the computer pilot when it may count on the laser, and leads it off to the side when it comes too close: with an energy weapon the game flies straight at the target and never breaks off.
    /// </summary>
    internal sealed class HelionAi
    {
        private const float Every = .5f;                     // s
        private const float Reach = 20000f, PlayerReach = 10000f, CraftReach = 15000f, Friends = 4000f;      // m: missiles for the computer and for a player, aircraft, how near a friend is worth it
        private const float Wide = 44f, High = 24f;          // degrees: a hair inside the field of the heads
        private const int Enough = 8;                        // pulses, below that the computer pilot does not start an attack with it
        private const float TooNear = 3000f, TooNearOther = 1500f, OutS = 15f, OutFar = 10000f, OutLeast = 60f;

        private readonly HelionBay bay;
        private float next;
        private bool ours;                                   // the target the turret has now was set here

        // the way out of an attack
        private float outUntil = -1f;
        private Vector3 outTo;
        private bool velocityWas, wasLocked;

        internal HelionAi(HelionBay bay) => this.bay = bay;

        // ------------------------------------------------------------------------------------------------ targets

        internal void Step()
        {
            float now = Time.timeSinceLevelLoad;
            if (now < next && next < now + 2f * Every) return;
            next = now + Every;
            Aircraft craft = bay.Craft; FactionHQ hq = craft.NetworkHQ;
            if (hq == null || craft.weaponManager == null) return;
            bool player = craft.Player != null, chosen = craft.weaponManager.currentWeaponStation == bay.Station;
            if (player && chosen) { ours = false; return; }                            // his target is his
            bool may = !player || !GameManager.IsLocalAircraft(craft) || SceneSingleton<CombatHUD>.i == null || SceneSingleton<CombatHUD>.i.turretAutoControl;     // "hold fire"
            Unit want = may ? Threat(craft, hq, player ? PlayerReach : Reach) : null;
            if (want == null && !player)
            {
                if (chosen)                                                            // the pilot attacks with it: back to his target when the missile is dealt with
                {
                    List<Unit> list = craft.weaponManager.GetTargetList();
                    want = list != null && list.Count > 0 && list[0] != null && !list[0].disabled ? list[0] : null;
                }
                else want = Nearest(craft, hq);
            }
            Unit has = bay.Turret.GetTarget();
            if (want == null && !ours && !(player && has != null && !(has is Missile))) return;        // whatever the game has given it stays; but what a player had targeted before he took another weapon is let go, unless it is a missile
            if (ReferenceEquals(want, has) || want == null && has == null) { ours = want != null; return; }
            craft.SetStationTurretTarget(bay.Station.Number, 0, want != null ? want.persistentID : PersistentID.None);      // for the turret alone: SetStationTargets would also write over the list of targets that the others know of this pilot
            ours = want != null;
            Log.Event("helion_target", "id", craft.persistentID.Id, "target", want != null && want.definition != null ? want.definition.jsonKey : "none", "metres", want != null ? (want.transform.position - Here).magnitude : 0f, "player", player);
        }

        private Vector3 Here => bay.transform.position;

        /// <summary>The missile that is there first: at us, at the C-75 that dropped us, or at a friend near us.</summary>
        private Unit Threat(Aircraft craft, FactionHQ hq, float reach)
        {
            Aircraft carrier = CarriedVandal.CarrierOf(craft);
            Unit best = null; float soonest = float.MaxValue;
            foreach (KeyValuePair<PersistentID, TrackingInfo> t in hq.trackingDatabase)
            {
                if (!t.Value.TryGetUnit(out Unit u) || !(u is Missile m) || !Hostile(m, hq)) continue;
                if (!m.targetID.TryGetUnit(out Unit victim) || victim == null || victim.disabled) continue;
                bool own = ReferenceEquals(victim, craft) || carrier != null && ReferenceEquals(victim, carrier);
                if (!own && (victim.NetworkHQ != hq || !FastMath.InRange(victim.transform.position, Here, Friends))) continue;
                float time = (victim.transform.position - m.transform.position).magnitude / Mathf.Max(m.speed, 50f);
                if (time >= soonest || !Seen(m, hq, reach)) continue;
                best = m; soonest = time;
            }
            return best;
        }

        private Unit Nearest(Aircraft craft, FactionHQ hq)
        {
            Unit best = null; float nearest = CraftReach;
            foreach (KeyValuePair<PersistentID, TrackingInfo> t in hq.trackingDatabase)
            {
                if (!t.Value.TryGetUnit(out Unit u) || !(u is Aircraft a) || !Hostile(a, hq)) continue;
                float far = (a.transform.position - Here).magnitude;
                if (far >= nearest || a.radarAlt < 5f && a.speed < 30f || !Seen(a, hq, nearest)) continue;      // one that stands on the ground is no fight in the air
                best = a; nearest = far;
            }
            return best;
        }

        private static bool Hostile(Unit u, FactionHQ hq) => u != null && !u.disabled && u.NetworkHQ != null && u.NetworkHQ != hq;

        /// <summary>In the field of the heads, near enough, its place known, and no hill in between.</summary>
        private bool Seen(Unit u, FactionHQ hq, float reach)
        {
            Vector3 d = u.transform.position - Here;
            if (d.sqrMagnitude > reach * reach) return false;
            d = bay.transform.InverseTransformDirection(d);
            if (Mathf.Abs(Mathf.Atan2(d.x, d.z)) * Mathf.Rad2Deg > Wide || Mathf.Abs(Mathf.Atan2(d.y, Mathf.Sqrt(d.x * d.x + d.z * d.z))) * Mathf.Rad2Deg > High) return false;
            return hq.IsTargetPositionAccurate(u, 100f) && u.LineOfSight(Here, 1000f);
        }

        /// <summary>The heads have been picking for themselves; the game would pick again at the end of every target, among what its own detector saw, and wipe ours.</summary>
        [HarmonyPatch(typeof(Turret), "ChooseTarget")]
        private static class Picks
        {
            private static bool Prefix(Turret __instance, List<Unit> ___potentialTargets)
            {
                foreach (HelionBay b in HelionBay.Live)
                    if (ReferenceEquals(b.Turret, __instance)) { ___potentialTargets.Clear(); return false; }
                return true;
            }
        }

        // ------------------------------------------------------------------------------------------------ may the computer pilot count on it?

        /// <summary>
        /// The game asks the aircraft's own supply before it takes an energy weapon, and that has nothing to do with the Helion. So for the length of this one call the station is no energy weapon, and it is not in the list at all while its bank is locked or almost empty.
        /// Works before and after the patch of AiWeapons on the same method: both only hand in a shorter copy of the list.
        /// </summary>
        [HarmonyPatch(typeof(CombatAI), nameof(CombatAI.ChooseHQTarget))]
        private static class Choice
        {
            private static readonly List<WeaponStation> shown = new List<WeaponStation>(8);         // read by the game only while the call lasts

            private static void Prefix(Unit searcher, ref List<WeaponStation> stationList, out WeaponInfo __state)
            {
                __state = null;
                HelionBay b = HelionBay.Of(searcher);
                if (b is null || b.Station == null || stationList == null) return;
                if (b.Power.Locked || b.Power.Pulses < Enough || !b.Runs)
                {
                    shown.Clear();
                    foreach (WeaponStation s in stationList) if (s != b.Station) shown.Add(s);
                    stationList = shown;
                    return;
                }
                WeaponInfo info = b.Station.WeaponInfo;
                if (info == null || !info.energy) return;
                info.energy = false; __state = info;
            }

            private static void Finalizer(WeaponInfo __state) { if (__state != null) __state.energy = true; }
        }

        // ------------------------------------------------------------------------------------------------ the way out

        /// <summary>Private fields of the game's combat state. Used behind Guard.Caught only.</summary>
        private static class Combat
        {
            public static readonly AccessTools.FieldRef<AIPilotCombatModes, Unit> Target = AccessTools.FieldRefAccess<AIPilotCombatModes, Unit>(Game.Need(typeof(AIPilotCombatModes), "currentTarget"));
            public static readonly AccessTools.FieldRef<AIPilotCombatModes, bool> Terrain = AccessTools.FieldRefAccess<AIPilotCombatModes, bool>(Game.Need(typeof(AIPilotCombatModes), "followTerrain")),
                WayNotNose = AccessTools.FieldRefAccess<AIPilotCombatModes, bool>(Game.Need(typeof(AIPilotCombatModes), "aimVelocity"));
            public static readonly AccessTools.FieldRef<PilotBaseState, GlobalPosition> Goal = AccessTools.FieldRefAccess<PilotBaseState, GlobalPosition>(Game.Need(typeof(PilotBaseState), "destination"));
            public static readonly AccessTools.FieldRef<PilotBaseState, Aircraft> Craft = AccessTools.FieldRefAccess<PilotBaseState, Aircraft>(Game.Need(typeof(PilotBaseState), "aircraft"));
        }

        /// <summary>After the game's own attack and before its evasion, which still has the last word.</summary>
        [HarmonyPatch(typeof(AIPilotCombatModes), "RunAttackMode")]
        private static class Attack
        {
            private static void Postfix(AIPilotCombatModes __instance)
            {
                if (HelionBay.Live.Count == 0) return;
                try { HelionBay b = HelionBay.Of(Combat.Craft(__instance)); if (!(b is null) && !(b.Ai is null)) b.Ai.Lead(__instance); }
                catch (Exception e) { Guard.Caught("helion_way_out", e); }
            }
        }

        private void Lead(AIPilotCombatModes mode)
        {
            Aircraft craft = bay.Craft; float now = Time.timeSinceLevelLoad;
            bool locked = bay.Power.Locked, emptied = locked && !wasLocked, chosen = bay.Runs && craft.weaponManager != null && craft.weaponManager.currentWeaponStation == bay.Station;
            wasLocked = locked;
            if (outUntil > now + OutS) outUntil = -1f;                                 // a new mission began in between
            if (outUntil > 0f && (!chosen || now > outUntil))                           // over, or the pilot has taken another weapon: with that one the game knows what to do
            {
                outUntil = -1f; Combat.WayNotNose(mode) = velocityWas;
            }
            if (!chosen) return;
            if (outUntil < 0f)
            {
                Unit target = Combat.Target(mode);
                if (target == null || target.disabled) return;
                Vector3 to = target.transform.position - craft.transform.position;
                bool near = to.magnitude < (target is Aircraft ? TooNear : TooNearOther);
                if (!near && !emptied) return;
                Vector3 line = Vector3.ProjectOnPlane(to, Vector3.up).normalized, nose = Vector3.ProjectOnPlane(craft.transform.forward, Vector3.up).normalized;
                if (line == Vector3.zero) line = nose;
                float side = Vector3.SignedAngle(line, nose, Vector3.up);
                outTo = Quaternion.AngleAxis(Mathf.Max(Mathf.Abs(side), OutLeast) * (side < 0f ? -1f : 1f), Vector3.up) * line;       // on the side of the nose, and never back towards the target
                outUntil = now + OutS;
                velocityWas = Combat.WayNotNose(mode);
                Log.Event("helion_way_out", "id", craft.persistentID.Id, "why", near ? "near" : "locked", "metres", to.magnitude, "nose_off", side);
            }
            Combat.Goal(mode) = craft.GlobalPosition() + outTo * OutFar;
            Combat.WayNotNose(mode) = true;
            Combat.Terrain(mode) = true;
        }
    }
}
