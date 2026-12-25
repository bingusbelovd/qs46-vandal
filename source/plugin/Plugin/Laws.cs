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
        public static float GLimit = 3f, SlipStrength = 0.1f, SlipFrom = 40f, SlipTo = 60f, HubArm = 0.60f, TrimArm = 0.95f;
        public static Vector3 Direct = new Vector3(3f, 3f, 1.6f), MaxRate = new Vector3(0.7f, 0.8f, 1.2f), P = new Vector3(2f, 0.4f, 0.3f), D = new Vector3(0.03f, 0f, 0.01f);

        private Vector3 before, sum;
        private readonly ControlInputs own = new ControlInputs();
        private Action<ControlInputs, Aircraft> hover;
        /// <summary>0 = rotor law, 1 = jet law.</summary>
        public float Share { get; private set; }
        /// <summary>How much of the stick the rotor law needs for good to keep the nose from rising; 1 = all of it.</summary>
        public float NoseDown => sum.x;

        /// <summary>As the hub of a helicopter does it: the pull of the rotors gets an arm by the stick. Side by side rotors have no other way to raise or lower the nose in the hover.</summary>
        public void Hub(Conversion c, ControlInputs pilot)
        {
            if (!c.Craft.LocalSim || c.Seq.Neutral || c.Seq.Stopped) return;
            float pull = 0f;
            Vector3 middle = c.Craft.cockpit is AeroPart main && main.HasSimplePhysics() ? c.Craft.rb.worldCenterOfMass : c.Craft.GetCenterOfMass(), turn = Vector3.zero;
            foreach (RotorUnit r in c.Rotors)
            {
                if (r.Broken) continue;
                pull += Mathf.Max(r.Thrust, 0f);
                turn += Vector3.Cross(r.Prop.transform.position - middle, r.Prop.transform.forward * r.Thrust);
            }
            // The shafts pass over the centre of mass as soon as the nacelles lean: the rotors trim their own pull out, so the stick only has to steer.
            float trim = Mathf.Clamp(-Vector3.Dot(turn, c.Craft.transform.right), -TrimArm * pull, TrimArm * pull);
            c.Craft.rb.AddTorque(c.Craft.transform.right * (Mathf.Clamp(pilot.pitch, -1f, 1f) * HubArm * pull + trim));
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
            Share = Mathf.Max(c.Seq.Progress, c.Tilt.Least > 80f ? Mathf.Clamp01((eas - 110f) / 40f) : 0f);     // the rotor law's gains do not fall with speed
            ControlsFilter.FlyByWire jet = filter.GetFlyByWire();
            Vector3 h = Share < 1f ? Rotor(a, raw, w) : Vector3.zero, j = Vector3.zero;
            if (Share > 0f)
            {
                own.pitch = raw.x; own.yaw = raw.y; own.roll = raw.z; own.throttle = inputs.throttle;
                Game.LimitFactor(jet) = 1f;
                jet.Filter(a, own, w, true);
                j = new Vector3(own.pitch, own.yaw, own.roll);
            }
            Vector3 o = Vector3.Lerp(h, j, Share);
            if (Share <= 0f) { Game.PitchAdjuster(jet) = o.x; Game.RollTrim(jet) = 0f; }
            if (Share >= 1f) { sum = new Vector3(o.x, o.y, -o.z) * 0.5f; before = Vector3.zero; }
            inputs.pitch = o.x; inputs.yaw = o.y; inputs.roll = o.z;
        }

        private Vector3 Rotor(Aircraft a, Vector3 raw, Vector3 w)
        {
            float most = GLimit * 9.81f / Mathf.Max(a.speed, 10f), dt = Time.fixedDeltaTime;
            Vector3 e = w - new Vector3(Mathf.Clamp(raw.x * MaxRate.x, -most, most), raw.y * MaxRate.y, -raw.z * MaxRate.z);
            Vector3 change = (e - before) / dt;
            before = e;
            if (a.speed > SlipFrom)
                e.y += TargetCalc.GetAngleOnAxis(a.rb.linearVelocity, a.transform.forward, a.transform.up) * 0.1f * SlipStrength * Mathf.Clamp01((a.speed - SlipFrom) / (SlipTo - SlipFrom));
            sum -= (Vector3.Scale(e, P) + Vector3.Scale(change, D)) * dt;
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
