using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>Only the test harness calls these (scenario step mod_call). Nothing here runs in a normal game.</summary>
    internal sealed class TestHooks : MonoBehaviour
    {
        private static TestHooks one;
        private float next, until;
        private int row;
        private readonly Dictionary<uint, float> flying = new Dictionary<uint, float>();      // interceptors in their first seconds: distance to the target

        /// <summary>{"seconds":40}: writes the way of every missile that flies to a target into the log, four times a second</summary>
        internal static string Track(float seconds)
        {
            if (one == null) { var g = new GameObject("QS46 test hooks"); DontDestroyOnLoad(g); one = g.AddComponent<TestHooks>(); }
            one.until = Time.time + seconds; one.next = 0f;
            return "tracking for " + seconds + " s";
        }

        /// <summary>{"off":"regex"}: particle systems and lights with this name within 40 m are not drawn; {"on":"regex"} draws them again. Tells which there are, how many particles they have and where, seen from the aircraft.</summary>
        internal static string Fx(Aircraft a, string off, string on)
        {
            var told = new List<string>(); var one = new ParticleSystem.Particle[1];
            bool Hit(string regex, string name) => regex != null && System.Text.RegularExpressions.Regex.IsMatch(name, regex);
            string At(Vector3 p) => a.transform.InverseTransformPoint(p).ToString("0.0");
            foreach (ParticleSystem p in FindObjectsByType<ParticleSystem>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if ((p.transform.position - a.transform.position).sqrMagnitude > 1600f) continue;
                var r = p.GetComponent<ParticleSystemRenderer>();
                if (Hit(off, p.name)) r.enabled = false;
                if (Hit(on, p.name)) r.enabled = true;
                if (p.particleCount > 0 && p.GetParticles(one) > 0) told.Add($"{p.transform.parent?.name}/{p.name} n={p.particleCount} at={At(p.transform.position)} drawn={r.enabled}");
            }
            foreach (Light l in FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (l.type != LightType.Directional && (l.transform.position - a.transform.position).sqrMagnitude > 1600f) continue;
                if (Hit(off, l.name)) l.enabled = false;
                if (Hit(on, l.name)) l.enabled = true;
                told.Add($"light {l.name} {l.type} i={l.intensity:0.##} r={l.range:0.#} at={At(l.transform.position)} lit={l.isActiveAndEnabled}");
            }
            return string.Join(" | ", told);
        }

        /// <summary>
        /// {"cast":"regex"}: these renderers near the aircraft cast no shadow · {"receive":"regex"}: their materials take none · {"size":4096}: size of the game's shadow map · "on":true turns the first two back.
        /// Tells where the sun is, as seen from the aircraft, and how the game draws shadows.
        /// </summary>
        internal static string Shade(Aircraft a, string cast, string receive, bool on, int size)
        {
            var done = new List<string>();
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if ((r.transform.position - a.transform.position).sqrMagnitude > 400f) continue;
                if (cast != null && System.Text.RegularExpressions.Regex.IsMatch(r.name, cast)) { r.shadowCastingMode = on ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off; done.Add(r.name); }
                if (receive != null && System.Text.RegularExpressions.Regex.IsMatch(r.name, receive))
                {
                    foreach (Material m in r.materials) { m.SetFloat("_ReceiveShadows", on ? 1f : 0f); if (on) m.DisableKeyword("_RECEIVE_SHADOWS_OFF"); else m.EnableKeyword("_RECEIVE_SHADOWS_OFF"); }
                    done.Add(r.name);
                }
            }
            object pipe = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            HarmonyLib.Traverse x = HarmonyLib.Traverse.Create(pipe);
            if (size > 0) x.Field("m_MainLightShadowmapResolution").SetValue(System.Enum.ToObject(x.Field("m_MainLightShadowmapResolution").GetValueType(), size));
            Light sun = RenderSettings.sun;
            Vector3 s = sun != null ? a.transform.InverseTransformDirection(-sun.transform.forward) : Vector3.zero;
            return $"sun x={s.x:0.00} y={s.y:0.00} z={s.z:0.00} map={x.Field("m_MainLightShadowmapResolution").GetValue()} distance={x.Property("shadowDistance").GetValue()} cascades={x.Property("shadowCascadeCount").GetValue()} soft={x.Property("supportsSoftShadows").GetValue()} "
                 + $"bias={x.Property("shadowDepthBias").GetValue()}/{x.Property("shadowNormalBias").GetValue()} level={QualitySettings.names[QualitySettings.GetQualityLevel()]} changed {done.Count}: {string.Join(" ", done.Distinct().Take(40))}";
        }

        /// <summary>Why a pallet fills an aircraft or not: every condition of Unit.SearchForRearm and Rearmer.ProcessRearmRequest, for each aircraft of a player, as this machine sees it.</summary>
        internal static string Rearm() => string.Join(" || ", UnitRegistry.allUnits.OfType<Aircraft>().Where(a => a.Player != null).Select(a =>
        {
            RearmMissionController control = a.NetworkHQ != null ? a.NetworkHQ.RearmMissionController : null;
            string stations = string.Join(" ", a.weaponStations.Select(s => System.FormattableString.Invariant($"{s.WeaponInfo.weaponName}:{s.GetAmmoTotal()}/{s.FullAmmo}:{s.WeaponInfo.massPerRound:0.##}kg:{s.WeaponInfo.costPerRound:0.###}m:rearmable={s.Weapons.Count(w => w.Rearmable)}/{s.Weapons.Count}")));
            string boxes = control == null ? "none" : string.Join(" ", control.Rearmers.Where(r => r != null && FastMath.InRange(r.GetPosition(), a.GlobalPosition(), 400f)).Select(r => System.FormattableString.Invariant($"{r.attachedUnit.unitName}:{r.Capacity:0}/{r.GetMaxCapacity():0}kg:{FastMath.Distance(r.GetPosition(), a.GlobalPosition()):0.0}m of {r.Range:0}:disabled={r.attachedUnit.disabled}")));
            Rearmer best = null;
            bool found = control != null && control.TryGetRearmer(a, out best);
            return System.FormattableString.Invariant($"{a.definition.jsonKey} server={a.IsServer} asked={a.HasRequestedRearm} hq={a.NetworkHQ != null} speed={a.speed:0.00} radar={a.radarAlt:0.00} funds={a.Player.Allocation:0} found={found} [{stations}] rearmers={control?.Rearmers.Count ?? -1} near=[{boxes}]");
        }));

        /// <summary>What every C-75 carries, its power, and whether radar and laser get enough of it (1 = all they ask for).</summary>
        internal static string Power() => string.Join(" || ", UnitRegistry.allUnits.OfType<Aircraft>().Where(a => a.definition.jsonKey == "CargoJet1").Select(a =>
        {
            PowerSupply p = a.GetPowerSupply();
            string Ratio(Component c) => HarmonyLib.Traverse.Create(c).Field("powerRatio").GetValue<float>().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string radars = string.Join(" ", FindObjectsByType<Radar>(FindObjectsSortMode.None).Where(r => ReferenceEquals(HarmonyLib.Traverse.Create(r).Field("attachedUnit").GetValue(), a)).Select(r => $"{r.name}:on={r.activated}:ratio={Ratio(r)}")), lasers = string.Join(" ", FindObjectsByType<Laser>(FindObjectsSortMode.None).Where(l => (l.transform.position - a.transform.position).sqrMagnitude < 2500f).Select(l => $"{l.name}:ratio={Ratio(l)}"));
            return System.FormattableString.Invariant($"load={string.Join(",", a.loadout.mounts.Select(m => m.WeaponMount == null ? "-" : m.WeaponMount.jsonKey))} mass={a.GetMass():0} charge_kj={p.GetChargeKJ():0} full={p.GetCharge():0.00} radar=[{radars}] laser=[{lasers}] knows={(a.NetworkHQ != null ? a.NetworkHQ.trackingDatabase.Count : -1)}");
        }));

        /// <summary>
        /// Both engines as this machine sees them, first those of the player's own aircraft, else of the first one flying. {"display":true}: the one in the hangar menu; {"unit":id}: a certain aircraft, also that of another player.
        /// "engine set" with {"kind":"standard|afterburner|economizer"} changes them on this machine first, until the game puts the loadout on again.
        /// The names in NozzleRig.T and Plume.T set strengths of the picture, e.g. {"burner":1}: a flame whatever the engine does, -1 = off again.
        /// </summary>
        internal static string Engine(string argsJson, bool set)
        {
            Newtonsoft.Json.Linq.JObject a = string.IsNullOrEmpty(argsJson) ? new Newtonsoft.Json.Linq.JObject() : Newtonsoft.Json.Linq.JObject.Parse(argsJson);
            bool display = (bool?)a["display"] ?? false; uint unit = (uint?)a["unit"] ?? 0;
            IEnumerable<AircraftDriver> all = AircraftDriver.Live.Where(x => x != null && x.Aircraft != null && x.IsDisplayCopy == display && (unit == 0 || x.Aircraft.persistentID.Id == unit));
            AircraftDriver d = all.FirstOrDefault(x => x.IsLocalPlayer) ?? all.LastOrDefault();
            if (d == null) return "no aircraft";
            if (set)
            {
                if (!System.Enum.TryParse((string)a["kind"], true, out EngineKind kind)) return "unknown engine '" + a["kind"] + "'";
                d.SetEngine(kind);
            }
            foreach (var p in a) { if (NozzleRig.T.ContainsKey(p.Key)) NozzleRig.T[p.Key] = (float)p.Value; else if (Plume.T.ContainsKey(p.Key)) Plume.T[p.Key] = (float)p.Value; }
            string shown = NozzleRig.Describe(d.Aircraft) + "\n" + Housings.Describe(d);
            Conversion c = Conversion.Of(d.Aircraft);
            string One(int i)
            {
                EngineState s = d.Engines[i];
                JetUnit j = c != null ? c.Jets[i] : null;
                return System.FormattableString.Invariant($"{(s.Right ? "R" : "L")}[kind={s.Kind} burner={s.Burner:0.00} dry={s.Dry:0.00} spool={s.Spool:0.00} dead={s.Dead} vector={s.Vectored.x:0.0}/{s.Vectored.y:0.0} swivel={(s.Swivel != null ? s.Swivel.localEulerAngles.ToString("0.0") : "none")} nozzle={(s.Nozzle != null ? s.Nozzle.name : "none")} lever={(j != null ? j.Lever : 0f):0.00} kN={(j != null ? j.Thrust / 1000f : 0f):0.0} kg_s={(j != null ? j.FuelFlow : 0f):0.00}]");
            }
            var heat = (List<IRSource>)HarmonyLib.AccessTools.Field(typeof(Unit), "IRSources").GetValue(d.Aircraft);
            if (c == null) return $"ok kind={d.Engine} display={d.IsDisplayCopy} {One(0)} {One(1)}\n{shown}";
            return System.FormattableString.Invariant($"ok kind={d.Engine} ready={c.BurnerReady} stage={c.Seq.Stage} v={d.Aircraft.speed:0.0} kmh={d.Aircraft.speed * 3.6f:0} h={d.Aircraft.GlobalPosition().y:0} kg_s={c.Jets.Sum(j => j.FuelFlow):0.00} fuel={d.Aircraft.GetFuelQuantity():0} heat={heat.Sum(x => x.intensity):0.0} g={d.Aircraft.gForce:0.0} unit={d.Aircraft.persistentID.Id} {c.Law.Said} {One(0)} {One(1)}\n{shown}");
        }

        /// <summary>
        /// {"flat":true}: the old flat HUD, {"flat":false}: the 3D one (F8 in the game), {}: no change. {"gauges":false}: as if the player had switched the gauges off in the settings, true = on again; in memory only, not saved.
        /// Tells what both throttle gauges say, whether the borrowed burner line of the flat one is shown, and which picture both tilt gauges show.
        /// </summary>
        internal static string Hud(bool? flat, bool? gauges)
        {
            if (gauges != null) { PlayerSettings.gauges = gauges.Value; if (SceneSingleton<HUDAppManager>.i != null) SceneSingleton<HUDAppManager>.i.RefreshSettings(); }
            var manager = SceneSingleton<NuclearOption.PhysicalHUD.HUDModeManager>.i;
            if (flat != null) manager.SetMode(flat.Value ? NuclearOption.PhysicalHUD.HUDMode.LegacyCanvas : NuclearOption.PhysicalHUD.HUDMode.Physical3D);
            var told = new List<string> { "mode=" + manager.CurrentMode, "gauges=" + PlayerSettings.gauges, "burner_line=" + BurnerMarks.LineShown };
            string Says(Component g) => string.Join("/", g.GetComponentsInChildren<TMPro.TMP_Text>(true).Select(t => t.text));
            foreach (var g in FindObjectsByType<ThrottleGauge>(FindObjectsInactive.Include, FindObjectsSortMode.None)) told.Add($"throttle_flat={Says(g)}");
            foreach (var g in FindObjectsByType<NuclearOption.PhysicalHUD.PhysicalThrottleGauge>(FindObjectsInactive.Include, FindObjectsSortMode.None)) told.Add($"throttle_3d={Says(g)}");
            foreach (var g in FindObjectsByType<WingAngleGauge>(FindObjectsInactive.Include, FindObjectsSortMode.None)) told.Add($"icon_flat={Game.TiltIcon(g).GetComponent<UnityEngine.UI.Image>().mainTexture.name}");
            foreach (var g in FindObjectsByType<NuclearOption.PhysicalHUD.PhysicalWingAngleGauge>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var block = new MaterialPropertyBlock();
                Game.TiltIcon3D(g).GetComponentInChildren<MeshRenderer>(true).GetPropertyBlock(block);
                Texture t = block.GetTexture("_BaseMap");
                told.Add($"icon_3d={(t != null ? t.name : "borrowed")}");
            }
            return string.Join(" ", told);
        }

        /// <summary>Pictures of the lamps need the night as it is; the game puts its night vision on by itself.</summary>
        internal static void NightVisionOff()
        {
            PlayerSettings.cameraAutoNVG = false;                 // in memory only, the setting is not saved
            if (NightVision.i != null) HarmonyLib.AccessTools.Method(typeof(NightVision), "SetActive").Invoke(NightVision.i, new object[] { false });
        }

        private void Update()
        {
            if (Time.time > until || Time.time < next) return;
            next = Time.time + 0.25f; row++;
            foreach (Missile m in FindObjectsByType<Missile>(FindObjectsSortMode.InstanceID))
            {
                Unit t = null; UnitRegistry.TryGetUnit(m.targetID, out t);
                Vector3 to = t != null ? t.transform.position - m.transform.position : Vector3.zero;
                if (m.GetWeaponInfo() != null && m.GetWeaponInfo().weaponName == SlowLaunch.Round && m.timeSinceSpawn < 3f)
                {
                    if (m.disabled && flying.TryGetValue(m.persistentID.Id, out float d) && (d == 0f || d > 200f)) Log.Error("round_lost_early", "id", m.persistentID.Id, "age", m.timeSinceSpawn, "d", d);
                    if (m.disabled) flying.Remove(m.persistentID.Id); else flying[m.persistentID.Id] = to.magnitude;
                }
                Log.Event("track", "id", m.persistentID.Id, "age", m.timeSinceSpawn, "v", m.speed, "h", m.transform.position.y, "d", to.magnitude, "off", t != null ? Vector3.Angle(m.transform.forward, to) : -1f, "aoa", m.speed > 1f ? Vector3.Angle(m.transform.forward, m.rb.linearVelocity) : 0f, "off_v", t != null ? Vector3.Angle(m.rb.linearVelocity, to) : -1f, "ir", t != null && t.HasIRSignature(), "engine", m.EngineOn(), "tangible", m.IsTangible());
            }
        }

        /// <summary>{"mode":n}: 0 describe; 1 keyword on; 2 the game's helicopter smear with our picture; 3 the game's propeller disc as it is; 4 our material, strong red; 5 like 0 with thickness 1</summary>
        internal static string Disc(Conversion c, int mode)
        {
            var said = new List<string>();
            foreach (ConstantSpeedProp p in c.Rotors.Select(x => x.Prop))        // in flight the parts are not children of the aircraft
            {
                MeshFilter f = Game.PropDiscMesh(p); var r = f.GetComponent<MeshRenderer>(); Material m = r.material;
                Texture pic = m.GetTexture("_BaseMap");
                if (mode == 1) m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                if (mode == 2 || mode == 3)
                {
                    string want = mode == 2 ? "attackHelo1_rotor_blur" : "CAS1_propdisc1";
                    Material stock = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(x => x.name == want);
                    if (stock == null) { said.Add("no " + want); continue; }
                    m = new Material(stock); if (mode == 2) { m.SetTexture("_BaseMap", pic); m.DisableKeyword("_METALLICSPECGLOSSMAP"); m.SetFloat("_Smoothness", 0.2f); m.SetFloat("_Cull", 0f); }
                    r.material = m;
                }
                if (mode == 4) { m.SetColor("_BaseColor", Color.red); m.SetTexture("_BaseMap", null); }
                Mesh s = f.sharedMesh;
                said.Add($"{f.name}: {m.name} shader={m.shader.name} on={string.Join("+", m.shaderKeywords)} enabled={string.Join("+", m.enabledKeywords.Select(k => k.name))} queue={m.renderQueue} zw={m.GetFloat("_ZWrite")} src={m.GetFloat("_SrcBlend")} dst={m.GetFloat("_DstBlend")} cull={m.GetFloat("_Cull")} base={m.GetColor("_BaseColor")} pic={(pic != null ? pic.name : "none")} depth={m.GetShaderPassEnabled("DepthOnly")} dn={m.GetShaderPassEnabled("DepthNormals")} mv={m.GetShaderPassEnabled("MOTIONVECTORS")} drawn={r.enabled} layer={r.gameObject.layer} scale={f.transform.localScale} mesh={(s != null ? s.name + " " + s.vertexCount + " uv " + s.uv.Length + " n " + s.normals.Length + " " + s.bounds.size : "none")}");
            }
            return string.Join(" | ", said);
        }
    }
}
