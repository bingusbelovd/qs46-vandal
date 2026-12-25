using System.Collections.Generic;
using UnityEngine;
using QS46Vandal.Runtime;

namespace QS46Vandal
{
    /// <summary>
    /// Turns the parts on the hinges listed in <see cref="TiltSettings"/> with the game's own AeroPart.SetHingeJoint, as SwingWingController and TiltWingController do: joints between bodies on the machine that simulates
    /// the aircraft, plain transforms where the aircraft is one body (other machines, distant AI). Plugin.OnBundleReady adds it to the prefab. Runs on every machine.
    /// Progress 0 = modelled pose, 1 = every hinge at its full angle. The wish comes from customAxis1, which the game sends to everybody, or from <see cref="Wish"/> when a controller of the mod sets it.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class TiltDriver : MonoBehaviour
    {
        private sealed class Hinge
        {
            public AeroPart Part;
            public Transform Anchor;
            public readonly List<AeroPart> To = new List<AeroPart>();
            public readonly List<Transform> Counter = new List<Transform>();
            public readonly List<(AeroPart part, float area, float drag)> Areas = new List<(AeroPart, float, float)>();
            public float Angle, Speed, From, Until, Spring, Damp, Break, Now;
            public int Iterations;
            public float Share => Angle == 0f ? 0f : Now / Angle;
            public float? Goal;
            public Quaternion Rest;          // the part seen from what carries the anchor, modelled pose
            public float Trim;               // degrees added to the spring's wish so that the part stands where it should
            public float Actual()
            {
                Quaternion zero = Anchor.parent.rotation * Rest;
                Vector3 axis = Anchor.forward, u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                return Vector3.SignedAngle(u, Part.xform.rotation * Quaternion.Inverse(zero) * u, axis);
            }
        }

        private readonly List<Hinge> hinges = new List<Hinge>();
        private ControlInputs inputs;
        private Aircraft aircraft;
        private bool flown;

        /// <summary>0..1 from a controller of the mod; null = follow customAxis1. Set it from values that every machine has, or the others see another angle.</summary>
        public float? Wish { get; set; }
        /// <summary>0..1, how far the slowest hinge has come. customAxis1 is the wish, never write the progress back into it: the keys change it from its present value.</summary>
        public float Progress { get; private set; }
        /// <summary>Degrees of hinge i now.</summary>
        public float Angle(int i) => hinges[i].Now;
        /// <summary>Degrees of hinge i as its body really stands: under load the joint of the game gives way by a few degrees.</summary>
        public float Actual(int i) => hinges[i].Part == null || hinges[i].Anchor == null ? hinges[i].Now : hinges[i].Now + Mathf.DeltaAngle(hinges[i].Now, hinges[i].Actual());
        public float Spring(int i) => hinges[i].Spring;
        public float Damp(int i) => hinges[i].Damp;
        public float Trim(int i) => hinges[i].Trim;
        public int Count => hinges.Count;
        public AeroPart Part(int i) => hinges[i].Part;
        public Transform Anchor(int i) => hinges[i].Anchor;
        /// <summary>The hinge of a part by its name, or -1.</summary>
        public int Find(string part) => hinges.FindIndex(h => h.Part != null && h.Part.name == part);
        /// <summary>Degrees from the modelled pose for one hinge, instead of the common wish; and its speed if above 0.</summary>
        public void Aim(int i, float degrees, float speed = 0f) { hinges[i].Goal = degrees; if (speed > 0f) hinges[i].Speed = speed; }
        /// <summary>Puts one hinge there without turning (aircraft seen for the first time). Only while the aircraft is one body.</summary>
        public void Set(int i, float degrees)
        {
            Hinge h = hinges[i];
            h.Goal = degrees;
            if (h.Part == null || h.Anchor == null || !h.Part.HasSimplePhysics()) return;
            Hold(h); Turn(h, degrees); Hold(h);
        }

        private void Awake()
        {
            if (!gameObject.scene.IsValid()) return;
            aircraft = GetComponent<Aircraft>();
            var s = GetComponent<TiltSettings>();
            if (aircraft == null || s == null) { enabled = false; return; }
            inputs = aircraft.GetInputs();
            for (int i = 0; i < s.parts.Length; i++)
            {
                var h = new Hinge
                {
                    Part = (AeroPart)s.parts[i], Anchor = s.anchors[i], Angle = s.angle[i], Speed = s.speed[i], From = s.window[2 * i], Until = s.window[2 * i + 1], Spring = s.spring[i], Damp = s.damp[i], Break = s.breakStrength[i], Iterations = s.iterations[i],
                };
                for (int k = 0; k < s.connected.Length; k++) if (s.connectedOf[k] == i) h.To.Add((AeroPart)s.connected[k]);
                for (int k = 0; k < s.counter.Length; k++) if (s.counterOf[k] == i) h.Counter.Add(s.counter[k]);
                for (int k = 0; k < s.areaParts.Length; k++) if (s.areaOf[k] == i) h.Areas.Add(((AeroPart)s.areaParts[k], s.areaChange[k], s.dragChange[k]));
                if (h.Part != null && h.Anchor != null) h.Rest = Quaternion.Inverse(h.Anchor.parent.rotation) * h.Part.transform.rotation;
                hinges.Add(h);
            }
        }

        /// <summary>
        /// Puts every hinge at once where `share` says, without turning: for an aircraft that comes into being in the air. False = too late, the aircraft is already many bodies on joints (a player's own aircraft after SetLocalSim)
        /// or has flown a step; then the hinges turn there at their own speed. In one body the game hangs the part below the anchor, so the first call must see the modelled pose and the second the wanted one.
        /// </summary>
        public bool StartAt(float share)
        {
            Wish = share;
            if (flown) return false;
            foreach (Hinge h in hinges) if (h.Part == null || h.Anchor == null || !h.Part.HasSimplePhysics()) return false;
            foreach (Hinge h in hinges)
            {
                Hold(h);
                Turn(h, Goal(h, share));
                Hold(h);
            }
            return true;
        }

        private static void Hold(Hinge h)
        {
            for (int k = 0; k < h.To.Count; k++) if (h.To[k] != null) h.Part.SetHingeJoint(k, h.To[k], h.Spring, h.Damp, h.Now + h.Trim, h.Break, h.Anchor, h.Iterations);
        }

        private static float Goal(Hinge h, float share) => h.Angle * Mathf.Clamp01((share - h.From) / (h.Until - h.From));

        private void Turn(Hinge h, float to)
        {
            float moved = to - h.Now;
            if (moved == 0f) return;
            h.Now = to;
            foreach (Transform t in h.Counter) if (t != null) t.Rotate(0f, 0f, -moved, Space.Self);
            foreach ((AeroPart part, float area, float drag) in h.Areas)
            {
                if (part == null) continue;
                if (area != 0f) part.ModifyWingArea(area * moved / h.Angle);
                if (drag != 0f) part.ModifyDrag(drag * moved / h.Angle);
            }
        }

        private void FixedUpdate()
        {
            if (inputs == null) return;
            float wish = !aircraft.networked ? 0f : Mathf.Clamp01(Wish ?? inputs.customAxis1), least = 1f;
            foreach (Hinge h in hinges)
            {
                if (h.Part == null || h.Anchor == null) continue;
                Turn(h, Mathf.MoveTowards(h.Now, h.Goal ?? Goal(h, wish), h.Speed * Time.fixedDeltaTime));
                if (h.Part.HasSimplePhysics() || h.Part.IsDetached()) h.Trim = 0f;
                else h.Trim = Mathf.Clamp(h.Trim + Mathf.Clamp(Mathf.DeltaAngle(h.Actual(), h.Now), -2f, 2f) * 1.5f * Time.fixedDeltaTime, -5f, 5f);
                // in every step, also when nothing moves: the first call makes the joint, and the game may change between one body and many at any time
                Hold(h);
                least = Mathf.Min(least, h.Share);
            }
            flown = true;
            Progress = hinges.Count == 0 ? 0f : least;
        }
    }
}
