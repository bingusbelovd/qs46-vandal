using HarmonyLib;
using NuclearOption.SavedMission;

namespace QS46Vandal
{
    /// <summary>
    /// A mission saved with 1.0.2 holds six weapon sets for this aircraft, one from 1.1 to 1.5 nine, since 1.6 there are ten. The game throws a loadout of another length away and takes the default (WeaponManager.InitializeWeaponManager).
    /// The new sets are the last ones, so the old entries mean what they meant: the missing ones are added empty. Everyone who joins gets the loadout from the server, so it only matters there.
    /// </summary>
    [HarmonyPatch(typeof(SavedLoadout), nameof(SavedLoadout.CreateLoadout), typeof(WeaponManager))]
    internal static class LoadoutLength
    {
        private static void Postfix(WeaponManager weaponManager, Loadout __result) => Guard.Run("loadout_length", () =>
        {
            if (weaponManager == null || __result == null || __result.mounts == null || __result.mounts.Count == 0) return;         // none at all: the game's default is meant
            int had = __result.mounts.Count, want = weaponManager.hardpointSets.Length;
            if (had >= want || !Ours(weaponManager)) return;
            while (__result.mounts.Count < want) __result.mounts.Add(Loadout.Mount.Empty);
            Log.Info("loadout_longer", "had", had, "now", want);
        });

        /// <summary>The game asks with the prefab, before there is an aircraft.</summary>
        private static bool Ours(WeaponManager weapons) => weapons.GetComponentInParent<AircraftDriver>(true) != null;
    }
}
