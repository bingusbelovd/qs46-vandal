using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The two tilting nacelles. The model stands with the nacelles upright: 0 = hover, 90 = forward. By hand the pilot sets any angle at any speed (Conversion.Hand). The automatic
    /// follows the speed on a curve, comes back from it as far as the aircraft needs the rotors to stay up, and brakes with them when the pilot wants to slow down (v18/SIM.md). The angle travels in customAxis1 (angle / 90, so below 0 when they lean back), which the game sends to every machine, the small difference for yaw comes from the synced pedals. Numbers: design\FLIGHT.md 4.
    /// </summary>
    internal sealed class Nacelles
    {
        /// <summary>Back: past upright, as far as the game's own tiltwing goes. Only by hand (and by up to YawDeg for yaw): to brake, to fly backwards, to roll back on the deck.</summary>
        public const float Forward = 90f, Back = -20f;
        public static float Rate = 25f, YawDeg = 12f;
        /// <summary>On the deck the blades fold and open at FoldLean; below FoldLeast they would hit the wing.</summary>
        public const float FoldLean = 62f, FoldLeast = 60.5f;
        private static readonly float[] UpperV = { 0f, 40f, 50f, 60f, 72f, 80f }, UpperA = { 30f, 42f, 50f, 64f, 84f, 90f };
        /// <summary>No further back than this the automatic comes in order to carry.</summary>
        private static readonly float[] FloorV = { 0f, 60f, 72f, 80f, 90f, 105f, 125f }, FloorA = { 0f, 0f, 10f, 45f, 66f, 78f, 90f };
        /// <summary>The way back for a pilot of the game, who brakes with the nose (HomeState).</summary>
        private static readonly float[] LowerV = { 30f, 50f, 70f, 90f, 110f, 125f }, LowerA = { 0f, 20f, 45f, 65f, 80f, 90f };
        /// <summary>Degrees back while the automatic brakes, and the change of the wish it does not follow, so that the hinges rest.</summary>
        public static float Brake = 18f, LeanMost = 25f, Dead = 1.5f;

        /// <summary>By hand in fast air the nacelles turn back at this share of the speed, so that the flight computer can follow. Slower, never shorter: every angle is within reach at every speed.</summary>
        public static float FastRate = 1f;
        /// <summary>On the wheels: 1.9 m between blades and ground, and the angle that lifts it off soonest on a rolling start; further forward it only rolls faster.</summary>
        private const float OnWheels = 45f;

        private readonly TiltDriver driver;
        private readonly int left, right;
        private float shown, guard, lead, cap = 90f, path, aoa, gain, was = -1f;
        private bool moving;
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
        /// <summary>How far forward the player may turn them by hand. In the air all the way; what stands further forward when the wheels touch stays there.</summary>
        public float Most(Conversion c) => c.OnGround ? OnWheels : Forward;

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
                bool ai = craft.Player == null, sinks = ai && plane && rotor && !deck.HasValue && pilot.throttle > 0.95f && craft.rb.linearVelocity.y < -0.8f;
                guard = Mathf.Clamp(guard + (sinks ? 9f : -4f) * dt, 0f, 45f);           // heavy and slow: lift first
                float low = Along(LowerV, LowerA, v);
                if (hand) a = Mathf.Clamp(c.Hand.Value, Back, Mathf.Max(Most(c), shown));
                else if (deck.HasValue) a = deck.Value * Forward;
                else if (!rotor) a = Forward;
                else if (ai)
                {
                    a = plane ? Mathf.Max(Along(UpperV, UpperA, v) - guard, low) : low;
                    a = Mathf.Min(a, Mathf.Max(low, Room(craft)));
                }
                else
                {
                    a = plane ? Carry(c, craft, v, dt) : c.Slows ? Braking(craft) : 0f;
                    if (Mathf.Abs(a - shown) > (a == 0f || a == Forward ? 0.2f : Dead)) moving = true; else if (Mathf.Abs(a - shown) < 0.2f) moving = false;
                    if (!moving) a = shown;
                }
                Feel(craft, plane && rotor && !deck.HasValue, v, dt);
                float rate = !hand && !plane && !ai && rotor ? Mathf.Lerp(1f, 0.32f, (craft.speed - 75f) / 20f) : hand && a < shown ? Mathf.Lerp(1f, FastRate, (v - 60f) / 30f) : 1f;
                a = Mathf.MoveTowards(shown, a, Rate * rate * dt);
                pilot.customAxis1 = a / Forward;
            }
            shown = a;
            float yaw = rotor && !deck.HasValue ? YawDeg * pilot.yaw * Mathf.Clamp01(1f - 0.03f * a) : 0f;
            driver.Aim(left, Mathf.Clamp(a + yaw, Back, Forward), Rate);
            driver.Aim(right, Mathf.Clamp(a - yaw, Back, Forward), Rate);
        }

        /// <summary>What the aircraft does, smoothed. While the automatic does not lead the nacelles forward, its own lead is kept at what they stand behind the curve, so that nothing jumps when it takes over.</summary>
        private void Feel(Aircraft craft, bool leads, float v, float dt)
        {
            Vector3 along = craft.rb.linearVelocity, own = craft.transform.InverseTransformDirection(along - craft.GetWindVelocity());
            float sink = -Mathf.Asin(Mathf.Clamp(along.y / Mathf.Max(craft.speed, 10f), -1f, 1f)) * Mathf.Rad2Deg, attack = Mathf.Atan2(-own.y, Mathf.Max(own.z, 35f)) * Mathf.Rad2Deg;
            path += (sink - path) * dt / 0.25f; aoa += (attack - aoa) * dt / 0.25f;
            gain += (was < 0f ? 0f : ((craft.speed - was) / dt - gain) * dt / 0.5f); was = craft.speed;
            if (leads) return;
            lead = Mathf.Clamp(Along(UpperV, UpperA, v) - shown, 0f, 90f); cap = 90f;
        }

        /// <summary>
        /// On rotors as an aeroplane. The curve is the wish; whenever the aircraft sinks although its nose does not point down, or the wing comes near its stall, the nacelles lean back from it until it no longer does,
        /// at any lever that can carry it. Near the speed of the jets the wing carries, and nothing keeps them from going forward. With too little power it keeps its speed instead of hanging on the rotors.
        /// </summary>
        private float Carry(Conversion c, Aircraft craft, float v, float dt)
        {
            float up = Along(UpperV, UpperA, v), floor = Along(FloorV, FloorA, v), low = c.LowestSpeed;
            float e = Mathf.Clamp(Mathf.Max(Mathf.Min(aoa, path) - 0.5f, aoa - 8f), -6f, 6f), room = 90f * Mathf.Clamp01((1.15f * low - craft.speed) / (0.08f * low));
            cap = v < 68f ? Mathf.Clamp(cap + Mathf.Clamp((gain - 0.4f * Mathf.Clamp01((68f - v) / 8f)) * 15f, -20f, 20f) * dt, 0f, 90f) : 90f;
            lead = Mathf.Clamp(lead + e * (e > 0f ? 3f : 1.5f) * dt, 0f, Mathf.Max(Mathf.Min(room, up - floor, cap), 0f));
            float a = Mathf.Max(up - Mathf.Clamp(lead + 4f * e, 0f, Mathf.Min(room, cap)), floor);
            return Mathf.Min(a, Mathf.Max(floor, Room(craft)));
        }

        /// <summary>Slowing down for the hover: they lean back and pull against the flight, less the slower it is and not at all with the nose down, which is how the pilot says that he wants to go on. Nose and nacelles together never lean back further than LeanMost.</summary>
        private static float Braking(Aircraft craft)
        {
            Vector3 nose = craft.transform.forward, flat = new Vector3(nose.x, 0f, nose.z).normalized;
            float ahead = Vector3.Dot(craft.rb.linearVelocity - craft.GetWindVelocity(), flat), up = Mathf.Asin(Mathf.Clamp(nose.y, -1f, 1f)) * Mathf.Rad2Deg;
            return Mathf.Max(-Brake * Mathf.Clamp01((ahead - 8f) / 12f) * Mathf.Clamp01((up + 4f) / 5f), Mathf.Min(up - LeanMost, 20f));
        }

        /// <summary>Does this angle belong to flying on rather than to slowing down? For the way from the hand back to the automatic.</summary>
        public bool Leans(Aircraft craft) => shown >= 0.5f * Along(UpperV, UpperA, Eas(craft));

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
