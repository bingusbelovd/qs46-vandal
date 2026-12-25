using System.Linq;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Wings that fold for the deck: rotors stop, the nacelles lean until the blades can pass the wing, the blades fold, the nacelles turn forward, then each outer wing swings back and down beside the body on one skewed hinge.
    /// The way back is the same in reverse. Only on the ground, standing, lever closed; the drives get no lever until everything is spread again.
    /// </summary>
    internal sealed class WingFold
    {
        public static float Angle = 120f, Seconds = 7f;

        private readonly TiltDriver driver;
        private readonly int left, right;
        public bool Works => driver != null && left >= 0 && right >= 0;
        public bool Wanted { get; private set; }
        /// <summary>0 spread .. 1 folded, as the hinge has it (the slower side).</summary>
        public float Share { get; private set; }
        public bool Spread => !Wanted && Share <= 0f;
        /// <summary>The opening in flight after a launch from a C-75; null for every other aircraft.</summary>
        public Unfold Quick { get; private set; }
        private float offGround, dimmed;
        private readonly Light[] tips;                                       // the shine of the position lights on what is around them; the lamps themselves are not touched
        private readonly float[] reach;

        public WingFold(AircraftDriver d)
        {
            driver = d.GetComponent<TiltDriver>();
            left = driver != null ? driver.Find("wing2_L") : -1; right = driver != null ? driver.Find("wing2_R") : -1;
            tips = d.All<Light>().Where(l => l.name == "nav_L_light" || l.name == "nav_R_light").ToArray(); reach = tips.Select(l => l.range).ToArray();
            if (Works && d.JustLaunched && Mathf.Abs(driver.Angle(left)) > 0.5f * Angle) { Share = 1f; Quick = new Unfold(d); }
            Log.Event("wing_fold", "works", Works, "tip_lights", tips.Length, "quick", Quick != null);
        }

        /// <summary>The player's wish. True = the tap was meant for the wings.</summary>
        public bool Ask(bool fold, Conversion c, ControlInputs pilot)
        {
            if (!Works || fold == Wanted) return false;
            if (fold)
            {
                if (!c.Craft.IsLanded()) { Hud.Say(c, "STOP TO FOLD WINGS"); return true; }
                if (c.Craft.GetFuelLevel() < 0.15f) { Hud.Say(c, "FUEL TOO LOW TO FOLD WINGS"); return true; }          // folded wings move the balance aft; the fuel in front of the wheels holds the nose down
                if (pilot.throttle > 0.1f) { Hud.Say(c, "THROTTLE DOWN TO FOLD WINGS"); return true; }
                if (!c.Rotors.All(r => r.CanFold)) { Hud.Say(c, "ROTOR DAMAGED"); return true; }
            }
            Wanted = fold;
            Hud.Say(c, fold ? "FOLDING WINGS" : "SPREADING WINGS");
            Log.Event("wings", "fold", fold);
            return true;
        }

        /// <summary>The rotors must be folded before the nacelles leave the upright position on the deck, and until they are back in it.</summary>
        public bool NeedsRotorsStowed => Wanted || Share > 0f;

        /// <summary>customAxis1 for the nacelles while the deck sequence runs; null = not my business.</summary>
        public float? DeckTilt(Conversion c)
        {
            if (Wanted) return c.Seq.FoldShare >= 1f ? 1f : c.Seq.Stopped && c.Seq.IndexDone >= 1f ? Nacelles.FoldLean / Nacelles.Forward : 0f;
            if (Share > 0f) return 1f;
            return !c.OnGround ? (float?)null : c.Seq.FoldShare > 0f ? Nacelles.FoldLean / Nacelles.Forward : 0f;
        }

        public void Step(Conversion c, float dt)
        {
            if (!Works) return;
            if (Quick != null && !Quick.Done)
            {
                float hinge = Mathf.Max(Mathf.Abs(driver.Angle(left)), Mathf.Abs(driver.Angle(right))), speed = Quick.Speed(hinge);
                driver.Aim(left, 0f, speed); driver.Aim(right, 0f, speed);
                Share = Mathf.Clamp01(hinge / Angle);
                Quick.Step(hinge, dt);
                Dim();
                return;
            }
            Quick?.Step(0f, dt);
            offGround = c.OnGround ? 0f : offGround + dt;
            if (Wanted && c.Craft.LocalSim && offGround > 1f) Wanted = false;
            bool go = Wanted && c.Seq.FoldShare >= 1f && (c.Tilt.Angle < 2f || Share > 0.02f);          // once on their way the wings do not turn round for a small swing of a nacelle
            driver.Aim(left, go ? Angle : 0f, Angle / Seconds); driver.Aim(right, go ? Angle : 0f, Angle / Seconds);
            Share = Mathf.Clamp01(Mathf.Max(Mathf.Abs(driver.Angle(left)), Mathf.Abs(driver.Angle(right))) / Angle);
            Dim();
        }

        /// <summary>Folded, the wing tips hang beside the tail and their light would colour the fins.</summary>
        private void Dim()
        {
            if (Share == dimmed) return;
            dimmed = Share;
            for (int i = 0; i < tips.Length; i++) if (tips[i] != null) tips[i].range = reach[i] * Mathf.Lerp(1f, 0.2f, Share * 2f);
        }

        /// <summary>Folded, before the aircraft is anything but one body. The nacelles must lie forward already.</summary>
        public static bool Place(TiltDriver d)
        {
            int l = d.Find("wing2_L"), r = d.Find("wing2_R");
            if (l < 0 || r < 0) return false;
            d.Set(l, Angle); d.Set(r, Angle);
            return d.Angle(l) == Angle;
        }

        /// <summary>From the machine that flies.</summary>
        public void Remote(bool wanted, float share, bool first)
        {
            if (!Works) return;
            Wanted = wanted;
            if (!first || share <= 0.5f) return;
            bool nacelles = Nacelles.Place(driver, Nacelles.Forward);            // they lie forward before the wings swing; both at once, or the wings would open again and wait for them
            driver.Set(left, Angle); driver.Set(right, Angle);
            Share = Mathf.Clamp01(Mathf.Min(driver.Angle(left), driver.Angle(right)) / Angle);
            Log.Event("wings_placed", "nacelles", nacelles, "share", Share);
        }
    }
}
