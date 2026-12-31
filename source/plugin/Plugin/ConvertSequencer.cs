using System;

namespace QS46Vandal
{
    /// <summary>Where the change stands. The order is the way out; the way back walks UNFOLD, SPIN, LOAD.</summary>
    public enum Stage : byte { Rotor, Spool, Stop, Index, Fold, Jet, Unfold, Spin, Load }

    /// <summary>Numbers of one change. The rates are times for the whole way of a value.</summary>
    public sealed class ConvertConfig
    {
        public float JetS = 1.5f;          // jet loss 1.1 x static thrust -> 0, and back
        public float UnloadS = 1.5f;       // rotor lever 1 -> 0, and back
        public float JetDownAt = 0.4f;     // way back: jets go down once the rotor lever is this far from full load
        public float IndexS = 0.7f;
        public float FoldS = 2.0f;
        public float RollEnd = 0.5f;       // share of the fold at which the blades lie flat; later, and blade 1 touches the spinner
        public float BrakeNm = 55000f;     // hubFriction in STOP
        public float SpinNm = 32000f;      // propTorqueLimit in SPIN
        public float StopBias = 0.5f;      // degrees above the neutral pitch: the safe side when stopping (below it the rotor windmills)
        public float SpunUp = 0.93f;       // rpm ratio at which the rotor takes load again
        public float StopTimeout = 6f, SpinTimeout = 8f, SpoolTimeout = 20f;
        public float FoldMaxG = 3f;        // above it the blades wait
        public float JetLeverMax = 1f;     // lever with the burner forbidden; an engine that has one gives its full dry thrust below 1 (Conversion.Fit)
        public float BiteS = 0.6f;         // blade force (bladeEfficiency, bladeDrag) 1 -> 0 in STOP, back in LOAD (corrected by check)
    }

    /// <summary>What the sequencer has to know each physics step.</summary>
    public struct ConvertSense
    {
        public float Rpm;                  // the faster rotor, ratio
        public float SlowRpm;              // the slower rotor, ratio
        public float Thrust;               // jets + rotors now, N
        public float Needed;               // N: thrust at entry x lever now / lever at entry (way out)
        public float G;
        public bool MayStop;               // fast enough for the wing alone; until then the blades keep turning
        public bool MayFold;               // the nacelles lean far enough for the blades to pass the wing
        public bool Parked;                // on the ground with the engines off: nothing will spin the rotors up
        public bool FoldJammed;            // blade broken or nacelle badly damaged: the hinge stays where it is
    }

    /// <summary>
    /// The change between rotors and jets as actuator values that each move at their own rate, so that a change of mind at any moment walks the same way back.
    /// No engine types in here: the offline test runs this very file.
    /// </summary>
    public sealed class ConvertSequencer
    {
        public readonly ConvertConfig Cfg;
        public ConvertSequencer(ConvertConfig cfg) { Cfg = cfg; }

        public bool WantJet;
        public Stage Stage { get; private set; } = Stage.Rotor;
        public float InStage { get; private set; }

        private float jet, unload, index, fold;    // 0 = rotor mode, 1 = jet mode
        private bool stopped;
        private float bite = 1f;

        public float JetOpen => Smooth(jet);                                  // loss = 1.1 x static x (1 - JetOpen)
        public bool JetsRun => jet > 0f || Stage == Stage.Spool;              // jets follow the lever, else idle
        public float RotorLever => 1f - Smooth(unload);                       // times the pilot's lever
        public bool Stopped => stopped;                                       // rotor class switched off
        public float IndexDone => Smooth(index);
        public float Fold => Smooth(fold);
        public float Roll => Clamp01(Fold / Cfg.RollEnd);
        /// <summary>The blades follow the air (neutral pitch) and carry nothing.</summary>
        public bool Neutral => Stage == Stage.Stop || Stage == Stage.Spin;
        /// <summary>Factor on bladeEfficiency and bladeDrag. Neutral blades still catch the cross flow of the aircraft's incidence; without the fade that lift ends in one step when the class goes off (corrected by check).</summary>
        public float Bite => bite;
        public bool Braking => Stage == Stage.Stop;
        public bool BurnerFree => Stage == Stage.Jet;
        public bool Changing => Stage != Stage.Rotor && Stage != Stage.Jet;
        /// <summary>For HUD, network and log: 0 rotor .. 1 jet.</summary>
        public float Progress => (jet + unload + (stopped ? 1f : 0f) + fold) / 4f;
        public bool TimedOut => (Stage == Stage.Stop && InStage > Cfg.StopTimeout) || (Stage == Stage.Spin && InStage > Cfg.SpinTimeout) || (Stage == Stage.Spool && InStage > Cfg.SpoolTimeout);

