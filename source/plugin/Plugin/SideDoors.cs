using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using QS46Vandal.Runtime;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The doors one load of the Combined bay opens. The weapon set names none, because the gun goes out on the right and the strip on the left: each load carries the names of its own (GunBaySettings.doors,
    /// StripSettings.doors), and they are put on the hardpoint of this one aircraft when the load is hung in. From then on everything in the game that opens the doors of a hardpoint opens the right ones.
    /// </summary>
    internal sealed class SideDoors
    {
        private static readonly AccessTools.FieldRef<BayDoor, float> amount = AccessTools.FieldRefAccess<BayDoor, float>(Game.Need(typeof(BayDoor), "openAmount")),
            speed = AccessTools.FieldRefAccess<BayDoor, float>(Game.Need(typeof(BayDoor), "openSpeed"));
        /// <summary>s the doors stay open after a shot when nothing else keeps them; the same as in the other sets of aircraft\qs46.json</summary>
        private const float Stay = 2.5f;

        private readonly BayDoor[] doors;

        public SideDoors(Hardpoint hardpoint) => doors = Game.HardpointDoors(hardpoint) ?? new BayDoor[0];

        /// <summary>Before the first shot: hardpoint.bayDoors of this aircraft, by the names the load brings along. Does nothing for any other load.</summary>
        public static void Give(AircraftDriver driver, Hardpoint hardpoint, GameObject store)
        {
            string[] names = store.TryGetComponent(out GunBaySettings gun) ? gun.doors : store.TryGetComponent(out StripSettings strip) ? strip.doors : store.TryGetComponent(out HelionSettings helion) ? helion.doors : store.TryGetComponent(out TritonSettings triton) ? triton.doors : null;
            if (names == null) return;
            List<BayDoor> all = driver.All<BayDoor>();
            BayDoor[] found = names.Select(n => all.FirstOrDefault(d => d != null && d.name == n)).Where(d => d != null).ToArray();
            Game.HardpointDoors(hardpoint) = found;
            hardpoint.doorOpenDuration = Stay;
            if (found.Length != names.Length) Log.Error("bay_doors_missing", "store", store.name, "want", string.Join(";", names), "found", found.Length);
        }

        public bool Open
        {
            get
            {
                foreach (BayDoor d in doors) if (d != null && !d.IsOpen()) return false;
                return true;
            }
        }

        /// <summary>Are all doors at least as far open as they are this many seconds after they began to open from shut? A load that waits for this on its way out never comes closer to a leaf than in the space checks.</summary>
        public bool AsAfter(float seconds)
        {
            foreach (BayDoor d in doors) if (d != null && amount(d) < Mathf.Min(speed(d) * seconds, .999f)) return false;
            return true;
        }

        /// <summary>Opens them, or keeps them open for so long from now. Sets the time anew, also to a shorter one.</summary>
        public void Hold(float seconds)
        {
            foreach (BayDoor d in doors) if (d != null) d.OpenDoor(seconds);
        }

        public override string ToString() => string.Join(";", doors.Where(d => d != null).Select(d => d.name + "=" + amount(d).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));

        /// <summary>Legs down or on the ground: nothing may hang out of the bay. The game's weapon safety says the same for a mount with GearSafety and GroundSafety; this holds whatever the mount says.</summary>
        public static bool Grounded(Aircraft craft) => craft.gearState != LandingGear.GearState.LockedRetracted || craft.radarAlt < .5f;
    }
}
