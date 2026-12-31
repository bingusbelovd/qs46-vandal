using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Where a head has to look for its bolt to meet the target. The game's own solver does that for the target of the invisible turret; this one does it for the other head when that has a target of its own. The bolt flies straight and at one speed, so the point can be worked out
    /// and needs no trial flights. The target's acceleration is smoothed as the game does it, over half a second.
    /// Of Unity only vectors, the tests run this very file.
    /// </summary>
    internal sealed class TritonLead
    {
        /// <summary>s, as in the game's solver</summary>
        private const float Smooth = .5f;

        private Vector3 was, gain, rate;                      // the target's speed a step ago, its acceleration, and how fast that changes
        private double at = -9.0;

        /// <summary>Another target. The first look starts from its own speed, not from that of the last one (GunBay.FirstLook).</summary>
        internal void Begin() => at = -9.0;

        /// <summary>From the head to the point where bolt and target meet, as seen from the moving aircraft. way: to the target now; target, own: m/s; bolt: its speed out of the head.</summary>
        internal Vector3 To(double now, float dt, Vector3 way, Vector3 target, Vector3 own, float bolt)
        {
            if (now - at > .1 || now < at) { was = target; gain = rate = Vector3.zero; }
            at = now;
            gain = Vector3.SmoothDamp(gain, (target - was) * (1f / dt), ref rate, Smooth, float.PositiveInfinity, dt);
            was = target;
            Vector3 speed = target - own, point = way;
            float t = way.magnitude / Mathf.Max(bolt - Vector3.Dot(way.normalized, speed), .3f * bolt);
            for (int i = 0; i < 6; i++) { point = way + speed * t + gain * (.5f * t * t); t = Mathf.Min(point.magnitude / bolt, 9f); }
            return point;
        }
    }
}
