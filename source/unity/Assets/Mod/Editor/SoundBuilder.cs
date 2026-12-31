using System;
using System.IO;
using System.Linq;
using NOKit.Editor;
using UnityEditor;
using UnityEngine;

namespace QS46Vandal.Editor
{
    /// <summary>
    /// Every WAV in art/sound becomes Assets/Mod/Generated/sound/&lt;prefix&gt;&lt;name&gt;.wav in the bundle. The aircraft's JSON points at them with {"asset": "sound/qs46_rotor_motor_loop.wav"},
    /// so they have to exist before the aircraft is built (order 1000); the plugin loads the conv_ files by path. The files come from VandalSoundLab.
    /// </summary>
    public static class SoundBuilder
    {
        [NOKitBuilder(500)]
        public static void Build()
        {
            string from = Path.Combine(StockIndex.Root, "art", "sound");
            string[] files = Directory.GetFiles(from, "*.wav").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            if (files.Length == 0) throw new Exception("no sounds in " + from);
            float seconds = 0f;
            foreach (string f in files)
            {
                string path = Kit.WriteBytes("sound/" + Kit.Prefix + Path.GetFileName(f), File.ReadAllBytes(f));
                Kit.Configure<AudioImporter>(path, i =>
                {
                    i.forceToMono = false;
                    i.loadInBackground = false;
                    i.ambisonic = false;
                    // PCM: the loops are cut to the sample, a lossy format could open their seam again
                    i.defaultSampleSettings = new AudioImporterSampleSettings
                    {
                        loadType = AudioClipLoadType.DecompressOnLoad, compressionFormat = AudioCompressionFormat.PCM, quality = 1f,
                        sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate, preloadAudioData = true,
                    };
                });
                AudioClip clip = Kit.Load<AudioClip>(path);
                int samples = Samples(f);
                if (clip.channels != 1 || clip.frequency != 48000 || clip.samples != samples)
                    throw new Exception($"{path}: {clip.channels} channel(s), {clip.frequency} Hz, {clip.samples} samples; the file has 1, 48000, {samples}");
                seconds += clip.length;
            }
            Kit.Log($"{files.Length} sounds, {seconds:F1} s");
        }

        /// <summary>Samples in the file's data chunk (16 bit, mono).</summary>
        private static int Samples(string file)
        {
            byte[] b = File.ReadAllBytes(file);
            for (int at = 12; at + 8 <= b.Length; at += 8 + BitConverter.ToInt32(b, at + 4) + (BitConverter.ToInt32(b, at + 4) & 1))
                if (b[at] == 'd' && b[at + 1] == 'a' && b[at + 2] == 't' && b[at + 3] == 'a') return BitConverter.ToInt32(b, at + 4) / 2;
            throw new Exception(file + " has no data chunk");
        }
    }
}
