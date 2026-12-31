using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace QS46Vandal
{
    /// <summary>
    /// THE ONE PLACE for the size of the two burner nozzles. Another nozzle: its radius goes in here, and flame, light, haze and the pivot of the Economizer follow (Plume, JetUnit.Gimbal).
    /// The metal has its size from nozzles.bin; NozzleRig.Preload writes a line into the log when that file and these numbers do not belong together.
    /// </summary>
    internal static class NozzleSize
    {
        /// <summary>m: radius of the opening with the burner full.</summary>
        private const float Afterburner = .2696f, Economizer = .2610f;

        /// <summary>m: the opening of the Standard nozzle, which stays when an upgrade cannot have its own; the flame then has to fit that one.</summary>
        public const float Standard = .189f;

        /// <summary>
        /// m, in the axes of the node nozzle_L / nozzle_R: the middle of the ball of the Economizer, on the axis of the nacelle. No radius tells it, because a longer housing moves it as well: it is the "gimbal centre" that the export of the nozzles prints.
        /// </summary>
        public static readonly Vector3 Ball = new Vector3(0f, -.23f, .035f);

        public static float Exit(EngineKind kind) => kind == EngineKind.Economizer ? Economizer : Afterburner;
    }

    /// <summary>
    /// The nozzle of one nacelle when the engine is not the Standard one: petals that open with the burner, the ball of the Economizer that follows the pivot of the turbofan, metal that begins to glow and cools again.
    /// Flame (Plume) and sound (BurnerSounds) of the same nacelle hang on it. It only shows: nothing in the flight depends on it, and it reads nothing but EngineState, which every machine fills for every aircraft.
    /// It sits on the nacelle and not on the aircraft, because the nacelle can outlive it: on a wreck the flame goes out, the sound ends and the metal cools.
    /// A nozzle that was shown once is kept and switched on again, meshes and pictures exist once per game, so changing the engine in the menu leaves nothing behind.
    /// </summary>
    [DefaultExecutionOrder(200)]                             // after Conversion (-200) and everything that moves the nacelles
    internal sealed class NozzleRig : MonoBehaviour
    {
        /// <summary>Starting values, chosen on paper; in one place so that the test harness can try others in a running game. The flame has its own in Plume.T.</summary>
        internal static readonly Dictionary<string, float> T = new Dictionary<string, float>
        {
            ["metal_day"] = 3.5f, ["metal_night"] = 1.3f, ["ember"] = .06f, ["idle"] = .35f, ["burner"] = -1f            // burner 0..1: shown whatever the engine does, for pictures
        };

        private const float HeatS = .6f, CoolS = 2.5f, OpenPerS = 1.6f;
        private static readonly int Emission = Shader.PropertyToID("_EmissionColor");
        private static readonly AccessTools.FieldRef<Aircraft, Renderer[]> outside = AccessTools.FieldRefAccess<Aircraft, Renderer[]>("exteriorRenderers");
        private static readonly AccessTools.FieldRef<TargetCam, Camera> lens = AccessTools.FieldRefAccess<TargetCam, Camera>("cam");
        private static readonly List<NozzleRig> Live = new List<NozzleRig>();
        private static Aircraft masked;                              // hidden from the camera that draws at this moment
        private static Camera through;

        /// <summary>One kind of nozzle on this nacelle.</summary>
        private sealed class Set
        {
            public GameObject Root; public NozzleData Data; public Transform[] Bones; public Vector3[] At; public Quaternion[] Turn;
            public SkinnedMeshRenderer Skin; public Transform Exit;         // forward = the way the jet goes
            public float Open = -1f, Glow = -1f; public Quaternion Vector;
            public Plume Flame; public bool Asked;
        }

        private readonly Dictionary<(EngineKind, bool), Set> sets = new Dictionary<(EngineKind, bool), Set>();
        private bool housed;                                         // the nacelle wears the housing that belongs to this nozzle
        private Renderer worn;                                       // the renderer of the nozzle that is seen now; null: the Standard one, as at the start
        private Aircraft craft;
        private AircraftDriver driver;
        private EngineState state;
        private UnitPart part;
        private JetNozzle jet;
        private MeshRenderer old;
        private Set now;
        private EngineKind kind;
        private HotAir air;
        private BurnerSounds sounds;
        private MaterialPropertyBlock block;
        private Action step, listen;
        private float open, heat;
        private bool bare;                                           // the pilot of this aircraft looks out from the nose tip and sees nothing of it (ShowAirframe = false)

        // ------------------------------------------------------------------------------------------------ putting it on

        /// <summary>Shows the nozzles of an engine. May be called again and again, in the hangar preview and in flight; the same engine twice does no harm.</summary>
        /// <param name="housing">the nacelles wear the housing of this engine. If not, the Standard nozzle stays and the flame comes out of that one. Only <see cref="Housings.Fit"/> calls this: one never goes without the other</param>
        internal static void Fit(Aircraft aircraft, EngineKind kind, bool housing) => Guard.Run("nozzle_fit", () =>
        {
            AircraftDriver d = aircraft != null ? aircraft.GetComponent<AircraftDriver>() : null;
            if (d == null || d.Engines == null) return;
            foreach (EngineState e in d.Engines)
            {
                NozzleRig rig = Live.Find(r => r != null && r.craft == aircraft && r.state == e);
                if (rig == null)
                {
                    if (kind == EngineKind.Standard) continue;                 // nothing was changed yet
                    JetNozzle j = e.Jet != null ? e.Jet : d.All<JetNozzle>().FirstOrDefault(n => n.name == (e.Right ? "nozzle_R" : "nozzle_L"));
                    UnitPart p = j != null ? j.GetComponentInParent<UnitPart>() : null;
                    if (p == null) { Log.Warn("nozzle_node_missing", "right", e.Right); continue; }
                    // On the part itself: whatever is done to the old node or its pivot, this one stands still in the nacelle.
                    var g = new GameObject("nozzle_rig"); g.transform.SetParent(p.transform, false);
                    g.transform.localPosition = p.transform.InverseTransformPoint(j.transform.position);
                    rig = g.AddComponent<NozzleRig>();
                    rig.craft = aircraft; rig.driver = d; rig.state = e; rig.part = p; rig.jet = j; rig.old = j.GetComponent<MeshRenderer>(); rig.block = new MaterialPropertyBlock();
                    rig.bare = !aircraft.TryGetComponent(out FlightView _);     // the aircraft itself knows it, the setting may have changed since it was made
                }
                rig.Show(kind, housing);
            }
        });

        /// <summary>Both nacelles show the nozzle of an upgrade in its own metal. A nacelle that is gone does not count.</summary>
        internal static bool Fitted(Aircraft aircraft)
        {
            AircraftDriver d = aircraft != null ? aircraft.GetComponent<AircraftDriver>() : null;
            NozzleRig Of(EngineState e) => Live.Find(r => r != null && r.craft == aircraft && r.state == e);
            return d != null && d.Engines.Any(e => Of(e) != null) && d.Engines.All(e => e.Jet == null || Of(e)?.now?.Data != null);
        }

        /// <summary>The nozzle of an engine as it is in the file, right side, or null.</summary>
        internal static NozzleData Shape(EngineKind kind) => Stock.Shape(NameOf(kind))?[0];

        private void Show(EngineKind next, bool housing)
        {
            if (next == kind && housing == housed && (now != null || next == EngineKind.Standard)) return;
            Set last = now; kind = next; housed = housing; now = null;
            if (last != null) { last.Flame?.Off(); last.Root.SetActive(false); }
            if (next != EngineKind.Standard)
            {
                if (!sets.TryGetValue((next, housing), out now)) sets[(next, housing)] = now = Build(next);
                now.Root.SetActive(true); now.Open = -1f; now.Glow = -1f;
            }
            else { air?.Set(false); sounds?.Off(); }
            Renderer was = worn != null ? worn : old, shown = now != null && now.Skin != null ? (Renderer)now.Skin : old;
            if (was != null && shown != null && was != shown)
            {
                // with ShowAirframe = false the game itself switches the outside of the aircraft off for the pilot, by this list
                Renderer[] all = outside(craft); int i = all != null ? Array.IndexOf(all, was) : -1;
                if (i >= 0) all[i] = shown;
                was.enabled = false; shown.enabled = i < 0 || !FlightView.Inside(craft); worn = shown;
            }
            Step();
        }

        private Set Build(EngineKind kind)
        {
            string name = NameOf(kind); NozzleData[] both = housed ? Stock.Shape(name) : null; NozzleData data = both?[state.Right ? 0 : 1];
            var s = new Set { Root = new GameObject("nozzle_" + name), Vector = Quaternion.identity };
            s.Root.layer = old != null ? old.gameObject.layer : gameObject.layer; s.Root.transform.SetParent(transform, false);
            s.Exit = new GameObject("exit").transform;
            Material metal = data != null && old != null ? Stock.Metal(name, old) : null;
            if (metal == null)
            {
                // without its shape the Standard nozzle stays, and the flame comes out of that one
                s.Exit.SetParent(s.Root.transform, false); s.Exit.localPosition = new Vector3(0f, -.17f, .035f); s.Exit.localRotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
                return s;
            }
            s.Data = data; int n = data.Pieces.Length; s.Bones = new Transform[n]; s.At = new Vector3[n]; s.Turn = new Quaternion[n];
            for (int i = 0; i < n; i++)
            {
                s.Bones[i] = new GameObject(data.Pieces[i].Name).transform;
                s.Bones[i].SetParent(data.Pieces[i].Parent < 0 ? s.Root.transform : s.Bones[data.Pieces[i].Parent], false);
            }
            s.Exit.SetParent(s.Bones[data.Swing], false); s.Exit.localRotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
            SkinnedMeshRenderer r = s.Skin = s.Root.AddComponent<SkinnedMeshRenderer>();
            r.sharedMesh = Stock.Mesh(name, state.Right); r.bones = s.Bones; r.rootBone = s.Root.transform; r.sharedMaterial = metal;
            r.quality = SkinQuality.Bone1; r.skinnedMotionVectors = false; r.updateWhenOffscreen = false; r.localBounds = new Bounds(data.Centre, data.Size * 1.05f);      // the box holds every pose
            r.shadowCastingMode = old.shadowCastingMode; r.receiveShadows = old.receiveShadows; r.renderingLayerMask = old.renderingLayerMask; r.lightProbeUsage = old.lightProbeUsage; r.reflectionProbeUsage = old.reflectionProbeUsage;
            Near(r);
            return s;
        }

        /// <summary>Beside the old nozzle in the nearest level of detail: far away both disappear together.</summary>
        private void Near(Renderer r)
        {
            LODGroup group = craft.GetComponentInChildren<LODGroup>(true); LOD[] all = group != null ? group.GetLODs() : null;
            if (all == null || all.Length == 0) return;
            int at = Array.FindIndex(all, l => l.renderers != null && Array.IndexOf(l.renderers, old) >= 0);
            all[Mathf.Max(at, 0)].renderers = all[Mathf.Max(at, 0)].renderers.Where(x => x != null).Append(r).ToArray();
            group.SetLODs(all);
        }

        private static string NameOf(EngineKind kind) => kind == EngineKind.Economizer ? "eco" : "ab";

        private void Awake()
        {
            if (Live.Count == 0) { RenderPipelineManager.beginCameraRendering += Begin; RenderPipelineManager.endCameraRendering += End; }
            Live.Add(this); step = Step; listen = Listen;
        }

        private void OnDestroy()
        {
            if (Live.Remove(this) && Live.Count == 0) { RenderPipelineManager.beginCameraRendering -= Begin; RenderPipelineManager.endCameraRendering -= End; masked = null; through = null; }
            foreach (Set s in sets.Values) s.Flame?.Off();
        }

        // ------------------------------------------------------------------------------------------------ every frame

        private void LateUpdate()
        {
            if (kind == EngineKind.Standard) return;
            Guard.Run("nozzle_rig", step);
            Guard.Run("burner_sounds", listen);
        }

        /// <summary>The nacelle is off, the engine is lost, or the aircraft is: no fire any more.</summary>
        private bool Gone => craft == null || craft.disabled || part == null || part.IsDetached() || state.Dead;

        private void Step()
        {
            if (now == null) return;
            bool gone = Gone; float dt = Time.deltaTime, burner = gone ? 0f : Mathf.Clamp01(T["burner"] >= 0f ? T["burner"] : state.Burner), spool = gone ? 0f : Mathf.Clamp01(Mathf.Max(state.Spool, burner)), dry = gone ? 0f : Mathf.Clamp01(state.Dry);
            // wide for the burner, half open while the engine idles, shut at full dry thrust and while it stands
            float want = Mathf.Max(burner, T["idle"] * (1f - dry) * Mathf.InverseLerp(.15f, .4f, spool));
            open = driver != null && driver.IsDisplayCopy ? want : Mathf.MoveTowards(open, want, dt * OpenPerS);
            float goal = Mathf.Max(burner, T["ember"] * dry);
            heat = Mathf.Lerp(heat, goal, 1f - Mathf.Exp(-dt / (goal > heat ? HeatS : CoolS)));
            if (now.Data != null)
            {
                if (old != null && old.enabled) old.enabled = false;
                Move(gone ? now.Vector : Vector());
                Shine();
            }
            if (burner > .005f && !now.Asked) { now.Asked = true; now.Flame = Plume.Make(NameOf(kind), now.Data != null ? NozzleSize.Exit(kind) : NozzleSize.Standard, now.Exit, craft, driver); }
            now.Flame?.Step(burner, spool, now.Data != null ? Mathf.Lerp(now.Data.RadiusDry, now.Data.RadiusLit, open) / now.Data.RadiusLit : Mathf.Lerp(.78f, 1f, open), !(bare && FlightView.Inside(craft)));
            if (air == null && burner > .005f) air = new HotAir(jet);
            air?.Feel(burner, now.Flame != null ? now.Flame.Grown : 1f);
        }

        /// <summary>How far the turbofan has turned its pivot, seen from the nacelle. Taken from the pivot itself, so that metal, flame and thrust can never point three ways.</summary>
        private Quaternion Vector()
        {
            Transform pivot = state.Swivel;
            if (pivot == null || pivot.parent == null) return Quaternion.identity;
            return NozzleData.AtMost(NozzleData.Carry(Quaternion.Inverse(transform.rotation) * pivot.parent.rotation, pivot.localRotation), now.Data.Pieces[now.Data.Swing].Lit);
        }

        private void Move(Quaternion vector)
        {
            Set s = now;
            if (Mathf.Abs(open - s.Open) < .001f && Mathf.Abs(Quaternion.Dot(vector, s.Vector)) > .99999994f) return;
            s.Open = open; s.Vector = vector;
            s.Data.Pose(open, vector, s.At, s.Turn);
            for (int i = 0; i < s.Bones.Length; i++) if (s.Bones[i] != null) s.Bones[i].SetLocalPositionAndRotation(s.At[i], s.Turn[i]);
            s.Exit.localPosition = s.Data.Exit(open);
        }

        /// <summary>First dark red, then orange, then the colours of the picture.</summary>
        private void Shine()
        {
            float power = Mathf.Lerp(T["metal_day"], T["metal_night"], LampBars.Night()) * heat * Mathf.Sqrt(heat);
            if (now.Glow >= 0f && Mathf.Abs(power - now.Glow) < .004f + .01f * now.Glow && (power > .004f || now.Glow <= .004f)) return;
            now.Glow = power;
            block.SetColor(Emission, new Color(power, power * Mathf.Lerp(.35f, 1f, heat), power * Mathf.Lerp(.12f, 1f, heat), 1f));
            now.Skin.SetPropertyBlock(block);
        }

        private void Listen()
        {
            if (sounds == null)
            {
                if (driver == null || driver.IsDisplayCopy || Gone) return;
                sounds = BurnerSounds.Make(craft, driver, state, part, jet, gameObject);
            }
            sounds.Step(Gone ? 0f : Mathf.Clamp01(state.Burner), kind);
        }

        // The target camera in the nose does not see the airframe while the pilot sits inside. FlightView took its list when the aircraft was made, before there were any nozzles of ours, so these are switched off here for the same camera.
        private static void Begin(ScriptableRenderContext context, Camera camera)
        {
            try
            {
                if (CameraStateManager.cameraMode != CameraMode.cockpit) return;
                CameraStateManager view = SceneSingleton<CameraStateManager>.i; var a = view != null ? view.followingUnit as Aircraft : null;
                if (a == null || a.targetCam == null || !ReferenceEquals(lens(a.targetCam), camera)) return;
                masked = a; through = camera; Hide(a, true);
            }
            catch (Exception e) { Guard.Caught("nozzle_mask", e); }
        }

        private static void End(ScriptableRenderContext context, Camera camera)
        {
            if (through is null || !ReferenceEquals(camera, through)) return;
            Aircraft a = masked; masked = null; through = null;
            try { Hide(a, false); } catch (Exception e) { Guard.Caught("nozzle_mask", e); }
        }

        /// <summary>Metal and fire of one aircraft, for as long as one camera draws. Twice does no harm.</summary>
        internal static void Hide(Aircraft aircraft, bool hidden)
        {
            foreach (NozzleRig r in Live)
            {
                if (r == null || !ReferenceEquals(r.craft, aircraft) || r.now == null) continue;
                if (r.now.Skin != null) r.now.Skin.forceRenderingOff = hidden;
                r.now.Flame?.Hide(hidden);
            }
        }

        /// <summary>For the test harness.</summary>
        internal static string Describe(Aircraft aircraft) => string.Join("\n", Live.Where(r => r != null && r.craft == aircraft).Select(r => FormattableString.Invariant(
            $"nozzle right={r.state.Right} kind={r.kind} shape={r.now?.Data != null} pieces={r.now?.Bones?.Length ?? 0} shown={r.now?.Skin != null && r.now.Skin.enabled} seen={r.now?.Skin != null && r.now.Skin.isVisible} old={r.old != null && r.old.enabled} open={r.open:0.00} heat={r.heat:0.00} swivel={(r.state.Swivel != null ? r.state.Swivel.localEulerAngles : Vector3.zero)} turned={(r.now != null ? Quaternion.Angle(Quaternion.identity, r.now.Vector) : 0f):0.0} kept={r.sets.Count} {r.now?.Flame?.Describe() ?? "flame=none"} {r.sounds?.Describe() ?? "sound=none"}")).DefaultIfEmpty("no nozzle of ours"));

        /// <summary>Called when the mod is ready: reading the files takes some tenths of a second, which nobody notices in the main menu. Whoever comes first later does it otherwise.</summary>
        internal static void Preload()
        {
            float start = Time.realtimeSinceStartup; int shapes = 0, pictures = 0, flames = 0, small = int.MaxValue;
            foreach (string name in new[] { "ab", "eco" })
            {
                if (Stock.Shape(name) != null)
                {
                    shapes++; Stock.Mesh(name, true); Stock.Mesh(name, false); Fits(name, Stock.Shape(name)[0]);
                    foreach (Texture2D t in Stock.Pictures(name)) if (t != null) { pictures++; small = Mathf.Min(small, t.mipmapCount); }
                }
                if (Plume.Preload(name)) flames++;
            }
            Log.Event("engine_pictures", "nozzles", shapes, "pictures", pictures, "mips", pictures > 0 ? small : 0, "flames", flames, "sounds", BurnerSounds.Preload(), "seconds", Time.realtimeSinceStartup - start);
        }

        /// <summary>The metal and the numbers of NozzleSize are changed by different hands. A flame wider than its nozzle, or a thrust that turns about another point than the ball, must not go unnoticed.</summary>
        private static void Fits(string name, NozzleData d)
        {
            bool eco = name == "eco"; float exit = NozzleSize.Exit(eco ? EngineKind.Economizer : EngineKind.Afterburner); Vector3 ball = Vector3.zero;
            for (int i = d.Swing; i >= 0; i = d.Pieces[i].Parent) ball = d.Pieces[i].At + d.Pieces[i].Turn * ball;
            float off = eco ? (ball - NozzleSize.Ball).magnitude : 0f;
            if (Mathf.Abs(d.RadiusLit - exit) > .005f || off > .02f) Log.Warn("nozzle_size_" + name, "says", exit, "model", d.RadiusLit, "ball_off_m", off);
        }

        // ------------------------------------------------------------------------------------------------ what exists once per game

        private static class Stock
        {
            private static Dictionary<string, NozzleData[]> shapes;
            private static readonly Dictionary<string, Mesh> Meshes = new Dictionary<string, Mesh>();
            private static readonly Dictionary<string, Texture2D[]> Images = new Dictionary<string, Texture2D[]>();
            private static readonly Dictionary<string, Material> Metals = new Dictionary<string, Material>();
            private static Texture2D nothing;

            public static NozzleData[] Shape(string name)
            {
                if (shapes == null) shapes = Embedded.Read("nozzles.bin", NozzleData.Read) ?? new Dictionary<string, NozzleData[]>();
                if (shapes.TryGetValue(name, out NozzleData[] d)) return d;
                Log.Warn("nozzle_missing_" + name, "file", "nozzles.bin");
                return null;
            }

            public static Mesh Mesh(string name, bool right)
            {
                string key = name + (right ? "_R" : "_L");
                if (Meshes.TryGetValue(key, out Mesh m) && m != null) return m;
                NozzleData d = Shape(name)[right ? 0 : 1];
                m = new Mesh { name = "qs46_nozzle_" + key, hideFlags = HideFlags.HideAndDontSave };
                m.SetVertices(d.Places); m.SetNormals(d.Normals); m.SetTangents(d.Tangents); m.SetUVs(0, d.Uv); m.SetTriangles(d.Triangles, 0, false);
                var w = new BoneWeight[d.Owner.Length]; for (int i = 0; i < w.Length; i++) w[i] = new BoneWeight { boneIndex0 = d.Owner[i], weight0 = 1f };
                m.boneWeights = w; m.bindposes = Enumerable.Repeat(Matrix4x4.identity, d.Pieces.Length).ToArray();        // the vertices are already written in the frames of their pieces
                m.bounds = new Bounds(d.Centre, d.Size);
                return Meshes[key] = m;
            }

            /// <summary>Colour, normals, metal and smoothness, shade, glow.</summary>
            public static Texture2D[] Pictures(string name)
            {
                if (!Images.TryGetValue(name, out Texture2D[] t)) Images[name] = t = new[] { Picture(name + "_b", false, true), Picture(name + "_n", true, false), Picture(name + "_m", true, true), Picture(name + "_ao", true, true), Picture(name + "_e", false, true) };
                return t;
            }

            /// <summary>The normals stay unpacked: blocks of 4 x 4 pixels show as steps in the reflections of polished metal.</summary>
            private static Texture2D Picture(string name, bool linear, bool pack) => Embedded.Read(name + ".png", file =>
            {
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = "qs46_nozzle_" + name, hideFlags = HideFlags.HideAndDontSave };
                if (!ImageConversion.LoadImage(t, file, false)) { Destroy(t); throw new InvalidOperationException("not a picture"); }
                t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Trilinear; t.anisoLevel = 4;
                if (pack && t.width % 4 == 0 && t.height % 4 == 0) t.Compress(true);
                t.Apply(false, true);
                return t;
            });

            /// <summary>
            /// The hot metal of the Standard nozzle with other pictures. The game was built with only one set of shader keywords that has normal, metal and shade maps together with a glow; it also asks for detail
            /// and height maps, which are made to do nothing here.
            /// </summary>
            public static Material Metal(string name, Renderer old)
            {
                if (Metals.TryGetValue(name, out Material m) && m != null) return m;
                Material like = old.sharedMaterials.FirstOrDefault(x => x != null && x.name.Contains("hot")) ?? old.sharedMaterial; Texture2D[] t = Pictures(name);
                if (like == null || t[0] == null) return null;
                m = new Material(like) { name = "qs46_nozzle_" + name, hideFlags = HideFlags.HideAndDontSave };
                m.SetTexture("_BaseMap", t[0]); m.SetTextureScale("_BaseMap", Vector2.one); m.SetTextureOffset("_BaseMap", Vector2.zero); m.SetColor("_BaseColor", Color.white);
                m.SetTexture("_BumpMap", t[1]); m.SetFloat("_BumpScale", 1f); m.SetTexture("_MetallicGlossMap", t[2]); m.SetFloat("_Smoothness", 1f); m.SetTexture("_OcclusionMap", t[3]); m.SetFloat("_OcclusionStrength", 1f);
                bool glows = t[4] != null, all = t[1] != null && t[2] != null && t[3] != null;
                if (glows && all)
                {
                    if (nothing == null) { nothing = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = "qs46_nothing", hideFlags = HideFlags.HideAndDontSave }; nothing.SetPixels32(new Color32[16]); nothing.Apply(false, true); }
                    m.SetTexture("_DetailMask", nothing); m.SetFloat("_Parallax", 0f); m.SetTexture("_EmissionMap", t[4]);
                    m.shaderKeywords = new[] { "_DETAIL_MULX2", "_EMISSION", "_METALLICSPECGLOSSMAP", "_NORMALMAP", "_OCCLUSIONMAP", "_PARALLAXMAP" };
                }
                else Log.Warn("nozzle_metal_plain_" + name, "glow", glows, "maps", all);
                m.SetColor(Emission, Color.black); m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                return Metals[name] = m;
            }
        }
    }
}
