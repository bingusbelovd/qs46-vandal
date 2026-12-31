using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What the Helion sounds like: a dry blow for every pulse, at the lens that fires and in the same frame as its beam; the arms swinging out, converters that come up when the heads lock outside and run down after a burst; two knocks when the empty bank locks and two when it is free again; a pump while it refills. All clips are our own
    /// simulation, the shot itself from the remix in sound/remix; all travel in the DLL. One that is missing is silent, and nothing else depends on it.
    /// Heard only: HelionLaser and HelionBay say what happens, on every machine.
    /// </summary>
    internal sealed class HelionSounds
    {
        /// <summary>Set in flight, not on paper: a pulse alone, through the game's mixer, lies 3 to 4 dB below a round of the 50 mm, outside and on board. Near and far clip belong into the same mixer group, or a pulse gets louder again with distance.</summary>
        public static float NearVolume = 1f, FarVolume = .7f, InsideVolume = 1f, OtherVolume = .8f, HumVolume = .8f, ArmVolume = .5f, KnockVolume = .8f;
        /// <summary>m: the near clip is gone at Near. The far one comes in from FarFrom and is loudest at FarPeak: early and soft enough that a pulse only ever gets quieter with distance. The game's lasers fall silent at 50; this is a train of blows and carries further.</summary>
        private const float Near = 400f, FarFrom = 50f, FarPeak = 250f, Far = 2500f, HumFar = 60f;
        private const float Detail = .2f, FadeS = .3f, Spread = .015f;
        private const float Core = (float)(HelionPower.Core / HelionPower.Fast);
        private const int Voices = 4;

        private static readonly string[] NearTakes = { "helion_pulse_near_1", "helion_pulse_near_2", "helion_pulse_near_3" }, FarTakes = { "helion_pulse_far_1", "helion_pulse_far_2" },
            InsideTakes = { "helion_pulse_int_1", "helion_pulse_int_2", "helion_pulse_int_3" }, Others = { "helion_charge_ext", "helion_charge_int", "helion_end_ext", "helion_end_int", "helion_hum_ext_loop", "helion_hum_int_loop",
            "helion_arm_ext", "helion_arm_int", "helion_lock_ext", "helion_lock_int", "helion_ready_ext", "helion_ready_int" };

        private static readonly AccessTools.FieldRef<Aircraft, bool> InCockpit = AccessTools.FieldRefAccess<Aircraft, bool>("usingCockpitSounds");
        private static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();

        private sealed class Head
        {
            public readonly AudioSource[] Near = new AudioSource[Voices], Far = new AudioSource[Voices];
            public int Voice;
            public float Detune;
        }

        private Aircraft craft;
        private AudioSource guide;                           // the spool of an engine: the game itself switches its Doppler and mutes it outside the cone of sound
        private readonly Head[] heads = new Head[2];
        private AudioSource shot, last, hum;
        private int nearTake = -1, farTake = -1, insideTake = -1;
        private readonly List<AudioSource> all = new List<AudioSource>();

        private bool Inside => craft != null && InCockpit(craft);

        internal static HelionSounds Make(Aircraft craft, Transform mount, Transform right, Transform left)
        {
            Conversion c = Conversion.Of(craft);
            AudioSource guide = c != null && c.Jets != null && c.Jets.Length > 0 && c.Jets[0].Jet != null ? c.Jets[0].Jet.GetComponent<AudioSource>() : null;
            if (guide == null) { Log.Warn("helion_sound_off", "why", "no engine sound to follow"); return null; }
            var s = new HelionSounds { craft = craft, guide = guide };
            var heavy = SoundManager.i != null ? SoundManager.i.HeavyEffectsMixer : null;           // where the game's guns play
            for (int i = 0; i < 2; i++)
            {
                var h = s.heads[i] = new Head { Detune = i == 0 ? 1.006f : .994f };           // a hair apart: two machines, and not one in the middle
                GameObject at = Place(i == 0 ? right : left);
                for (int v = 0; v < Voices; v++) { h.Near[v] = s.Source(at, Near, null); h.Far[v] = s.Source(at, Far, Mathf.Clamp01(FarFrom / Far)); if (heavy != null) h.Near[v].outputAudioMixerGroup = h.Far[v].outputAudioMixerGroup = heavy; }
            }
            GameObject middle = Place(mount);
            s.shot = s.Source(middle, Near, null); s.last = s.Source(middle, Near, null);
            s.hum = s.Source(middle, HumFar, null); s.hum.loop = true;
            int have = 0, want = 0;
            foreach (string[] names in new[] { NearTakes, FarTakes, InsideTakes, Others }) foreach (string n in names) { want++; if (Clip(n) != null) have++; }       // read now: 2 MB in the frame of the first pulse would be a jerk
            Log.Event("helion_sounds", "unit", craft.persistentID.Id, "clips", have, "of", want);
            return s;
        }

        private static GameObject Place(Transform on)
        {
            var g = new GameObject("helion_sound");
            g.transform.SetParent(on, false);
            return g;
        }

        /// <param name="fadeIn">share of the reach below which nothing is heard, for the far clips; null for the others</param>
        private AudioSource Source(GameObject on, float reach, float? fadeIn)
        {
            AudioSource s = on.AddComponent<AudioSource>();
            s.playOnAwake = false; s.loop = false; s.volume = 0f; s.priority = 128; s.spatialBlend = 1f; s.spread = 10f;
            s.outputAudioMixerGroup = guide.outputAudioMixerGroup; s.dopplerLevel = 0f; s.mute = guide.mute;
            s.rolloffMode = AudioRolloffMode.Custom; s.minDistance = reach * .1f; s.maxDistance = reach;
            s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, fadeIn is float a
                ? new AnimationCurve(new Keyframe(0f, 0f, 0f, 0f), new Keyframe(a, 0f, 0f, 0f), new Keyframe(FarPeak / reach, .98f, 0f, -1.9f), new Keyframe(1f, 0f, -.0146f, -.0146f))
                : new AnimationCurve(new Keyframe(0f, 1f, -1.3542f, -1.3542f), new Keyframe(1f, 0f, -.0146f, -.0146f)));
            all.Add(s);
            return s;
        }

        // ------------------------------------------------------------------------------------------------ what happens

        /// <summary>A pulse of this head, 0 right, 1 left.</summary>
        internal void Pulse(int side)
        {
            if (craft == null || Time.timeScale == 0f) return;
            Head h = heads[side];
            int v = h.Voice = (h.Voice + 1) % Voices;
            float pitch = h.Detune * Random.Range(1f - Spread, 1f + Spread);
            if (Inside) { Play(h.Near[v], Take(InsideTakes, ref insideTake), InsideVolume, pitch, false); return; }
            if (craft.displayDetail <= Detail) return;                                   // further than 5 km
            Play(h.Near[v], Take(NearTakes, ref nearTake), NearVolume, pitch, true);
            Play(h.Far[v], Take(FarTakes, ref farTake), FarVolume, pitch, true);
        }

        /// <summary>The heads have locked outside.</summary>
        internal void Charge() => Other("helion_charge_", OtherVolume);

        /// <summary>The arms begin to swing out: the stop is .765 s into the clip, as long as the way takes.</summary>
        internal void Arm() => Other("helion_arm_", ArmVolume);

        /// <summary>The bank is empty and locked: two knocks, the second lower.</summary>
        internal void Locked() => Other("helion_lock_", KnockVolume);

        /// <summary>It may fire again: two knocks, the second higher.</summary>
        internal void Free() => Other("helion_ready_", KnockVolume);

        /// <summary>The last pulse of a burst is out.</summary>
        internal void End() => Other("helion_end_", OtherVolume);

        /// <summary>Two sources take turns, so that one does not cut off the other.</summary>
        private void Other(string name, float volume)
        {
            if (craft == null || Time.timeScale == 0f || !Inside && craft.displayDetail <= Detail) return;
            (shot, last) = (last, shot);
            Play(shot, Clip(name + (Inside ? "int" : "ext")), volume, 1f, !Inside);
        }

        /// <summary>Every frame. flow: 1 while the hot cell refills the bank, less with a cold one, 0 when nothing flows. The ear hears the slow refill too.</summary>
        internal void Frame(float flow)
        {
            if (guide == null || hum == null) return;
            foreach (AudioSource s in all) if (s != null && s.isPlaying) Follow(s, !Inside);
            bool on = flow > 0f && Time.timeScale != 0f && craft != null && !craft.disabled && (Inside || craft.displayDetail > Detail);
            if (!on && !hum.isPlaying) return;
            AudioClip clip = Clip(Inside ? "helion_hum_int_loop" : "helion_hum_ext_loop");
            if (clip == null) { if (hum.isPlaying) hum.Stop(); return; }
            hum.volume = Mathf.MoveTowards(hum.volume, on ? HumVolume : 0f, Time.unscaledDeltaTime * HumVolume / FadeS);
            if (!on) { if (hum.volume <= 0f) hum.Stop(); return; }
            hum.pitch = Mathf.Lerp(.80f, 1f, Mathf.InverseLerp(Core, 1f, flow));
            if (hum.clip != clip) { hum.Stop(); hum.clip = clip; }
            if (!hum.isPlaying) { hum.time = Random.Range(0f, clip.length * .95f); hum.Play(); }
        }

        internal void Off()
        {
            foreach (AudioSource s in all) if (s != null) { s.volume = 0f; s.Stop(); }
        }

        // ------------------------------------------------------------------------------------------------ helpers

        private void Play(AudioSource s, AudioClip clip, float volume, float pitch, bool outside)
        {
            if (s == null || clip == null) return;
            s.Stop();
            s.clip = clip; s.volume = volume; s.pitch = pitch; s.time = 0f;
            Follow(s, outside);
            s.Play();
        }

        private void Follow(AudioSource s, bool outside)
        {
            if (guide == null) return;
            float doppler = outside ? guide.dopplerLevel : 0f;
            if (s.dopplerLevel != doppler) s.dopplerLevel = doppler;
            if (s.mute != guide.mute) s.mute = guide.mute;
        }

        /// <summary>One of the takes, never the same twice in a row.</summary>
        private static AudioClip Take(string[] names, ref int before)
        {
            int n = names.Length > 1 && before >= 0 ? (before + 1 + Random.Range(0, names.Length - 1)) % names.Length : Random.Range(0, names.Length);
            before = n;
            return Clip(names[n]);
        }

        private static AudioClip Clip(string name)
        {
            if (Clips.TryGetValue(name, out AudioClip c)) return c;
            WaveData w = Embedded.Read(name + ".wav", WaveData.Read);
            if (w != null)
            {
                c = AudioClip.Create("qs46_" + name, w.Samples.Length, 1, w.Rate, false); c.hideFlags = HideFlags.HideAndDontSave;
                if (!c.SetData(w.Samples, 0)) { Log.Warn("clip_refused_" + name); c = null; }
            }
            return Clips[name] = c;
        }
    }
}
