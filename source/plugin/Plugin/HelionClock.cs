using System;

namespace QS46Vandal
{
    /// <summary>
    /// When a pulse leaves. Between the machines of a network game travels only the game's own "this station fires" and "it stops"; everybody else counts the pulses by himself, a quarter of a second apart. For both sides to count the same, the signal must begin with the
    /// first pulse and end between two pulses. So a burst decides early whether there will be one more: seven steps after a pulse it looks whether the trigger is still held. If so, the next pulse is committed and leaves whatever happens; if not, the burst is over and the
    /// signal falls long before the others would count another one. A tap is one pulse.
    /// The same as class Clock in v23\helion\numbers\pulses.py, name for name; tests\ holds the two against each other. Nothing of Unity in here.
    /// </summary>
    internal sealed class HelionClock
    {
        /// <summary>s: a step of the game's physics; between two pulses, with both heads and with one.</summary>
        public const double Step = 1.0 / 60, Both = .25, One = .5;
        /// <summary>So long before the next pulse is due it is decided: .117 s after the last one with both heads.</summary>
        private const double Ahead = 8 * Step;

        public double Gap = Both;
        private bool committed, fresh = true, was;
        private double next, last = -9.0;
        private int callStep = -9, callFrame = -9;

        /// <summary>A burst runs. On the machine that flies this is what the others see as "fires", give or take a frame.</summary>
        public bool Burst { get; private set; }
        /// <summary>What WeaponStation.LastFiredTime has to be. The game takes "fires" back once it is more than .2 s old, and lets the trigger through only while it is over.</summary>
        public double LastFired { get; private set; } = -9.0;
        public double LastPulse => last;

        /// <summary>Before WeaponStation.Fire: false = the game must not even send "fires".</summary>
        public bool May(Func<bool> able) => Burst || able();

        /// <summary>The trigger is pulled, in a step of the physics or in a frame.</summary>
        public void Fire(double t, int step, int frame)
        {
            callStep = step; callFrame = frame;
            if (!Burst) { Burst = committed = fresh = true; next = Math.Max(t, last + Gap); }
            LastFired = t - .02;
        }

        /// <summary>Every step of the physics on the machine that flies. True = a pulse leaves now.</summary>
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
            if (t >= last + (Gap - Ahead) - Step / 2)
            {
                bool held = step - callStep <= 1 || frame - callFrame <= 1;
                if (held && able()) committed = true;               // from here on the next pulse leaves whatever happens
                else { Burst = false; LastFired = t - .2; }         // "fires" falls in the next frame
            }
            return false;
        }

        /// <summary>Every step of the physics on all other machines, with what the game says about the station. True = a pulse leaves now.</summary>
        public bool Watch(double t, bool fires)
        {
            if (fires && !was) { next = Math.Max(t, last + Gap); fresh = true; }
            Burst = was = fires;
            if (!fires || t < next - Step / 2) return false;
            last = t; next = (fresh ? t : next) + Gap; fresh = false;
            return true;
        }

        /// <summary>The aircraft has changed hands: whoever flies it now begins anew.</summary>
        public void Stop() { Burst = committed = was = false; fresh = true; }
    }
}
