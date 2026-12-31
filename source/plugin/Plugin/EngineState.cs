using UnityEngine;

namespace QS46Vandal
{
    /// <summary>The three engines of the set "Engines". Standard is the empty entry of the menu; the other two are mounts (EngineChoice).</summary>
    internal enum EngineKind { Standard, Afterburner, Economizer }

    /// <summary>
    /// What one engine is doing, for everything that shows or sounds it (NozzleRig, Plume, BurnerSounds). One per nacelle and aircraft, filled on every machine, for its own and for remote aircraft.
    /// There is no network message of its own: the engine travels with the loadout, lever and stick with the position of the aircraft, and every machine works out the rest.
    /// </summary>
    internal sealed class EngineState
    {
        public bool Right;
        public EngineKind Kind;
        /// <summary>0..1, smoothed: what the flame shows and the thrust gives.</summary>
        public float Burner;
        /// <summary>0..1, dry thrust ratio of the turbofan.</summary>
        public float Dry;
        /// <summary>0..1, rpm ratio.</summary>
        public float Spool;
        /// <summary>Engine lost: no flame, no sound.</summary>
        public bool Dead;
        /// <summary>Degrees as really applied to the thrust: x pitch (+ = as Turbofan's localEulerAngles.x), y yaw.</summary>
        public Vector2 Vectored;
        /// <summary>The present node nozzle_L / nozzle_R; its MeshRenderer is the Standard nozzle.</summary>
        public JetNozzle Jet;
        public Transform Nozzle;
        /// <summary>Economizer: the pivot the Turbofan turns (forward = nose, up = aircraft up in jet flight). Null with the other two.</summary>
        public Transform Swivel;
    }
}
