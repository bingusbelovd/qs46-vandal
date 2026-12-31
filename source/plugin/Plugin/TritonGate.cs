using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NuclearOption.SavedMission;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Who may have the Triton: only missions with event content, and there only players. The first is a flag of the game on the mount and comes with the bundle (aircraft list, server and hangar all ask for it); here it is only looked at, and put right with an error in the log should it be missing.
    /// The second: a computer pilot's weapons are drawn by lot from the very list a player chooses from. While the game draws, the Triton is not in that list. A mission's author can still hand it to one by name.
    /// </summary>
    internal static class TritonGate
    {
        private static readonly List<WeaponMount> Ours = new List<WeaponMount>();
        private static int drawing;

        internal static bool Is(WeaponMount m)
        {
            foreach (WeaponMount o in Ours) if (ReferenceEquals(o, m)) return true;
            return false;
        }

        /// <summary>From TritonBay.Install.</summary>
        internal static void Take(WeaponMount mount)
        {
            if (!Is(mount)) Ours.Add(mount);
            bool was = !mount.IsAllowed(false);
            if (!was) { Set(mount, "isEventContent"); Log.Error("triton_not_event_content", "id", mount.jsonKey, "note", "the flag was missing in the bundle, it is set now", "holds", !mount.IsAllowed(false)); }
            Log.Event("triton_gate", "id", mount.jsonKey, "event_in_bundle", was, "without_event", mount.IsAllowed(false), "with_event", mount.IsAllowed(true), "price", mount.emptyCost);
        }

        /// <summary>It does not work with this game: then nobody gets it. Else a stand-in gun without sound and flash would hang in the bay.</summary>
        internal static void Shut(WeaponMount mount)
        {
            Set(mount, "disabled");
            Log.Error("triton_shut", "id", mount.jsonKey, "note", "the Triton is off, everything else works", "holds", !mount.IsAllowed(true));
        }

        private static void Set(WeaponMount mount, string field) => AccessTools.Field(typeof(WeaponMount), field)?.SetValue(mount, true);

        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.SelectAIAircraftWeapons))]
        private static class Draw
        {
            private static void Prefix() => drawing++;
            private static void Finalizer() { if (drawing > 0) drawing--; }
        }

        [HarmonyPatch(typeof(WeaponChecker), nameof(WeaponChecker.GetAvailableWeaponsNonAlloc))]
        private static class List
        {
            private static void Postfix(List<WeaponMount> outAvailable)
            {
                if (drawing == 0 || outAvailable == null) return;
                for (int i = outAvailable.Count - 1; i >= 0; i--) if (Is(outAvailable[i])) outAvailable.RemoveAt(i);
            }
        }

        /// <summary>Test call "triton event" {on}: the mission that runs here allows event content, or not, as if its author had ticked it. In memory, for this mission only; on the host, before anybody joins and before the aircraft is there. Without "on" it only tells.</summary>
        internal static string Event(string json)
        {
            if (MissionManager.CurrentMission?.missionSettings == null) return "no mission";
            bool? on = string.IsNullOrEmpty(json) ? null : (bool?)Newtonsoft.Json.Linq.JObject.Parse(json)["on"];
            if (on.HasValue) MissionManager.CurrentMission.missionSettings.allowEventContent = on.Value;
            return "event_content=" + (MissionManager.AllowEventContent ? "1" : "0");
        }

        /// <summary>Test call "triton draw": n times what the game would hang under this aircraft for a computer pilot, without hanging it there; and whether a player's list has the Triton at this moment.</summary>
        internal static string Test(Aircraft craft, int n)
        {
            if (craft == null || craft.weaponManager == null || craft.NetworkHQ == null) return "no aircraft";
            var drawn = new SortedDictionary<string, int>(StringComparer.Ordinal); int triton = 0;
            for (int k = 0; k < n; k++)
                foreach (Loadout.Mount m in craft.weaponManager.SelectAIAircraftWeapons(null).mounts)
                {
                    WeaponMount w = m.MountType == MountType.Empty ? null : m.WeaponMount;
                    if (w == null || !w.jsonKey.StartsWith("qs46_", StringComparison.Ordinal)) continue;
                    drawn.TryGetValue(w.jsonKey, out int c); drawn[w.jsonKey] = c + 1;
                    if (Is(w)) triton++;
                }
            int listed = 0; var list = new List<WeaponMount>();
            foreach (HardpointSet s in craft.weaponManager.hardpointSets) { WeaponChecker.GetAvailableWeaponsNonAlloc(null, s, craft.NetworkHQ.GetNearestAirbase(craft.transform.position), craft.NetworkHQ, false, list); listed += list.Count(Is); }
            return FormattableString.Invariant($"draws={n} triton={triton} listed={listed} event_content={(MissionManager.AllowEventContent ? 1 : 0)} drawn={string.Join(";", drawn.Select(x => x.Key + ":" + x.Value))}");
        }
    }
}
