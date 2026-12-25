using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace QS46Vandal
{
    /// <summary>
    /// Blueprinter loads every skin of a mod when the game starts and keeps it, 6 to 22 MB each, whether anybody flies it or not (Blueprinter's LiveryAddressableLocator). Here a skin's texture is let go at the
    /// start, read from the bundle when the first aircraft puts it on, shared by all that wear it, and let go again after the mission. A skin that cannot be found by name in the bundle is left alone.
    /// A skin can also bring its own metal and smoothness map and its own normal map (LiverySurfaces on the prefab); they come and go with it, and LiverySurface.cs puts them on.
    /// Purely local: which skin an aircraft wears is still the game's business, so every machine shows the same for its own, remote and AI aircraft, in the hangar and in the menus.
    /// </summary>
    internal static class SkinMemory
    {
        private sealed class Skin
        {
            /// <summary>Project paths in the bundle; null = the skin has no such map.</summary>
            public string Colour, MetallicPath, NormalPath;
            public Texture2D Metallic, Normal;
            public readonly HashSet<LiveryBehaviour> Wearers = new HashSet<LiveryBehaviour>();
        }

        private static readonly Dictionary<LiveryData, Skin> skins = new Dictionary<LiveryData, Skin>();
        private static readonly Dictionary<LiveryBehaviour, LiverySurface> surfaces = new Dictionary<LiveryBehaviour, LiverySurface>();
        private static readonly AccessTools.FieldRef<UnitPart, DamageMaterial> SkinOf = AccessTools.FieldRefAccess<UnitPart, DamageMaterial>("damageMaterial");

        public static void OnBundleReady()
        {
            string[] files = ModAssets.Files();
            string Find(string name) => string.IsNullOrEmpty(name) ? null : files.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
            foreach (LiveryData data in ModAssets.LoadAll<LiveryData>())
            {
                if (data.Texture == null || skins.ContainsKey(data)) continue;
                string path = Find(data.Texture.name);
                if (path == null) Log.Warn("skin_stays_loaded", "skin", data.name);
                skins[data] = new Skin { Colour = path };
            }
            foreach (KeyValuePair<LiveryData, Skin> s in skins) LetGo(s.Key, s.Value);
            foreach (Runtime.LiverySurfaces s in ModAssets.Aircraft.Select(a => a.unitPrefab.GetComponent<Runtime.LiverySurfaces>()).Where(s => s != null && s.livery != null))
                for (int i = 0; i < s.livery.Length; i++)
                {
                    Skin skin = skins.FirstOrDefault(x => x.Key.name == s.livery[i]).Value;
                    string metallic = Find(s.metallic[i]), normal = Find(s.normal[i]);
                    if (skin == null || metallic == null && !string.IsNullOrEmpty(s.metallic[i]) || normal == null && !string.IsNullOrEmpty(s.normal[i])) { Log.Error("skin_surface_missing", "skin", s.livery[i]); continue; }
                    skin.MetallicPath = metallic;
                    skin.NormalPath = normal;
                }
            SceneManager.sceneUnloaded += _ => Guard.Run("skins_after_mission", AfterMission);
            Log.Event("skins_waiting", "count", skins.Count(s => s.Value.Colour != null), "own_surface", skins.Count(s => s.Value.MetallicPath != null || s.Value.NormalPath != null));
        }

        private static bool Loaded(LiveryData data, Skin skin) => skin.Colour != null && data.Texture != null || skin.Metallic != null || skin.Normal != null;

        private static void LetGo(LiveryData data, Skin skin)
        {
            Texture2D colour = skin.Colour != null ? data.Texture : null, metallic = skin.Metallic, normal = skin.Normal;
            if (skin.Colour != null) data.Texture = null;
            skin.Metallic = skin.Normal = null;
            foreach (Texture2D t in new[] { colour, metallic, normal })
                if (t != null && !skins.Any(s => s.Key.Texture == t || s.Value.Metallic == t || s.Value.Normal == t)) Resources.UnloadAsset(t);       // two skins can share a map
        }

        private static void Load(LiveryData data, Skin skin)
        {
            float start = Time.realtimeSinceStartup;
            bool missing = false, read = false;
            void Map(string path, ref Texture2D map)
            {
                if (path == null || map != null) return;
                map = ModAssets.Load<Texture2D>(path);
                read = true;
                missing |= map == null;
            }
            Map(skin.Colour, ref data.Texture);
            Map(skin.MetallicPath, ref skin.Metallic);
            Map(skin.NormalPath, ref skin.Normal);
            if (missing) Log.Error("skin_missing", "skin", data.name);
            else if (read)
                Log.Event("skin_loaded", "skin", data.name, "size", Size(data.Texture), "metallic", Size(skin.Metallic), "normal", Size(skin.Normal), "ms", ((Time.realtimeSinceStartup - start) * 1000f).ToString("0"));
        }

        private static string Size(Texture2D t) => t != null ? t.width + "x" + t.height : "none";

        private static void AfterMission()
        {
            foreach (LiveryBehaviour b in surfaces.Keys.Where(b => b == null).ToList()) surfaces.Remove(b);
            foreach (KeyValuePair<LiveryData, Skin> s in skins)
            {
                s.Value.Wearers.RemoveWhere(b => b == null);
                if (s.Value.Wearers.Count > 0 || !Loaded(s.Key, s.Value)) continue;
                LetGo(s.Key, s.Value);
                Log.Event("skin_let_go", "skin", s.Key.name);
            }
        }

        /// <summary>After the game has put colour and gloss on. Also for a skin that is not ours (a player's own): it gets the aircraft's own surface back.</summary>
        private static void PutSurface(LiveryBehaviour wearer, Aircraft aircraft, LiveryData livery)
        {
            skins.TryGetValue(livery, out Skin skin);
            Texture2D metallic = skin?.Metallic, normal = skin?.Normal;
            if (!surfaces.TryGetValue(wearer, out LiverySurface surface))
            {
                if (metallic == null && normal == null) return;         // every aircraft of the game, and ours in a skin without own maps: nothing is touched
                surfaces[wearer] = surface = new LiverySurface();
            }
            int changed = surface.Put(SkinMaterials(aircraft), metallic, normal);
            if (changed > 0) Log.Event("skin_surface", "unit", aircraft.persistentID.Id, "skin", livery.name, "own", surface.Worn, "materials", changed);
        }

        /// <summary>The same instances that UnitPart.SetLivery has just painted.</summary>
        private static IEnumerable<Material> SkinMaterials(Aircraft aircraft)
        {
            foreach (UnitPart part in aircraft.partLookup)
                foreach (Renderer r in SkinOf(part).renderers)
                    if (r != null) yield return r.material;
        }

        [HarmonyPatch(typeof(LiveryBehaviour), "SetLivery")]
        private static class PutOn
        {
            private static void Prefix(LiveryBehaviour __instance, LiveryData livery) => Guard.Run("skin_put_on", () =>
            {
                if (livery == null || !skins.TryGetValue(livery, out Skin skin)) return;
                skin.Wearers.Add(__instance);
                Load(livery, skin);
            });

            private static void Postfix(LiveryBehaviour __instance, Aircraft ___aircraft, LiveryData livery) => Guard.Run("skin_surface", () =>
            {
                if (livery != null && ___aircraft != null) PutSurface(__instance, ___aircraft, livery);
            });
        }
    }
}
