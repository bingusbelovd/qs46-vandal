using Newtonsoft.Json.Linq;
using NOKit.Editor;
using UnityEditor;
using UnityEngine;

namespace QS46Vandal.Editor
{
    /// <summary>
    /// The two engine upgrades of the loadout menu, as mounts without a weapon: the prefab is an empty node, and what they do is done by the plugin (EngineChoice reads the key, EngineTuning has the numbers). The nozzles are not in here
    /// either, the plugin fits them. So the game sees something to buy, to weigh, to save and to send, and nothing that could be selected or fired.
    /// The standard engines need no mount, they are the empty entry. The kit's own mounts must have a model, hence this builder.
    /// </summary>
    public static class EngineBuilder
    {
        // The game has no other place for the price of a single entry, so it stands in the text. Numbers as in EngineTuning: whoever changes them there changes them here.
        private const string Afterburner =
            "Afterburning engines with a wider nozzle. In full afterburner about 1,310 km/h at 1,500 m; the standard engines reach 650 km/h. The afterburner starts at 90% throttle and works only in jet mode. " +
            "It is very thirsty: a full tank lasts about 4.5 minutes in full afterburner. It also gives off a lot more heat. $10m.";
        private const string Economizer =
            "Afterburning engines with a fuel economizer and swiveling nozzles. The same top speed as the Afterburner for half the fuel: a full tank lasts about 9 minutes in full afterburner. " +
            "The nozzles follow the stick by up to 6 degrees, for a faster roll at low speed, and turns can reach 9 g instead of 8 while the jets push. $25m.";

        // after the kit's mounts (900), before the aircraft (1000), whose weapon set points at these assets
        [NOKitBuilder(950)]
        public static void Build()
        {
            var entries = new JArray();
            // price in millions and mass in kg for each nacelle: the game counts both once for every socket of the set
            void Add(string key, string name, float price, float mass, string text)
            {
                GameObject prefab = Kit.SavePrefab(new GameObject(key), "engines/" + key + ".prefab");
                var mount = ScriptableObject.CreateInstance<WeaponMount>();
                mount.prefab = prefab;
                mount.jsonKey = key;
                mount.info = null;                                      // the menu then shows the text alone, without a picture and a table of ranges
                mount.mountName = name;
                mount.description = text;
                mount.ammo = 1;
                mount.sortWeapons = false;
                mount.emptyCost = price;
                mount.emptyMass = mount.mass = mass;
                entries.Add(Kit.AssetRef(Kit.Save(mount, key + "_mount.asset")));
            }
            Add(Kit.Prefix + "engine_ab", "Afterburner", 5f, 60f, Afterburner);
            Add(Kit.Prefix + "engine_eco", "Afterburner + Economizer", 12.5f, 85f, Economizer);
            // without an entry the network has no number for a mount and the other players would see none
            Kit.AddOp("OpAddToEncyclopedia", new JObject { ["entries"] = entries });
        }
    }
}
