using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What the machine that flies does about the Triton's target. It looks for none: the target is the one the pilot has given it, and it is let go as soon as he takes another weapon. No missile, no aircraft brings it out by itself; that is the Helion's work.
    /// Computer pilots do not get it by lot (<see cref="TritonGate"/>), but a mission can hand it to one. For him: may he count on it, and off to the side when he comes too close, for with an energy weapon the game flies straight at the target and never breaks off.
    /// </summary>
    internal sealed class TritonAi
    {
        private const float Every = .5f;                     // s
        private const int Enough = 30;                       // bolts, two seconds; below that the computer pilot does not start an attack with it
        private const float TooNear = 1500f, OutS = 15f, OutFar = 10000f, OutLeast = 60f;

        private readonly TritonBay bay;
        private float next;

        // the way out of an attack
        private float outUntil = -1f;
        private Vector3 outTo;
        private bool velocityWas, wasLocked;

        internal TritonAi(TritonBay bay) => this.bay = bay;

        // ------------------------------------------------------------------------------------------------ targets

        internal void Step()
        {
            float now = Time.timeSinceLevelLoad;
            if (now < next && next < now + 2f * Every) return;
            next = now + Every;
            Aircraft craft = bay.Craft;
            if (craft.NetworkHQ == null || craft.weaponManager == null) return;
            bool player = craft.Player != null, chosen = bay.Chosen;
            if (player && chosen) return;                                              // his target is his
            Unit want = null, has = bay.Turret.GetTarget();
            if (chosen)
            {
                List<Unit> list = craft.weaponManager.GetTargetList();
                want = list != null && list.Count > 0 && list[0] != null && !list[0].disabled ? list[0] : null;
            }
            if (ReferenceEquals(want, has) || want == null && has == null) return;
            craft.SetStationTurretTarget(bay.Station.Number, 0, want != null ? want.persistentID : PersistentID.None);      // for the turret alone: SetStationTargets would also write over the list of targets that the others know of this pilot
            Log.Event("triton_target", "id", craft.persistentID.Id, "target", want != null && want.definition != null ? want.definition.jsonKey : "none", "metres", want != null ? (want.transform.position - bay.transform.position).magnitude : 0f, "player", player);
        }

        /// <summary>The game's turret would pick a target for itself from what its detector sees, also with another weapon in the pilot's hand.</summary>
        [HarmonyPatch(typeof(Turret), "ChooseTarget")]
        private static class Picks
        {
            private static bool Prefix(Turret __instance, List<Unit> ___potentialTargets)
            {
                foreach (TritonBay b in TritonBay.Live)
                    if (ReferenceEquals(b.Turret, __instance)) { ___potentialTargets.Clear(); return false; }
                return true;
            }
        }

        // ------------------------------------------------------------------------------------------------ may the computer pilot count on it?

        /// <summary>
        /// The game asks the aircraft's own supply before it takes an energy weapon, and that has nothing to do with the Triton. So for the length of this one call the station is no energy weapon, and it is not in the list at all while its bank is locked or almost empty.
        /// Works before and after the patches of AiWeapons and HelionAi on the same method: all only hand in a shorter copy of the list.
        /// </summary>
        [HarmonyPatch(typeof(CombatAI), nameof(CombatAI.ChooseHQTarget))]
        private static class Choice
        {
            private static readonly List<WeaponStation> shown = new List<WeaponStation>(8);         // read by the game only while the call lasts

            private static void Prefix(Unit searcher, ref List<WeaponStation> stationList, out WeaponInfo __state)
            {
                __state = null;
                TritonBay b = TritonBay.Of(searcher);
                if (b is null || b.Station == null || stationList == null) return;
                if (b.Power.Locked || b.Power.Bolts < Enough || !b.Runs)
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
                if (TritonBay.Live.Count == 0) return;
                try { TritonBay b = TritonBay.Of(Combat.Craft(__instance)); if (!(b is null) && !(b.Ai is null)) b.Ai.Lead(__instance); }
                catch (Exception e) { Guard.Caught("triton_way_out", e); }
            }
        }

        private void Lead(AIPilotCombatModes mode)
        {
            Aircraft craft = bay.Craft; float now = Time.timeSinceLevelLoad;
            bool locked = bay.Power.Locked, emptied = locked && !wasLocked, chosen = bay.Runs && bay.Chosen;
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
                bool near = to.magnitude < TooNear;
                if (!near && !emptied) return;
                Vector3 line = Vector3.ProjectOnPlane(to, Vector3.up).normalized, nose = Vector3.ProjectOnPlane(craft.transform.forward, Vector3.up).normalized;
                if (line == Vector3.zero) line = nose;
                float side = Vector3.SignedAngle(line, nose, Vector3.up);
                outTo = Quaternion.AngleAxis(Mathf.Max(Mathf.Abs(side), OutLeast) * (side < 0f ? -1f : 1f), Vector3.up) * line;       // on the side of the nose, and never back towards the target
                outUntil = now + OutS;
                velocityWas = Combat.WayNotNose(mode);
                Log.Event("triton_way_out", "id", craft.persistentID.Id, "why", near ? "near" : "locked", "metres", to.magnitude, "nose_off", side);
            }
            Combat.Goal(mode) = craft.GlobalPosition() + outTo * OutFar;
            Combat.WayNotNose(mode) = true;
            Combat.Terrain(mode) = true;
        }
    }
}
