using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What one sees of a pulse, for one head: beam, flash at the lens, hit. All three are those of the EW-25's laser, borrowed from the game while it runs: same mesh, width, shader, clouds and brightness. Only the colour is ours, on own copies of the materials,
    /// so every other laser stays red. If the game does not have them any more, that is one line in the log; damage and sound go on.
    /// </summary>
    internal sealed class HelionBeam
    {
        /// <summary>Before air density x 5, as Laser.color. As bright to the eye as the EW-25's (1534, 41, 15), and no channel above her highest. Chosen from pictures in the game.</summary>
        private static readonly Color Blue = new Color(85f, 340f, 1300f, 1f);
        /// <summary>The EW-25's flash is her beam's colour times this, the one at the target sixteen times more.</summary>
        private const float FlashShare = .1296f, HitShare = 16f * FlashShare;
        /// <summary>m wide at the lens; s of full light, and until it is dark</summary>
        private const float Width = .30f, Full = .05f, Dark = .11f;
        private const string From = "Laser_EW1";

        private static readonly int ColorId = Shader.PropertyToID("_Color"), EmissionId = Shader.PropertyToID("_EmissionColor"), OffsetId = Shader.PropertyToID("_WorldOffset");

        private static class Stock
        {
            public static readonly AccessTools.FieldRef<Laser, Renderer> Beam = AccessTools.FieldRefAccess<Laser, Renderer>(Game.Need(typeof(Laser), "beamRenderer"));
            public static readonly AccessTools.FieldRef<Laser, ParticleSystem[]> Muzzle = AccessTools.FieldRefAccess<Laser, ParticleSystem[]>(Game.Need(typeof(Laser), "muzzleParticles"));
            public static readonly AccessTools.FieldRef<Laser, GameObject> Hit = AccessTools.FieldRefAccess<Laser, GameObject>(Game.Need(typeof(Laser), "hitEffectPrefab"));
        }

        private static Laser model;
        private static bool searched;
        private static readonly Dictionary<string, Material> Tinted = new Dictionary<string, Material>();        // name of the stock material -> our blue copy

        private readonly Transform lens;
        private bool made;
        private Renderer beam;
        private Material paint;
        private readonly List<ParticleSystem> flash = new List<ParticleSystem>();
        private GameObject hit;
        private ParticleSystem[] sparks = new ParticleSystem[0];

        // the pulse that is lit
        private float began;
        private bool lit, fresh;
        private float light;                                 // air density x 5
        private Transform on;                                // what was hit, and where on it; the end of the beam goes with it
        private Vector3 there;
        private GlobalPosition end;

        internal HelionBeam(Transform lens) => this.lens = lens;

        /// <summary>For the log and the tests: is there anything to be seen?</summary>
        internal bool Works => beam != null;

        /// <summary>One pulse. target = what the ray met, or null: then the beam is 20 km long, as the stock one.</summary>
        internal void Flash(Vector3 dir, Transform target, Vector3 at, float density)
        {
            if (!made) Make();
            if (beam == null || lens == null) return;
            began = Time.timeSinceLevelLoad; lit = fresh = true; light = density * 5f;
            on = target;
            end = (target != null ? at : lens.position + dir * HelionPower.Far).ToGlobalPosition();
            if (target != null) there = target.InverseTransformPoint(at);
            foreach (ParticleSystem p in flash) if (p != null) p.Play(false);
            if (target != null) Strike(target, at);
        }

        /// <summary>Every frame, after everything has moved.</summary>
        internal void Draw(float now)
        {
            if (!lit) return;
            if (beam == null || lens == null) { lit = false; return; }
            float age = now - began, shape = fresh ? 1f : Mathf.Clamp01((Dark - age) / (Dark - Full));       // however slow the machine, one frame shows it
            fresh = false;
            if (shape <= 0f) { lit = false; beam.enabled = false; return; }
            if (on != null) end = on.TransformPoint(there).ToGlobalPosition();
            Vector3 from = lens.position, way = end.ToLocalPosition() - from;
            float length = way.magnitude;
            if (length < .1f) { beam.enabled = false; return; }
            Transform t = beam.transform;
            t.SetPositionAndRotation(from, Quaternion.LookRotation(way));
            t.localScale = new Vector3(Width, Width, length);
            paint.SetVector(OffsetId, Datum.originPosition);
            paint.SetColor(ColorId, Blue * (shape * light));
            beam.enabled = true;
        }

        internal void Off()
        {
            lit = false;
            if (beam != null) beam.enabled = false;
        }

        internal void Destroy()
        {
            if (beam != null) UnityEngine.Object.Destroy(beam.gameObject);
            if (paint != null) UnityEngine.Object.Destroy(paint);
            foreach (ParticleSystem p in flash) if (p != null) UnityEngine.Object.Destroy(p.gameObject);
            if (hit != null) UnityEngine.Object.Destroy(hit);
        }

        // ------------------------------------------------------------------------------------------------ borrowed parts

        private void Make()
        {
            made = true;
            Laser from = Model();
            if (from == null) return;
            Renderer stock = Stock.Beam(from);
            GameObject b = UnityEngine.Object.Instantiate(stock.gameObject, lens, false);
            b.name = "helion_beam";
            beam = b.GetComponent<Renderer>();
            beam.enabled = false;
            paint = new Material(stock.sharedMaterial) { name = "helion_beam", hideFlags = HideFlags.HideAndDontSave };
            beam.sharedMaterial = paint;
            b.SetActive(true);
            foreach (ParticleSystem p in Stock.Muzzle(from) ?? new ParticleSystem[0])
            {
                if (p == null) continue;
                GameObject f = UnityEngine.Object.Instantiate(p.gameObject, lens, false);
                f.name = "helion_flash";
                foreach (Transform child in f.transform) UnityEngine.Object.Destroy(child.gameObject);       // the stock beam hangs below its flash
                f.transform.localPosition = Vector3.zero; f.transform.localRotation = Quaternion.identity;
                Tint(f);
                f.SetActive(true);
                flash.Add(f.GetComponent<ParticleSystem>());
            }
        }

        /// <summary>The hit effect hangs on what was hit and may be destroyed with it; then the next hit makes a new one, as in the game's own class.</summary>
        private void Strike(Transform target, Vector3 at)
        {
            if (hit == null)
            {
                GameObject stock = model != null ? Stock.Hit(model) : null;
                if (stock == null) return;
                hit = UnityEngine.Object.Instantiate(stock);
                hit.name = "helion_hit";
                Tint(hit);
                sparks = hit.GetComponentsInChildren<ParticleSystem>(true);
            }
            Rigidbody body = target.GetComponentInParent<Rigidbody>();
            hit.transform.SetParent(body != null ? body.transform : target, true);          // RaycastHit.transform, as the game does: the body, if there is one
            hit.transform.position = at;
            foreach (ParticleSystem p in sparks) if (p != null) p.Play(false);
        }

        /// <summary>The two flash materials in our colour. Sparks and smoke have others and stay as they are.</summary>
        private static void Tint(GameObject thing)
        {
            foreach (ParticleSystemRenderer r in thing.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                Material m = r.sharedMaterial;
                if (m == null) continue;
                bool one = m.name.StartsWith("laserFlash1", StringComparison.OrdinalIgnoreCase), two = m.name.StartsWith("laserFlash2", StringComparison.OrdinalIgnoreCase);
                if (!one && !two) continue;
                string key = one ? "laserFlash1" : "laserFlash2";
                if (!Tinted.TryGetValue(key, out Material own) || own == null)
                {
                    own = new Material(m) { name = "helion_" + key, hideFlags = HideFlags.HideAndDontSave };
                    Color c = Blue * (one ? FlashShare : HitShare); c.a = 1f;
                    own.SetColor(EmissionId, c);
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
                if (l == null || !l.transform.root.name.StartsWith(From, StringComparison.Ordinal) && !l.name.StartsWith(From, StringComparison.Ordinal)) continue;
                Renderer r = Stock.Beam(l);
                if (r == null || r.sharedMaterial == null) continue;
                found = l;
                if (!l.gameObject.scene.IsValid()) break;                 // the prefab itself, not one that flies
            }
            if (found == null && !searched) Log.Warn("helion_beam_missing", "laser", From, "note", "pulses are not to be seen; damage and sound go on");
            searched = true;
            return model = found;
        }
    }
}
