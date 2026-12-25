using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The stores on the side racks are the game's own, made for other bays. Three things make them fit ours, measured in the fit study for 1.1 (v11\fit\FIT.md): a few hang some centimetres off the node, some
    /// missiles leave forward along a slope instead of down onto the open lower leaf, and for bombs from the inner and the heavy racks the lower leaf hangs straight down. Only on this mod's aircraft, only for the
    /// mounts in the table, and always the copy on this one aircraft, never the game's own prefab. What is loaded is the same on every machine, so all of them do the same.
    /// </summary>
    internal static class RackFit
    {
        private enum Way { AsMade, Slope, LeafDown }

        private sealed class Fit
        {
            /// <summary>Start of the socket's name, key of the mount.</summary>
            public string Rack, Mount;
            /// <summary>m from the node, with the rack out: x away from the aircraft, y up, z to the nose.</summary>
            public Vector3 Offset;
            public Way Leaves;
            /// <summary>The offset counts only beside this mount on the other rack, or not beside that one. null = always.</summary>
            public string Beside, NotBeside;
        }

        private const string Inner = "hp_in_", Outer = "hp_out_", Heavy = "hp_mid_", Crates = "hp_cargo_", Sill = "sill_";

        private static readonly Fit[] table =
        {
            // tail fins cut a roof rib. Beside IRM-S1 on the outer rack the offset would make the two touch
            new Fit { Rack = Inner, Mount = "bomb_125_internalx2", Offset = new Vector3(.02f, 0f, 0f), NotBeside = "IRMS1_internalx2", Leaves = Way.LeafDown },
            new Fit { Rack = Inner, Mount = "bomb_250_internal", Leaves = Way.LeafDown },
            new Fit { Rack = Inner, Mount = "bomb_250_glide_internal", Leaves = Way.LeafDown },
            new Fit { Rack = Inner, Mount = "AAM3_double_internal", Leaves = Way.Slope },
            // the two pairs would cut each other by 24 mm
            new Fit { Rack = Inner, Mount = "IRMS1_internalx2", Offset = new Vector3(0f, 0f, .12f), Beside = "IRMS1_internalx2" },
            new Fit { Rack = Outer, Mount = "IRMS1_internalx2", Offset = new Vector3(.03f, 0f, -.12f), Beside = "IRMS1_internalx2" },
            new Fit { Rack = Outer, Mount = "AGM2_internalx4", Leaves = Way.Slope },
            new Fit { Rack = Outer, Mount = "AGM_heavy_internal", Offset = new Vector3(.03f, 0f, 0f), Leaves = Way.Slope },        // fins cut the clamp of the leaf
            new Fit { Rack = Heavy, Mount = "AAM1_double_internal", Leaves = Way.Slope },
            new Fit { Rack = Heavy, Mount = "AAM3_triple_internal_flat", Leaves = Way.Slope },
            new Fit { Rack = Heavy, Mount = "AGM_heavy_internalx2", Leaves = Way.Slope },
            new Fit { Rack = Heavy, Mount = "bomb_250_glide_internalx2", Leaves = Way.LeafDown },
            new Fit { Rack = Heavy, Mount = "bomb_250_internalx2", Leaves = Way.LeafDown },
            new Fit { Rack = Heavy, Mount = "bomb_250_internalx3", Offset = new Vector3(0f, 0f, .13f), Leaves = Way.LeafDown },
            new Fit { Rack = Heavy, Mount = "bomb_500_internal", Offset = new Vector3(0f, 0f, .13f), Leaves = Way.LeafDown },
            new Fit { Rack = Heavy, Mount = "bomb_500_internalx2", Offset = new Vector3(0f, 0f, .13f), Leaves = Way.LeafDown },
        };

        /// <summary>In the axes of the rack. The leaf comes down .05 m per m towards the nose: a level slide would meet it.</summary>
        private static readonly Vector3 slope = new Vector3(0f, -.05f, 1f);
        /// <summary>m and m/s of that slide.</summary>
        private const float SlopeLength = 2f, SlopeSpeed = 20f;
        /// <summary>Degrees of the lower leaf when it hangs straight down. As shipped it opens to 100, and a crate slides out over it, so never with cargo.</summary>
        private const float Down = 175f;

        private static readonly ConditionalWeakTable<MountedMissile, object> sloped = new ConditionalWeakTable<MountedMissile, object>();          // its way in its own axes: some rounds hang rolled
        private static readonly ConditionalWeakTable<BayDoor, object> made = new ConditionalWeakTable<BayDoor, object>();                // the angle each lower leaf came with

        private static class Stock
        {
            public static readonly AccessTools.FieldRef<MountedMissile, float> RailLength = AccessTools.FieldRefAccess<MountedMissile, float>(Game.Need(typeof(MountedMissile), "railLength")),
                RailSpeed = AccessTools.FieldRefAccess<MountedMissile, float>(Game.Need(typeof(MountedMissile), "railSpeed"));
            public static readonly AccessTools.FieldRef<BayDoor, float> Angle = AccessTools.FieldRefAccess<BayDoor, float>(Game.Need(typeof(BayDoor), "hingeAngle"));
        }

        /// <summary>After every change of the loadout, in a mission as in the hangar, once all sets are hung in.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.SpawnWeapons))]
        private static class Loaded
        {
            private static void Postfix(WeaponManager __instance, Aircraft ___aircraft) => Guard.Run("rack_fit", () => { if (Airframe.DriverOf(___aircraft) != null) Apply(___aircraft, __instance); });
        }

        private static IEnumerable<Hardpoint> All(WeaponManager weapons) => weapons.hardpointSets.SelectMany(s => s.hardpoints).Where(h => h != null && h.transform != null);
        private static bool On(Hardpoint h, string rack) => h.transform.name.StartsWith(rack, StringComparison.Ordinal);
        private static string Key(Hardpoint h) => h.GetSpawnedPrefab() != null && h.GetMount().WeaponMount != null ? h.GetMount().WeaponMount.jsonKey : null;
        /// <summary>"R" or "L", the last letter of a socket.</summary>
        private static char Side(Hardpoint h) => h.transform.name[h.transform.name.Length - 1];
        private static Fit For(string rack, string mount) => table.FirstOrDefault(f => f.Rack == rack && f.Mount == mount);

        private static void Apply(Aircraft craft, WeaponManager weapons)
        {
            List<Hardpoint> all = All(weapons).ToList();
            bool crates = all.Any(h => On(h, Crates) && Key(h) != null);
            var down = new HashSet<char>();
            var said = new List<string>();
            foreach (Hardpoint h in all)
                foreach (string rack in new[] { Inner, Outer, Heavy })
                {
                    if (!On(h, rack) || !(Key(h) is string mount) || !(For(rack, mount) is Fit f)) continue;
                    string other = rack == Heavy ? null : all.Where(x => On(x, rack == Inner ? Outer : Inner) && Side(x) == Side(h)).Select(Key).FirstOrDefault(k => k != null);
                    bool moves = f.Offset != Vector3.zero && (f.Beside == null || f.Beside == other) && (f.NotBeside == null || f.NotBeside != other);
                    if (moves) h.GetSpawnedPrefab().transform.localPosition += new Vector3(Side(h) == 'L' ? -f.Offset.x : f.Offset.x, f.Offset.y, f.Offset.z);
                    if (f.Leaves == Way.LeafDown) down.Add(Side(h));
                    if (f.Leaves == Way.Slope)
                        foreach (MountedMissile m in h.GetSpawnedPrefab().GetComponentsInChildren<MountedMissile>(true))
                        {
                            Stock.RailLength(m) = SlopeLength;
                            Stock.RailSpeed(m) = SlopeSpeed;
                            sloped.Remove(m);
                            sloped.Add(m, Quaternion.Inverse(m.transform.rotation) * (h.transform.rotation * slope));
                        }
                    said.Add(h.transform.name + "=" + mount + (moves ? "+offset" : "") + (f.Leaves == Way.AsMade ? "" : "+" + f.Leaves));
                }
            foreach (BayDoor sill in Sills(all))
            {
                if (!made.TryGetValue(sill, out object was)) made.Add(sill, was = Stock.Angle(sill));
                Stock.Angle(sill) = !crates && down.Contains(sill.name[sill.name.Length - 1]) ? Mathf.Sign((float)was) * Down : (float)was;
            }
            if (said.Count > 0) Log.Info("rack_fit", "unit", craft.persistentID.Id, "racks", string.Join(";", said), "leaf_down", string.Join("", down.OrderBy(x => x)), "crates", crates);
        }

        private static IEnumerable<BayDoor> Sills(List<Hardpoint> all) =>
            all.Where(h => On(h, Inner) || On(h, Outer) || On(h, Heavy)).SelectMany(h => Game.HardpointDoors(h) ?? new BayDoor[0]).Where(d => d != null && d.name.StartsWith(Sill, StringComparison.Ordinal)).Distinct();

        /// <summary>Fire has just set the direction of the rail from the mount's own setting; the slide reads it anew every frame.</summary>
        [HarmonyPatch(typeof(MountedMissile), "RailLaunch")]
        private static class Rail
        {
            private static void Prefix(MountedMissile __instance, ref Vector3 ___railVector)
            {
                if (sloped.TryGetValue(__instance, out object way)) ___railVector = (Vector3)way;
            }
        }

        /// <summary>For Plugin.TestCall, case "rack": what hangs where, how it leaves, and where the lower leaves open to.</summary>
        public static string Test(Aircraft craft)
        {
            if (craft == null || craft.weaponManager == null) return "no weapons";
            List<Hardpoint> all = All(craft.weaponManager).ToList();
            var words = new List<string>();
            foreach (Hardpoint h in all)
            {
                if (!(Key(h) is string mount)) continue;
                Vector3 p = h.GetSpawnedPrefab().transform.localPosition;
                MountedMissile m = h.GetSpawnedPrefab().GetComponentInChildren<MountedMissile>(true);
                words.Add(FormattableString.Invariant($"{h.transform.name}={mount}@{p.x:0.00},{p.y:0.00},{p.z:0.00}{(m != null && sloped.TryGetValue(m, out _) ? "/slope" : "")}"));
            }
            words.AddRange(Sills(all).Select(d => FormattableString.Invariant($"{d.name}={Stock.Angle(d):0}deg")));
            return "rack " + string.Join(" ", words);
        }
    }
}
