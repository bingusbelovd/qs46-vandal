using System.Collections.Generic;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The sounds of the change that no part of the game plays: rotor brake, hub, blade hinges, spin-up, and the drives that tilt the nacelles. It only watches the sequence and the hinges, on every machine;
    /// nothing in the conversion depends on it. What plays when is decided in ConversionCues.
    /// </summary>
    [DefaultExecutionOrder(100)]                             // after Conversion (-200) and TiltDriver (50)
    internal sealed class ConversionSounds : MonoBehaviour
    {
        /// <summary>Per nacelle; both play.</summary>
        public static float Volume = 0.7f, HubVolume = 0.55f, TiltVolume = 0.3f;
        public static float FadeS = 0.1f, Far = 600f;
        /// <summary>Degrees per second: below the first the drives are silent (small corrections in a hover), from the second on at full level.</summary>
        public static float TiltLeast = 3f, TiltFull = 20f;
        private const string Folder = "Assets/Mod/Generated/sound/qs46_";

        /// <summary>The brake still rings when the hub is parked and the first latch opens: three at once.</summary>
        private const int Voices = 3;

        private sealed class Side
        {
            public UnitPart Part;
            public AudioSource Tilt;
            public readonly AudioSource[] Shots = new AudioSource[Voices];
            public readonly bool[] Fading = new bool[Voices];
            public readonly float[] Goal = new float[Voices];
            public int Hinge, Last;
            public float Detune, Angle, Turning;
        }

        private static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();
        private readonly List<Side> sides = new List<Side>();
        private Conversion conversion;
        private TiltDriver tilt;
        private AudioSource guide;                           // a sound the game looks after: it knows when Doppler and mute are on
        private ConversionCues cues;

        public static void Attach(AircraftDriver driver)
        {
            Conversion c = Conversion.Of(driver.Aircraft);
            if (c == null) return;
            ConversionSounds s = driver.gameObject.AddComponent<ConversionSounds>();
            s.conversion = c; s.cues = new ConversionCues(c.Seq);
            s.tilt = driver.GetComponent<TiltDriver>();
            s.guide = c.Jets[0].Jet.GetComponent<AudioSource>();
            foreach (RotorUnit r in c.Rotors) s.Add(r);
        }

        private void Add(RotorUnit r)
        {
            AudioSource model = Game.PropAudio(r.Prop);
            var at = new GameObject("conversion_sound");
            at.transform.SetParent(r.Part.transform, false);
            at.transform.position = r.Prop.transform.position;
            // the same clip on both wings, a hair apart in pitch, sounds like two machines and not like one in the middle
            var side = new Side { Part = r.Part, Hinge = tilt != null ? tilt.Find(r.Right ? "engine_R" : "engine_L") : -1, Detune = r.Right ? 1.006f : 0.994f };
            for (int i = 0; i < Voices; i++) side.Shots[i] = Source(at, model);
            side.Tilt = Source(at, model);
            side.Tilt.clip = Clip("conv_nacelle_tilt_loop"); side.Tilt.loop = true;
            if (side.Hinge >= 0) side.Angle = tilt.Angle(side.Hinge);
            sides.Add(side);
        }

        /// <summary>Same mixer group and falloff as the rotor beside it, over a shorter way.</summary>
        private static AudioSource Source(GameObject on, AudioSource model)
        {
            AudioSource s = on.AddComponent<AudioSource>();
            s.playOnAwake = false; s.loop = false; s.volume = 0f; s.priority = 128;
            s.outputAudioMixerGroup = model.outputAudioMixerGroup;
            s.spatialBlend = 1f; s.spread = model.spread;
            s.rolloffMode = AudioRolloffMode.Custom;
            s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, model.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            s.minDistance = model.minDistance * Far / model.maxDistance; s.maxDistance = Far;
            return s;
        }

        private static AudioClip Clip(string name)
        {
            if (Clips.TryGetValue(name, out AudioClip c) && c != null) return c;
            c = ModAssets.Load<AudioClip>(Folder + name + ".wav");
            if (c == null) Log.Warn("sound_missing", "clip", name);
            return Clips[name] = c;
        }

        private void FixedUpdate() => Guard.Run("conversion_sounds", Watch);
        private void Update() => Guard.Run("conversion_sounds_mix", Mix);

        private void Watch()
        {
            if (conversion == null || conversion.Craft == null) return;
            if (conversion.Craft.disabled) { Cut(); foreach (Side s in sides) s.Turning = 0f; return; }
            float rpm = 0f;
            foreach (RotorUnit r in conversion.Rotors) rpm = Mathf.Max(rpm, r.Ratio);
            cues.Step(conversion.Seq, rpm);
            if (cues.Cut) Cut();
            if (cues.Clip != null) Play(cues.Clip, cues.Clip == ConversionCues.HubIndex ? HubVolume : Volume, cues.From);
            foreach (Side s in sides) Turn(s);
        }

        private void Turn(Side s)
        {
            if (s.Hinge < 0) return;
            float angle = tilt.Angle(s.Hinge), step = Mathf.Abs(angle - s.Angle);
            s.Angle = angle;
            float rate = step > 5f || s.Part == null || s.Part.IsDetached() ? 0f : step / Time.fixedDeltaTime;
            s.Turning = Mathf.MoveTowards(s.Turning, Mathf.InverseLerp(TiltLeast, TiltFull, rate), Time.fixedDeltaTime / (rate > 0f ? 0.12f : 0.25f));
        }

        private void Play(string name, float volume, float from)
        {
            AudioClip clip = Clip(name);
            if (clip == null || conversion.Craft.displayDetail <= 0.5f) return;      // the game's own limit for the rotors
            if (from > clip.length - 0.1f) return;
            foreach (Side s in sides)
            {
                if (s.Part == null || s.Part.IsDetached()) continue;
                int i = s.Last = (s.Last + 1) % Voices;
                AudioSource a = s.Shots[i];
                if (a == null) continue;
                a.Stop();
                a.clip = clip; a.pitch = s.Detune; a.time = from;
                s.Goal[i] = volume; s.Fading[i] = false;
                a.volume = from > 0f ? 0f : volume;                                 // into the middle of a clip: no click
                Follow(a);
                a.Play();
            }
            Log.Event("conversion_sound", "unit", conversion.Craft.persistentID.Id, "clip", name, "from", from);
        }

        private void Cut()
        {
            foreach (Side s in sides) for (int i = 0; i < Voices; i++) s.Fading[i] = true;
        }

        private void Follow(AudioSource a)
        {
            if (guide == null) return;
            if (a.dopplerLevel != guide.dopplerLevel) a.dopplerLevel = guide.dopplerLevel;
            if (a.mute != guide.mute) a.mute = guide.mute;
        }

        private void Mix()
        {
            bool stands = Time.timeScale == 0f;                                      // paused: no step comes to end a loop
            float dt = Time.unscaledDeltaTime;
            foreach (Side s in sides)
            {
                bool gone = s.Part == null || s.Part.IsDetached();
                for (int i = 0; i < Voices; i++)
                {
                    AudioSource a = s.Shots[i];
                    if (a == null || !a.isPlaying) continue;
                    Follow(a);
                    float goal = s.Fading[i] || gone ? 0f : s.Goal[i];
                    if (a.volume != goal) a.volume = Mathf.MoveTowards(a.volume, goal, dt / FadeS);
                    if (goal == 0f && a.volume <= 0f) a.Stop();
                }
                AudioSource t = s.Tilt;
                if (t == null || t.clip == null) continue;
                float level = stands || gone || conversion == null || conversion.Craft == null || conversion.Craft.displayDetail <= 0.5f ? 0f : s.Turning;
                if (level <= 0f && !t.isPlaying) continue;
                Follow(t);
                t.volume = Mathf.MoveTowards(t.volume, level * TiltVolume, dt * TiltVolume / FadeS);
                t.pitch = s.Detune * (0.88f + 0.12f * level);
                if (!t.isPlaying) { t.time = Random.Range(0f, t.clip.length * 0.95f); t.Play(); }
                else if (level <= 0f && t.volume <= 0f) t.Stop();
            }
        }
    }
}
