using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The two tilting nacelles. The model stands with the nacelles upright: 0 = hover, 90 = forward. Which angle belongs to which speed is written down in two curves, one for the way out and one for the
    /// way back; the pilot wishes, or sets the angle by hand (Conversion.Hand). The angle travels in customAxis1 (angle / 90, so below 0 when they lean back), which the game sends to every machine, the small difference for yaw comes from the synced pedals. Numbers: design\FLIGHT.md 4.
    /// </summary>
    internal sealed class Nacelles
    {
        /// <summary>Back: past upright, as far as the game's own tiltwing goes. Only by hand (and by up to YawDeg for yaw): to brake, to fly backwards, to roll back on the deck.</summary>
        public const float Forward = 90f, Back = -20f;
        public static float Rate = 25f, YawDeg = 12f;
        /// <summary>On the deck the blades fold and open at FoldLean; below FoldLeast they would hit the wing.</summary>
        public const float FoldLean = 62f, FoldLeast = 60.5f;
        private static readonly float[] UpperV = { 0f, 40f, 50f, 60f, 72f, 80f }, UpperA = { 30f, 42f, 50f, 64f, 84f, 90f };
        private static readonly float[] LowerV = { 30f, 50f, 70f, 90f, 110f, 125f }, LowerA = { 0f, 20f, 45f, 65f, 80f, 90f };

        /// <summary>
        /// By hand: the least angle for each speed. Upright rotors in fast air lift the nose more than stick and tail can hold: measured from 86 m/s with 35 degrees and less, at 100 m/s with 50 (v12/tilt_power.py).
        /// Behind the curve stands a second guard: the more of the stick the flight computer needs just to hold the nose down, the further forward the nacelles go, up to Most degrees. In fast air they also turn back more slowly, so that it can follow.
        /// </summary>
        private static readonly float[] HandV = { 30f, 50f, 70f, 80f, 90f, 100f, 110f, 125f }, HandA = { Back, 0f, 20f, 48f, 62f, 72f, 80f, 90f };
        private const float Steady = 0.5f, Most = 25f, GuardFrom = 55f, GearDown = 75f;
        private float strain;

        private readonly TiltDriver driver;
        private readonly int left, right;
        private float shown, guard;
        public bool Works => driver != null && left >= 0 && right >= 0;
        /// <summary>Degrees short of the forward stop, the worse of the two.</summary>
        public float Angle => Works ? Mathf.Max(Forward - driver.Angle(left), Forward - driver.Angle(right)) : 90f;
        public float Upright => Works ? Mathf.Max(Mathf.Abs(driver.Angle(left)), Mathf.Abs(driver.Angle(right))) : 0f;
        public float Least => 90f - Angle;
        /// <summary>The angle both nacelles are told to take, without the difference for yaw.</summary>
        public float Commanded => shown;
        /// <summary>For the test harness: where the two bodies really stand, and the trim that holds them there.</summary>
        public string Seen() => !Works ? "-" : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.00}/{1:0.00},trim{2:0.00}/{3:0.00}", driver.Actual(left), driver.Actual(right), driver.Trim(left), driver.Trim(right));

        public Nacelles(AircraftDriver d)
        {
            driver = d.GetComponent<TiltDriver>();
            left = driver != null ? driver.Find("engine_L") : -1; right = driver != null ? driver.Find("engine_R") : -1;
            if (!Works) { Log.Error("nacelles_missing", "driver", driver != null, "left", left, "right", right); return; }
            shown = 0.5f * (driver.Angle(left) + driver.Angle(right));
        }

        /// <summary>Before the game takes the aircraft apart into bodies on joints: a craft that comes into being in fast flight has its nacelles forward.</summary>
        public static bool Place(TiltDriver d, float degrees)
        {
            int l = d.Find("engine_L"), r = d.Find("engine_R");
            if (l < 0 || r < 0) return false;
            d.Set(l, degrees); d.Set(r, degrees);
            return d.Angle(l) == degrees;
        }

        private static float Eas(Aircraft a) => a.speed * Mathf.Sqrt(a.airDensity / 1.225f);
        /// <summary>Blades clear of the ground: at most 45 degrees below 4 m (1.9 m of room on the wheels), free from 12 m.</summary>
        private static float Room(Aircraft a) => 45f + 45f * Mathf.InverseLerp(4f, 12f, a.radarAlt);
        /// <summary>What the player may set by hand now. Gear down not all the way forward, a margin for a deck edge, where the ground comes up faster than the nacelles.</summary>
        public (float least, float most) Range(Conversion c)
        {
            float least = Mathf.Min(Along(HandV, HandA, Eas(c.Craft)) + strain, Forward);
            return (least, Mathf.Max(least, Mathf.Min(Room(c.Craft), c.Craft.gearDeployed ? GearDown : Forward)));
        }

        /// <summary>Every step on every machine, before the hinges turn.</summary>
        public void Step(Conversion c, ControlInputs pilot, float dt)
        {
            if (!Works) return;
            Aircraft craft = c.Craft;
            float? deck = c.Wings.DeckTilt(c);
            bool rotor = c.Seq.Stage == Stage.Rotor;
            float a;
            if (!craft.LocalSim) a = c.Wings.Share > 0f ? Forward : pilot.customAxis1 * Forward;
            else
            {
                float v = Eas(craft);
                bool hand = c.Hand.HasValue && rotor && c.Wings.Spread, plane = !hand && c.Wish >= 1 && !craft.IsAutoHoverEnabled();
                bool sinks = plane && rotor && !deck.HasValue && pilot.throttle > 0.95f && craft.rb.linearVelocity.y < -0.8f;
                guard = Mathf.Clamp(guard + (sinks ? 9f : -4f) * dt, 0f, 45f);           // heavy and slow: lift first
                float low = Along(LowerV, LowerA, v);
                strain = Mathf.MoveTowards(strain, hand && v > GuardFrom ? Most * Mathf.InverseLerp(Steady, 1f, c.Law.NoseDown) : 0f, 12f * dt);
                if (hand) { (float least, float most) = Range(c); a = Mathf.Clamp(c.Hand.Value, least, most); }
                else if (deck.HasValue) a = deck.Value * Forward;
                else if (!rotor) a = Forward;
                else
                {
                    a = plane ? Mathf.Max(Along(UpperV, UpperA, v) - guard, low) : low;
                    a = Mathf.Min(a, Mathf.Max(low, Room(craft)));
                }
                a = Mathf.MoveTowards(shown, a, Rate * (hand && a < shown ? Mathf.Lerp(1f, 0.45f, (v - 60f) / 30f) : 1f) * dt);
                pilot.customAxis1 = a / Forward;
            }
            shown = a;
            float yaw = rotor && !deck.HasValue ? YawDeg * pilot.yaw * Mathf.Clamp01(1f - 0.03f * a) : 0f;
            driver.Aim(left, Mathf.Clamp(a + yaw, Back, Forward), Rate);
            driver.Aim(right, Mathf.Clamp(a - yaw, Back, Forward), Rate);
        }

        private static float Along(float[] at, float[] value, float v)
        {
            if (v <= at[0]) return value[0];
            for (int i = 1; i < at.Length; i++) if (v < at[i]) return Mathf.Lerp(value[i - 1], value[i], (v - at[i - 1]) / (at[i] - at[i - 1]));
            return value[value.Length - 1];
        }

        /// <summary>The game has just moved customAxis1 with the keys; the true angle goes back in.</summary>
        public void AfterKeys(Conversion c, ControlInputs pilot)
        {
            if (c.Craft.LocalSim) pilot.customAxis1 = shown / Forward;
        }
    }
}