        public void Step(float dt, in ConvertSense s)
        {
            InStage += dt;
            bool mayFold = s.MayFold && !s.FoldJammed && s.G <= Cfg.FoldMaxG;
            if (WantJet)
            {
                if (!stopped)
                {
                    if (jet < 1f || unload < 1f)
                    {
                        Go(Stage.Spool);
                        jet = Up(jet, dt, Cfg.JetS);
                        // the rotors let go only as fast as the jets take over
                        if (s.Thrust >= 0.98f * s.Needed || jet >= 1f) unload = Up(unload, dt, Cfg.UnloadS);
                    }
                    else if (Stage == Stage.Spool && !s.MayStop) { }
                    else if (s.Rpm > 0.001f) Go(Stage.Stop);
                    else { stopped = true; index = 0f; Go(Stage.Index); }
                }
                else if (index < 1f) { Go(Stage.Index); index = Up(index, dt, Cfg.IndexS); }
                else if (fold < 1f) { Go(Stage.Fold); if (mayFold) fold = Up(fold, dt, Cfg.FoldS); }
                else Go(Stage.Jet);
            }
            else
            {
                if (fold > 0f) { Go(Stage.Unfold); if (mayFold) fold = Down(fold, dt, Cfg.FoldS); }
                else if (stopped) { stopped = false; index = 0f; Go(Stage.Spin); }
                else if (unload >= 1f && s.SlowRpm < Cfg.SpunUp && !s.Parked) Go(Stage.Spin);
                else if (unload > 0f || jet > 0f)
                {
                    Go(Stage.Load);
                    unload = Down(unload, dt, Cfg.UnloadS);
                    if (unload <= Cfg.JetDownAt) jet = Down(jet, dt, Cfg.JetS);
                }
                else Go(Stage.Rotor);
            }
            bite = Neutral || stopped ? Down(bite, dt, Cfg.BiteS) : Up(bite, dt, Cfg.BiteS);
        }

        /// <summary>Puts an aircraft that is first seen in the middle of things into its stage (late joiner, air start as a jet).</summary>
        public void Snap(bool wantJet, Stage stage, float foldShare)
        {
            WantJet = wantJet; InStage = 0f; Stage = stage;
            bool jets = stage != Stage.Rotor && stage != Stage.Load;
            jet = jets ? 1f : 0f; unload = jets ? 1f : 0f;
            stopped = stage == Stage.Index || stage == Stage.Fold || stage == Stage.Jet || stage == Stage.Unfold;
            index = stopped ? 1f : 0f;
            fold = stage == Stage.Jet ? 1f : stopped ? Clamp01(foldShare) : 0f;
            bite = stopped || Neutral ? 0f : 1f;
        }

        /// <summary>Linear fold value for the network (Fold is the smoothed one).</summary>
        public float FoldShare => fold;

        private void Go(Stage to) { if (Stage == to) return; Stage = to; InStage = 0f; }
        private static float Down(float v, float dt, float s) => Math.Max(0f, v - dt / Math.Max(s, 0.01f));
        private static float Up(float v, float dt, float s) => Math.Min(1f, v + dt / Math.Max(s, 0.01f));
        internal static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
        internal static float Smooth(float v) => v * v * (3f - 2f * v);
    }
}
