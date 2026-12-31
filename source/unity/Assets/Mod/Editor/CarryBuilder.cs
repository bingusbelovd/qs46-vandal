using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NOKit.Editor;
using QS46Vandal.Runtime;
using UnityEditor;
using UnityEngine;

namespace QS46Vandal.Editor
{
    /// <summary>
    /// The QS-46 as cargo of the C-75: for every package in art/c75/packages.json a prefab, a WeaponInfo and a WeaponMount, entered in the encyclopedia and in the hold's weapon set. Written by art/c75/make_packages.py,
    /// which also works out prices and masses, so nothing is calculated here.
    /// The prefabs hold data only. The picture of the folded aircraft is put together in the game from the aircraft's own meshes: baked in here it would lie in the bundle eight times, and it could differ from the aircraft.
    /// </summary>
    public static class CarryBuilder
    {
        private const string Folder = "carry/";

        // after the kit's mounts (900: the cradle is one) and the aircraft (1000)
        [NOKitBuilder(1100)]
        public static void Build()
        {
            JObject doc = Read("packages.json");
            Sprite icon = Icon();
            TextAsset pose = Kit.Load<TextAsset>(Kit.WriteText(Folder + Kit.Prefix + "fold_pose.json", File.ReadAllText(Source("fold_pose.json"))));
            JArray liveries = (JArray)JObject.Parse(File.ReadAllText(Path.Combine(StockIndex.Root, "aircraft", (string)doc["aircraft"] + ".json")))["visuals"]["liveries"];
            string[] Maps(string kind) => liveries.Select(l => Path.GetFileNameWithoutExtension((string)l[kind] ?? "")).ToArray();
            string cradlePath = $"{Kit.GeneratedDir}/{Kit.Prefix}cradle/{Kit.Prefix}cradle.prefab";
            GameObject cradle = AssetDatabase.LoadAssetAtPath<GameObject>(cradlePath);

            var entries = new JArray();
            int off = 0;
            foreach (JObject p in doc["packages"])
            {
                string key = (string)p["key"];
                if (!key.StartsWith(Kit.Prefix, StringComparison.Ordinal)) throw new Exception($"{key}: a key of ours starts with {Kit.Prefix}");

                var root = new GameObject(key);
                var data = root.AddComponent<CarrySettings>();
                data.package = key;
                data.fuel = (float)p["fuel"];
                data.mounts = p["mounts"].Select(m => (string)m).ToArray();
                data.mass = (float)p["mass"];
                data.pose = pose;
                data.skinColour = Maps("texture");
                data.skinMetallic = Maps("metallic");
                if (cradle != null)
                {
                    GameObject pallet = UnityEngine.Object.Instantiate(cradle, root.transform, false);
                    pallet.name = "cradle";
                }
                GameObject prefab = Kit.SavePrefab(root, Folder + key + ".prefab");

                var info = ScriptableObject.CreateInstance<WeaponInfo>();
                // what the game asks of a drone it carries itself (Q-4D); the pilot of a C-75 drops both the same way
                info.effectiveness = new RoleIdentity { antiSurface = 1f, antiAir = 1f };
                info.targetRequirements = new TargetRequirements { maxAltitude = 200f, maxRange = 4500f, maxSpeed = 30f, minAlignment = 30f };
                info.pK = .01f;
                info.weaponName = info.shortName = (string)p["shortName"];
                info.description = (string)p["description"];
                info.fireInterval = 1f;
                info.dragCoef = .1f;
                info.weaponIcon = icon;
                info.armorTierEffectiveness = 7f;
                info.costPerRound = (float)p["price"];
                info.massPerRound = (float)doc["supplyMass"];           // what a supply truck has to carry for a new one, not what weighs on the C-75
                info.mountedUnit = true;
                info = Kit.Save(info, Folder + key + "_info.asset");

                var mount = ScriptableObject.CreateInstance<WeaponMount>();
                mount.prefab = prefab;
                mount.jsonKey = key;
                mount.info = info;
                mount.mountName = (string)p["name"];
                mount.description = "";
                mount.ammo = 1;
                mount.missileBay = true;
                mount.Cargo = false;                                    // true would cast it to the game's own crates
                mount.sortWeapons = false;
                mount.mass = (float)p["mass"];
                if (p["mounts"].Any(m => IsOff((string)m))) { SwitchOff(mount); off++; }
                mount = Kit.Save(mount, Folder + key + "_mount.asset");

                entries.Add(Kit.AssetRef(mount));
                Kit.AddOp("OpAddWeaponToHardpoint", new JObject
                {
                    ["weaponJsonKey"] = key,
                    ["aircraft"] = new JArray(new JObject { ["aircraftJsonKey"] = doc["carrier"], ["hardpointIndices"] = new JArray(doc["set"]) }),
                });
            }
            Kit.AddOp("OpAddToEncyclopedia", new JObject { ["entries"] = entries });
            Kit.Log($"{entries.Count} packages for {doc["carrier"]}, {off} of them switched off, cradle: {(cradle != null ? cradlePath : "none")}");
        }

        /// <summary>One of our own weapons that is switched off in mounts/(key).json ("mount": "disabled"). A package that carries it is not offered either. It stays registered: the network counts places in the game's lists.</summary>
        private static bool IsOff(string key)
        {
            string path = Path.Combine(StockIndex.Root, "mounts", key + ".json");
            return key.Length > 0 && File.Exists(path) && (bool?)JObject.Parse(File.ReadAllText(path))["mount"]?["disabled"] == true;
        }

        /// <summary>The game's own switch, a private field: no menu lists the mount and no server hands it out.</summary>
        private static void SwitchOff(WeaponMount mount)
        {
            var so = new SerializedObject(mount);
            (so.FindProperty("disabled") ?? throw new Exception("WeaponMount has no field 'disabled' any more (game update?)")).boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static string Source(string file)
        {
            string path = Path.GetFullPath(Path.Combine(StockIndex.Root, "..", "art", "c75", file));
            return File.Exists(path) ? path : throw new Exception(path + " is missing: run art/c75/make_packages.py and art/c75/icon.py");
        }

        private static JObject Read(string file) => JObject.Parse(File.ReadAllText(Source(file)));

        /// <summary>Settings as the kit gives the icons of our other mounts.</summary>
        private static Sprite Icon()
        {
            string file = Kit.Prefix + "c75_icon.png", path = Kit.WriteBytes(Folder + file, File.ReadAllBytes(Source(file)));
            Kit.Configure<TextureImporter>(path, i =>
            {
                i.textureType = TextureImporterType.Sprite;
                i.sRGBTexture = true;
                i.mipmapEnabled = false;
                i.alphaIsTransparency = true;
                i.wrapMode = TextureWrapMode.Clamp;
                i.anisoLevel = 1;
                i.npotScale = TextureImporterNPOTScale.None;
                i.textureCompression = TextureImporterCompression.CompressedHQ;
                i.spriteImportMode = SpriteImportMode.Single;
                var s = new TextureImporterSettings();
                i.ReadTextureSettings(s);
                s.spriteMeshType = SpriteMeshType.FullRect;
                s.spriteGenerateFallbackPhysicsShape = false;
                i.SetTextureSettings(s);
            });
            return Kit.Load<Sprite>(path);
        }
    }
}
