using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// One rotor of the pair on the game's ConstantSpeedProp: brakes it to a standstill with the blades following the air, switches the class off, turns the hub to its
    /// parking place and folds the blades aft; and back. Node tree of the model (hub_visible turns about z):
    ///   hub_visible / blade1 (pitch node, on the shaft) / fold1 (hinge) / roll1 (turns about the span) / mesh
    /// </summary>
    internal sealed class RotorUnit
    {
        // measured on the finished nacelle (art\nacelle\fold.json); right side, the left one is the mirror image
        // park: nacelle level, seen from up (0) towards outboard (90); fold and roll in Blender's sense of turn
        public static float FoldDeg = 88f;
        public static float[] ParkDeg = { 55f, 175f, 295f };
        public static float[] RollDeg = { -90f, 75f, 70f };

        public readonly ConstantSpeedProp Prop;
        public readonly UnitPart Part;
        public bool Broken { get; private set; }
        public readonly bool Right;

        private readonly ControlInputs own = new ControlInputs();
        private readonly Collider disc;
        private readonly GameObject hub;
        private readonly Transform[] roots, folds, rolls;
        private readonly Quaternion[] foldRest, rollRest;
        private readonly List<ConstantSpeedProp.PropBlade> blades;
        private readonly float power, friction, torque, pitchMin, pitchMax, rpmLimit, pitchSign, turn, bite, drag;
        private readonly float bladeLength;
        private bool wasStopped, parked;
        private float hubFrom, hubTo, pitchAtStop;
        private readonly float[] rest;               // where each blade stands with the hub at 0, up to outboard
        private readonly int[] slot;

        public RotorUnit(ConstantSpeedProp prop, bool right)
        {
            Prop = prop; Right = right;
            Part = Game.PropPart(prop);
            disc = Game.PropDisc(prop); hub = Game.PropHub(prop); blades = Game.PropBlades(prop);
            power = Game.PropPower(prop); friction = Game.PropFriction(prop); torque = Game.PropTorque(prop);
            pitchMin = Game.PitchMin(prop); pitchMax = Game.PitchMax(prop); rpmLimit = Game.PropRpmLimit(prop);
            bite = Game.PropBite(prop); drag = Game.PropDrag(prop);
            turn = (int)Game.PropTurn.GetValue(prop);
            pitchSign = turn * (int)Game.PropPitchSide.GetValue(prop);           // PropBlade.SetPitch gets change x -turn x -side
            roots = blades.Select(b => Game.BladeRoot(b)).ToArray();
            bladeLength = Game.BladeLift(blades[0]).localPosition.z;
            folds = roots.Select(r => Child(r, "fold")).ToArray();
            rolls = folds.Select(f => Child(f, "roll")).ToArray();
            foldRest = folds.Select(f => f != null ? f.localRotation : Quaternion.identity).ToArray();
            rollRest = rolls.Select(f => f != null ? f.localRotation : Quaternion.identity).ToArray();
            rest = roots.Select(r => { Vector3 d = hub.transform.InverseTransformDirection(r.forward); return Mathf.Atan2(d.x * (right ? 1f : -1f), d.y) * Mathf.Rad2Deg; }).ToArray();
            slot = new int[roots.Length];
            Game.PropInputs(prop) = own;
            prop.OnBladeDamage += () => Broken = true;
            Part.OnDetach += _ => Broken = true;
        }

        private static Transform Child(Transform of, string start)
        {
            if (of == null) return null;
            foreach (Transform t in of) if (t.name.StartsWith(start, System.StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        public float Ratio => Game.PropSpin(Prop) * 9.549297f / rpmLimit;
        public float Thrust => Prop.enabled ? Game.PropThrust(Prop) : 0f;
        /// <summary>All the blades did to the hub in the last step, also across the shaft. N and Nm in the world.</summary>
        public ForceAndTorque Force => Prop.enabled ? Game.PropForce(Prop) : default;
        /// <summary>Degrees the blades may stand steeper than the air that meets them, and the share of full speed at which that has shrunk to nothing.</summary>
        public static float BiteMost = 10f, SpinLeast = 0.88f;
        public float FullSpin => rpmLimit / 9.549297f;
        public float Spin { get => Game.PropSpin(Prop); set { Game.PropSpin(Prop) = value; Prop.RPM = value * 9.549297f; } }
        public bool CanFold => folds.All(f => f != null) && !Broken;

        /// <summary>A copy of the aircraft that is first seen in the air starts at 0 rpm: the game sets the speed before the first position has come.</summary>
        public void AtSpeed() => Spin = rpmLimit * 1.02f / 9.549297f;

        /// <summary>In fast flight from the first moment: blades at the angle they will need, or they would stand in the wind as a brake until the governor has turned them.</summary>
        public void AtSpeed(Aircraft a) { AtSpeed(); Pitch(Mathf.Clamp(Neutral(a) + 5f, pitchMin, pitchMax)); }

        /// <summary>The blade angle at which the rotor neither pulls nor brakes: the class's own angle of attack solved for 0.</summary>
        private float Neutral(Aircraft a)
        {
            Rigidbody rb = Part.rb;
            if (rb == null) return Prop.PropPitch;
            Vector3 v = a.simplePhysics ? rb.GetPointVelocity(Part.xform.position) : rb.linearVelocity;
            if (NetworkSceneSingleton<LevelInfo>.i != null) v -= NetworkSceneSingleton<LevelInfo>.i.GetWind(Prop.transform.GlobalPosition());
            float axial = Mathf.Max(Vector3.Dot(v, Prop.transform.forward), 0f);
            return Mathf.Atan2(axial, 0.75f * bladeLength * Prop.RPM * 0.1047f) * Mathf.Rad2Deg;
        }

        /// <summary>Every physics step, before the class itself runs.</summary>
        public void Write(ConvertSequencer q, ControlInputs pilot, Aircraft a, float lever)
        {
            if (Prop == null || Part == null) return;
            own.pitch = pilot.pitch; own.roll = pilot.roll; own.yaw = pilot.yaw; own.brake = pilot.brake; own.customAxis1 = pilot.customAxis1;
            own.throttle = lever * q.RotorLever;
            if (Broken)
            {
                if (!q.Neutral && !q.Stopped) { Game.PitchMin(Prop) = pitchMin; Game.PitchMax(Prop) = pitchMax; }       // what is left of it keeps pulling
                Friction(q.Braking || q.Stopped); if (q.Stopped && Prop.enabled) Halt(q);
                return;
            }
            if (q.Stopped != wasStopped)
            {
                wasStopped = q.Stopped;
                if (q.Stopped) Halt(q); else Restart();
            }
            disc.enabled = !(q.Neutral || q.Stopped);                            // below 60 rpm a touch would make the disc solid
            if (q.Stopped) return;
            Game.PropBite(Prop) = bite * q.Bite; Game.PropDrag(Prop) = drag * q.Bite;       // the lift that incidence leaves on neutral blades must not end in one step
            Game.PropPower(Prop) = q.Braking ? 0f : power;
            Friction(q.Braking, q.Cfg.BrakeNm);
            Game.PropTorque(Prop) = q.Stage == Stage.Spin ? q.Cfg.SpinNm : torque;
            if (q.Neutral)
            {
                float p = Mathf.Min(Neutral(a) + (q.Braking ? q.Cfg.StopBias : 0f), 90f);
                if (a.speed < 25f) p = Mathf.MoveTowards(Prop.PropPitch, p, 90f * Time.fixedDeltaTime);      // on deck there is no air to follow: turn them at a visible pace
                Game.PitchMin(Prop) = Game.PitchMax(Prop) = p;
            }
            else
            {
                Game.PitchMin(Prop) = pitchMin;
                // The governor of the game wants a fixed angle to the air and runs the blades up to their stop when it does not get it: turned out of fast air they stalled, one rotor stood still and the aircraft rolled over. So they give way when it slows down, and below SpinLeast the air drives it.
                Game.PitchMax(Prop) = q.Stage == Stage.Rotor && a.speed > 50f ? Mathf.Clamp(Neutral(a) + Mathf.Clamp((Ratio - SpinLeast) * 100f, -14f, BiteMost), pitchMin, pitchMax) : pitchMax;
            }
        }

        private void Friction(bool brake, float nm = 14000f) => Game.PropFriction(Prop) = brake ? nm : friction;

        private void Halt(ConvertSequencer q)
        {
            Spin = 0f;
            pitchAtStop = q.InStage == 0f && q.IndexDone < 1f ? Prop.PropPitch : 90f;      // seen for the first time as a jet: feathered at once
            if (pitchAtStop == 90f) Pitch(90f);
            AudioSource s = Game.PropAudio(Prop);
            if (s != null) { s.volume = 0f; s.enabled = false; }
            List<Mesh> blur = Game.PropDiscMeshes(Prop);
            MeshFilter shown = Game.PropDiscMesh(Prop);
            if (shown != null && blur != null && blur.Count > 0) shown.mesh = blur[0];
            foreach (ConstantSpeedProp.PropBlade b in blades) if (b.renderer != null) b.renderer.enabled = true;
            Prop.enabled = false;
            // nearest parking place: with three equal blades never more than 60 degrees away
            float out_ = Right ? 1f : -1f, now = hub.transform.localEulerAngles.z, turnBy = 360f;       // the hub angle grows from up towards the left wing
            foreach (float p in ParkDeg) { float d = Mathf.DeltaAngle(now, (rest[0] - p) * out_); if (Mathf.Abs(d) < Mathf.Abs(turnBy)) turnBy = d; }
            hubFrom = now; hubTo = now + turnBy;
            for (int i = 0; i < slot.Length; i++)
            {
                float at = rest[i] - hubTo * out_, best = 360f;
                for (int k = 0; k < ParkDeg.Length; k++) { float off = Mathf.Abs(Mathf.DeltaAngle(at, ParkDeg[k])); if (off < best) { best = off; slot[i] = k; } }
            }
            parked = true;
        }

        private void Restart()
        {
            Pitch(90f);
            Spin = 0f;
            Prop.enabled = true;
            parked = false;
        }

        /// <summary>Turns the blades by hand while the class is off, and keeps its own count right.</summary>
        private void Pitch(float to)
        {
            float change = (to - Prop.PropPitch) * pitchSign;
            if (Mathf.Abs(change) < 0.0001f) return;
            foreach (Transform t in roots) if (t != null) t.Rotate(0f, 0f, change, Space.Self);
            Prop.PropPitch = to;
        }

        /// <summary>Once a frame: hub, fold and roll. Also once with fold 0 after the way back, so that nothing is left bent.</summary>
        public void Pose(ConvertSequencer q)
        {
            if (Prop == null || hub == null) return;
            if (q.Stopped && parked)
            {
                if (q.WantJet || q.IndexDone < 1f) hub.transform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Lerp(hubFrom, hubTo, q.IndexDone));
                Pitch(Mathf.Lerp(pitchAtStop, 90f, q.IndexDone));
            }
            float side = Right ? 1f : -1f;
            for (int i = 0; i < folds.Length; i++)
            {
                if (folds[i] == null) continue;
                folds[i].localRotation = foldRest[i] * Quaternion.Euler(0f, FoldDeg * q.Fold * side, 0f);
                if (rolls[i] != null) rolls[i].localRotation = rollRest[i] * Quaternion.Euler(0f, 0f, -RollDeg[slot[i]] * q.Roll * side);
            }
        }

    }
}
