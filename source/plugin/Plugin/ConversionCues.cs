using System;

namespace QS46Vandal
{
    /// <summary>
    /// Which sound belongs to what the sequence has just done. No engine types in here, as in ConvertSequencer: an offline test runs this very file with that one.
    /// The clips are as long as their stage plus the ring of the last lock, so a finished stage rings out under the next one and a broken-off one is faded.
    /// </summary>
    internal sealed class ConversionCues
    {
        public const string BladeStop = "conv_blade_stop", HubIndex = "conv_hub_index", Fold = "conv_blade_fold", Unfold = "conv_blade_unfold", SpinUp = "conv_spin_up";
        /// <summary>Seconds the clips of brake and spin-up take from full speed to none and back.</summary>
        public const float StopS = 1.28f, SpinS = 2f;

        /// <summary>After a step: fade what still sounds.</summary>
        public bool Cut { get; private set; }
        /// <summary>After a step: the clip that begins now, or null; and where in it, s.</summary>
        public string Clip { get; private set; }
        public float From { get; private set; }

        private Stage stage;
        private float share;
        private int way;                     // blades: 1 folding, -1 opening, 0 at rest

        public ConversionCues(ConvertSequencer q) { stage = q.Stage; share = q.FoldShare; }

        /// <summary>Once after each step of the sequence. rpm = ratio of the faster rotor.</summary>
        public void Step(ConvertSequencer q, float rpm)
        {
            Cut = false; Clip = null; From = 0f;
            if (q.Stage != stage) { Stage from = stage; stage = q.Stage; Changed(from, rpm); }
            Blades(q);
        }

        /// <summary>A jump of the sequence (air start, late joiner) comes from a stage that cannot lead there and stays silent.</summary>
        private void Changed(Stage from, float rpm)
        {
            Cut = !(from == Stage.Stop && stage == Stage.Index || from == Stage.Index && stage == Stage.Fold || from == Stage.Fold && stage == Stage.Jet
                || from == Stage.Unfold && stage == Stage.Spin || from == Stage.Spin && stage == Stage.Load || from == Stage.Load && stage == Stage.Rotor);
            // half stopped or half spun up when the pilot changes his mind: the clip begins where the rotor is
            if (stage == Stage.Stop && (from == Stage.Spool || from == Stage.Spin)) Play(BladeStop, (1f - rpm) * StopS);
            else if (stage == Stage.Index && (from == Stage.Stop || from == Stage.Spool || from == Stage.Spin)) Play(HubIndex, 0f);
            else if (stage == Stage.Spin && (from == Stage.Unfold || from == Stage.Index || from == Stage.Stop)) Play(SpinUp, rpm * SpinS);
        }

        /// <summary>Fold and unfold follow the hinge, not the stage: it waits in hard turns and can turn round halfway.</summary>
        private void Blades(ConvertSequencer q)
        {
            float before = share, moved = q.FoldShare - before;
            share = q.FoldShare;
            if (Math.Abs(moved) > 0.1f) { way = 0; return; }             // set, not moved
            int now = Math.Sign(moved);
            if (now == way) return;
            if (way != 0 && before > 0f && before < 1f) Cut = true;
            way = now;
            if (now > 0) Play(Fold, before * q.Cfg.FoldS);
            else if (now < 0) Play(Unfold, (1f - before) * q.Cfg.FoldS);
        }

        private void Play(string clip, float from) { Clip = clip; From = from < 0.12f ? 0f : from; }
    }
}
