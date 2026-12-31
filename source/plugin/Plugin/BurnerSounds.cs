using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What one burner sounds like: a rumble near by, another far away, a third through the canopy, and the thump when it catches and when it goes out. All of it comes from the simulator (v22\burnersim\sound).
    /// Loudness, reach and Doppler follow the game's own afterburner (JetNozzle.Afterburner.Audio), so a Vandal is neither louder nor quieter than the aircraft it meets. NozzleRig drives it, on every machine.
    /// </summary>
    internal sealed class BurnerSounds
    {
        public static float Volume = .8f, FarVolume = .8f, InsideVolume = .8f, ShotVolume = .8f;
        /// <summary>The Economizer on the clips both engines share: far away and going out. Its own ones, near by, on board and catching, were made as they should sound and play as they are.</summary>
        public static float EcoPitch = 1.035f, EcoVolume = .84f;
        private const float Catch = .05f, Leave = .6f, LateS = .03f;
        private static readonly string[] Names = { "burner_near_loop", "burner_far_loop", "burner_int_loop", "burner_eco_near_loop", "burner_light_ext", "burner_light_int", "burner_out_ext", "burner_out_int",
            "burner_eco_int_loop", "burner_eco_light_ext", "burner_eco_light_int" };

        private static readonly AccessTools.FieldRef<Aircraft, bool> InCockpit = AccessTools.FieldRefAccess<Aircraft, bool>("usingCockpitSounds");
        private static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();

        private Aircraft craft;
        private AircraftDriver driver;
        private EngineState state;
        private JetNozzle jet;
        private AudioSource guide;                           // the spool of the same engine: the game itself switches its Doppler and mutes it outside the cone of sound
        private AudioSource near, far, inside, shot, last;
        private float detune, nextLight, was, wanted, when = -1f;
        private bool lit, seen;

        internal static int Preload() { int n = 0; foreach (string name in Names) if (Clip(name) != null) n++; return n; }

        internal static BurnerSounds Make(Aircraft craft, AircraftDriver driver, EngineState state, UnitPart part, JetNozzle jet, GameObject on)
        {
            AudioSource guide = part.GetComponent<AudioSource>();                // the first on the engine part, see Turbofan
            var s = new BurnerSounds { craft = craft, driver = driver, state = state, jet = jet, guide = guide, detune = state.Right ? 1.006f : .994f };      // a hair apart: two machines, and not one in the middle
            if (guide == null) { Log.Warn("burner_sound_off", "why", "no engine sound to follow"); return s; }
            s.near = s.Source(on, false); s.far = s.Source(on, true); s.inside = s.Source(on, false); s.shot = s.Source(on, false); s.last = s.Source(on, false);
            s.shot.loop = s.last.loop = false;
            return s;
        }

        /// <summary>Reach and falloff as the two sources of the game's afterburners.</summary>
        private AudioSource Source(GameObject on, bool distant)
        {
            AudioSource s = on.AddComponent<AudioSource>();
            s.playOnAwake = false; s.loop = true; s.volume = 0f; s.priority = 128; s.spatialBlend = 1f; s.spread = 10f;
            s.outputAudioMixerGroup = guide.outputAudioMixerGroup; s.dopplerLevel = 0f; s.mute = guide.mute;
            s.rolloffMode = AudioRolloffMode.Custom; s.minDistance = 100f; s.maxDistance = distant ? 5000f : 1000f;
            s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, distant
                ? new AnimationCurve(new Keyframe(0f, 0f, 7.1525f, 7.1525f), new Keyframe(.2f, .98f, -1.4651f, -1.4651f), new Keyframe(1f, 0f, -.0146f, -.0146f))
                : new AnimationCurve(new Keyframe(0f, 1f, -1.3542f, -1.3542f), new Keyframe(1f, 0f, -.0146f, -.0146f)));
            return s;
        }

        /// <param name="amount">0..1; 0 also when the nacelle or the aircraft is gone</param>
        public void Step(float amount, EngineKind kind)
        {
            if (guide == null || near == null) return;
            bool there = craft != null, cockpit = there && InCockpit(craft), eco = kind == EngineKind.Economizer, stands = Time.timeScale == 0f;
            float detail = there ? craft.displayDetail : 0f, facing = jet != null ? jet.camFacing : 0f;
            AudioClip own = eco ? Clip("burner_eco_near_loop") : null, ownIn = eco ? Clip("burner_eco_int_loop") : null; float thin = eco ? EcoVolume : 1f, high = eco ? EcoPitch : 1f;
            float level = stands ? 0f : amount, around = level * Mathf.LerpUnclamped(.5f, 1f, facing), pitch = detune * (.94f + .06f * amount);
            float doppler = !cockpit && guide.dopplerLevel > 0f ? Mathf.Max(1f - 2f * facing, .01f) : 0f;
            Loop(near, own != null ? own : Clip("burner_near_loop"), !cockpit && detail > .9f ? around * Volume * (own != null ? 1f : thin) : 0f, own != null ? pitch : pitch * high, doppler);
            Loop(far, Clip("burner_far_loop"), !cockpit && detail > .2f ? around * FarVolume * thin : 0f, pitch * high, doppler);
            Loop(inside, ownIn != null ? ownIn : Clip("burner_int_loop"), cockpit ? level * InsideVolume * (ownIn != null ? 1f : thin) : 0f, ownIn != null ? pitch : pitch * high, 0f);
            Follow(shot, doppler); Follow(last, doppler);

            // The flame needs a second and a half to die away. The pop belongs to the first moment of that, not to its end: it comes as soon as the lever wants no fire any more and .6 of it is left.
            float aim = Aim(amount); bool burns = amount > Catch && (lit ? amount > Leave || aim > Catch * .5f : aim > Catch);
            if (!seen) { seen = true; lit = burns; return; }                      // whoever joins later hears it burn, and no thump
            if (stands || burns == lit) return;
            if (burns)
            {
                if (Time.time < nextLight) { lit = true; return; }               // a lever that plays around the detent is no drum
                nextLight = Time.time + 1.5f;
            }
            lit = burns;
            if (!there || detail <= .2f) return;
            AudioClip ownShot = eco && burns ? Clip("burner_eco_light_" + (cockpit ? "int" : "ext")) : null;
            if (ownShot != null) thin = high = 1f;
            Shot(ownShot != null ? ownShot : Clip((burns ? "burner_light_" : "burner_out_") + (cockpit ? "int" : "ext")), (cockpit ? ShotVolume : ShotVolume * Mathf.LerpUnclamped(.5f, 1f, facing)) * thin, detune * high);
            // both engines catch together: one jolt in the seat, from the left one or from the only one
            if (burns && cockpit && driver != null && driver.IsLocalPlayer && (!state.Right || driver.Engines[0].Dead)) craft.ShakeAircraft(0f, .15f);
            Log.Event("burner_sound", "unit", craft.persistentID.Id, "right", state.Right, "lit", burns, "inside", cockpit);
        }

        /// <summary>Where the flame is on its way to. The game lets it follow the lever by the same share of the rest in every step of the physics (JetNozzle.Afterburner.Run), so two values tell the end; the lever itself is not in EngineState.</summary>
        private float Aim(float amount)
        {
            float t = Time.fixedTime; if (t == when) return wanted;
            float step = Time.fixedDeltaTime, share = when >= 0f && t > when ? 1f - Mathf.Pow(Mathf.Clamp01(1f - EngineTuning.Smoothing * step), (t - when) / step) : 1f;
            wanted = share > 0f ? was + (amount - was) / share : amount; was = amount; when = t;
            return wanted;
        }

        /// <summary>Two sources take turns, so that going out does not cut off the thump of catching. The right engine is a moment later.</summary>
        private void Shot(AudioClip clip, float volume, float pitch)
        {
            (shot, last) = (last, shot);
            if (clip == null) return;
            shot.Stop(); shot.clip = clip; shot.volume = volume; shot.pitch = pitch;
            if (state.Right) shot.PlayDelayed(LateS); else shot.Play();
        }

        private void Loop(AudioSource s, AudioClip clip, float volume, float pitch, float doppler)
        {
            if (clip == null || volume <= .001f) { if (s.isPlaying) { s.volume = 0f; s.Stop(); } return; }
            Follow(s, doppler);
            s.pitch = pitch; s.volume = volume;
            if (s.clip != clip) { s.Stop(); s.clip = clip; }
            if (!s.isPlaying) { s.time = UnityEngine.Random.Range(0f, clip.length * .95f); s.Play(); }
        }

        private void Follow(AudioSource s, float doppler)
        {
            if (s.dopplerLevel != doppler) s.dopplerLevel = doppler;
            if (s.mute != guide.mute) s.mute = guide.mute;
        }

        public void Off()
        {
            seen = false; lit = false; when = -1f;
            foreach (AudioSource s in new[] { near, far, inside, shot, last }) if (s != null) { s.volume = 0f; s.Stop(); }
        }

        public string Describe() => near == null ? "sound=off" : FormattableString.Invariant($"sound={lit} near={(near.isPlaying ? near.volume : 0f):0.00} far={(far.isPlaying ? far.volume : 0f):0.00} inside={(inside.isPlaying ? inside.volume : 0f):0.00} mute={guide.mute} doppler={near.dopplerLevel:0.00} clip={(inside.isPlaying ? inside.clip.name : near.isPlaying ? near.clip.name : "none")} thump={(shot.clip != null ? shot.clip.name : "none")}");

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
