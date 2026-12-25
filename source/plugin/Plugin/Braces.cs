using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Locking pins of the folding wings. Where the game flies the aircraft as many bodies on joints, everything outboard of the fold would hang on one light wing panel, and the joint solver lets it sway.
    /// With the wings spread, each outer panel is therefore also fixed to the body, and each nacelle held to the body by a second hinge with its own spring on the tilt axis. Before folding the pins are pulled.
    /// </summary>
    internal sealed class Braces
    {
        public static float Strength = 6e6f;

        private readonly Aircraft craft;
        private readonly TiltDriver tilt;
        private readonly List<int> panels = new List<int>(), nacelles = new List<int>();
        private readonly List<(HingeJoint joint, int hinge, float from)> springs = new List<(HingeJoint, int, float)>();
        private readonly List<Joint> pins = new List<Joint>();
        private float still;
        private bool lost, fresh = true;
        public bool In => pins.Count > 0;

        public Braces(AircraftDriver d)
        {
            craft = d.Aircraft;
            tilt = d.GetComponent<TiltDriver>();
            if (tilt == null) return;
            foreach (string side in new[] { "L", "R" })
            {
                int w = tilt.Find("wing2_" + side), e = tilt.Find("engine_" + side);
                if (w >= 0) panels.Add(w);
                if (e >= 0) nacelles.Add(e);
            }
            foreach (UnitPart p in craft.partLookup)
            {
                if (p == null || !(p.name.StartsWith("wing") || p.name.StartsWith("engine_"))) continue;
                p.OnDetach += _ => { lost = true; Pull(); };
                // shot to pieces: the game weakens only its own joints, so the folding hinge and the pins would still carry the part. Limits only, because a hit can arrive inside a collision, where nothing may be destroyed
                UnitPart q = p;
                q.onApplyDamage += hit =>
                {
                    if (craft.simplePhysics || hit.hitPoints > q.GetStructuralThreshold()) return;
                    lost = true;
                    foreach (Joint j in pins) if (j != null) j.breakForce = j.breakTorque = 0f;
                    foreach (HingeJoint h in q.GetComponents<HingeJoint>()) h.breakForce = h.breakTorque = 0f;
                };
            }
            craft.onSetPhysicsLod += () => { if (craft.simplePhysics) { Pull(); fresh = true; } };       // one body again: its parts come back as built
        }

        public void Step(bool spread, float dt)
        {
            if (craft.simplePhysics || lost) { if (In) Pull(); return; }
            if (!spread) { still = 0f; fresh = false; if (In) Pull(); return; }
            if (In)
            {
                foreach ((HingeJoint joint, int hinge, float from) in springs) if (joint != null) joint.spring = Spring(hinge, from);
                return;
            }
            still += dt;
            float bent = 0f;
            bool ready = true;
            foreach (int i in panels) bent = Mathf.Max(bent, Mathf.Abs(tilt.Actual(i)));
            foreach (int i in panels.Concat(nacelles)) ready &= tilt.Part(i) is AeroPart p && p != null && (p.IsDetached() || p.rb != null && !p.HasSimplePhysics());
            // Just made, the aircraft stands exactly as built: pinned in the first step. One that starts in fast flight, heavy, bends its wings at once and would otherwise hang on the bare hinges for two seconds; that can tear them off.
            if (!(fresh && ready && bent < 1f) && (still < 0.05f || bent >= 0.15f && still < 2f)) return;
            fresh = false;
            foreach (int i in panels.Concat(nacelles))
            {
                AeroPart part = tilt.Part(i);
                Transform axis = tilt.Anchor(i);
                if (part == null || part.rb == null || part.IsDetached() || part.HasSimplePhysics()) continue;
                Joint j;
                if (panels.Contains(i)) j = part.gameObject.AddComponent<FixedJoint>();
                else
                {
                    var h = part.gameObject.AddComponent<HingeJoint>();
                    h.anchor = part.transform.InverseTransformPoint(axis.position);
                    h.axis = part.transform.InverseTransformDirection(axis.forward);
                    float from = tilt.Actual(i);
                    h.useSpring = true; h.spring = Spring(i, from);
                    springs.Add((h, i, from));
                    j = h;
                }
                j.connectedBody = craft.rb;
                j.enableCollision = false;
                j.breakForce = Strength; j.breakTorque = Strength;
                pins.Add(j);
            }
            Log.Event("pins", "in", pins.Count);
        }

        private JointSpring Spring(int i, float from) => new JointSpring { spring = tilt.Spring(i), damper = tilt.Damp(i), targetPosition = tilt.Angle(i) + tilt.Trim(i) - from };

        /// <summary>At once: the game takes the bodies away in the same step, and a body with a joint on it stays.</summary>
        private void Pull()
        {
            foreach (Joint j in pins) if (j != null) Object.DestroyImmediate(j);
            if (pins.Count > 0) Log.Event("pins", "in", 0);
            pins.Clear(); springs.Clear(); still = 0f;
        }
    }
}
