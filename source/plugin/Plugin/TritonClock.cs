using System;

namespace QS46Vandal
{
    /// <summary>
    /// When a bolt leaves: fifteen a second, one every four steps of the physics. The Clock of the Helion with other numbers. Between the machines of a network game travels only the game's own "this station fires" and "it stops"; everybody else counts the bolts by himself.
    /// Half way to the next bolt it is settled whether it comes. If the trigger is still held it is committed and leaves whatever happens; if not, the burst is over and the signal falls before the others would count another one. A pull of one frame is one bolt.
    /// The others are told of every "it fires" (<see cref="Raise"/>) and owe one bolt for it, also when "it stops" came in the same frame; and they are one step late, which puts the end of a burst in the middle between two bolts. A signal that comes late or early still makes them count
    /// one or two bolts more or less now and then. That costs nothing: the hits are those of the machine that flies. Nothing of Unity in here, the tests run this very file.
    /// </summary>
    internal sealed class TritonClock
    {
        /// <summary>s: a step of the game's physics; between two bolts, with both heads and with one, which keeps its own beat.</summary>
        public const double Step = 1.0 / 60, Both = 4 * Step, One = 8 * Step;
        /// <summary>Signals that can wait for their bolt. A hand does not get ahead of the clock by so many; a changed game that flips the signal in every step would make the others fire on for as long again.</summary>
        private const int Waiting = 3;

        public double Gap = Both;
        private bool committed, fresh = true, was, began;
        private double next, last = -9.0;
        private int owed;                                   // others: signals for which no bolt has left yet
        private int callStep = -9, callFrame = -9;

        /// <summary>A burst runs. On the machine that flies this is what the others see as "fires", give or take a frame.</summary>
        public bool Burst { get; private set; }
        /// <summary>What WeaponStation.LastFiredTime has to be. The game takes "fires" back once it is more than .2 s old, and lets the trigger through only while it is over.</summary>
        public double LastFired { get; private set; } = -9.0;
        public double LastBolt => last;

        /// <summary>Before WeaponStation.Fire: false = the game must not even send "fires".</summary>
        public bool May(Func<bool> able) => Burst || able();

        /// <summary>The trigger is pulled, in a step of the physics or in a frame.</summary>
        public void Fire(double t, int step, int frame)
        {
            callStep = step; callFrame = frame;
            if (!Burst) { Burst = committed = fresh = true; next = Math.Max(t, last + Gap); }
            LastFired = t - .02;
        }

        /// <summary>Every step of the physics on the machine that flies. True = a bolt leaves now.</summary>
        public bool Physics(double t, int step, int frame, Func<bool> able)
        {
            if (!Burst) return false;
            LastFired = t - .02;
            if (committed)
            {
                if (t < next - Step / 2) return false;
                last = t; next = (fresh ? t : next) + Gap; fresh = committed = false;
                return true;
            }
            if (t >= (last + next) / 2 - Step / 2)
            {
                bool held = step - callStep <= 1 || frame - callFrame <= 1;
                if (held && able()) committed = true;               // from here on the next bolt leaves whatever happens
                else { Burst = false; LastFired = t - .2; }         // "fires" falls in the next frame
            }
            return false;
        }

        /// <summary>All other machines, the moment the game's "this station fires" comes in: at least one bolt belongs to it.</summary>
        public void Raise() { owed = Math.Min(owed + 1, Waiting); began = true; }

        /// <summary>The bolt that Watch has just let go was owed for a signal. The server has entered that one already (TritonRecord).</summary>
        public bool WasRaised { get; private set; }

        /// <summary>Every step of the physics on all other machines, with what the game says about the station. True = a bolt leaves now.</summary>
        public bool Watch(double t, bool fires)
        {
            if (fires && !was && owed == 0) Raise();            // somebody who joined in the middle of a burst was never told
            was = fires;
            if (began) { next = Math.Max(t + Step, last + Gap); fresh = true; began = false; }
            Burst = fires || owed > 0;
            if (!Burst || t < next - Step / 2) return false;
            WasRaised = owed > 0; if (WasRaised) owed--;
            last = t; next = (fresh ? t : next) + Gap; fresh = false;
            return true;
        }

        /// <summary>The aircraft has changed hands: whoever flies it now begins anew.</summary>
        public void Stop() { Burst = committed = was = began = false; owed = 0; fresh = true; }
    }
}
