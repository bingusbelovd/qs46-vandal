using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What the Triton sounds like: one clip for every bolt, 15 a second, at the lens it leaves. Plain Play() starts with the next block of the mixer, 21 ms apart, and 15 blows a second would limp; so the clips are set on the audio clock, 3,200 samples of 48 kHz from one to
    /// the next, and always two bolts further than the laser has fired. When it says that no more come, those that have not begun are taken back. A frame that takes long is not heard that way.
    /// The first bolt has a layer of its own on top (harder cell, contactor), a loop of the mechanism comes up under the burst, and after four bolts or more an end clip stands in the place of the bolt that does not come.
    /// All clips are our own simulation (triton_*.wav) and travel in the DLL. One that is missing is silent, and nothing else depends on it.
    /// Heard only: TritonLaser says what happens, on every machine. It calls Bolt in the physics step in which a bolt leaves, and Ended in the step that settles that no more comes.
    /// </summary>
    [DefaultExecutionOrder(-100)]        // early in Update, right after the physics steps of the frame: the less time has gone by, the closer the two clocks compare
    public sealed class TritonSounds : MonoBehaviour
    {
        /// <summary>All 1: the balance of the clips is the one that was chosen by ear. For the level of the gun as a whole see Lift.</summary>
        public static float NearVolume = 1f, InsideVolume = 1f, FarVolume = 1f, DrumVolume = 1f;
        /// <summary>
        /// On every sample when a clip is read, 2.9 dB. With it one bolt alone lies 7.0 dB below a round of the 50 mm in the chase view and 7.6 on board; the plan wants 6 to begin with, but at 1.41 the loudest take reaches the end of the scale. Without it, 9.8 and 10.5.
        /// Calculated from recordings of the game's own mix, the gun alone and the Helion alone; not measured with the Triton. All layers get the same, so their balance stays.
        /// </summary>
        private const float Lift = 1.39f;
        /// <summary>m, as for the Helion: the near clip is gone at Near, the far one comes in from FarFrom and is loudest at FarPeak.</summary>
        private const float Near = 400f, FarFrom = 50f, FarPeak = 250f, Far = 2500f;
        private const float Detail = .2f, Spread = .015f;

        /// <summary>s from one bolt to the next: 3,200 samples. With one head lost it is twice that.</summary>
        private const double Beat = 3200.0 / 48000;
        /// <summary>s between the audio clock and the clock of the physics; above that the beat is laid anew with the next bolt, never bent.</summary>
        private const double Limit = .025;
        /// <summary>s: what begins later than this has surely not begun and can be taken back, and what is set at least this far ahead begins in time.</summary>
        private const double Safe = .005;
        /// <summary>s: so much too late a bolt is still played, at once. Later than that it is left out: a blow less is better than one between two others.</summary>
        private const double Late = .010;
        /// <summary>s after a bolt in which the laser settles whether there will be another one (two steps), less a reserve. With long frames the sound keeps this much more distance, or a bolt would be heard that never flies.</summary>
        private const double Settled = 2.0 / 60 - .010;
        private const double Step = 1.0 / 60;
        private const double DrumFrom = .06, DrumUp = .24, DrumOut = .12;
        private const int Ahead = 2, EndFrom = 4;
        /// <summary>One ring of voices for both heads, because one head may have to send all 15. At most 5 near and 9 far ones sound at once, and two more of each wait for their moment. The rest is only used when a clip lasts longer, by the Doppler of a Vandal that flies away: a voice is never cut off.</summary>
        private const int NearVoices = 10, FarVoices = 16;

        private static readonly string[] NearTakes = Names("triton_shot_near_", 8), InsideTakes = Names("triton_shot_int_", 6), FarTakes = Names("triton_shot_far_", 4),
            Others = { "triton_start_near", "triton_start_int", "triton_end_near", "triton_end_int", "triton_end_far", "triton_drum_near_loop", "triton_drum_int_loop" };

        private static readonly AccessTools.FieldRef<Aircraft, bool> InCockpit = AccessTools.FieldRefAccess<Aircraft, bool>("usingCockpitSounds");
        private static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();

        private sealed class Voice
        {
            public AudioSource Source; public Transform Head;
            public int Burst, Number; public bool Waits;            // set on the clock, and may still be taken back
            public double Begin = -99, End = -99;                   // on the audio clock
        }

        private sealed class Ring
        {
            public Voice[] All;
            public int Next;                                        // the first bolt that has no voice yet
            public int Most;                                        // clips that sounded at once in this burst, for the log
        }

        private sealed class Takes
        {
            public readonly string[] Names; private readonly int[] last; private int at;
            public Takes(string[] names) { Names = names; last = new int[Math.Min(4, names.Length - 2)]; for (int i = 0; i < last.Length; i++) last[i] = -1; }
            /// <summary>Never one of the last four, with four takes never one of the last two.</summary>
            public AudioClip Pick(System.Random dice)
            {
                int n; do n = dice.Next(Names.Length); while (Array.IndexOf(last, n) >= 0);
                last[at] = n; at = (at + 1) % last.Length;
                return Clip(Names[n]);
            }
        }

        private struct Said { public bool End, Held, Right; public int Number; public double Step; }

        private Aircraft craft; private Transform rightHead, leftHead;
        private AudioSource guide;                                  // the spool of an engine: the game itself switches its Doppler and mutes it outside the cone of sound
        private bool built; private int tries; private float retry;
        private readonly Ring near = new Ring(), far = new Ring();
        private Voice[] ends, farEnds; private Voice start; private AudioSource drum;
        private readonly List<AudioSource> all = new List<AudioSource>();
        private readonly Takes nearTakes = new Takes(NearTakes), insideTakes = new Takes(InsideTakes), farTakes = new Takes(FarTakes);
        private readonly System.Random dice = new System.Random();
        private readonly List<Said> said = new List<Said>(8);       // since the last frame
        private Action run;
        private double block;                                       // s, of the mixer

        // the burst
        private bool burst, right, pair, held, wasInside;
        private int id, bolts, last, sounded, laid, missed;         // sounded: the last bolt whose clip has begun; laid: how often the beat was laid
        private double step;                                        // physics time of the last bolt
        // the beat: bolt number zero begins at origin, and lag is how far the sound runs behind the physics
        private bool anchored; private double origin, lag, behind, gap = Beat; private int zero;             // behind: the same distance without what the clocks begin with, for the log
        private double drumIn, drumEnd; private float level;

        private bool Inside => craft != null && InCockpit(craft);

        // ------------------------------------------------------------------------------------------------ what the laser says

        /// <summary>Once, when the mount hangs on its aircraft (not on the copy in the loadout menu). right and left: the lenses.</summary>
        public void Setup(TritonLaser laser, Transform right, Transform left)
        {
            craft = laser != null ? laser.attachedUnit as Aircraft : null; rightHead = right; leftHead = left; run = Run;
            if (craft == null || right == null || left == null) { Log.Warn("triton_sound_off", "why", "no aircraft or no lens"); enabled = false; return; }
            if (!craft.networked) { enabled = false; return; }                              // the one on show in the hangar is silent
            Guard.Run("triton_sounds", () => built = Build());
        }

        /// <summary>A bolt leaves. number: counts up by one from bolt to bolt, from wherever it likes. age: s since it left; 0 in a physics step, where nobody can know it yet: this class then measures it itself at the end of the steps of this frame.</summary>
        public void Bolt(int number, bool rightSide, double age)
        {
            if (built && enabled) said.Add(new Said { Number = number, Right = rightSide, Step = Time.inFixedTimeStep ? Time.fixedTimeAsDouble : Time.timeAsDouble - age });
        }

        /// <summary>The bolt of this number is kept back, our own aircraft is in its way. Its clip has long been set on the clock and is taken back; the beat goes on.</summary>
        public void Held(int number, bool rightSide) { if (built && enabled) said.Add(new Said { Held = true, Number = number, Right = rightSide, Step = Time.inFixedTimeStep ? Time.fixedTimeAsDouble : Time.timeAsDouble }); }

        /// <summary>It is settled that no more bolts come in this burst. If nobody says so, silence of .2 s means the same.</summary>
        public void Ended() { if (built && enabled) said.Add(new Said { End = true }); }

        /// <summary>At once silent: the mount is gone.</summary>
        public void Off()
        {
            foreach (AudioSource s in all) if (s != null) { s.volume = 0f; s.Stop(); }
            foreach (Ring r in new[] { near, far }) if (r.All != null) foreach (Voice v in r.All) { v.Waits = false; v.End = -99; }
            said.Clear(); burst = anchored = false; level = 0f;
        }

        private void OnDisable() => Off();

        // ------------------------------------------------------------------------------------------------ every frame

        private void Update() { if (run != null) Guard.Run("triton_sounds", run); }

        private void Run()
        {
            if (!built)
            {
                if (Time.unscaledTime < retry) return;
                retry = Time.unscaledTime + 1f; built = Build();
                return;
            }
            if (craft == null || guide == null || rightHead == null || leftHead == null) { enabled = false; return; }                 // OnDisable makes it silent
            double now = Clock();
            float scale = Time.timeScale;
            bool still = scale == 0f, even = scale == 1f, inside = Inside, heard = !still && !craft.disabled && (inside || craft.displayDetail > Detail);        // further than 5 km: nothing
            Begun(now);
            if (inside != wasInside) { wasInside = inside; if (burst) { Withdraw(sounded); near.Next = far.Next = sounded + 1; } }                 // what has begun rings out, what comes is of the other kind
            foreach (Said s in said) if (s.End) Finish(now, heard, inside); else if (s.Held) Miss(s); else Shoot(s, now, even, heard, inside);
            said.Clear();
            if (still) { Withdraw(last); anchored = false; since = -1; }                     // the game may hold the audio clock as well: measure it anew afterwards
            else if (burst)
            {
                double quiet = Time.timeAsDouble - step;
                if (quiet > .2) Finish(now, heard, inside);
                else if (quiet > gap + 1.5 * Step) { if (!held) { held = true; Withdraw(last); } }         // the next bolt should have come: a head is lost, or the end
                else if (anchored && heard && even)
                {
                    Fill(near, now, inside);
                    if (!inside) Fill(far, now, false); else far.Next = near.Next;
                }
            }
            Drum(now, heard, inside);
            foreach (AudioSource s in all) if (s.isPlaying) Follow(s, !inside);
        }

        // ------------------------------------------------------------------------------------------------ the clocks

        private double since = -1, before, top;

        /// <summary>
        /// The audio clock. AudioSettings.dspTime stands still for a whole block and may then jump by two; what it is ahead of the real clock at its best moment is the truth. So: the best of the last half to one second.
        /// </summary>
        private double Clock()
        {
            double real = Time.realtimeSinceStartupAsDouble, off = AudioSettings.dspTime - real;
            if (since < 0 || off < Math.Max(before, top) - .1) { before = top = off; since = real; }                        // the first time, or the mixer stood still
            else if (real - since > .5) { before = top; top = off; since = real; }
            else if (off > top) top = off;
            return real + Math.Max(before, top);
        }

        private double At(int number) => origin + (number - zero) * gap;

        /// <summary>
        /// The beat is laid through the last bolt: at the beginning of a burst, after a pause, or when the clocks have come apart. due: when that bolt left, on the audio clock; age: how old its step is in this frame.
        /// Where it runs on, the sound keeps its distance to the physics, and two clips never come closer than three quarters of a beat.
        /// </summary>
        private void Lay(double due, double age, double now)
        {
            Withdraw(sounded);
            int next = last;
            zero = last; origin = anchored ? due + lag : now + Math.Max(block, Math.Min(Time.unscaledDeltaTime, .1) - Settled - age);
            if (anchored) for (next = sounded + 1; next <= last && At(next) < now - Late; next++) missed++;
            double soonest = now + Safe;
            foreach (Voice v in near.All) soonest = Math.Max(soonest, v.Begin + (anchored ? .75 : 1) * gap);
            if (At(next) < soonest) origin += soonest - At(next);
            lag = origin - due; behind = origin - now + age; anchored = true; laid++;
            near.Next = far.Next = next;
        }

        // ------------------------------------------------------------------------------------------------ bolts

        private void Shoot(Said s, double now, bool even, bool heard, bool inside)
        {
            bool first = !burst || s.Number <= last, other = false;
            if (first) { id++; burst = true; anchored = false; bolts = laid = missed = near.Most = far.Most = 0; sounded = s.Number - 1; }
            else
            {
                double g = (s.Step - step) / (s.Number - last) > 1.5 * Beat ? 2 * Beat : Beat;
                other = g != gap; gap = g;
            }
            pair = first || s.Right != right;                                               // in turn, or one head has them all
            right = s.Right; last = s.Number; step = s.Step; bolts++; held = false;
            if (!heard || !even)
            {
                Withdraw(last - 1); anchored = false; near.Next = far.Next = last + 1;
                if (heard) Plain(now, first, inside);
                if (first) drumIn = now;
                return;
            }
            // Several steps run in one frame, and the frame has been running for a while: both come off before the clocks are compared. What the real clock and the game's begin with is the same for every bolt and falls out.
            double age = Time.timeAsDouble - step, due = now - age - (Time.realtimeSinceStartupAsDouble - Time.unscaledTimeAsDouble);
            if (!anchored || other || Math.Abs(At(last) - due - lag) > Limit) Lay(due, age, now);
            if (!first) return;
            drumIn = At(last);
            if (Idle(start, now)) Place(start, Clip(inside ? "triton_start_int" : "triton_start_near"), At(last), inside ? InsideVolume : NearVolume, 1f, !inside);
        }

        /// <summary>A bolt that was kept back: for the beat one like the others, and silent. The first one of a burst leaves nothing to take back.</summary>
        private void Miss(Said s)
        {
            if (!burst || s.Number <= last) return;
            pair = s.Right != right; right = s.Right; last = s.Number; step = s.Step; held = false;
            Miss(near); Miss(far);
        }

        private void Miss(Ring ring)
        {
            ring.Next = Math.Max(ring.Next, last + 1);
            foreach (Voice v in ring.All) if (v.Waits && v.Burst == id && v.Number == last) Back(v);
        }

        /// <summary>Gives a voice to every bolt up to two after the last one. When none is free it tries again in the next frame.</summary>
        private void Fill(Ring ring, double now, bool inside)
        {
            for (; ring.Next <= last + Ahead; ring.Next++)
            {
                double at = At(ring.Next);
                if (at < now - Late) { missed++; continue; }
                bool side = pair ? right == ((ring.Next - last) % 2 == 0) : right;
                bool isNear = ring == near;
                Voice v = Free(ring, isNear ? side ? rightHead : leftHead : null, now);
                if (v == null) return;
                v.Burst = id; v.Number = ring.Next;
                float pitch = (side ? 1.006f : .994f) * (float)(1 + Spread * (2 * dice.NextDouble() - 1));                 // a hair apart: two machines
                if (isNear) Place(v, (inside ? insideTakes : nearTakes).Pick(dice), Math.Max(at, now + Safe), inside ? InsideVolume : NearVolume, pitch, !inside);
                else Place(v, farTakes.Pick(dice), Math.Max(at, now + Safe), FarVolume, pitch, true);
            }
        }

        private static bool Idle(Voice v, double now) => !v.Waits && now >= v.End && !v.Source.isPlaying;

        /// <summary>A voice that is free, if there is one, at this head: one that has to move to the other head does so while it is silent, or its Doppler would jump. Voices without a head (far) stay in the middle.</summary>
        private Voice Free(Ring ring, Transform head, double now)
        {
            Voice any = null;
            foreach (Voice v in ring.All)
            {
                if (!Idle(v, now)) continue;
                if (head == null || v.Head == head) return v;
                if (any == null) any = v;
            }
            if (any != null) { any.Source.transform.SetParent(head, false); any.Head = head; }
            return any;
        }

        /// <summary>Which of the waiting clips have begun, or can no longer be stopped before they do.</summary>
        private void Begun(double now) { Begun(near, now); Begun(far, now); if (start.Waits && start.Begin <= now + Safe) start.Waits = false; }

        private void Begun(Ring ring, double now)
        {
            foreach (Voice v in ring.All)
            {
                if (!v.Waits || v.Begin > now + Safe) continue;
                v.Waits = false;
                if (v.Burst == id) sounded = Math.Max(sounded, v.Number);
                int used = 0; foreach (Voice x in ring.All) if (!x.Waits && v.Begin < x.End) used++;
                ring.Most = Math.Max(ring.Most, used);
            }
        }

        /// <summary>Takes back the clips of this burst for bolts after this one, as far as they have not begun. A clip that sounds is never cut off.</summary>
        private void Withdraw(int after) { Withdraw(near, after); Withdraw(far, after); }

        private void Withdraw(Ring ring, int after) { foreach (Voice v in ring.All) if (v.Waits && v.Burst == id && v.Number > after) { ring.Next = Math.Min(ring.Next, v.Number); Back(v); } }

        private static void Back(Voice v) { v.Source.Stop(); v.Waits = false; v.Begin = v.End = -99; }

        /// <summary>Slow motion or time lapse: the clock of the physics is not that of the ear. Every bolt at once, not more than 20 a second, and only while a voice is free.</summary>
        private void Plain(double now, bool first, bool inside)
        {
            foreach (Voice x in near.All) if (now < x.Begin + .05) return;
            float pitch = right ? 1.006f : .994f;
            Voice v = Free(near, right ? rightHead : leftHead, now);
            if (v == null) return;
            v.Burst = id; v.Number = last; Place(v, (inside ? insideTakes : nearTakes).Pick(dice), 0, inside ? InsideVolume : NearVolume, pitch, !inside);
            if (!inside && (v = Free(far, null, now)) != null) { v.Burst = id; v.Number = last; Place(v, farTakes.Pick(dice), 0, FarVolume, pitch, true); }
            if (first && Idle(start, now)) Place(start, Clip(inside ? "triton_start_int" : "triton_start_near"), 0, inside ? InsideVolume : NearVolume, 1f, !inside);
        }

        private void Finish(double now, bool heard, bool inside)
        {
            if (!burst) return;
            Withdraw(last);
            burst = false;
            double at = now + Safe;
            if (anchored) at = Math.Max(at, At(Math.Max(sounded, last) + 1));               // where the next bolt would have come
            drumEnd = at;
            if (heard && bolts >= EndFrom)
            {
                bool even = Time.timeScale == 1f;
                foreach (Voice v in ends) if (Idle(v, now)) { Place(v, Clip(inside ? "triton_end_int" : "triton_end_near"), even ? at : 0, inside ? InsideVolume : NearVolume, 1f, !inside); v.Waits = false; break; }
                if (!inside) foreach (Voice v in farEnds) if (Idle(v, now)) { Place(v, Clip("triton_end_far"), even ? at : 0, FarVolume, 1f, true); v.Waits = false; break; }
            }
            Log.Event("triton_sound_burst", "id", craft.persistentID.Id, "bolts", bolts, "beat_laid", laid, "left_out", missed, "too_many", anchored ? Math.Max(0, sounded - last) : 0, "voices_near", near.Most, "voices_far", far.Most, "behind_ms", behind * 1000);
            anchored = false;
        }

        /// <summary>The loop under a burst: in from .06 to .30 s after the first bolt, out within .12 s after the place of the bolt that does not come.</summary>
        private void Drum(double now, bool heard, bool inside)
        {
            bool on = burst && heard; float dt = Mathf.Min(Time.unscaledDeltaTime, .1f);
            if (on && now >= drumIn + DrumFrom) level = Mathf.Min(1f, level + dt / (float)DrumUp);
            else if (!on && (now >= drumEnd || !heard)) level = Mathf.Max(0f, level - dt / (float)DrumOut);
            if (level <= 0f) { if (drum.isPlaying) drum.Stop(); return; }
            AudioClip clip = Clip(inside ? "triton_drum_int_loop" : "triton_drum_near_loop");
            if (clip == null) return;
            drum.volume = level * DrumVolume;
            if (drum.clip != clip) { drum.Stop(); drum.clip = clip; }
            if (!drum.isPlaying) { drum.time = (float)dice.NextDouble() * clip.length * .95f; drum.Play(); }
        }

        // ------------------------------------------------------------------------------------------------ sources and clips

        private bool Build()
        {
            Conversion c = Conversion.Of(craft);
            guide = c != null && c.Jets != null && c.Jets.Length > 0 && c.Jets[0].Jet != null ? c.Jets[0].Jet.GetComponent<AudioSource>() : null;
            if (guide == null)
            {
                if (++tries < 5) return false;
                Log.Warn("triton_sound_off", "why", "no engine sound to follow"); enabled = false;
                return false;
            }
            AudioSettings.GetDSPBufferSize(out int length, out _);
            block = (double)length / AudioSettings.outputSampleRate;
            near.All = new Voice[NearVoices]; far.All = new Voice[FarVoices];
            for (int i = 0; i < near.All.Length; i++) near.All[i] = Make(i % 2 == 0 ? rightHead : leftHead, Near, false, 128);
            for (int i = 0; i < far.All.Length; i++) far.All[i] = Make(transform, Far, true, 140);                       // from 50 m on nobody hears which of the two heads it was. They go first when the game runs out of voices
            start = Make(transform, Near, false, 128);
            ends = new[] { Make(transform, Near, false, 132), Make(transform, Near, false, 132) }; farEnds = new[] { Make(transform, Far, true, 144), Make(transform, Far, true, 144) };
            drum = Make(transform, Near, false, 150).Source; drum.loop = true;
            wasInside = Inside;
            int have = 0, want = 0;
            foreach (string[] names in new[] { NearTakes, InsideTakes, FarTakes, Others }) foreach (string n in names) { want++; if (Clip(n) != null) have++; }       // read now, not in the frame of the first bolt
            Log.Event("triton_sounds", "unit", craft.persistentID.Id, "clips", have, "of", want, "block_ms", block * 1000);
            return true;
        }

        private Voice Make(Transform on, float reach, bool distant, int priority)
        {
            var g = new GameObject("triton_sound");
            g.transform.SetParent(on, false);
            AudioSource s = g.AddComponent<AudioSource>();
            s.playOnAwake = false; s.loop = false; s.volume = 0f; s.priority = priority; s.spatialBlend = 1f; s.spread = 10f;
            // everything in the group where the game's guns play: near and far apart, a bolt would get louder again with distance; the other layers apart, the balance would be another one
            var heavy = SoundManager.i != null ? SoundManager.i.HeavyEffectsMixer : null;
            s.outputAudioMixerGroup = heavy != null ? heavy : guide.outputAudioMixerGroup; s.dopplerLevel = 0f; s.mute = guide.mute;
            s.rolloffMode = AudioRolloffMode.Custom; s.minDistance = reach * .1f; s.maxDistance = reach;
            s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, distant
                ? new AnimationCurve(new Keyframe(0f, 0f, 0f, 0f), new Keyframe(FarFrom / reach, 0f, 0f, 0f), new Keyframe(FarPeak / reach, .98f, 0f, -1.9f), new Keyframe(1f, 0f, -.0146f, -.0146f))
                : new AnimationCurve(new Keyframe(0f, 1f, -1.3542f, -1.3542f), new Keyframe(1f, 0f, -.0146f, -.0146f)));
            all.Add(s);
            return new Voice { Source = s, Head = on };
        }

        /// <param name="at">on the audio clock; 0 = at once</param>
        private void Place(Voice v, AudioClip clip, double at, float volume, float pitch, bool outside)
        {
            if (clip == null) return;
            AudioSource s = v.Source;
            s.clip = clip; s.volume = volume; s.pitch = pitch; s.time = 0f;
            Follow(s, outside);
            if (at > 0) s.PlayScheduled(at); else { s.Play(); at = AudioSettings.dspTime; }
            v.Begin = at; v.End = at + clip.length / pitch; v.Waits = true;
        }

        private void Follow(AudioSource s, bool outside)
        {
            float doppler = outside ? guide.dopplerLevel : 0f;
            if (s.dopplerLevel != doppler) s.dopplerLevel = doppler;
            if (s.mute != guide.mute) s.mute = guide.mute;
        }

        private static string[] Names(string stem, int n) { var a = new string[n]; for (int i = 0; i < n; i++) a[i] = stem + (i + 1); return a; }

        private static AudioClip Clip(string name)
        {
            if (Clips.TryGetValue(name, out AudioClip c)) return c;
            WaveData w = Embedded.Read(name + ".wav", WaveData.Read);
            if (w != null)
            {
                for (int i = 0; i < w.Samples.Length; i++) w.Samples[i] = Mathf.Clamp(w.Samples[i] * Lift, -1f, 1f);
                c = AudioClip.Create("qs46_" + name, w.Samples.Length, 1, w.Rate, false); c.hideFlags = HideFlags.HideAndDontSave;
                if (!c.SetData(w.Samples, 0)) { Log.Warn("clip_refused_" + name); c = null; }
            }
            return Clips[name] = c;
        }
    }
}
