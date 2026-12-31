using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace QS46Vandal
{
    /// <summary>
    /// The light bars under the brow: three tubes and two hexagonal projectors per side, each with its own light pattern, a soft round glow on the projectors, light that falls on the craft's own nose,
    /// a pool on the ground with a weaker beam that reaches further, and at night a faint shaft in the air. No rays, no stars.
    /// Gear down or navigation lights on: full. Gear up on turning rotors: a dim running light. As a jet: dark.
    /// Everything follows from states that every machine already has, except the pilot's light key, for which ConvertNet has a bit.
    /// </summary>
    internal sealed class LampBars : MonoBehaviour
    {
        /// <summary>Strengths, in one place so that the test harness can try others in a running game.</summary>
        internal static readonly Dictionary<string, float> T = new Dictionary<string, float>
        {
            ["level"] = -1f, ["day"] = 15f, ["night"] = 5f, ["halo"] = 1f, ["glow"] = 1f, ["spill"] = 1f, ["pool"] = 190f, ["reach"] = 300f, ["beam"] = 1f, ["shadow"] = 1f
        };

        private const float Running = 0.26f, SpotSight = 3000f, BeamSight = 1500f, GlowSight = 9000f, SpillSight = 160f, ShadowSight = 120f;
        private static readonly Color White = new Color(0.90f, 0.95f, 1f);
        private static readonly int Emission = Shader.PropertyToID("_EmissionColor"), Picture = Shader.PropertyToID("_BaseMap"), Pattern = Shader.PropertyToID("_EmissionMap");
        private static readonly AccessTools.FieldRef<NavLights, bool> NavOn = AccessTools.FieldRefAccess<NavLights, bool>("isOn");

        private static Texture2D barPicture, tubePicture, glowPicture, haloPicture, beamPicture;
        private static Mesh quad, shaft;

        private sealed class Eye { public Vector3 At, Out; public MeshRenderer Glow; }                 // places in the nose's own frame
        private sealed class Side { public Transform Nose; public Vector3 Front, Rear, Out, BeamDir; public Eye[] Eyes; public MeshRenderer Halo, Beam; public Light Pool, Spill; }

        private readonly List<Side> sides = new List<Side>();
        private readonly List<MeshRenderer> strips = new List<MeshRenderer>(), extras = new List<MeshRenderer>();
        private Material glow, stripOwn, tubeOwn, footOwn, extraOwn;
        private MeshRenderer tube;
        private Light reach;
        private Aircraft craft;
        private UnitPart part;
        private MaterialPropertyBlock block;
        private float level, beams, clear = 1f;
        private bool shown = true;

        /// <summary>Called from Awake of the aircraft, while the nose is still its child.</summary>
        public static void Attach(AircraftDriver driver)
        {
            Transform[] all = driver.GetComponentsInChildren<Transform>(true);
            MeshRenderer Find(string name) => all.Where(t => t.name == name).Select(t => t.GetComponent<MeshRenderer>()).FirstOrDefault(r => r != null);
            MeshRenderer left = Find("lamp_bar_L"), right = Find("lamp_bar_R");
            ParticleSystemRenderer sprite = all.Where(t => t.name.StartsWith("nav_")).Select(t => t.GetComponent<ParticleSystemRenderer>()).FirstOrDefault(r => r != null);
            // the material of a glow of the game: from our own position lights, or by its name if they ever lose their sprite
            Material like = sprite != null ? sprite.sharedMaterial : Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m => m.name.StartsWith("lights_red_nav"));
            if (left == null || right == null || like == null) { Log.Error("lamps_off", "left", left != null, "right", right != null, "glow", like != null); return; }
            // on the nose part: when the nose is torn off, the lamps and this component stay with it
            LampBars me = left.transform.parent.gameObject.AddComponent<LampBars>();
            me.Build(driver, all, left, right, Find("lamp_nose"), like, new[] { "taillight", "formation_foot_L", "formation_foot_R" }.Select(Find).Where(r => r != null));
        }

        private void Build(AircraftDriver driver, Transform[] all, MeshRenderer left, MeshRenderer right, MeshRenderer brow, Material likeGlow, IEnumerable<MeshRenderer> small)
        {
            craft = driver.Aircraft; part = GetComponentInParent<UnitPart>(); block = new MaterialPropertyBlock();
            Pictures();
            glow = new Material(likeGlow) { name = "qs46_lamp_glow", renderQueue = 2951 };
            glow.SetFloat("_DstBlend", 1f); glow.SetFloat("_DstBlendAlpha", 1f); glow.SetFloat("_Cull", 0f); glow.SetColor("_BaseColor", Color.black);
            stripOwn = Lit(left.sharedMaterial, "qs46_lamp", barPicture); tubeOwn = Lit(left.sharedMaterial, "qs46_lamp_tube", tubePicture); footOwn = Lit(left.sharedMaterial, "qs46_lamp_tail", tubePicture); extraOwn = Lit(left.sharedMaterial, "qs46_lamp_small", null); tube = brow;
            strips.Add(left); strips.Add(right); extras.AddRange(small);
            foreach (MeshRenderer strip in strips)
            {
                float s = strip == left ? -1f : 1f; string name = strip == left ? "L" : "R"; Transform nose = strip.transform.parent;
                var b = new Side { Nose = nose };
                // the strip runs from the inner front end, which lies lower, to the outer rear end
                Bounds box = strip.GetComponent<MeshFilter>().sharedMesh.bounds;
                Vector3 Corner(float x, float y, float z) => nose.InverseTransformPoint(strip.transform.TransformPoint(new Vector3(box.center.x + x * box.extents.x, box.center.y + y * box.extents.y, box.center.z + z * box.extents.z)));
                b.Front = Corner(-s * .9f, -.75f, .97f); b.Rear = Corner(s * .9f, .75f, -.97f);
                b.Out = new Vector3(s * .74f, -.17f, .65f).normalized; b.BeamDir = new Vector3(s * .15f, -.14f, .98f).normalized;
                Eye Make(int n, float at)
                {
                    Transform mark = all.FirstOrDefault(t => t.name == $"lamp_eye_{name}{n}");      // its +Y in the model file is +Z here
                    return new Eye { At = mark != null ? nose.InverseTransformPoint(mark.position) : Vector3.Lerp(b.Front, b.Rear, at) + b.Out * .02f,
                        Out = mark != null ? nose.InverseTransformDirection(mark.forward).normalized : b.Out, Glow = Sheet(nose, quad, glowPicture) };
                }
                b.Eyes = new[] { Make(1, .33f), Make(2, .75f) };
                b.Halo = Sheet(nose, quad, haloPicture); b.Beam = Sheet(nose, shaft, beamPicture);
                // ahead of the nose tip: from inside the hull it lit the backs of every small part and shone through the gaps
                b.Pool = Lamp(nose, "lamp_spot_" + name, new Vector3(s * .32f, b.Front.y, b.Front.z + 1.5f), b.BeamDir, 72f, 4f, 700f);
                b.Spill = Lamp(nose, "lamp_spill_" + name, Vector3.Lerp(b.Front, b.Rear, .5f) + new Vector3(s * .62f, -.06f, .04f), b.Out, 0f, 0f, 2.2f);      // well away from the paint, so that it makes no round spot
                sides.Add(b);
            }
            reach = Lamp(sides[0].Nose, "lamp_reach", new Vector3(0f, sides[0].Front.y, sides[0].Front.z + 1.5f), new Vector3(0f, -.045f, 1f), 22f, 2f, 1500f);
            Apply(null, 0f);
        }

        private static Material Lit(Material like, string name, Texture2D pattern)
        {
            var m = new Material(like) { name = name }; m.EnableKeyword("_EMISSION"); m.SetColor("_BaseColor", new Color(.20f, .22f, .24f, 1f)); m.SetFloat("_Smoothness", .85f);      // switched off it is grey glass, not a black hole
            if (pattern != null) m.SetTexture(Pattern, pattern);
            return m;
        }

        /// <param name="shape">white picture whose alpha is the shape</param>
        private MeshRenderer Sheet(Transform under, Mesh mesh, Texture2D shape)
        {
            var g = new GameObject("lamp_sheet"); g.transform.SetParent(under, false);
            g.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = g.AddComponent<MeshRenderer>();
            r.sharedMaterial = glow; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            var own = new MaterialPropertyBlock(); own.SetTexture(Picture, shape); r.SetPropertyBlock(own);
            r.enabled = false;
            return r;
        }

        private static Light Lamp(Transform under, string name, Vector3 at, Vector3 along, float outer, float inner, float range)
        {
            var g = new GameObject(name); g.transform.SetParent(under, false); g.transform.localPosition = at; g.transform.localRotation = Quaternion.LookRotation(along);
            Light l = g.AddComponent<Light>();
            l.type = outer > 0f ? LightType.Spot : LightType.Point; if (outer > 0f) { l.spotAngle = outer; l.innerSpotAngle = inner; } l.color = White; l.range = range; l.intensity = 0f; l.shadows = LightShadows.None; l.renderMode = LightRenderMode.Auto; l.enabled = false;
            g.AddComponent<UniversalAdditionalLightData>();
            return l;
        }

        /// <summary>The key for the navigation lights works only on the player's own machine; ConvertNet passes it on. Elsewhere the game's flag says no more than "gear down", and can be stale.</summary>
        internal static bool KeyOn(Aircraft a) => GameManager.IsLocalAircraft(a) && a.TryGetComponent(out NavLights n) && NavOn(n);

        /// <summary>0 dark, Running, or 1.</summary>
        private float Wanted()
        {
            if (T["level"] >= 0f) return T["level"];
            if (craft == null || (part != null && part.IsDetached())) return 0f;
            if (!craft.networked) return 1f;                                  // hangar preview and encyclopedia
            if (craft.disabled) return 0f;
            Conversion c = Conversion.Of(craft);
            bool down = craft.gearState == LandingGear.GearState.LockedExtended || craft.gearState == LandingGear.GearState.Extending;
            if (down || (GameManager.IsLocalAircraft(craft) ? KeyOn(craft) : c != null && c.Net != null && (c.Net.Now.Flags & (byte)ConvertNet.Bits.Lamps) != 0)) return 1f;
            return c != null && c.Seq.Stage == Stage.Jet ? 0f : Running;
        }

        private void LateUpdate() => Guard.Run("lamps", () =>
        {
            float want = Wanted(), dt = Time.deltaTime;
            level = Mathf.MoveTowards(level, want, dt / (want > level ? .28f : .7f));
            beams = Mathf.MoveTowards(beams, level > .9f ? 1f : 0f, dt / (level > .9f ? .16f : .3f));      // first the strip, then the beam
            // gun smoke drifting round the small light at the nose shows it as a white star: out with the first shot, under its flash, and back when the smoke has gone (it lives 5 s)
            clear = GunBay.Quiet(craft) < 5f ? 0f : Mathf.MoveTowards(clear, 1f, dt / 1.5f);
            Camera cam = SceneSingleton<CameraStateManager>.i != null ? SceneSingleton<CameraStateManager>.i.mainCamera : Camera.main;
            // the game's NavLights put their own material on the strips whenever the gear moves
            foreach (MeshRenderer r in strips) if (r != null && r.sharedMaterial != stripOwn) r.sharedMaterial = stripOwn;
            foreach (MeshRenderer r in extras)
            {
                if (r == null) continue;
                Material own = r.name.StartsWith("formation") ? footOwn : extraOwn;      // the bars at the tail are laid out like a tube, the small tail light is not
                if (r.sharedMaterial != own) r.sharedMaterial = own;
            }
            if (tube != null && tube.sharedMaterial != tubeOwn) tube.sharedMaterial = tubeOwn;
            bool any = level > 0f || beams > 0f;
            if (cam == null || (!any && !shown)) return;
            shown = any;
            Apply(cam, Vector3.Distance(cam.transform.position, transform.position));
        });

        internal static float Night()
        {
            LevelInfo l = NetworkSceneSingleton<LevelInfo>.i;
            return l == null ? .5f : 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.05f, .75f, l.GetAmbientLight()));
        }

        private void Apply(Camera cam, float far)
        {
            float night = Night(), ease = level * level * (3f - 2f * level), bright = Mathf.Lerp(T["day"], T["night"], night) * ease;
            stripOwn.SetColor(Emission, Opaque(White * bright)); tubeOwn.SetColor(Emission, Opaque(White * (bright * .8f))); footOwn.SetColor(Emission, Opaque(White * (Mathf.Lerp(6f, 2.2f, night) * ease))); extraOwn.SetColor(Emission, Opaque(White * (Mathf.Lerp(3f, 1.2f, night) * ease)));
            if (cam == null) return;
            Vector3 view = cam.transform.position;
            foreach (Side b in sides)
            {
                Halo(b, view, far < BeamSight, night, ease);
                foreach (Eye e in b.Eyes) Glow(e, b, cam, view, far < GlowSight, night, ease);
                Shaft(b, view, far < BeamSight, night, beams);
                Set(b.Pool, far < SpotSight, beams * T["pool"], night > .3f && far < ShadowSight);
                Set(b.Spill, far < SpillSight, ease * Mathf.Lerp(1.6f, .42f, night) * T["spill"] * clear, false);
            }
            Set(reach, far < SpotSight, beams * T["reach"], false);
        }

        private static Color Opaque(Color c) { c.a = 1f; return c; }

        private static void Set(Light l, bool use, float power, bool shadows)
        {
            if (l == null) return;
            bool on = use && power > .001f;
            if (l.enabled != on) l.enabled = on;
            if (!on) return;
            l.intensity = power;
            LightShadows want = shadows && T["shadow"] > 0f && Pipe != null && Pipe.supportsAdditionalLightShadows ? LightShadows.Soft : LightShadows.None;
            if (l.shadows != want) { l.shadows = want; l.shadowStrength = .9f; l.shadowNearPlane = .3f; }
        }

        private static UniversalRenderPipelineAsset Pipe => GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;

        /// <summary>For the test harness: what the game's renderer can do, and what the lamps do now.</summary>
        internal static string Info()
        {
            UniversalRenderPipelineAsset p = Pipe; LampBars l = FindFirstObjectByType<LampBars>();
            return FormattableString.Invariant($"extra_lights={p?.additionalLightsRenderingMode} per_object={p?.maxAdditionalLightsCount} shadows={p?.supportsAdditionalLightShadows} night={Night():0.00} level={(l != null ? l.level : -1f):0.00} beam={(l != null ? l.beams : -1f):0.00}");
        }

        private void Paint(MeshRenderer r, float power)
        {
            bool on = power > .002f;
            if (r.enabled != on) r.enabled = on;
            if (!on) return;
            r.GetPropertyBlock(block); block.SetColor(Emission, Opaque(White * power)); r.SetPropertyBlock(block);
        }

        private void Halo(Side b, Vector3 view, bool near, float night, float lit)
        {
            Vector3 f = b.Nose.TransformPoint(b.Front), r = b.Nose.TransformPoint(b.Rear), mid = (f + r) * .5f, to = view - mid; float d = to.magnitude;
            if (!near || lit <= 0f || d < .8f) { Paint(b.Halo, 0f); return; }
            to /= d;
            float open = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-.05f, .45f, Vector3.Dot(b.Nose.TransformDirection(b.Out), to)));
            Vector3 along = (r - f).normalized, face = to - along * Vector3.Dot(to, along);
            if (face.sqrMagnitude < 1e-4f) { Paint(b.Halo, 0f); return; }
            float wide = .50f + .006f * d, len = (r - f).magnitude;
            b.Halo.transform.SetPositionAndRotation(mid + to * .12f, Quaternion.LookRotation(-face.normalized, Vector3.Cross(face.normalized, along)));
            Scale(b.Halo.transform, len + wide * 1.1f, wide);
            Paint(b.Halo, open * lit * Mathf.Lerp(.55f, .12f, night) * T["halo"]);
        }

        /// <summary>A round glow without rays on a projector: small beside the craft so that the bar keeps its shape, and from far away still a point of light. Brighter for somebody the lamp points at.</summary>
        private void Glow(Eye e, Side b, Camera cam, Vector3 view, bool near, float night, float lit)
        {
            Vector3 at = b.Nose.TransformPoint(e.At), to = view - at; float d = to.magnitude;
            if (!near || lit <= 0f || d < .8f) { Paint(e.Glow, 0f); return; }
            to /= d;
            float open = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-.05f, .40f, Vector3.Dot(b.Nose.TransformDirection(e.Out), to)));
            float into = Mathf.Pow(Mathf.Clamp01(Vector3.Dot(b.Nose.TransformDirection((e.Out * .5f + b.BeamDir * .85f).normalized), to)), 5f);
            float zoom = Mathf.Tan(cam.fieldOfView * .5f * Mathf.Deg2Rad) / .577f, r = (.15f + .026f * Mathf.Pow(d, .82f) * zoom) * (.7f + .5f * into);
            Transform t = e.Glow.transform;
            t.SetPositionAndRotation(at + to * Mathf.Min(.25f, d * .3f), Quaternion.LookRotation(-to, cam.transform.up));
            Scale(t, r * 2f, r * 2f);
            Paint(e.Glow, open * lit * (.35f + .9f * into) * Mathf.Lerp(5f, 1.5f, night) * Mathf.Exp(-d * RenderSettings.fogDensity * 1.5f) * T["glow"]);
        }

        private void Shaft(Side b, Vector3 view, bool near, float night, float eye)
        {
            float dark = Mathf.Clamp01((night - .35f) / .65f);
            Vector3 from = b.Nose.TransformPoint(Vector3.Lerp(b.Front, b.Rear, .33f)), axis = b.Nose.TransformDirection(b.BeamDir), to = view - from; float d = to.magnitude;
            if (!near || dark <= 0f || eye <= 0f || d < 1.5f || FlightView.Inside(craft)) { Paint(b.Beam, 0f); return; }
            to /= d;
            float along = Vector3.Dot(axis, to); Vector3 face = to - axis * along; float side = face.magnitude;
            if (side < .05f) { Paint(b.Beam, 0f); return; }
            // air scatters forwards: the shaft is brighter for somebody it points at; seen along its axis a flat sheet would show, so it fades there
            float power = dark * dark * eye * Mathf.Lerp(.08f, .19f, (1f + along) * .5f) * Mathf.SmoothStep(0f, 1f, side * 2.2f) * T["beam"];
            b.Beam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(-face / side, axis));
            Scale(b.Beam.transform, 1f, 1f);
            Paint(b.Beam, power);
        }

        private static void Scale(Transform t, float x, float y)
        {
            Vector3 p = t.parent.lossyScale; t.localScale = new Vector3(x / p.x, y / p.y, 1f);
        }

        private void OnDestroy()
        {
            foreach (Material m in new[] { glow, stripOwn, tubeOwn, footOwn, extraOwn }) if (m != null) Destroy(m);
        }

        // ------------------------------------------------------------------------------------------------ pictures, made once per game start

        /// <summary>Called when the mod is ready, so that no spawn has to wait for it.</summary>
        internal static void Pictures()
        {
            if (haloPicture != null) return;
            barPicture = Draw("bar", 2048, 64, BarAt); tubePicture = Draw("tube", 256, 64, (u, v) => TubeAt(u, v, 0f, 1f, 6f));
            glowPicture = Draw("glow", 256, 256, GlowAt);
            haloPicture = Draw("halo", 256, 64, (u, v) => Mathf.Exp(-Sq((v - .5f) * 5.2f)) * .55f * Ends(u, .20f) + Mathf.Exp(-Sq((v - .5f) * 13f)) * .45f * Ends(u, .16f));
            beamPicture = Draw("beam", 64, 256, (u, v) => Mathf.Exp(-Sq((u - .5f) * 4.4f)) * Mathf.Pow(1f - v, 2.4f) * Mathf.SmoothStep(0f, 1f, v * 30f) * Mathf.SmoothStep(0f, 1f, (.5f - Mathf.Abs(u - .5f)) * 7f));
            quad = Grid("lamp_quad", 1, (x, y) => new Vector3(x - .5f, y - .5f, 0f));
            shaft = Grid("lamp_shaft", 14, (x, y) => new Vector3((x - .5f) * (.12f + 11f * y), 17f * y, 0f));
        }

        private static float Sq(float x) => x * x;
        private static float Ends(float u, float soft) => Mathf.SmoothStep(0f, 1f, u / soft) * Mathf.SmoothStep(0f, 1f, (1f - u) / soft);

        private static readonly Color Rim = new Color(.70f, .86f, 1f);

        /// <summary>One tube between a and b along the bar: a bright line of small cells in the middle, dimmer and a little bluer towards the edges, so that it reads as a lit body and not as a white sticker.</summary>
        private static Color TubeAt(float u, float v, float a, float b, float cells)
        {
            float x = (u - a) / (b - a), y = v - .5f, end = .012f / (b - a);
            float line = Mathf.Exp(-Sq(y / .115f)), body = Mathf.Exp(-Sq(y / .27f)), chip = .78f + .22f * Mathf.Cos(x * cells * 2f * Mathf.PI + Mathf.PI);
            float ends = .30f + .70f * Mathf.SmoothStep(0f, 1f, Mathf.Min(x, 1f - x) / end);
            Color c = Color.Lerp(Rim, Color.white, line) * ((line * chip + .20f * body + .055f) * ends); c.a = 1f;
            return c;
        }

        /// <summary>The whole bar by the texture places of its mesh: tubes at 0 to .298, .369 to .714, .786 to 1, hexagons around .3335 and .750.</summary>
        private static Color BarAt(float u, float v)
        {
            foreach (float at in new[] { .3335f, .750f })
            {
                float x = (u - at) / .0245f; if (Mathf.Abs(x) > 1.2f) continue;
                float q = Mathf.Sqrt(x * x + Sq((v - .5f) * 2f)), core = Mathf.Exp(-Sq(q / .36f)), ring = Mathf.Exp(-Sq((q - .70f) / .13f));      // lens, dark gap, lit reflector
                Color c = Color.Lerp(Rim, Color.white, core) * (3f * core + .28f * ring + .05f); c.a = 1f;
                return c;
            }
            return u < .305f ? TubeAt(u, v, 0f, .298f, 15f) : u < .75f ? TubeAt(u, v, .369f, .714f, 18f) : TubeAt(u, v, .786f, 1f, 11f);
        }

        /// <summary>Round and smooth: a small core in a wide skirt that has ended at the border.</summary>
        private static float GlowAt(float u, float v)
        {
            float r = Mathf.Sqrt(Sq(u - .5f) + Sq(v - .5f)) * 2f;
            return (.55f * Mathf.Exp(-Sq(r / .11f)) + .11f / (1f + Sq(r / .13f))) * (1f - Mathf.SmoothStep(0f, 1f, (r - .35f) / .65f));
        }

        /// <summary>Half floats: with 8 bits the soft edges would show steps at night, when the game's exposure is wide open.</summary>
        private static Texture2D Draw(string name, int w, int h, Func<float, float, float> f) => Draw(name, w, h, (u, v) => new Color(1f, 1f, 1f, f(u, v)));

        private static Texture2D Draw(string name, int w, int h, Func<float, float, Color> f)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBAHalf, true, true) { name = "qs46_lamp_" + name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave };
            var c = new Color[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) c[y * w + x] = f((x + .5f) / w, (y + .5f) / h);
            t.SetPixels(c); t.Apply(true, true);
            return t;
        }

        private static Mesh Grid(string name, int rows, Func<float, float, Vector3> at)
        {
            const int cols = 4; var v = new List<Vector3>(); var uv = new List<Vector2>(); var c = new List<Color>(); var t = new List<int>();
            for (int y = 0; y <= rows; y++) for (int x = 0; x <= cols; x++) { float a = x / (float)cols, b = y / (float)rows; b = rows > 1 ? b * b : b; v.Add(at(a, b)); uv.Add(new Vector2(a, b)); c.Add(Color.white); }
            for (int y = 0; y < rows; y++) for (int x = 0; x < cols; x++) { int i = y * (cols + 1) + x; t.AddRange(new[] { i, i + cols + 1, i + 1, i + 1, i + cols + 1, i + cols + 2 }); }
            var m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetColors(c); m.SetTriangles(t, 0); m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }
    }
}
