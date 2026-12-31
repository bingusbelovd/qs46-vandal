using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace QS46Vandal
{
    /// <summary>
    /// The burner flame of one nozzle, drawn from what the simulator computed (PlumeData): from the side one sheet along the axis that turns to whoever looks, from behind a stack of discs, in between a mix of both.
    /// Two pressures are drawn at a time and mixed, so the shock diamonds wander as the aircraft gets faster. At night a light falls on the tail. NozzleRig drives it; whoever flies, every machine works out the same picture.
    /// </summary>
    internal sealed class Plume
    {
        /// <summary>
        /// day and night: what the value 1 of the flame files is shown as (.55 = the brightest channel behind the exit of the Afterburner at a pressure ratio of 4; the Economizer's file is set beside it, so nothing is evened out here).
        /// Both are the same, and the goggles change nothing (nvg), because a burner of the game has one brightness at all hours. Measured at night from above beside the full burners of FS-12 and KR-67, which flicker by half their light: mean light
        /// across the flame .47 (Afterburner) and .33 (Economizer) against .43 and .32 of theirs, the brightest place .84 and .66 against .92 and .97. By day it was only compared by eye. Judge them only in pictures taken through an HDR target: the offline harness draws into 8 bit, which cuts every light at 1 before it is blended and all but hides the flames of the game; the old 8 and 2.7
        /// came from such pictures. The fighters have no light at the nozzle at all, so ours is weak. The test harness can change all of these in a running game.
        /// </summary>
        internal static readonly Dictionary<string, float> T = new Dictionary<string, float>
        {
            ["day"] = 1.1f, ["night"] = 1.1f, ["nvg"] = 1f, ["behind"] = .65f, ["light"] = 5f, ["noise"] = .05f, ["flash"] = .2f, ["npr"] = 0f       // npr above 0: that pressure ratio, whatever the speed
        };

        private const float Sight = 2000f, Fading = 1200f, LightSight = 600f;      // the flames of the game end at about 1,000 m with the setting High
        private static readonly Color Fire = new Color(1f, .62f, .38f);
        private static readonly int Shape = Shader.PropertyToID("_BaseMap"), Glow = Shader.PropertyToID("_EmissionMap"), Power = Shader.PropertyToID("_EmissionColor");

        /// <summary>Pictures and meshes of one engine, once per game.</summary>
        private sealed class Film { public PlumeData Data; public Texture2D[] Sheet, Disc; public Mesh Side, Behind; public float[] Part; }

        /// <summary>
        /// How bright the flame is with the burner at 0, .05, .1 .. 1, of its full light (burnersim\plume\out\partial.csv). Below .05 the simulator has no steady flame: there it fades in along a straight line, set by hand.
        /// Length and width of the same table need no numbers here: both are the share of the widest opening that the nozzle has at that moment, because the diamonds shrink with the nozzle.
        /// </summary>
        private static readonly float[] PartAfterburner = { 0f, .025f, .086f, .107f, .131f, .158f, .187f, .218f, .252f, .290f, .330f, .374f, .423f, .476f, .535f, .602f, .679f, .762f, .847f, .926f, 1f },
            PartEconomizer = { 0f, .031f, .102f, .126f, .153f, .182f, .214f, .247f, .284f, .323f, .364f, .409f, .457f, .509f, .566f, .630f, .702f, .779f, .857f, .931f, 1f };

        private static readonly Dictionary<string, Film> Films = new Dictionary<string, Film>();
        private static readonly List<Plume> Lit = new List<Plume>();
        private static Material matter;

        private Film film;
        private Aircraft craft;
        private Transform axis;                                              // origin in the exit plane, forward = the way the jet goes
        private readonly MeshRenderer[] sheet = new MeshRenderer[2], disc = new MeshRenderer[2];
        private readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        private Light lamp;
        private readonly float seed = UnityEngine.Random.value * 200f;           // no two flames flicker together
        private float power, flash, was, size = 1f, share, npr;
        private int first, second;
        /// <summary>This nozzle against the one the file was made for; every length of the flame and round it goes by that.</summary>
        internal float Grown { get; private set; } = 1f;
        private bool on, hidden, unseen;

        internal static bool Preload(string name) => Load(name) != null;

        /// <summary>Null when the data or the game's glow material are missing.</summary>
        /// <param name="exit">m: radius of the nozzle with the burner full (NozzleSize)</param>
        internal static Plume Make(string name, float exit, Transform axis, Aircraft craft, AircraftDriver driver)
        {
            Film f = Load(name); Material m = f != null ? Matter(driver) : null;
            if (m == null) return null;
            var p = new Plume { film = f, craft = craft, axis = axis, Grown = exit / f.Data.Exit };
            for (int i = 0; i < 2; i++) { p.sheet[i] = Sheet(axis, "flame_side", f.Side, m); p.disc[i] = Sheet(axis, "flame_behind", f.Behind, m); }
            var g = new GameObject("flame_light"); g.transform.SetParent(axis, false); g.transform.localPosition = new Vector3(0f, 0f, .5f * p.Grown);
            Light l = p.lamp = g.AddComponent<Light>();
            l.type = LightType.Point; l.color = Fire; l.range = 25f * p.Grown; l.intensity = 0f; l.shadows = LightShadows.None; l.renderMode = LightRenderMode.Auto; l.enabled = false;
            g.AddComponent<UniversalAdditionalLightData>();
            return p;
        }

        private static MeshRenderer Sheet(Transform under, string name, Mesh mesh, Material matter)
        {
            var g = new GameObject(name); g.transform.SetParent(under, false);
            g.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = g.AddComponent<MeshRenderer>();
            r.sharedMaterial = matter; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off; r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            r.enabled = false;
            return r;
        }

        // ------------------------------------------------------------------------------------------------ every frame

        /// <param name="open">radius of the nozzle now, as a share of the widest: the flame is as much thinner and as much shorter</param>
        /// <param name="seen">false while the pilot sits in an aircraft whose outside is switched off for him: then no camera draws the flame. Its light stays, it falls on the ground and on others</param>
        public void Step(float burner, float spool, float open, bool seen)
        {
            unseen = !seen;
            if (axis == null) { Off(); return; }
            if (burner > .05f && was <= .05f) flash = 1f;                       // it catches with a jolt
            was = burner; flash = Mathf.MoveTowards(flash, 0f, Time.deltaTime / .5f);
            if (burner < .01f) { Off(); return; }
            float night = LampBars.Night(), alive = Part(burner) * (1f + T["flash"] * flash * flash) * (1f + T["noise"] * 2f * (Mathf.PerlinNoise1D(Time.time * 23f + seed) - .5f));
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            power = alive * Mathf.Lerp(T["day"], T["night"], night);
            if (level != null && level.PostProcessing != null && !level.PostProcessing.enabled) power *= T["nvg"];      // through the goggles
            size = open * Grown;
            npr = T["npr"] > 0f ? T["npr"] : Pressure(spool);
            film.Data.Between(npr, out first, out second, out share);
            if (!on)
            {
                on = true;
                if (Lit.Count == 0) RenderPipelineManager.beginCameraRendering += Facing;
                Lit.Add(this);
                foreach (MeshRenderer r in sheet) r.enabled = true;
                foreach (MeshRenderer r in disc) r.enabled = true;
            }
            Camera cam = SceneSingleton<CameraStateManager>.i != null ? SceneSingleton<CameraStateManager>.i.mainCamera : null;
            float shine = cam != null && (cam.transform.position - axis.position).sqrMagnitude < LightSight * LightSight ? T["light"] * alive * Mathf.InverseLerp(.25f, .8f, night) : 0f;
            if (lamp.enabled != shine > .05f) lamp.enabled = shine > .05f;
            if (shine > .05f) lamp.intensity = shine;
        }

        private float Part(float burner)
        {
            float x = Mathf.Clamp01(burner) * (film.Part.Length - 1); int i = Mathf.Min((int)x, film.Part.Length - 2);
            return Mathf.Lerp(film.Part[i], film.Part[i + 1], x - i);
        }

        /// <summary>
        /// Pressure before the nozzle over the pressure of the air: 4.0 standing at full spool, 5.6 at 1,313 km/h (v22\study\sound.md, section 3). The ram pressure of the flight comes on top of what the fan makes.
        /// </summary>
        private float Pressure(float spool)
        {
            float mach = craft != null ? craft.speed / Mathf.Max(LevelInfo.GetSpeedOfSound(craft.GlobalPosition().y), 100f) : 0f;
            return 1f + 3.03f * spool * spool * Mathf.Pow(1f + .2f * mach * mach, 3.5f * .553f);
        }

        public void Off()
        {
            if (!on) return;
            on = false; Lit.Remove(this);
            if (Lit.Count == 0) RenderPipelineManager.beginCameraRendering -= Facing;
            foreach (MeshRenderer r in sheet) if (r != null) r.enabled = false;
            foreach (MeshRenderer r in disc) if (r != null) r.enabled = false;
            if (lamp != null) lamp.enabled = false;
        }

        public void Hide(bool now)
        {
            hidden = now; if (!now) return;                                     // coming back is done by the next camera
            foreach (MeshRenderer r in sheet) if (r != null) r.forceRenderingOff = true;
            foreach (MeshRenderer r in disc) if (r != null) r.forceRenderingOff = true;
        }

        /// <summary>For each camera anew, just before it draws: the target camera and the player look at the same flame from different places.</summary>
        private static void Facing(ScriptableRenderContext context, Camera camera)
        {
            try { for (int i = Lit.Count - 1; i >= 0; i--) if (Lit[i].axis != null) Lit[i].Face(camera); else Lit[i].Off(); }
            catch (Exception e) { Guard.Caught("plume_face", e); }
        }

        private void Face(Camera cam)
        {
            Vector3 along = axis.forward, from = cam.transform.position - axis.position; float length = .7f * film.Data.X1 * size, x = Vector3.Dot(from, along);        // the box of the file goes on for a good while after the last light
            Vector3 to = from - along * (.3f * length); float far = Mathf.Max(to.magnitude, .01f); to /= far;
            float c = Vector3.Dot(to, along), s = Mathf.Sqrt(Mathf.Max(1f - c * c, 0f)), degrees = Mathf.Asin(Mathf.Clamp01(s)) * Mathf.Rad2Deg, d = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(38f, 58f, degrees));
            Vector3 face = to - along * c;
            // inside the fire there is no picture of it
            float gap = (from - along * Mathf.Clamp(x, 0f, length)).magnitude, p = hidden || unseen || far > Sight ? 0f : power * Mathf.InverseLerp(Sight, Fading, far) * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.15f * Grown, .7f * Grown, gap));
            // Thinner than a pixel and a half it would flicker: far away it is drawn wider and as much weaker.
            float pixel = 2f * far * Mathf.Tan(cam.fieldOfView * .5f * Mathf.Deg2Rad) / Mathf.Max(cam.pixelHeight, 1), more = Mathf.Clamp(1.5f * pixel / (.3f * Grown), 1f, 12f), w = size * more;
            var turn = face.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(along, face) : axis.rotation;
            // Straight from behind one looks through the whole flame, and its true sum would be a flat white disc. With too little of it (.2) only the ring of the nozzle was left, where the fighters of the game show a full bright disc.
            float through = Mathf.Lerp(T["behind"], 1f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(3f, 30f, degrees)));
            float side = p * (1f - d) / Mathf.Max(s, .4f) / more, behind = p * d * through / Mathf.Max(Mathf.Abs(c), .4f) / (more * more);
            for (int i = 0; i < 2; i++)
            {
                int frame = i == 0 ? first : second; float part = i == 0 ? 1f - share : share, stretch = size * film.Data.Longer(frame, first, second, share);
                Transform a = sheet[i].transform, b = disc[i].transform;
                a.rotation = turn; a.localScale = new Vector3(w, 1f, stretch); b.localScale = new Vector3(w, w, stretch);
                Paint(sheet[i], film.Sheet[frame], side * part); Paint(disc[i], film.Disc[frame], behind * part);
            }
        }

        private void Paint(MeshRenderer r, Texture2D picture, float strength)
        {
            bool dark = strength <= .002f;
            if (r.forceRenderingOff != dark) r.forceRenderingOff = dark;
            if (dark) return;
            block.SetTexture(Shape, picture); block.SetTexture(Glow, picture); block.SetColor(Power, new Color(strength, strength, strength, 1f));
            r.SetPropertyBlock(block);
        }

        public string Describe() => FormattableString.Invariant($"flame={on} power={power:0.00} size={size:0.000} grown={Grown:0.000} npr={npr:0.00} longer={film.Data.Longer(first, first, second, share):0.000}/{film.Data.Longer(second, first, second, share):0.000} frames={first}/{second}/{share:0.00} light={(lamp != null && lamp.enabled ? lamp.intensity : 0f):0.0} lit={Lit.Count}");

        // ------------------------------------------------------------------------------------------------ what exists once per game

        /// <summary>The additive glow of the game, from our own position lights as LampBars does it. The clouds and the haze know this shader.</summary>
        private static Material Matter(AircraftDriver driver)
        {
            if (matter != null) return matter;
            ParticleSystemRenderer sprite = driver != null ? driver.All<ParticleSystemRenderer>().FirstOrDefault(r => r != null && r.name.StartsWith("nav_") && r.sharedMaterial != null) : null;
            Material like = sprite != null ? sprite.sharedMaterial : Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m => m.name.StartsWith("lights_red_nav"));
            if (like == null) { Log.Warn("flame_off", "why", "no glow material"); return null; }
            matter = new Material(like) { name = "qs46_flame", hideFlags = HideFlags.HideAndDontSave };
            foreach ((string name, float value) in new[] { ("_Surface", 1f), ("_SrcBlend", 5f), ("_DstBlend", 1f), ("_SrcBlendAlpha", 1f), ("_DstBlendAlpha", 1f), ("_ZWrite", 0f), ("_Cull", 0f) }) matter.SetFloat(name, value);
            matter.SetColor("_BaseColor", Color.black); matter.SetVector("_SoftParticleFadeParams", new Vector4(0f, 10f, 0f, 0f));
            matter.shaderKeywords = new[] { "_EMISSION", "_SOFTPARTICLES_ON", "_SURFACE_TYPE_TRANSPARENT" };
            matter.renderQueue = 3048;                                          // after the clouds
            return matter;
        }

        private static Film Load(string name)
        {
            if (Films.TryGetValue(name, out Film f)) return f;
            Films[name] = null;                                                 // whatever happens below, it is tried once
            PlumeData d = Embedded.Read("plume_" + name + ".bin", PlumeData.Read);
            if (d == null) return null;
            f = new Film { Data = d, Sheet = new Texture2D[d.Frames], Disc = new Texture2D[d.Frames], Part = name == "eco" ? PartEconomizer : PartAfterburner };
            float best = 0f;
            for (int i = 0; i < d.Frames; i++)
            {
                f.Sheet[i] = Picture(name + "_side" + i, d.SheetW, d.SheetH, d.Sheet[i], true); f.Disc[i] = Picture(name + "_behind" + i, d.Discs, d.DiscH, d.Disc[i], false);
                best = Mathf.Max(best, d.Brightest(i));
            }
            if (best <= 0f) { Log.Warn("flame_dark_" + name); return null; }
            f.Side = Side(d); f.Behind = Behind(d);
            return Films[name] = f;
        }

        /// <param name="far">smaller copies for a distant view. The discs have none: neighbours in the picture are neighbours in the flame only along the radius</param>
        private static Texture2D Picture(string name, int w, int h, ushort[] pixels, bool far)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBAHalf, far, true) { name = "qs46_flame_" + name, wrapMode = TextureWrapMode.Clamp, filterMode = far ? FilterMode.Trilinear : FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            t.SetPixelData(pixels, 0); t.Apply(far, true);
            return t;
        }

        /// <summary>In the plane of x and z, the axis along z, facing y.</summary>
        private static Mesh Side(PlumeData d)
        {
            const int steps = 24; var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            for (int i = 0; i <= steps; i++)
                for (int k = -1; k <= 1; k++) { float u = i / (float)steps; v.Add(new Vector3(k * d.RMax, 0f, Mathf.Lerp(d.X0, d.X1, u))); uv.Add(new Vector2(u, Mathf.Abs(k))); }
            for (int i = 0; i < steps; i++) for (int k = 0; k < 2; k++) { int a = i * 3 + k; t.AddRange(new[] { a, a + 3, a + 1, a + 1, a + 3, a + 4 }); }
            return Mesh("side", v, uv, t, d);
        }

        /// <summary>One round disc in the middle of each slice, all in one mesh.</summary>
        private static Mesh Behind(PlumeData d)
        {
            const int sides = 24; var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            for (int k = 0; k < d.Discs; k++)
            {
                float z = .5f * (d.Station[k] + d.Station[k + 1]), u = (k + .5f) / d.Discs; int c = v.Count;
                v.Add(new Vector3(0f, 0f, z)); uv.Add(new Vector2(u, 0f));
                for (int i = 0; i < sides; i++)
                {
                    float a = i * 2f * Mathf.PI / sides; v.Add(new Vector3(Mathf.Cos(a) * d.RMax, Mathf.Sin(a) * d.RMax, z)); uv.Add(new Vector2(u, 1f));
                    t.AddRange(new[] { c, c + 1 + i, c + 1 + (i + 1) % sides });
                }
            }
            return Mesh("behind", v, uv, t, d);
        }

        private static Mesh Mesh(string name, List<Vector3> v, List<Vector2> uv, List<int> t, PlumeData d)
        {
            var m = new Mesh { name = "qs46_flame_" + name, hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetColors(Enumerable.Repeat(Color.white, v.Count).ToList()); m.SetTriangles(t, 0, false); m.RecalculateNormals();
            m.bounds = new Bounds(new Vector3(0f, 0f, .5f * (d.X0 + d.X1)), new Vector3(2f * d.RMax, 2f * d.RMax, d.X1 - d.X0));        // round, although the sheet is flat: it turns after the aircraft was sorted out
            return m;
        }
    }

    /// <summary>
    /// The shimmer behind the nozzle belongs to the game and goes on as it is. The game's own fighters have no more of it with the burner than without, only their haze is wider against the nozzle (5.6 radii, ours 4.4), so with the
    /// burner ours becomes as wide as theirs, and wider still behind a larger nozzle. JetNozzle writes the particle system itself ten times a second from numbers of its own, so it is one of these that changes, and only when the burner passes a step: the way there makes garbage.
    /// </summary>
    internal sealed class HotAir
    {
        private const float Wider = 1.25f;
        private static readonly FieldInfo Haze = AccessTools.Field(typeof(JetNozzle), "heatHaze"), Size = Haze != null ? AccessTools.Field(Haze.FieldType, "sizeMax") : null;

        private readonly JetNozzle jet;
        private readonly float own;
        private float grown = 1f;
        private bool wide;

        public HotAir(JetNozzle jet)
        {
            this.jet = jet;
            if (jet == null || Size == null || Size.FieldType != typeof(float)) { Log.Warn("haze_unknown"); this.jet = null; return; }
            own = (float)Size.GetValue(Haze.GetValue(jet));
        }

        /// <param name="grown">the nozzle against the one Wider was chosen for (Plume.Grown)</param>
        public void Feel(float burner, float grown)
        {
            this.grown = grown;
            if (wide ? burner < .2f : burner > .5f) Set(!wide);
        }

        public void Set(bool more)
        {
            if (jet == null || more == wide) return;
            wide = more; object h = Haze.GetValue(jet);                          // a struct: read, change the copy, put it back
            Size.SetValue(h, more ? own * Wider * grown : own); Haze.SetValue(jet, h);
        }
    }
}
