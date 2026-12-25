using System.Linq;
using HarmonyLib;
using NuclearOption.SavedMission;

namespace QS46Vandal
{
    /// <summary>
    /// With a Vandal in its hold the C-75 keeps its forward drop bays: for the GX-5 power modules, without which its laser and its radar do not work, or for anything else that fits there.
    /// The game shuts all four drop bays as soon as the Cargo Bay holds something, because its own cargo may fill the whole floor. The folded Vandal ends at z 1.2, the frame of the forward bays begins at 2.5 and
    /// a power module at 2.8 (metres from the middle of the C-75). The rear bays lie under the Vandal and stay shut.
    ///
    /// Menu, mission editor and server all ask this one method. For the hold to be open to a Vandal while the forward bays are in use, it has to be open to the game's own cargo too: if that is chosen, it is the
    /// forward bays that are emptied, by the game's own rule.
    /// </summary>
    [HarmonyPatch(typeof(HardpointSet), nameof(HardpointSet.BlockedByOtherHardpoint))]
    internal static class FrontBays
    {
        private const string Carrier = "CargoJet1", Name = "Forward Drop Bays";
        private const int Hold = 0, Front = 1;
        private static bool known;

        /// <summary>From Plugin.OnBundleReady. If a game update or another mod has moved the bays, the game's rule stays as it is.</summary>
        internal static void Install()
        {
            AircraftDefinition c75 = Encyclopedia.Lookup != null && Encyclopedia.Lookup.TryGetValue(Carrier, out UnitDefinition d) ? d as AircraftDefinition : null;
            HardpointSet[] sets = c75 != null && c75.unitPrefab != null ? c75.unitPrefab.GetComponent<Aircraft>().weaponManager.hardpointSets : null;
            known = sets != null && sets.Length > Front && sets[Front].name == Name && Holds(sets[Hold]);
            if (known) Log.Event("front_bays", "open", true);
            else Log.Source.LogWarning("[QS46Vandal] front_bays open=False: the C-75's bays are not where they were, with a Vandal aboard they stay shut");
        }

        private static bool Holds(HardpointSet set) => set.weaponOptions.Any(IsVandal);
        private static bool IsVandal(WeaponMount m) => m != null && m.prefab != null && m.prefab.TryGetComponent(out CarriedVandal _);

        private static void Postfix(HardpointSet __instance, Loadout loadout, ref bool __result)
        {
            if (!known || !__result) return;
            bool open = false;
            Guard.Run("front_bays", () =>
            {
                if (Holds(__instance)) open = OnlyBlockedBy(Front, __instance, loadout);
                else if (__instance.name == Name && loadout.mounts.Count > Hold && IsVandal(loadout.mounts[Hold].WeaponMount)) open = OnlyBlockedBy(Hold, __instance, loadout);
            });
            if (open) __result = false;
        }

        private static bool OnlyBlockedBy(int one, HardpointSet set, Loadout loadout)
        {
            for (int i = 0; i < loadout.mounts.Count; i++)
                if (i != one && loadout.mounts[i].MountType != MountType.Empty && set.precludingHardpointSets.Contains((byte)i)) return false;
            return true;
        }
    }
}
