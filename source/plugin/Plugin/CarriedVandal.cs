using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using QS46Vandal.Runtime;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// A folded QS-46 in the hold of the C-75, one round of the hold's weapon set. The trigger opens the ramp; when it is all the way down the aircraft slides out on its pallet, and three seconds later the server
    /// puts the real one in its place, folded, in the air. From there Launch.cs flies it.
    ///
    /// Who does what: the game calls Fire once on every machine (the pilot's at once, the others by its own CmdLaunchMissile and RpcLaunchMissile), and every machine opens its ramp and plays its own slide. Only the
    /// server decides: it spawns the aircraft, or gives up when the ramp does not open and puts the round back everywhere with the game's own RpcSetStationAmmoLevel. The rules when it may go are asked where
    /// the C-75 is flown.
    ///
    /// What lies in the hold is a picture: the meshes of our own prefab in the pose of CarrySettings.pose, without colliders. The game's MountedUnit cannot be used: it would show the aircraft spread and with its gear
    /// down, and its slide is a straight line through floor and ramp.
    /// </summary>
    internal sealed class CarriedVandal : Weapon
    {
        internal enum Stage { Aboard, Opening, Sliding, Gone, Lost }

        // The way out, measured against the meshes of both aircraft (v14/study/cradle.md). Metres in the frame of the hardpoint, which looks forward like the C-75; way = how far the aircraft has slid.
        private static readonly Vector3 Hinge = new Vector3(0f, -.0197f, -10.3572f);        // of the ramp, at floor height
        private const float Above = 1.68f, NoseUp = 2f;                                     // the aircraft's root over the floor, and how it stands on the pallet
        private const float ToHinge = 4.242f, TiltFrom = -.8f, TiltLength = 2.6f;           // the root's way to the hinge; the tilt onto the ramp begins before it and is spread over so much
        private const float Slope = 8.86f;                                                  // degrees of the open ramp
        private const float Clear = 20.9f, End = 25.1f;                                     // the nose has left the ramp and comes down to level; the real aircraft takes over
        private const float Accel = 6f;                                                     // m/s2
        private static readonly float SlideTime = Mathf.Sqrt(2f * End / Accel);

        // when it may go
        private const float Lowest = 200f, Fastest = 200f, MostBank = 30f, NoseDown = -5f, NoseHigh = 8f;
        private const float RampS = 6f, LeastSlope = 5f;                                    // s for the ramp to come down, it needs 2.8; its measured slope sags and bounces, so well below the nominal one

        private const float Gap = 1.5f, Late = 5f;                                          // s: a client shows the picture so long after its own slide, and so long it still looks for the real one
        private const float Reach = 40f, Lag = .25f;                                        // m; s: how near that has to appear. The C-75 flown here has flown on while the message was on its way
        private const float Apart = 60f, Again = .25f;                                      // m; s between two rounds of pairing, because a collider that is made anew forgets it

        /// <summary>Private members of the game. One that a game update renames throws on the first use, with its name.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<WeaponStation, int> Index = AccessTools.FieldRefAccess<WeaponStation, int>(Game.Need(typeof(WeaponStation), "weaponIndex"));
            public static readonly AccessTools.FieldRef<CargoRamp, float> RampAngle = AccessTools.FieldRefAccess<CargoRamp, float>(Game.Need(typeof(CargoRamp), "currentAngle"));
            public static readonly AccessTools.FieldRef<BayDoor, float> OpenAngle = AccessTools.FieldRefAccess<BayDoor, float>(Game.Need(typeof(BayDoor), "hingeAngle"));
            public static readonly AccessTools.FieldRef<CargoRamp, Transform> RampSurface = AccessTools.FieldRefAccess<CargoRamp, Transform>(Game.Need(typeof(CargoRamp), "rampSurfaceNormal"));
            public static readonly AccessTools.FieldRef<CargoRamp, AeroPart> RampBody = AccessTools.FieldRefAccess<CargoRamp, AeroPart>(Game.Need(typeof(CargoRamp), "attachedPart"));
        }

        private CarrySettings settings;
        private Aircraft craft;                     // the C-75
        private Stage stage;
        private float since;                        // Time.time of the stage's beginning
        private Transform rig, cradle;              // the picture, its origin is the aircraft's root; the pallet under it
        private Material skin;
        private int livery;
        private bool aboard;                        // its mass weighs on the C-75
        private float weight;                       // kg that really arrived there
        private Aircraft launched;                  // while it is still close to the C-75
        private float pairAt;
        private int askedFrame = -10;
        private string saidWhy;
        private float saidAt = -100f;

        // ------------------------------------------------------------------------------------------------ set-up

        /// <summary>From Plugin.OnBundleReady: onto the prefabs, before the first C-75 exists.</summary>
        internal static void Install()
        {
            int packages = 0;
            foreach (WeaponMount m in ModAssets.Mounts)
            {
                if (m.prefab == null || !m.prefab.TryGetComponent(out CarrySettings _)) continue;
                if (!m.prefab.TryGetComponent(out CarriedVandal v)) v = m.prefab.AddComponent<CarriedVandal>();
                v.info = m.info;                    // the game asks for it before it tells us our mount
                packages++;
            }
            Log.Event("carry_ready", "packages", packages);
        }

        private static readonly Dictionary<Aircraft, Aircraft> carriers = new Dictionary<Aircraft, Aircraft>();
        private static Aircraft dropping;

        /// <summary>The C-75 that dropped this aircraft, or null. Already known while the server spawns it.</summary>
        internal static Aircraft CarrierOf(Aircraft launched)
        {
            if (launched == null) return null;
            Aircraft c = carriers.TryGetValue(launched, out Aircraft known) ? known : dropping;
            return c != null ? c : null;
        }

        private static AircraftDefinition Definition => ModAssets.Aircraft.FirstOrDefault(a => a.jsonKey == ModInfo.Id);

        private void Awake()
        {
            enabled = false;                        // runs only while something moves
            ammo = 1;
        }

        /// <summary>Every machine, also the hangar's preview.</summary>
        public override void AttachToHardpoint(Aircraft aircraft, Hardpoint hardpoint, WeaponMount weaponMount)
        {
            base.AttachToHardpoint(aircraft, hardpoint, weaponMount);
            Guard.Run("carry_attach", () =>
            {
                craft = aircraft;
                settings = GetComponent<CarrySettings>();
                if (info == null) info = weaponMount.info;
                Weigh(true);
                Build();
            });
        }

        private void OnDestroy() => Guard.Run("carry_destroy", () =>
        {
            Weigh(false);
            if (skin != null) Destroy(skin);
        });

        /// <summary>On or off exactly once. The hardpoint swallows a change while its part has no body, so what really arrived is measured, and only that is taken off again.</summary>
        private void Weigh(bool on)
        {
            if (on == aboard) return;
            aboard = on;
            UnitPart part = hardpoint?.part;
            if (part == null) { weight = 0f; return; }
            float before = part.mass;
            hardpoint.ModifyMass(on ? settings.mass : -weight);
            weight = on ? part.mass - before : 0f;
        }

        // ------------------------------------------------------------------------------------------------ what the game asks

        public override float GetMass() => aboard ? settings.mass : 0f;
        public override int GetAmmoLoaded() => ammo;
        public override int GetAmmoTotal() => ammo;

        /// <summary>Every machine, once per launch.</summary>
        public override void Fire(Unit owner, Unit target, Vector3 inheritedVelocity, WeaponStation weaponStation, GlobalPosition aimpoint)
        {
            if (stage != Stage.Aboard || ammo == 0 || craft == null || owner != craft) return;
            ammo = 0;
            this.weaponStation = weaponStation;
            Go(Stage.Opening);
            if (craft.IsServer) craft.RpcLaunchMissile(weaponStation.Number, target, aimpoint);
            else if (craft.HasAuthority) craft.CmdLaunchMissile(weaponStation.Number, target, aimpoint);
            Guard.Run("carry_ramp", () =>
            {
                // once: the ramp stays down for eight seconds after it has arrived, and every further call starts it, its sound and the pilot's message again
                hardpoint.SpringOpenBayDoors();
                if (!craft.IsServer) foreach (AircraftDriver d in AircraftDriver.Live) if (d.Launched && !carriers.ContainsKey(d.Aircraft)) carriers[d.Aircraft] = null;       // in the air already, so not this one
            });
            Log.Event("rear_launch_ordered", "from", craft.persistentID.Id, "package", settings.package, "v", craft.speed, "h", craft.radarAlt, "local", craft.LocalSim, "server", craft.IsServer);
        }

        public override void Rearm(int ammoToRearm, WeaponStation weaponStation)
        {
            if (ammoToRearm <= 0 || stage == Stage.Aboard || !IsAttached()) return;
            this.weaponStation = weaponStation;
            Guard.Run("carry_rearm", Stow);
        }

        public override void SetAmmoLevel(float ratio)
        {
            if (ratio < .5f) ForceRemoval();
            else if (stage != Stage.Aboard && IsAttached())
            {
                if (enabled && launched == null) Say("Vandal: the cargo ramp did not open");    // on its way and nothing came of it: from GiveUp. The pilot's machine may be further than the server, its own ramp may be down
                Guard.Run("carry_rearm", Stow);
            }
        }

        public override void ForceRemoval() => Guard.Run("carry_remove", () =>
        {
            ammo = 0;
            Weigh(false);
            Show(false);
            Go(Stage.Gone);
        });

        /// <summary>A full hold again, whatever was going on: also stops a slide.</summary>
        private void Stow()
        {
            ammo = 1;
            if (weaponStation != null) Stock.Index(weaponStation) = 0;          // the game counts it back only for its own missiles and units
            Weigh(true);
            Go(Stage.Aboard);
            Place(0f);
            Show(true);
            ReportReloading(false);
        }

        // ------------------------------------------------------------------------------------------------ may it go?

        private static CarriedVandal Of(WeaponStation s) => s != null && s.Weapons.Count > 0 && s.Weapons[0] is CarriedVandal v && v != null && v.craft != null ? v : null;

        /// <summary>null = it may. Otherwise the reason, one word. Asked where the C-75 is flown.</summary>
        private string Refusal()
        {
            if (craft.gearState != LandingGear.GearState.LockedRetracted) return "gear";
            if (craft.radarAlt < Lowest) return "low";
            if (craft.speed < Slowest()) return "slow";
            if (craft.speed > Fastest) return "fast";
            Vector3 right = craft.transform.right, up = craft.transform.up, ahead = craft.transform.forward;
            if (Mathf.Abs(Mathf.Atan2(right.y, up.y)) * Mathf.Rad2Deg > MostBank) return "bank";
            float nose = Mathf.Asin(Mathf.Clamp(ahead.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (nose < NoseDown || nose > NoseHigh) return "nose";
            return Ramp() == null ? "ramp" : null;
        }

        /// <summary>m/s of the C-75: the aircraft leaves 17 m/s slower and must still fly while its wings open.</summary>
        private float Slowest() => 82f * Mathf.Sqrt(settings.mass / 9034f * 1.225f / Mathf.Max(craft.GetAirDensity(), .1f)) + 24f;

        private string Words(string why)
        {
            switch (why)
            {
                case "gear": return "Vandal: raise the landing gear";
                case "low": return "Vandal: climb above " + UnitConverter.AltitudeReading(Lowest);
                case "slow": return "Vandal: too slow, " + Hud.Speed(Mathf.Ceil(Slowest())) + " or more";
                case "fast": return "Vandal: too fast, " + Hud.Speed(Fastest) + " or less";
                case "bank": return "Vandal: level the wings";
                case "nose": return "Vandal: level the nose";
                default: return "Vandal: cargo ramp is lost";
            }
        }

        private void Say(string text)
        {
            if (GameManager.IsLocalAircraft(craft) && SceneSingleton<AircraftActionsReport>.i != null) SceneSingleton<AircraftActionsReport>.i.ReportText(text, 4f);
        }

        /// <summary>The trigger is down. The game asks every frame while it is held and never says why nothing happens: a word per press.</summary>
        private void Asked()
        {
            bool held = Time.frameCount - askedFrame <= 1;
            askedFrame = Time.frameCount;
            if (held || stage != Stage.Aboard) return;
            string why = Refusal();
            if (why == null) return;
            Say(Words(why));
            if (why == saidWhy && Time.time - saidAt < 10f && !GameManager.IsLocalAircraft(craft)) return;        // the game's own pilot asks once a second
            saidWhy = why;
            saidAt = Time.time;
            Log.Event("launch_refused", "why", why, "from", craft.persistentID.Id, "package", settings.package, "v", craft.speed, "least", Slowest(), "h", craft.radarAlt);
        }

        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.SafetyIsOn))]
        private static class Locked
        {
            private static void Postfix(WeaponStation __instance, ref bool __result)
            {
                if (__result) return;
                CarriedVandal v = Of(__instance);
                if (v == null || v.stage != Stage.Aboard) return;
                try { __result = v.Refusal() != null; }
                catch (Exception e) { Guard.Caught("carry_safety", e); }
            }
        }

        /// <summary>With several targets selected the game asks the safety once and launches later without it: at the first target that still lives, or when the round has come back in the middle.
        /// Only where the C-75 is flown: a client's launch passes through here on the server too, and that must not say no.</summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.LaunchMount))]
        private static class Salvo
        {
            private static bool Prefix(WeaponStation __instance)
            {
                CarriedVandal v = Of(__instance);
                if (v == null || v.stage != Stage.Aboard || !v.craft.LocalSim) return true;
                try { return v.Refusal() == null; }
                catch (Exception e) { Guard.Caught("carry_salvo", e); return true; }
            }
        }

        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
        private static class Trigger
        {
            private static void Prefix(WeaponManager __instance)
            {
                CarriedVandal v = Of(__instance.currentWeaponStation);
                if (v == null) return;
                try { v.Asked(); }
                catch (Exception e) { Guard.Caught("carry_trigger", e); }
            }
        }

        /// <summary>The factions' own aircraft draw their weapons by lot, crates left out. A C-75 of theirs would then carry one of these without anybody having paid for it. A mission can still give it one.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.SelectAIAircraftWeapons))]
        private static class NotByLot
        {
            private static void Postfix(Loadout __result) => Guard.Run("carry_lot", () =>
            {
                if (__result?.mounts == null) return;
                for (int i = 0; i < __result.mounts.Count; i++)
                {
                    WeaponMount m = __result.mounts[i].WeaponMount;
                    if (m != null && m.prefab != null && m.prefab.TryGetComponent(out CarrySettings _)) __result.mounts[i] = Loadout.Mount.Empty;
                }
            });
        }

        // ------------------------------------------------------------------------------------------------ on the way

        private void Go(Stage to)
        {
            stage = to;
            since = Time.time;
            enabled = to == Stage.Opening || to == Stage.Sliding || to == Stage.Gone || launched != null;
        }

        /// <summary>Null when it was shot off.</summary>
        private CargoRamp Ramp() => hardpoint.bayDoors.Length > 0 && hardpoint.bayDoors[0] is CargoRamp r && r != null ? r : null;

        /// <summary>All the way down: the drive has arrived, and the ramp itself, which hangs on a spring, has followed. The game's IsOpen says so a second too early.</summary>
        private bool RampDown(out float slope)
        {
            slope = 0f;
            CargoRamp ramp = Ramp();
            if (ramp == null) return false;
            slope = Mathf.Asin(Mathf.Clamp(Vector3.Dot(Stock.RampSurface(ramp).forward, Stock.RampBody(ramp).transform.up), -1f, 1f)) * Mathf.Rad2Deg;
            return Stock.RampAngle(ramp) == Stock.OpenAngle(ramp) && slope > LeastSlope;
        }

        private void FixedUpdate()
        {
            try { Step(); }
            catch (Exception e) { Guard.Caught("carry_step", e); }
        }

        private void Step()
        {
            if (craft == null) { enabled = false; return; }                         // a torn-off floor outlives its aircraft
            if (launched != null) KeepApart();
            if (stage == Stage.Aboard || stage == Stage.Lost) { if (launched == null) enabled = false; return; }
            if (stage != Stage.Gone && (craft.disabled || !IsAttached()))
            {
                Go(Stage.Lost);                     // goes down with the C-75; the picture stays where it is
                Log.Event("rear_launch_lost", "from", craft.persistentID.Id, "package", settings.package);
                return;
            }
            if (!craft.IsServer && launched == null && FindReal()) return;
            float t = Time.time - since;
            switch (stage)
            {
                case Stage.Opening:
                    if (RampDown(out float slope))
                    {
                        Go(Stage.Sliding);
                        Log.Event("rear_launch_slide", "from", craft.persistentID.Id, "ramp_s", t, "slope", slope);
                    }
                    else if (craft.IsServer) { if (t > RampS || Ramp() == null) GiveUp(slope); }
                    else if (t > RampS + SlideTime + Late)
                    {
                        // the ramp of this machine never came down far enough. The server has launched or given up long ago, and had it given up, the round would be back
                        Log.Event("rear_launch_unseen", "from", craft.persistentID.Id, "package", settings.package, "slope", slope);
                        ForceRemoval();
                    }
                    break;
                case Stage.Sliding:
                    if (t >= SlideTime) HandOver(t);
                    break;
                case Stage.Gone:
                    if (!craft.IsServer && rig != null && rig.gameObject.activeSelf && t < Gap) break;      // the server's aircraft is still on its way to this machine
                    Show(false);
                    if (launched == null && (craft.IsServer || t > Late)) enabled = false;
                    break;
            }
        }

        /// <summary>Server. The round is back on every machine.</summary>
        private void GiveUp(float slope)
        {
            Log.Event("rear_launch_aborted", "from", craft.persistentID.Id, "package", settings.package, "why", "ramp", "gone", Ramp() == null, "slope", slope);
            WeaponStation station = weaponStation;
            station.SetAmmoLevel(1f);               // ends in Stow
            craft.RpcSetStationAmmoLevel(station.Number, 1f);
        }

        /// <summary>In a physics step, where every transform stands where the physics has it. t = s since the slide began.</summary>
        private void HandOver(float t)
        {
            float way = .5f * Accel * t * t, speed = Accel * t;
            Pose(way, out Vector3 root, out Quaternion turn, out Vector3 back);
            Vector3 at = transform.TransformPoint(root);
            Quaternion heading = transform.rotation * turn;
            Rigidbody body = hardpoint.part.rb != null ? hardpoint.part.rb : craft.rb;
            Vector3 velocity = body.GetPointVelocity(at) + transform.TransformDirection(back) * speed;
            Place(way);
            Weigh(false);
            Go(Stage.Gone);
            Guard.Run("carry_pallet", () => Throw(velocity));           // only a picture: the aircraft is paid for and must come whatever happens to it
            if (!craft.IsServer) return;
            Show(false);
            Drop(at, heading, velocity);
            Say("Vandal away");
        }

        private void Drop(Vector3 at, Quaternion heading, Vector3 velocity)
        {
            var load = new Loadout();
            foreach (string key in settings.mounts)
            {
                WeaponMount m = null;
                if (!string.IsNullOrEmpty(key) && !Encyclopedia.WeaponLookup.TryGetValue(key, out m)) Log.Error("carry_mount_missing", "package", settings.package, "mount", key);
                load.mounts.Add(new Loadout.Mount(m));                                  // an entry for every set, or the game replaces the whole load by its default
            }
            // The packages name the weapons only. The set of the engines is the last one and stays empty: without a pilot aboard no burner would ever be lit.
            int sets = Definition.unitPrefab.GetComponent<Aircraft>().weaponManager.hardpointSets.Length;
            while (load.mounts.Count < sets) load.mounts.Add(Loadout.Mount.Empty);
            EngineChoice.TakeOut(load);
            dropping = craft;
            try
            {
                // no player, no hangar, no name, fast: the marks by which every machine knows it (AircraftDriver.Launched)
                launched = NetworkSceneSingleton<Spawner>.i.SpawnAircraft(null, Definition.unitPrefab, load, settings.fuel, new LiveryKey(livery), at.ToGlobalPosition(), heading, velocity, null, craft.NetworkHQ, null, 1f, .5f);
            }
            finally { dropping = null; }
            Remember(launched);
            Log.Event("rear_launch", "unit", launched.persistentID.Id, "from", craft.persistentID.Id, "package", settings.package, "v", velocity.magnitude, "h", craft.radarAlt, "carrier_v", craft.speed,
                "pitch", Mathf.Asin(Mathf.Clamp((heading * Vector3.forward).y, -1f, 1f)) * Mathf.Rad2Deg, "mass", settings.mass);
        }

        private void Remember(Aircraft a)
        {
            foreach (Aircraft gone in carriers.Keys.Where(k => k == null).ToList()) carriers.Remove(gone);
            carriers[a] = craft;
            launched = a;
            pairAt = 0f;
            KeepApart();                            // before the next physics step
        }

        /// <summary>A client: the server's aircraft has arrived. It takes over from the picture, however far that has got.</summary>
        private bool FindReal()
        {
            Pose(End, out Vector3 root, out _, out _);
            Vector3 at = transform.TransformPoint(root);
            float reach = Reach + Lag * craft.speed;
            foreach (AircraftDriver d in AircraftDriver.Live)
            {
                if (!d.Launched || carriers.ContainsKey(d.Aircraft) || d.Aircraft.NetworkHQ != craft.NetworkHQ || (d.transform.position - at).sqrMagnitude > reach * reach) continue;
                Log.Event("rear_launch_seen", "unit", d.Aircraft.persistentID.Id, "from", craft.persistentID.Id, "stage", stage, "s", Time.time - since, "off", (d.transform.position - at).magnitude);
                Weigh(false);
                Guard.Run("carry_pallet", () => Throw(d.Aircraft.startingVelocity));
                Show(false);
                Go(Stage.Gone);
                Remember(d.Aircraft);
                Say("Vandal away");
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------------------------------------ the pair must not touch

        private static readonly HashSet<Collider> own = new HashSet<Collider>(), other = new HashSet<Collider>();
        private static readonly List<Collider> found = new List<Collider>();

        /// <summary>Every machine: each one moves at least one of the two by its own physics.</summary>
        private void KeepApart()
        {
            if (Time.time < pairAt) return;
            pairAt = Time.time + Again;
            bool near = (launched.transform.position - craft.transform.position).sqrMagnitude < Apart * Apart;
            Colliders(craft, own);
            Colliders(launched, other);
            foreach (Collider a in own) foreach (Collider b in other) Physics.IgnoreCollision(a, b, near);
            if (!near) launched = null;
        }

        private static void Colliders(Aircraft a, HashSet<Collider> into)
        {
            into.Clear();
            if (a.partLookup == null) return;
            foreach (UnitPart p in a.partLookup)
            {
                if (p == null) continue;
                p.GetComponentsInChildren(false, found);
                foreach (Collider c in found) if (c.enabled && !c.isTrigger) into.Add(c);
            }
        }

        // ------------------------------------------------------------------------------------------------ the picture

        private void Update()
        {
            if (stage != Stage.Sliding && stage != Stage.Gone || rig == null || !rig.gameObject.activeSelf) return;
            float t = Time.time - since;
            // a client goes on at the last speed until the real one is there
            Place(stage == Stage.Sliding ? .5f * Accel * t * t : End + Accel * SlideTime * t);
        }

        private static void Pose(float way, out Vector3 root, out Quaternion turn, out Vector3 back)
        {
            float c = way - ToHinge, tilt = Slope * Mathf.SmoothStep(0f, 1f, (c - TiltFrom) / TiltLength), rad = tilt * Mathf.Deg2Rad;
            Vector3 ahead = new Vector3(0f, Mathf.Sin(rad), Mathf.Cos(rad)), up = new Vector3(0f, ahead.z, -ahead.y);
            root = Hinge - c * ahead + Above * up;
            turn = Quaternion.Euler(-(tilt + NoseUp) * (1f - Mathf.SmoothStep(0f, 1f, (way - Clear) / (End - Clear))), 0f, 0f);
            back = -ahead;
        }

        private void Place(float way)
        {
            if (rig == null) return;
            Pose(way, out Vector3 root, out Quaternion turn, out _);
            rig.localPosition = root;
            rig.localRotation = turn;
        }

        private void Show(bool on)
        {
            if (rig == null) return;
            rig.gameObject.SetActive(on);
            if (on && cradle != null) cradle.gameObject.SetActive(true);
        }

        private struct Row { public string Node, Far; public Vector3 At; public Quaternion Turn; }
        private static List<Row> rows;                                              // the same for all packages

        private static List<Row> Read(string json) => Newtonsoft.Json.Linq.JObject.Parse(json)["nodes"].Select(n =>
        {
            float[] p = n["position"].ToObject<float[]>(), q = n["rotation"].ToObject<float[]>();
            return new Row { Node = (string)n["node"], Far = (string)n["lod1"], At = new Vector3(p[0], p[1], p[2]), Turn = new Quaternion(q[0], q[1], q[2], q[3]) };
        }).ToList();

        /// <summary>Two sets of meshes as on the aircraft itself, near and far. What has no far model is in both.</summary>
        private void Build()
        {
            if (rows == null) rows = Read(settings.pose.text);
            AircraftDefinition d = Definition;
            GameObject prefab = d.unitPrefab;
            FactionHQ hq = craft.NetworkHQ;
            livery = d.aircraftParameters.GetFirstLiveryForFaction(hq != null ? hq.faction : null);
            rig = new GameObject("vandal").transform;
            rig.SetParent(transform, false);
            var nodes = new Dictionary<string, MeshRenderer>();
            foreach (MeshRenderer r in prefab.GetComponentsInChildren<MeshRenderer>(true)) if (!nodes.ContainsKey(r.name)) nodes.Add(r.name, r);
            List<Renderer> near = new List<Renderer>(), far = new List<Renderer>();
            int missing = 0;
            foreach (Row row in rows)
            {
                if (!nodes.TryGetValue(row.Node, out MeshRenderer body)) { missing++; continue; }
                Renderer copy = Copy(body, row.At, row.Turn, Vector3.one);
                near.Add(copy);
                far.Add(row.Far != null && nodes.TryGetValue(row.Far, out MeshRenderer small) ? Copy(small, row.At, row.Turn, Vector3.one) : copy);
            }
            if (missing > 0) Log.Error("carry_picture", "missing", missing, "of", rows.Count);
            Stores(prefab, near);
            LODGroup group = rig.gameObject.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.045f, near.ToArray()), new LOD(.004f, far.ToArray()) });
            group.RecalculateBounds();

            cradle = transform.Find("cradle");
            if (cradle != null)
            {
                // rigid with the aircraft all the way: its origin is the floor below the aircraft's root, and it stands level while the aircraft stands nose up on it
                cradle.SetParent(rig, false);
                cradle.localRotation = Quaternion.Euler(NoseUp, 0f, 0f);
                cradle.localPosition = cradle.localRotation * new Vector3(0f, -Above, 0f);
            }
            Place(0f);
        }

        private static bool Lamp(string node) => node.StartsWith("lamp_", StringComparison.Ordinal) || node.StartsWith("nav_", StringComparison.Ordinal) || node.StartsWith("taillight", StringComparison.Ordinal);

        private static MaterialPropertyBlock dark;
        /// <summary>The lamps' materials glow by themselves; on the real aircraft LampBars and the game's own lights switch them. In the hold nobody does.</summary>
        private static MaterialPropertyBlock Dark
        {
            get
            {
                if (dark != null) return dark;
                dark = new MaterialPropertyBlock();
                dark.SetColor("_EmissionColor", Color.black);
                return dark;
            }
        }

        private Renderer Copy(MeshRenderer from, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            var o = new GameObject(from.name);
            o.transform.SetParent(rig, false);
            o.transform.localPosition = position;
            o.transform.localRotation = rotation;
            o.transform.localScale = scale;
            o.AddComponent<MeshFilter>().sharedMesh = from.GetComponent<MeshFilter>().sharedMesh;
            MeshRenderer r = o.AddComponent<MeshRenderer>();
            r.sharedMaterials = from.sharedMaterials.Select(m => m != null && m.name == ModInfo.Prefix + "skin" ? Skin(m) : m).ToArray();
            r.shadowCastingMode = from.shadowCastingMode;
            r.receiveShadows = from.receiveShadows;
            if (Lamp(from.name)) r.SetPropertyBlock(Dark);
            return r;
        }

        /// <summary>In the colours the real aircraft will wear, which are those of its faction. On a material of our own: the asset belongs to every QS-46 there is.</summary>
        private Material Skin(Material asset)
        {
            if (skin != null) return skin;
            skin = new Material(asset);
            void Map(string property, string[] names)
            {
                string name = names != null && livery < names.Length ? names[livery] : null;
                if (string.IsNullOrEmpty(name)) return;
                string path = ModAssets.Files().FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
                Texture2D map = path != null ? ModAssets.Load<Texture2D>(path) : null;
                if (map != null) skin.SetTexture(property, map);
                else Log.Error("carry_skin_missing", "map", name);
            }
            Map("_Livery", settings.skinColour);
            Map("_Metallic", settings.skinMetallic);
            return skin;
        }

        /// <summary>What hangs outside, under the wing's root. Loads in the shut bays cannot be seen.</summary>
        private void Stores(GameObject prefab, List<Renderer> near)
        {
            HardpointSet[] sets = prefab.GetComponentInChildren<WeaponManager>(true).hardpointSets;
            Transform root = prefab.transform;
            for (int i = 0; i < sets.Length && i < settings.mounts.Length; i++)
            {
                if (string.IsNullOrEmpty(settings.mounts[i]) || !Encyclopedia.WeaponLookup.TryGetValue(settings.mounts[i], out WeaponMount m) || m.prefab == null) continue;
                foreach (Hardpoint h in sets[i].hardpoints)
                {
                    if (h.bayDoors.Length > 0 || h.transform == null || !(h.Pylon is MeshRenderer pylon)) continue;
                    near.Add(Copy(pylon, root.InverseTransformPoint(pylon.transform.position), Quaternion.Inverse(root.rotation) * pylon.transform.rotation, Vector3.one));
                    Vector3 at = root.InverseTransformPoint(h.transform.position);
                    Quaternion q = Quaternion.Inverse(root.rotation) * h.transform.rotation;
                    var distant = new HashSet<Renderer>(m.prefab.GetComponentsInChildren<LODGroup>(true).SelectMany(g => g.GetLODs().Skip(1).SelectMany(l => l.renderers).Except(g.GetLODs()[0].renderers)));
                    foreach (MeshRenderer r in m.prefab.GetComponentsInChildren<MeshRenderer>(true))
                        if (r.enabled && r.gameObject.activeSelf && !distant.Contains(r) && r.sharedMaterial != GameAssets.i.LoDMat && r.GetComponent<MeshFilter>() != null)
                            near.Add(Copy(r, at + q * m.prefab.transform.InverseTransformPoint(r.transform.position), q * (Quaternion.Inverse(m.prefab.transform.rotation) * r.transform.rotation), r.transform.lossyScale));
                }
            }
        }

        /// <summary>The pallet lets go. Purely a picture and on every machine by itself: nothing can touch it.</summary>
        private void Throw(Vector3 velocity)
        {
            if (cradle == null || !cradle.gameObject.activeSelf || !rig.gameObject.activeSelf) return;
            GameObject loose = Instantiate(cradle.gameObject, cradle.position, cradle.rotation, Datum.origin);
            LoosePallet pallet = loose.AddComponent<LoosePallet>();
            pallet.Velocity = velocity - cradle.up * LoosePallet.Push;
            if (craft.LocalSim) pallet.Clock = Time.time;               // a C-75 flown here stands where the physics has it at this step's time; any other where the last frame has put it
            cradle.gameObject.SetActive(false);
        }
    }

    /// <summary>The empty pallet behind the C-75: opens its four arms, drops out from under the aircraft, is caught by the air and tumbles. Under Datum.origin, so that it moves with the world when the game shifts it.</summary>
    internal sealed class LoosePallet : MonoBehaviour
    {
        internal const float Push = 3f;                                             // m/s down, away from the aircraft
        private const float Open = 75f, OpenS = .25f, Life = 12f;                   // the arms' degrees and time
        private const float Drag = .012f, DragFrom = .3f, DragTo = 1.2f;            // 1/m: falls with 29 m/s in the end. Not before it is clear, or the air would push it into the tail
        private const float Tumble = 50f;                                           // degrees a second

        internal Vector3 Velocity;
        internal float? Clock;                                                      // Time.time at which it stood where it stands. At 150 m/s a whole frame too much puts it 2.5 m further forward, into the aircraft
        private readonly List<(Transform arm, Quaternion shut, float side)> arms = new List<(Transform, Quaternion, float)>();
        private float age;

        private void Awake()
        {
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("cradle_arm_", StringComparison.Ordinal)) arms.Add((t, t.localRotation, t.name.EndsWith("L", StringComparison.Ordinal) ? 1f : -1f));
        }

        private void Update()
        {
            float dt = Time.time - (Clock ?? Time.time - Time.deltaTime);
            Clock = Time.time;
            age += dt;
            if (age > Life) { Destroy(gameObject); return; }
            if (age - dt < OpenS) foreach ((Transform arm, Quaternion shut, float side) in arms) arm.localRotation = shut * Quaternion.Euler(0f, 0f, side * Open * Mathf.SmoothStep(0f, 1f, age / OpenS));
            float caught = Mathf.SmoothStep(0f, 1f, (age - DragFrom) / (DragTo - DragFrom));
            Velocity += Physics.gravity * dt;
            Velocity /= 1f + Drag * caught * Velocity.magnitude * dt;               // implicit: stays stable in a long frame
            transform.position += Velocity * dt;
            transform.Rotate(Tumble * caught * dt, 0f, 0f, Space.Self);
        }
    }
}
