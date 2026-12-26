using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The jet of one nacelle and the motor beside it. The jet has inputs of its own, so that the lever can mean rotor pull and jet thrust at different times. An idling jet
    /// pushes exactly 0 N because its loss is set above its thrust.
    /// </summary>
    internal sealed class JetUnit
    {
        public readonly Turbofan Jet;
        public readonly TurbineEngine Motor;
        private readonly ControlInputs own = new ControlInputs();
        private readonly float motorVolume;
        public float Limit = 1f;
        /// <summary>0..1: what of the thrust gets out while the wings of a launched aircraft open.</summary>
        public float Gate = 1f;

        public JetUnit(Turbofan jet, TurbineEngine motor)
        {
            Jet = jet; Motor = motor;
            motorVolume = motor != null ? Game.MotorVolume(motor) : 0f;
            Game.JetInputs(jet) = own;
            if (jet != null) Guard.Run("jet_curve", () => Game.JetBySpeed(jet) = new AnimationCurve(BySpeed));
        }

        /// <summary>km/h, for the encyclopedia: level flight ends near it at every height, clean a little above, with full pylons a little below (v18/speed18.py).</summary>
        public const float TopSpeed = 650f;
        /// <summary>
        /// Share of the static thrust over m/s, in place of the bundle's curve. Up to 125 m/s nearly the same, so take-off, climb and the change to the jet stay as they were; above that it fades until it only just
        /// carries the drag at 180 m/s. Two fans that share their nacelles with stopped rotors are no fighter's engines.
        /// </summary>
        private static readonly Keyframe[] BySpeed =
        {
            new Keyframe(0f, 1f, 0f, 0f), new Keyframe(40f, 1f, 0f, 0f), new Keyframe(64.8642f, 0.9394f, -0.0013f, -0.0013f), new Keyframe(125f, 0.875f, -0.0008f, -0.0012f),
            new Keyframe(150f, 0.71f, -0.0127f, -0.0127f), new Keyframe(180f, 0.262f, -0.0095f, -0.0095f), new Keyframe(215f, 0.09f, -0.002f, -0.002f), new Keyframe(400f, 0.05f, 0f, 0f),
        };

        public float Thrust => Jet != null ? Game.JetThrust(Jet) : 0f;

        public void Write(ConvertSequencer q, float lever)
        {
            if (Jet == null) return;
            own.throttle = q.JetsRun ? Mathf.Min(lever, q.BurnerFree ? 1f : q.Cfg.JetLeverMax) * Limit : 0f;
            Jet.SetParasiticLoss(1.1f * Jet.staticThrust * (1f - q.JetOpen * Gate));
            if (Motor != null) Game.MotorVolume(Motor) = motorVolume * (1f - q.Progress);
        }
    }
}
