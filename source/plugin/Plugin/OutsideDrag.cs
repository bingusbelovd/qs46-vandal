using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The air holds back what hangs out of the Combined bay: the twin guns on their arms, with the open doors. As a force of its own and not through dragArea of the part: the landing gear writes that number anew
    /// while it moves, and what was added before would then be taken off twice. Only on the machine that flies, like the air brakes of the game (Airbrake.FixedUpdate), and at the middle of the body, so one side
    /// alone does not turn the nose.
    /// </summary>
    internal static class OutsideDrag
    {
        /// <summary>m2, drag coefficient x frontal area, all the way out, in fast flight: about 450 km/h in level flight instead of 650, less than a Tarantula. The whole clean aircraft has about .9.</summary>
        public static float Guns = 6f;

        /// <summary>The same up to 100 m/s. With all of it the rotors end at 75 m/s, and the change to the jets, which wants about 100, would never come while the guns are out.
        /// Heavy or high up it wants more (Conversion.Automatic: 1.16 x LowestSpeed), and the drag then also begins later.</summary>
        public static float GunsSlow = 1f;

        /// <summary>N, for both guns together: what they hold back at 175 m/s, 1.2 g. Behind a burner the square of the speed would tear at them with 4 to 5 g, which nobody would call a brake any more.</summary>
        private const float Most = 110000f;

        private const float SlowTo = 100f, FastFrom = 125f, OverLowest = 1.22f, Rise = 15f;

        /// <summary>The push in N; share: 0 folded, 1 out; part: of the twin guns' drag.</summary>
        public static float Push(Aircraft craft, Hardpoint hardpoint, float share, float part = 1f)
        {
            if (share <= 0f || !craft.LocalSim || hardpoint.part == null || hardpoint.part.rb == null) return 0f;
            Vector3 air = hardpoint.part.rb.linearVelocity - craft.GetWindVelocity();
            float v = air.magnitude;
            if (v < 1f) return 0f;
            Conversion c = Conversion.Of(craft);
            float slow = Mathf.Max(SlowTo, c != null ? OverLowest * c.LowestSpeed : 0f), fast = Mathf.Max(FastFrom, slow + Rise);
            float force = part * Mathf.Min(0.5f * craft.airDensity * v * v * share * Mathf.Lerp(GunsSlow, Guns, Mathf.InverseLerp(slow, fast, v)), Most);
            hardpoint.part.rb.AddForce(-force / v * air);
            return force;
        }
    }
}
