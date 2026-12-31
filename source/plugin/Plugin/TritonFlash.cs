using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What one sees of a bolt besides the bolt: the flash at its outlet, the flash with sparks and smoke where it hits, and a small one where it ends after 11 km. Borrowed from the laser of the EW-25 while the game runs, as the Helion does it, on own copies of the materials in the
    /// Triton's colour; every other laser stays as it is. If the game does not have them any more, that is one line in the log, and bolts, damage and sound go on.
    /// Every one of these clouds is over with its single burst after .05 s and can be lit again; bolts are .067 s apart.
    /// </summary>
    internal sealed class TritonFlash
    {
        /// <summary>The flash at the outlet against that of the Helion, 3 to 4 m across. That one comes four times a second and this one fifteen times: it shall flicker and not blind, and leave the housing round the window free. By test call.</summary>
        internal static float Muzzle = .45f;
        /// <summary>
        /// The game's flash is one flat picture that faces the eye, and it fades within 1 m of whatever lies behind it, so that it does not end in a hard line there. In the outlet itself it would be out just where it belongs, over the window, and be seen on the bay's wall only.
        /// So it stands Ahead m in front of the window, nearer to the eye by a share of its own size, and fades within Soft m.
        /// </summary>
        internal static float Ahead = .04f, Nearer = .20f, Soft = .30f;
        /// <summary>Emission of this one against the bolt's. Its picture has 255 steps of strength; at more than this the lowest of them show as petals with hard edges.</summary>
        internal static float Light = .10f;
        /// <summary>At night the game lets every glow bloom six times as much and from a quarter of the brightness on: the flash was a white ball there that hid the window. So it is weaker then, by this much in full darkness, as the lamps on the nose are (<see cref="LampBars.Night"/>).</summary>
        internal static float Night = .3f;
        /// <summary>Strength of a flash, by chance between these; the stock one goes down to 0, and the window would stay dark for many bolts.</summary>
        internal static float Least = .25f, Most = .4667f;
        /// <summary>of the hit: the end in the open air</summary>
        private const float Small = .5f;
        /// <summary>Emission against the bolt's: the glow at the outlet and around a hit; its white core</summary>
        private const float Glow = 1.1f, Core = 16f;
        private const int Hits = 4, Fades = 3;               // two bolts may arrive in the same step
        private const string From = "Laser_EW1", Own = "triton_muzzle";

        private static readonly int EmissionId = Shader.PropertyToID("_EmissionColor"), FadeId = Shader.PropertyToID("_SoftParticleFadeParams");

        private static class Stock
        {
            public static readonly AccessTools.FieldRef<Laser, ParticleSystem[]> Muzzle = AccessTools.FieldRefAccess<Laser, ParticleSystem[]>(Game.Need(typeof(Laser), "muzzleParticles"));
            public static readonly AccessTools.FieldRef<Laser, GameObject> Hit = AccessTools.FieldRefAccess<Laser, GameObject>(Game.Need(typeof(Laser), "hitEffectPrefab"));
        }

        private sealed class Cloud { public Transform Place; public ParticleSystem[] Parts; }

        private static Laser model;
        private static bool searched;
        private static readonly Dictionary<string, Material> Tinted = new Dictionary<string, Material>();        // name of the stock material -> our copy
        private static Color tint;
        private static float dark;                           // 0 by day, 1 at night; the materials are painted for it

        private bool made;
        private readonly Cloud[] shots = new Cloud[2];
        private readonly bool[] due = new bool[2];          // fired in a physics step, not drawn yet
        private static readonly ParticleSystem.Particle[] One = new ParticleSystem.Particle[1];
        private static float life = .05f;
        private Cloud[] hits = new Cloud[0], fades = new Cloud[0];
        private int nextHit, nextFade;

        /// <summary>For the log and the tests: is there anything to be seen?</summary>
        internal bool Works => hits.Length > 0;

        internal void Shot(Transform outlet, int side)
        {
            if (!Ready()) return;
            Cloud c = shots[side];
            if (c == null || c.Place == null) shots[side] = c = Outlet(outlet);
            if (c == null) return;
            if (c.Place.parent != outlet) c.Place.SetParent(outlet, false);
            if (c.Place.localScale.x != Muzzle) c.Place.localScale = Vector3.one * Muzzle;
            c.Parts[0].Emit(new ParticleSystem.EmitParams { startLifetime = 1f }, 1);                       // more than a frame can last; Show makes it the stock .05 s
            due[side] = true;
        }

        /// <summary>
        /// The flash of a shot begins with the frame that shows it. From LateUpdate. Left alone it would be a whole frame old when it is first seen, of its .05 s: at 30 pictures/s an eighth of its strength would be left and at 20 nothing at all.
        /// It has to be there before the frame's own look at all clouds, or it is not drawn before the next one: so it is lit in the step and set back to its beginning here.
        /// </summary>
        internal void Show()
        {
            for (int i = 0; i < due.Length; i++)
            {
                if (!due[i]) continue;
                due[i] = false;
                Cloud c = shots[i];
                if (c == null || c.Place == null || c.Parts[0].GetParticles(One, 1) == 0) continue;
                One[0].startLifetime = One[0].remainingLifetime = life;
                c.Parts[0].SetParticles(One, 1);
            }
        }

        internal void Hit(Vector3 at, Vector3 way) { if (Ready()) nextHit = Next(hits, nextHit, at, way); }

        internal void Fade(Vector3 at, Vector3 way) { if (Ready()) nextFade = Next(fades, nextFade, at, way); }

        private static int Next(Cloud[] ring, int i, Vector3 at, Vector3 way)
        {
            if (ring.Length == 0 || ring[i] == null || ring[i].Place == null) return 0;
            ring[i].Place.SetPositionAndRotation(at, Quaternion.LookRotation(-way));
            Play(ring[i]);
            return (i + 1) % ring.Length;
        }

        private static void Play(Cloud c) { foreach (ParticleSystem p in c.Parts) if (p != null) p.Play(false); }

        internal void Destroy()
        {
            foreach (Cloud c in shots) if (c != null && c.Place != null) UnityEngine.Object.Destroy(c.Place.gameObject);
            foreach (Cloud c in hits) if (c != null && c.Place != null) UnityEngine.Object.Destroy(c.Place.gameObject);
            foreach (Cloud c in fades) if (c != null && c.Place != null) UnityEngine.Object.Destroy(c.Place.gameObject);
        }

        // ------------------------------------------------------------------------------------------------ borrowed parts

        private bool Ready()
        {
            if (GameManager.IsHeadless) return false;
            float now = LampBars.Night();
            if (tint != TritonBolts.Colour || Mathf.Abs(now - dark) > .02f) { tint = TritonBolts.Colour; dark = now; foreach (KeyValuePair<string, Material> m in Tinted) if (m.Value != null) Paint(m.Value, m.Key); }
            if (made) return Works;
            made = true;
            Laser from = Model();
            GameObject stock = from != null ? Stock.Hit(from) : null;
            if (stock == null) return false;
            hits = new Cloud[Hits]; fades = new Cloud[Fades];
            for (int i = 0; i < Hits; i++) hits[i] = Strike(stock, false);
            for (int i = 0; i < Fades; i++) fades[i] = Strike(stock, true);
            return true;
        }

        private static Cloud Outlet(Transform outlet)
        {
            ParticleSystem[] stock = model != null ? Stock.Muzzle(model) : null;
            if (stock == null || stock.Length == 0 || stock[0] == null) return null;
            GameObject g = UnityEngine.Object.Instantiate(stock[0].gameObject, outlet, false);
            g.name = "triton_flash";
            foreach (Transform child in g.transform) UnityEngine.Object.Destroy(child.gameObject);           // the stock beam hangs below its flash
            g.transform.localPosition = new Vector3(0f, 0f, Ahead); g.transform.localRotation = Quaternion.identity;
            Tint(g, Own);
            g.GetComponent<ParticleSystemRenderer>().pivot = new Vector3(0f, 0f, Nearer);
            ParticleSystem p = g.GetComponent<ParticleSystem>(); ParticleSystem.MainModule main = p.main;
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 1f, 1f, Least), new Color(1f, 1f, 1f, Most));
            ParticleSystem.EmissionModule burst = p.emission; burst.enabled = false;                          // Shot lights it
            life = main.startLifetime.constant;
            g.SetActive(true);
            return new Cloud { Place = g.transform, Parts = new[] { p } };
        }

        /// <summary>A copy of the hit. Its clouds stay where they were lit while the copy goes on to the next hit: the game's own small component would see to that a frame too late, so it is done here at once.</summary>
        private static Cloud Strike(GameObject stock, bool faint)
        {
            GameObject g = UnityEngine.Object.Instantiate(stock, Datum.origin, false);
            g.name = faint ? "triton_fade" : "triton_hit";
            foreach (SetGlobalParticles s in g.GetComponentsInChildren<SetGlobalParticles>(true)) UnityEngine.Object.DestroyImmediate(s);
            var parts = new List<ParticleSystem>();
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (faint && !Flashes(p.GetComponent<ParticleSystemRenderer>())) { p.gameObject.SetActive(false); continue; }        // no sparks and no smoke: there is nothing it could have hit
                ParticleSystem.MainModule main = p.main;
                main.simulationSpace = ParticleSystemSimulationSpace.Custom; main.customSimulationSpace = Datum.origin;
                if (faint) p.transform.localScale *= Small;
                parts.Add(p);
            }
            Tint(g);
            g.SetActive(true);
            return new Cloud { Place = g.transform, Parts = parts.ToArray() };
        }

        private static string Key(Material m) => m == null ? null : m.name.StartsWith("laserFlash1", StringComparison.OrdinalIgnoreCase) ? "laserFlash1" : m.name.StartsWith("laserFlash2", StringComparison.OrdinalIgnoreCase) ? "laserFlash2" : null;
        private static bool Flashes(ParticleSystemRenderer r) => r != null && Key(r.sharedMaterial) != null;

        private static void Paint(Material m, string key)
        {
            Color c = tint * (key == Own ? Light * Mathf.Lerp(1f, Night, dark) : key == "laserFlash1" ? Glow : Core); c.a = 1f;
            m.SetColor(EmissionId, c);
            if (key == Own) m.SetVector(FadeId, new Vector4(0f, 1f / Soft, 0f, 0f));
        }

        /// <summary>The two flash materials in our colour. Sparks and smoke have others and stay as they are. own: a copy apart, for the flash at the outlet.</summary>
        private static void Tint(GameObject thing, string apart = null)
        {
            foreach (ParticleSystemRenderer r in thing.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                string key = Key(r.sharedMaterial);
                if (key == null) continue;
                key = apart ?? key;
                if (!Tinted.TryGetValue(key, out Material own) || own == null)
                {
                    own = new Material(r.sharedMaterial) { name = apart ?? "triton_" + key, hideFlags = HideFlags.HideAndDontSave };
                    Paint(own, key);
                    Tinted[key] = own;
                }
                r.sharedMaterial = own;
            }
        }

        /// <summary>The laser of the EW-25 as the game keeps it for its mounts. It is loaded with the list of weapons, whether an EW-25 flies or not.</summary>
        private static Laser Model()
        {
            if (model != null) return model;
            Laser found = null;
            foreach (Laser l in Resources.FindObjectsOfTypeAll<Laser>())
            {
                if (l == null || !l.transform.root.name.StartsWith(From, StringComparison.Ordinal) && !l.name.StartsWith(From, StringComparison.Ordinal) || Stock.Hit(l) == null) continue;
                found = l;
                if (!l.gameObject.scene.IsValid()) break;                 // the prefab itself, not one that flies
            }
            if (found == null && !searched) Log.Warn("triton_flash_missing", "laser", From, "note", "no flash and no light on a hit; bolts, damage and sound go on");
            searched = true;
            return model = found;
        }
    }
}
