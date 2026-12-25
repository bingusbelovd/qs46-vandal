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
        }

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
