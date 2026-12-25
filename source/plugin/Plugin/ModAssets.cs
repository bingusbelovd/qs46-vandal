using System;
using System.Collections.Generic;
using System.Linq;
using Mirage;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>The mod's loaded bundle and the definitions in it. Blueprinter loads the bundle; the plugin only looks it up.</summary>
    internal static class ModAssets
    {
        private static AssetBundle bundle;
        /// <summary>Only a part of the C-75 packages, so on purpose not in the encyclopedia.</summary>
        private const string Pallet = "qs46_cradle";

        public static List<AircraftDefinition> Aircraft { get; private set; } = new List<AircraftDefinition>();
        public static List<WeaponMount> Mounts { get; private set; } = new List<WeaponMount>();

        public static bool Find()
        {
            bundle = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(b => string.Equals(b.name, ModInfo.Bundle, StringComparison.OrdinalIgnoreCase));
            if (bundle == null) return false;
            Aircraft = bundle.LoadAllAssets<AircraftDefinition>().Where(a => a.unitPrefab != null).OrderBy(a => a.jsonKey, StringComparer.Ordinal).ToList();
            Mounts = bundle.LoadAllAssets<WeaponMount>().OrderBy(m => m.jsonKey, StringComparer.Ordinal).ToList();
            return true;
        }

        /// <summary>An asset by its project path, e.g. "Assets/Mod/Generated/qs46_probe.prefab"; null when absent.</summary>
        public static T Load<T>(string path) where T : UnityEngine.Object => bundle != null ? bundle.LoadAsset<T>(path) : null;

        public static T[] LoadAll<T>() where T : UnityEngine.Object => bundle.LoadAllAssets<T>();

        /// <summary>The project paths of everything that can be loaded by name, in lower case.</summary>
        public static string[] Files() => bundle.GetAllAssetNames();

        /// <summary>
        /// Is every definition of the bundle really in the game? Needs the encyclopedia entry, the network index (assigned when the
        /// encyclopedia loads) and, for units, a prefab hash nobody else uses: two prefabs with one hash spawn the wrong unit.
        /// </summary>
        public static int CheckRegistry()
        {
            int problems = 0;
            void Problem(string what, string key) { problems++; Log.Source.LogError($"[QS46Vandal] registry_{what} key={key}"); }
            ILookup<int, NetworkIdentity> hashes = Resources.FindObjectsOfTypeAll<NetworkIdentity>()
                .Where(n => n != null && n.PrefabHash != 0 && n.transform.parent == null && !n.gameObject.scene.IsValid()).ToLookup(n => n.PrefabHash);
            foreach (UnitDefinition d in bundle.LoadAllAssets<UnitDefinition>())
            {
                if (Encyclopedia.Lookup == null || !Encyclopedia.Lookup.TryGetValue(d.jsonKey, out UnitDefinition live) || live != d) Problem("missing", d.jsonKey);
                else if (((INetworkDefinition)d).LookupIndex == null) Problem("no_network_index", d.jsonKey);
                NetworkIdentity identity = d.unitPrefab != null ? d.unitPrefab.GetComponent<NetworkIdentity>() : null;
                if (identity == null) Problem("no_prefab", d.jsonKey);
                else if (identity.PrefabHash == 0 || hashes[identity.PrefabHash].Count() > 1) Problem("prefab_hash", d.jsonKey);
            }
            foreach (WeaponMount m in Mounts)
                if (m.jsonKey != Pallet && (Encyclopedia.WeaponLookup == null || !Encyclopedia.WeaponLookup.TryGetValue(m.jsonKey, out WeaponMount live) || live != m)) Problem("missing", m.jsonKey);
            return problems;
        }
    }
}
