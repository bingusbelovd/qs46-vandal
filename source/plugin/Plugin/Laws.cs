using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The flight computer. On rotors it works like the game's helicopter law (HeloControlsFilter.HeloFlyByWire: turn rates, sideslip kept small), as a jet it is the game's own FlyByWire; between the two it
    /// blends, and the law that is not in charge is kept at the present stick, so nothing jumps. The stock ControlsFilter runs no law below 25 m/s, therefore this takes its place. Numbers: design\FLIGHT.md 6.
    /// </summary>
    internal sealed class Laws
    {
        public static float GLimit = 3f, SlipStrength = 0.1f, SlipFrom = 40f, SlipTo = 60f, HubArm = 0.60f, TrimArm = 1f, StickLeast = 0.5f, TrimS = 0.1f;
        public static Vector3 Direct = new Vector3(3f, 3f, 1.6f), MaxRate = new Vector3(0.7f, 0.8f, 1.2f), P = new Vector3(2f, 0.4f, 0.3f), D = new Vector3(0.03f, 0f, 0.01f);

        private Vector3 before, sum;
        private readonly ControlInputs own = new ControlInputs();
        private Action<ControlInputs, Aircraft> hover;
        /// <summary>0 = rotor law, 1 = jet law.</summary>
        public float Share { get; private set; }
        private float trim;
        private float restG, restAlpha;                         // what the aircraft was built with

        /// <summary>As the hub of a helicopter does it: the pull of the rotors gets an arm by the stick. Side by side rotors have no other way to raise or lower the nose in the hover.</summary>
        public void Hub(Conversion c, ControlInputs pilot)
        {
            if (!c.Craft.LocalSim || c.Seq.Stopped) { trim = 0f; return; }
            float pull = 0f, airborne = Mathf.InverseLerp(0.6f, 5f, c.Craft.radarAlt);           // on the wheels the push across the shaft helps to lift the nose on a rolling start
            Vector3 middle = c.Craft.cockpit is AeroPart main && main.HasSimplePhysics() ? c.Craft.rb.worldCenterOfMass : c.Craft.GetCenterOfMass(), turn = Vector3.zero;
            foreach (RotorUnit r in c.Rotors)
            {
                if (r.Broken) continue;
                pull += Mathf.Max(r.Thrust, 0f);
                ForceAndTorque f = r.Force;
                Vector3 at = r.Part.xform.position - middle, shaft = r.Prop.transform.forward * r.Thrust;
                turn += Vector3.Cross(at, shaft) + airborne * (Vector3.Cross(at, f.force - shaft) + f.torque);
            }
            // The shafts pass over the centre of mass as soon as the nacelles lean, and in fast air the blades push back across the shaft: the rotors trim all of it out, so the stick only has to steer.
            // In fast air both hold at least as much as at a pull of some of the weight: with the lever low the rotors pull nothing, and just then the pilot brakes with them.
            float air = c.Craft.GetMass() * 9.81f * Mathf.InverseLerp(15f, 40f, c.Craft.speed) * c.Seq.Bite, most = TrimArm * Mathf.Max(pull, air);
            trim = Mathf.Lerp(trim, Mathf.Clamp(-Vector3.Dot(turn, c.Craft.transform.right), -most, most), Time.fixedDeltaTime / TrimS);
            c.Craft.rb.AddTorque(c.Craft.transform.right * (Mathf.Clamp(pilot.pitch, -1f, 1f) * HubArm * Mathf.Max(pull, StickLeast * air) + trim));
        }

        public void Filter(Conversion c, ControlsFilter filter, ControlInputs inputs, Rigidbody rb)
        {
            Aircraft a = c.Craft;
            object auto = Game.AutoHover.GetValue(filter);
            if (a.IsAutoHoverEnabled())
            {
                if (hover == null) hover = (Action<ControlInputs, Aircraft>)Delegate.CreateDelegate(typeof(Action<ControlInputs, Aircraft>), auto, Game.HoverMethod);
                hover(inputs, a);
                if (a.LocalSim) inputs.customAxis1 = c.Tilt.Commanded / Nacelles.Forward;                    // it writes its own angle
            }
            Vector3 raw = new Vector3(inputs.pitch, inputs.yaw, inputs.roll), w = rb.transform.InverseTransformDirection(rb.angularVelocity);
            float eas = a.speed * Mathf.Sqrt(a.airDensity / 1.225f);
            Share = Mathf.Max(c.Seq.Progress, Mathf.InverseLerp(70f, 85f, c.Tilt.Least) * Mathf.Clamp01((eas - 110f) / 40f));     // the rotor law's gains do not fall with speed
            ControlsFilter.FlyByWire jet = filter.GetFlyByWire();
            Vector3 h = Share < 1f ? Rotor(a, raw, w) : Vector3.zero, j = Vector3.zero;
            if (Share > 0f)
            {
                own.pitch = raw.x; own.yaw = raw.y; own.roll = raw.z; own.throttle = inputs.throttle;
                Game.LimitFactor(jet) = 1f;
                Limits(c, jet);
                jet.Filter(a, own, w, true);
                j = new Vector3(own.pitch, own.yaw, own.roll);
            }
            Vector3 o = Vector3.Lerp(h, j, Share);
            if (Share <= 0f) { Game.PitchAdjuster(jet) = o.x; Game.RollTrim(jet) = 0f; }
            if (Share >= 1f) { sum = new Vector3(o.x, o.y, -o.z) * 0.5f; before = Vector3.zero; }
            inputs.pitch = o.x; inputs.yaw = o.y; inputs.roll = o.z;
        }

        /// <summary>N for each jet: from here on all of the wider limits.</summary>
        private const float FullPush = 25000f;

        /// <summary>
        /// Nozzles that turn let the computer pull harder, 9 g instead of 8 and 17 degrees instead of 15, but only as far as the jets really push: with the lever back, on rotors or with one jet dead it is the aircraft it always was.
        /// The nozzles alone hardly raise the nose, they sit only two metres behind the balance point; what they add is mostly roll at low speed.
        /// </summary>
        private void Limits(Conversion c, ControlsFilter.FlyByWire jet)
        {
            if (restG <= 0f) { restG = jet.GetGLimit(); restAlpha = Game.AlphaLimit(jet); }
            EngineTuning e = c.Engine;
            float push = e.Vector > 0f ? Mathf.Clamp01(Mathf.Min(c.Jets[0].Thrust, c.Jets[1].Thrust) / FullPush) * c.Seq.JetOpen : 0f;
            jet.SetGLimit(Mathf.Lerp(restG, e.GLimit, push));
            Game.AlphaLimit(jet) = Mathf.Lerp(restAlpha, e.Alpha, push);
            allowedG = jet.GetGLimit(); allowedAlpha = Game.AlphaLimit(jet);
        }
        private float allowedG, allowedAlpha;
        /// <summary>For the tests: what the computer allows at the moment; zero before the first step as a jet.</summary>
        public string Said => System.FormattableString.Invariant($"g_limit={allowedG:0.0} alpha_limit={allowedAlpha:0.0}");

        private Vector3 Rotor(Aircraft a, Vector3 raw, Vector3 w)
        {
            float most = GLimit * 9.81f / Mathf.Max(a.speed, 10f), dt = Time.fixedDeltaTime;
            Vector3 e = w - new Vector3(Mathf.Clamp(raw.x * MaxRate.x, -most, most), raw.y * MaxRate.y, -raw.z * MaxRate.z);
            Vector3 change = (e - before) / dt;
            before = e;
            if (a.speed > SlipFrom)
                e.y += TargetCalc.GetAngleOnAxis(a.rb.linearVelocity, a.transform.forward, a.transform.up) * 0.1f * SlipStrength * Mathf.Clamp01((a.speed - SlipFrom) / (SlipTo - SlipFrom))
                    * Mathf.Clamp01(2f * Vector3.Dot(a.rb.linearVelocity, a.transform.forward) / a.speed);      // flying backwards it must not turn the aircraft round
            Vector3 more = -(Vector3.Scale(e, P) + Vector3.Scale(change, D)) * dt, now = -Vector3.Scale(e, Direct) + sum;
            for (int i = 0; i < 3; i++) if (Mathf.Abs(now[i]) < 1f || more[i] * now[i] < 0f) sum[i] += more[i];      // at the end of the stick it stops adding up, or it would swing over afterwards
            sum = new Vector3(Mathf.Clamp(sum.x, -1f, 1f), Mathf.Clamp(sum.y, -1f, 1f), Mathf.Clamp(sum.z, -1f, 1f));
            if (a.radarAlt < 0.5f) sum = Vector3.zero;
            return new Vector3(Mathf.Clamp(-e.x * Direct.x + sum.x, -1f, 1f), Mathf.Clamp(-e.y * Direct.y + sum.y, -1f, 1f), -Mathf.Clamp(-e.z * Direct.z + sum.z, -1f, 1f));
        }

        [HarmonyPatch(typeof(ControlsFilter), nameof(ControlsFilter.Filter))]
        private static class Patch
        {
            private static bool Prefix(ControlsFilter __instance, Aircraft ___aircraft, ControlInputs inputs, Rigidbody rb)
            {
                Conversion c = ___aircraft != null ? Conversion.Of(___aircraft) : null;
                if (c == null || !c.Tilt.Works) return true;
                Guard.Run("law", () => c.Law.Filter(c, __instance, inputs, rb));
                return false;
            }
        }
    }
}
