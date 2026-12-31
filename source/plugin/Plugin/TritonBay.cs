using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using QS46Vandal.Runtime;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The Triton's two heads: how they come out of the side doors and go back, where they look, and when they may fire. A copy of <see cref="HelionBay"/>, which stays as it was tested; what differs is what makes it a gun and not a beam:
    /// the heads look at where the target will be when the bolt arrives, the bolts leave along the lens' own line, and it comes out for the pilot who has selected it and for nobody else.
    /// It sits on the mount's prefab, runs on every machine and reads only what the game already sends round: the selected station, the locked targets, the gear, "this station fires". The game's Turret aims a chain of empty nodes that nobody sees; the station, the
    /// reticle, the lead and the computer pilots live from it. That chain stands at the head that has the target in its field.
    /// With more than one target locked each head has its own (<see cref="TritonSplit"/>): own point, own lead, own part of a ship, own "on target".
    /// </summary>
    [DefaultExecutionOrder(50)]     // after Turret and BayDoor of the same physics step, before TritonLaser
    internal sealed class TritonBay : MonoBehaviour
    {
        internal static readonly List<TritonBay> Live = new List<TritonBay>();

        /// <summary>N: how hard the heads outside hold this aircraft back now, on the machine that flies it.</summary>
        internal static float Braking(Aircraft a)
        {
            foreach (TritonBay b in Live) if (b.craft == a) return b.drag;
            return 0f;
        }

        /// <summary>The Triton of an aircraft, or null.</summary>
        internal static TritonBay Of(Unit u)
        {
            foreach (TritonBay b in Live) if (ReferenceEquals(b.craft, u)) return b;
            return null;
        }

        /// <summary>Private members of the game, apart, so that a renamed one throws inside Guard.Run, with its name.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<Weapon, Hardpoint> Hardpoint = AccessTools.FieldRefAccess<Weapon, Hardpoint>(Game.Need(typeof(Weapon), "hardpoint"));
            public static readonly AccessTools.FieldRef<Turret, Weapon> AimSafety = AccessTools.FieldRefAccess<Turret, Weapon>(Game.Need(typeof(Turret), "aimSafetyWeapon"));
            public static readonly AccessTools.FieldRef<Turret, bool> Manual = AccessTools.FieldRefAccess<Turret, bool>(Game.Need(typeof(Turret), "manual"));
            public static readonly AccessTools.FieldRef<Turret, Vector3> View = AccessTools.FieldRefAccess<Turret, Vector3>(Game.Need(typeof(Turret), "manualVector"));
            public static readonly AccessTools.FieldRef<Turret, Vector3> Aim = AccessTools.FieldRefAccess<Turret, Vector3>(Game.Need(typeof(Turret), "aimVector"));
            public static readonly AccessTools.FieldRef<Turret, AimSolver> Solver = AccessTools.FieldRefAccess<Turret, AimSolver>(Game.Need(typeof(Turret), "aimSolver"));
            public static readonly AccessTools.FieldRef<Gun, GameObject> Splash = AccessTools.FieldRefAccess<Gun, GameObject>(Game.Need(typeof(Gun), "impactEffectWater"));
        }

        /// <summary>One arm with its head.</summary>
        private sealed class Side
        {
            private readonly Transform arm, level, yoke, head;
            private readonly Quaternion armRest, levelRest, yokeRest, headRest;
            private readonly float swing, inboard, outboard, stop, nod;
            private readonly int out_;
            private readonly Transform[] outlets;
            private int next;
            public readonly Transform Lens;
            /// <summary>degrees from straight ahead, right and up are positive</summary>
            public float Yaw, Pitch;
            /// <summary>InField: the point lies where this head may fire at all. On: and the head looks at it. Free: and nothing of our own is in the way, which only the machine that flies finds out.</summary>
            public bool InField, On, Free;
            /// <summary>What it shoots at; the other head's as well when both have the same target.</summary>
            public Mark Mark;
            public int Bolts;

            public Side(bool right, Transform arm, Transform level, Transform yoke, Transform head, Transform lens, TritonSettings set)
            {
                this.arm = arm; this.level = level; this.yoke = yoke; this.head = head; Lens = lens; out_ = right ? 1 : -1;
                armRest = arm.localRotation; levelRest = level.localRotation; yokeRest = yoke.localRotation; headRest = head.localRotation;
                swing = out_ * set.swingDegrees; inboard = set.inboard; outboard = set.outboard; stop = set.stop; nod = set.pitch;
                var found = new List<Transform>();
                Transform[] below = head.GetComponentsInChildren<Transform>(true);
                for (int i = 1; ; i++)
                {
                    string name = "triton_out_" + i + (right ? "" : "_L");
                    Transform t = below.FirstOrDefault(x => x.name == name);
                    if (t == null) break;
                    found.Add(t);
                }
                outlets = found.Count > 0 ? found.ToArray() : new[] { lens };
            }

            public int Outlets => outlets.Length;

            /// <summary>The bolts of a head leave one after another along its window. From the count alone, so on every machine the same.</summary>
            public Transform Outlet() { Transform t = outlets[next]; next = (next + 1) % outlets.Length; Bolts++; return t != null ? t : Lens; }
            public void Begin() => next = 0;

            /// <summary>turned: 0 to 1 of the swing. The second joint turns back by the same angle, so the head looks at the nose all the way.</summary>
            public void Pose(float turned)
            {
                arm.localRotation = armRest * Quaternion.Euler(0f, turned * swing, 0f);
                level.localRotation = levelRest * Quaternion.Euler(0f, -turned * swing, 0f);
            }

            /// <summary>The way to a point as seen from this head. Lens and both axes lie on one line, so its angles are those of the head.</summary>
            public Vector2 To(Vector3 point)
            {
                Vector3 d = Quaternion.Inverse(level.rotation * yokeRest) * (point - head.position);
                return new Vector2(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, Mathf.Atan2(d.y, Mathf.Sqrt(d.x * d.x + d.z * d.z)) * Mathf.Rad2Deg);
            }

            /// <summary>So many degrees these angles lie inside the field, below 0 outside.</summary>
            public float Inside(Vector2 a) => Mathf.Min(Mathf.Min(a.x * out_ + inboard, outboard - a.x * out_), nod - Mathf.Abs(a.y));

            /// <summary>A step towards these angles, within what the joints allow.</summary>
            public void Turn(Vector2 want, float yawStep, float pitchStep)
            {
                float yaw = Mathf.MoveTowards(Yaw, Mathf.Clamp(want.x * out_, -stop, outboard) * out_, yawStep), pitch = Mathf.MoveTowards(Pitch, Mathf.Clamp(want.y, -nod, nod), pitchStep);
                if (yaw != Yaw) { Yaw = yaw; yoke.localRotation = yokeRest * Quaternion.Euler(0f, yaw, 0f); }
                if (pitch != Pitch) { Pitch = pitch; head.localRotation = headRest * Quaternion.Euler(-pitch, 0f, 0f); }
            }

            public bool Centred => Mathf.Abs(Yaw) < 1f && Mathf.Abs(Pitch) < 1f;
        }

        private enum Aim { None, View, Target }

        /// <summary>What a head shoots at, and where to look for it now. Unit null: nothing locked, along the view.</summary>
        private sealed class Mark
        {
            public Unit Unit { get; private set; }
            public Aim Aim;
            public Vector3 Point;
            public bool Reached;                              // the target was within a bolt's reach since the head has it
            public readonly TritonLead Lead = new TritonLead();
            private Transform part;                           // of a ship the part the bolts go to, and how many have
            private UnitPart partOf;
            private int atPart;

            public void Set(Unit u) { if (ReferenceEquals(u, Unit)) return; Unit = u; part = null; partOf = null; atPart = 0; Reached = false; Lead.Begin(); }
            public void Shot() { if (Aim == Aim.Target) atPart++; }
            public void Another() => atPart = AtOnePart;

            /// <summary>From the middle of a ship to the part of it that is shot at now. Her middle alone is one compartment; she sinks when several are open.</summary>
            public Vector3 Beside()
            {
                if (part == null || atPart >= AtOnePart || partOf != null && partOf.IsDetached())
                {
                    part = Unit.partLookup != null && Unit.partLookup.Count > 0 ? Unit.GetRandomPart() : Unit.transform;
                    if (part == null) part = Unit.transform;
                    partOf = part.GetComponent<UnitPart>(); atPart = 0;
                }
                return part.position - Unit.transform.position;
            }
        }

        /// <summary>degrees: so close to the line a head must be before a bolt leaves. It turns in the same step, before the bolt, so on a target that does not outrun it, it stands on its point exactly</summary>
        private const float Gate = .3f;
        /// <summary>degrees past the middle before the invisible turret goes over to the other head</summary>
        private const float Over = 5f;
        /// <summary>m: so far ahead our own aircraft may not be in the way</summary>
        internal const float Hull = 200f;
        /// <summary>of the twin guns' drag, as the Helion</summary>
        private const float Drag = .65f;
        /// <summary>m: a computer pilot's target brings the heads out from here on</summary>
        private const float Reach = 1.1f * TritonFlight.End;
        /// <summary>Bolts at one spot of a ship, then at another part of it: two seconds. All others are hit in the middle; the spread does the rest</summary>
        private const int AtOnePart = 30;
        /// <summary>s: so long after the turret was given another target from here its solver does not know that one's acceleration well</summary>
        private const float Settles = 2f;

        private TritonSettings set;
        private Turret turret;
        private Side[] sides = new Side[0];
        private int next;                                    // the head whose turn it is
        private Aircraft craft;
        private Hardpoint hardpoint;
        private WeaponStation station;
        private SideDoors doors;
        private Action step, think, tellPlayer;
        private float way, until = -1f, drawn = -1f;          // s along the way out; the way in is the same backwards
        private bool held;                                    // test call "triton out"
        private bool chosen, tell;                            // see Tell
        private readonly Latecomers latecomers = new Latecomers();
        private float drag, asked = -9f, refusedAt = -9f;     // N, see OutsideDrag; trigger pulled, also while folded
        private float noseSent = -9f;                         // see Sight
        private bool refused, gone;
        private Vector3 aimRest;
        private bool aimLeft;
        private Unit aimAt;                                   // what the turret has
        private float settled = -9f;                          // see Look
        private int pullStep = -9, pullFrame = -9;            // trigger pulled, by the clock's measure of "held"
        private bool foe, fought;                             // see Meant
        private readonly Mark[] marks = { new Mark(), new Mark() };                 // the first is the right head's; the second the left one's, or idle
        private readonly TritonSplit split = new TritonSplit();
        private readonly List<TritonSplit.Lock> locks = new List<TritonSplit.Lock>();
        private readonly List<(Unit unit, int bolts)> shotAt = new List<(Unit unit, int bolts)>();      // in this burst
        private readonly bool[] lose = new bool[2], hasWing = new bool[2];      // test call "triton lose"
        private readonly UnitPart[] wings = new UnitPart[2];
        private readonly GunBay.Eye eye = new GunBay.Eye();
        private TritonBolts bolts;
        internal TritonAi Ai { get; private set; }

        internal TritonLaser Laser { get; private set; }
        internal TritonSounds Sounds { get; private set; }
        internal TritonHud Hud { get; private set; }
        internal Aircraft Craft => craft;
        internal WeaponStation Station => station;
        internal Turret Turret => turret;
        internal TritonPower Power => Laser.Power;
        /// <summary>0 folded, 1 out; Ready = out, unlocked, may fire when on target</summary>
        internal float Share => set != null && set.swing > 0f ? way / set.swing : 0f;
        internal bool Ready { get; private set; }
        internal bool Runs => craft != null && !gone;
        internal bool Free(int side) => sides[side].Free;
        /// <summary>Is it the weapon in the pilot's hand? For a computer pilot only the machine that flies knows.</summary>
        internal bool Chosen => craft.weaponManager != null && craft.weaponManager.currentWeaponStation == station;
        /// <summary>This side is gone for good: the inner wing part beside it is off, and the head with it dark.</summary>
        internal bool Lost(int side) => lose[side] || hasWing[side] && (wings[side] == null || wings[side].IsDetached());

        // ------------------------------------------------------------------------------------------------ the mount

        /// <summary>
        /// From Plugin.OnBundleReady, before the first aircraft exists: every mount with TritonSettings gets its laser. The mount kit can only build a turret with a Gun; that one never fires and goes here, with what came with it, only its splash is kept.
        /// The muzzle velocity is that of the JSON and stays: the game works out the lead from it.
        /// </summary>
        internal static void Install()
        {
            int done = 0;
            foreach (WeaponMount mount in ModAssets.Mounts)
            {
                if (mount.prefab == null || !mount.prefab.TryGetComponent(out TritonSettings set)) continue;
                TritonGate.Take(mount);                                              // first of all: whatever goes wrong below, it is and stays event content
                bool fits = false;
                Guard.Run("triton_install", () => fits = Fit(mount, set));
                if (fits) done++; else TritonGate.Shut(mount);
            }
            if (done == 0) Log.Warn("triton_missing", "mounts", ModAssets.Mounts.Count); else Log.Event("triton_installed", "mounts", done, "splash", TritonBolts.Splash != null);
        }

        /// <summary>False, or an exception with the name of a member that the game does not have any more: not to be used.</summary>
        private static bool Fit(WeaponMount mount, TritonSettings set)
        {
            TritonBolts.Check();
            GameObject prefab = mount.prefab;
            Turret turret = prefab.GetComponentInChildren<Turret>(true);
            TritonLaser laser = prefab.GetComponentInChildren<TritonLaser>(true);
            Gun old = prefab.GetComponentInChildren<Gun>(true);
            string[] missing = Missing(set);
            WeaponStation[] stations = turret != null ? turret.GetWeaponStations() : null;
            WeaponInfo i = mount.info;
            if (missing.Length > 0 || i == null || stations == null || stations.Length == 0 || stations[0] == null || old == null && laser == null || prefab.GetComponent<GunBaySettings>() != null || prefab.GetComponent<HelionSettings>() != null || !mount.turret)
            {
                Log.Error("triton_mount", "id", mount.jsonKey, "note", "not usable", "missing", missing.Length > 0 ? string.Join(";", missing) : "nothing", "info", i != null, "turret", turret != null, "is_turret", mount.turret, "stations", stations?.Length ?? 0, "gun", old != null);
                return false;
            }
            if (!i.energy || i.gun || i.fireInterval != 0f || i.dragCoef != 0f || i.gravMult != 0f || i.blastDamage != 0f || i.muzzleVelocity < 1000f || i.muzzleVelocity > 5000f)
            {
                Log.Error("triton_mount", "id", mount.jsonKey, "note", "energy must be on, gun off, fireInterval, dragCoef, gravMult and blastDamage 0, muzzleVelocity that of the bolt", "energy", i.energy, "gun", i.gun, "interval", i.fireInterval, "drag", i.dragCoef, "drop", i.gravMult,
                    "blast", i.blastDamage, "speed", i.muzzleVelocity);
                return false;
            }
            Stock.AimSafety(turret) = null;
            if (laser == null)
            {
                GameObject node = old.gameObject; int priority = old.priority;
                TritonBolts.Splash = Stock.Splash(old);
                DestroyImmediate(old, true);
                foreach (AudioSource s in prefab.GetComponentsInChildren<AudioSource>(true)) DestroyImmediate(s, true);
                foreach (ParticleSystem p in prefab.GetComponentsInChildren<ParticleSystem>(true)) DestroyImmediate(p, true);
                laser = node.AddComponent<TritonLaser>();
                laser.priority = priority;
            }
            laser.info = i; laser.ammo = 1; laser.Rearmable = true; laser.RequestRearmLevel = 0f;
            if (stations[0].Weapons == null) stations[0].Weapons = new List<Weapon>();
            stations[0].Weapons.Clear(); stations[0].Weapons.Add(laser);
            stations[0].WeaponInfo = i;                                         // the very same thing: a joined pilot's hits are matched to the station by it (Unit.RegisterHit)
            mount.mountName = i.weaponName; mount.ammo = 1;                     // the kit writes "(1 rounds)" behind it
            if (prefab.GetComponent<TritonBay>() == null) prefab.AddComponent<TritonBay>();
            return true;
        }

        private static string[] Missing(TritonSettings s) => new (string name, Transform node)[]
        {
            ("arm", s.arm), ("level", s.level), ("yoke", s.yoke), ("head", s.head), ("lens", s.lens), ("arm2", s.arm2), ("level2", s.level2), ("yoke2", s.yoke2), ("head2", s.head2), ("lens2", s.lens2), ("aim", s.aim),
        }.Where(x => x.node == null).Select(x => x.name).Concat(s.doors == null || s.doors.Length == 0 ? new[] { "doors" } : new string[0]).Concat(s.swing <= 0f ? new[] { "swing" } : new string[0]).ToArray();

        private void Awake()
        {
            step = Step;
            Guard.Run("triton_awake", () =>
            {
                set = GetComponent<TritonSettings>(); Laser = GetComponentInChildren<TritonLaser>(true); turret = GetComponentInChildren<Turret>(true);
                sides = new[] { new Side(true, set.arm, set.level, set.yoke, set.head, set.lens, set), new Side(false, set.arm2, set.level2, set.yoke2, set.head2, set.lens2, set) };
                foreach (Side s in sides) s.Mark = marks[0];
                aimRest = set.aim.localPosition;
            });
        }

        private void OnDestroy()
        {
            Live.Remove(this);
            GunBay.Eyes.Remove(eye);
            if (!ReferenceEquals(craft, null)) craft.OnRearmUnit -= Refilled;
            if (bolts != null) bolts.Finish();
        }

        private void FixedUpdate() => Guard.Run("triton_bay", step);

        /// <summary>The hangar's copy gets a station too, but it stands on its legs, so there the heads stay folded.</summary>
        private bool Attached()
        {
            if (Laser == null || turret == null || set == null || sides.Length < 2) { enabled = false; return false; }
            hardpoint = Stock.Hardpoint(Laser);
            if (hardpoint == null || !(Laser.attachedUnit is Aircraft a) || a == null) return false;
            station = turret.GetWeaponStation();
            if (station == null || !a.weaponStations.Contains(station)) return false;
            doors = new SideDoors(hardpoint);
            Live.Add(this);
            craft = a;
            Laser.Bay = this; Laser.Station = station; Laser.Craft = a;
            Guard.Run("triton_eye", () => { eye.Solver = Stock.Solver(turret); if (!GunBay.Eyes.Contains(eye)) GunBay.Eyes.Add(eye); });
            if (!a.IsServer && a.TryGetComponent(out ConvertNet net)) net.Learn(Laser.Power);
            a.OnRearmUnit += Refilled;
            Guard.Run("triton_wings", Wings);
            if (a.networked) Guard.Run("triton_sound_setup", () => { TritonSounds s = gameObject.AddComponent<TritonSounds>(); s.Setup(Laser, set.lens, set.lens2); Sounds = s; });      // not the one on show in the loadout menu
            Guard.Run("triton_ai", () => { Ai = new TritonAi(this); think = Ai.Step; });
            Guard.Run("triton_hud", () => { Hud = new TritonHud(this); tellPlayer = Hud.Step; });
            if (sides[0].Outlets != sides[1].Outlets) Log.Warn("triton_outlets", "right", sides[0].Outlets, "left", sides[1].Outlets);
            return true;
        }

        /// <summary>Mounts have no hit points in this game. What stands for "one arm is shot off" is the inner wing part beside it, whose loss every machine sees.</summary>
        private void Wings()
        {
            AircraftDriver driver = Airframe.DriverOf(craft);
            IEnumerable<UnitPart> all = driver != null ? driver.All<UnitPart>() : craft.GetComponentsInChildren<UnitPart>(true).ToList();
            foreach (UnitPart p in all)
                if (p != null && (p.name == "wing1_R" || p.name == "wing1_L")) { int i = p.name == "wing1_R" ? 0 : 1; wings[i] = p; hasWing[i] = true; }
            if (!hasWing[0] || !hasWing[1]) Log.Warn("triton_wings", "note", "part not found, that head cannot be lost", "right", hasWing[0], "left", hasWing[1]);
        }

        /// <summary>The event of a finished rearming comes on every machine. Nothing is put in that has a mass or a price: capacitors charged, the cell hot again.</summary>
        private void Refilled() => Guard.Run("triton_rearm", () =>
        {
            Laser.ammo = 1; Power.Fill();
            Log.Event("triton_rearmed", "id", craft.persistentID.Id, "bank", Power.Bank, "store", Power.Cell);
        });

        // ------------------------------------------------------------------------------------------------ one step

        private void Step()
        {
            if (gone || craft == null && !Attached()) return;
            if (turret == null || craft.disabled || hardpoint.part == null || hardpoint.part.IsDetached() || Lost(0) && Lost(1)) { Gone(); return; }

            float now = Time.timeSinceLevelLoad, dt = Time.fixedDeltaTime;
            bool shut = SideDoors.Grounded(craft) || station.SafetyIsOn(craft);                              // gear down or on the ground
            if (!craft.LocalSim && craft.NetworkremoteWeaponStates.Get(station.Number)) until = now + set.lingering;      // heads that fire are out; who joined later was never told which station is selected
            else if (!shut && Wanted()) until = now + set.lingering;
            bool want = !shut && now < until, open = doors.Open;

            Move(want || held, dt);
            drag = OutsideDrag.Push(craft, hardpoint, Share, Drag);

            bool was = Ready, ready = want && way >= set.swing && open;
            if (ready != Ready)
            {
                Ready = ready;
                if (ready && bolts == null) bolts = TritonBolts.Make(craft, Laser.info);                    // now and not in the middle of the step of the first bolt: whether its own step would still run in that one, Unity does not say
                Log.Event("triton_bay", "ready", ready, "share", Share, "id", craft.persistentID.Id, "local", craft.LocalSim, "bank", Power.Bank, "store", Power.Cell);
            }
            bool aimed = was && ready;                                                                      // ready a step ago already, so the turret has looked since; until then its answer is the one from before it was folded (GunBay)
            Allot();
            Look(aimed);
            Fight();
            turret.SetStowed(!ready);                                                                       // stowed: does not aim, and engage-at-will does not fire
            Follow(ready, aimed, dt);
            Stand();
            bool reloading = !ready || Power.Locked;
            if (station.Reloading != reloading) { station.Reloading = reloading; station.Updated(); }        // the game's own reload circle and bar show the way out and the lock; set anew in every step, a rearming clears it

            Tell();
            if (craft.LocalSim && think != null) Guard.Run("triton_ai", think);
            if (tellPlayer != null && GameManager.IsLocalAircraft(craft)) Guard.Run("triton_hud", tellPlayer);
        }

        /// <summary>
        /// Sends the player's targets round again, the way the game does when they change: when he takes the Triton, and at the start of a burst for those who joined later. Nobody tells them the target, and their heads would look elsewhere.
        /// </summary>
        private void Tell()
        {
            if (!GameManager.IsLocalAircraft(craft) || craft.weaponManager == null) return;
            bool mine = Chosen;
            if (latecomers.Tell(craft) || mine && (tell || !chosen)) craft.weaponManager.TargetListChanged();
            chosen = mine; tell = false;
        }

        /// <summary>m/s, the limits of the twin guns, for the same reasons (GunBay.Alone, Fastest).</summary>
        private const float Alone = 100f, Fastest = 236f;

        /// <summary>
        /// A player who has selected it, and nobody else: no missile brings it out by itself, that is the Helion's work. One bolt in fifty would meet it, and the bank would be empty when the pilot needs it.
        /// A computer pilot, should a mission give him one: when it is his weapon and he has a target in reach.
        /// </summary>
        private bool Wanted()
        {
            bool player = craft.Player != null && craft.weaponManager != null, selected = player && Chosen;
            float more = craft.LocalSim ? 0f : 10f;           // the others measure the speed a little differently; heads folded only there would show no bolts, heads out only there do no harm
            if (player && way <= 0f && craft.speed > Fastest + more)
            {
                if (selected && (!refused || asked > refusedAt + 3f)) { refused = true; refusedAt = Time.timeSinceLevelLoad; HelionHud.Say(craft, "SLOW TO " + QS46Vandal.Hud.Speed(Fastest) + " FOR LASER"); }      // once, and again when the trigger is pulled
                refused &= selected;
                return false;
            }
            refused = false;
            Unit t = turret.GetTarget();
            if (player) return selected && (craft.weaponStations.Count > 1 || craft.speed < Alone + more || t != null || Time.timeSinceLevelLoad - Mathf.Max(Laser.LastBolt, asked) < set.lingering);
            if (t == null || t.disabled || t.NetworkHQ == craft.NetworkHQ || craft.LocalSim && !Chosen) return false;
            return (t.transform.position - transform.position).sqrMagnitude < Reach * Reach;
        }

        // ------------------------------------------------------------------------------------------------ the way out and in

        private void Move(bool outward, float dt)
        {
            if (outward)
            {
                doors.Hold(Mathf.Max(.1f, 3f * dt));
                if (way < set.swing && doors.AsAfter(set.doorLead + way)) way = Mathf.Min(way + dt, set.swing);
            }
            else if (way > 0f)
            {
                if (Mathf.SmoothStep(0f, 1f, way / set.swing) > set.closeShare) doors.Hold(Mathf.Max(.1f, 3f * dt));       // later they may shut behind it
                if (way < set.swing || sides[0].Centred && sides[1].Centred) way = Mathf.Max(way - dt, 0f);
            }
            if (way == drawn) return;
            drawn = way;
            float turned = Mathf.SmoothStep(0f, 1f, way / set.swing);
            foreach (Side s in sides) s.Pose(turned);
        }

        // ------------------------------------------------------------------------------------------------ where to look

        private static Vector3 Speed(Unit u) => u.speed < 1f || u.rb == null ? Vector3.zero : u.rb.linearVelocity;                                   // the solver's own rule

        /// <summary>
        /// A target for each head. The turret has only the newest of the locked ones; the whole list, the newest in front, is on every machine: the pilot's has it, all others get it with the station's targets (Unit.RpcSetStationTargets), and who joined later with Tell.
        /// Computer pilots stay with one. So does a player with one, and one of whose targets none can be reached: then both heads do what they always did. A friend that is locked as well is no target while there are others.
        /// One target, or none, comes from the list too: a joined pilot's turret hears of a change only when the server has answered, and until then both heads would be on the one that is gone.
        /// </summary>
        private void Allot()
        {
            Unit t = turret.GetTarget(), right = t, left = t;
            if (!ReferenceEquals(t, aimAt)) { aimAt = t; Laser.SetTarget(t); }
            List<Unit> all = craft.Player != null && craft.weaponManager != null && Chosen ? craft.weaponManager.GetTargetList() : null;
            if (Ready && all != null && all.Count < 2) right = left = all.Count > 0 && all[0] != null ? all[0] : null;
            if (all == null || all.Count < 2 || !Ready) split.Both(Ready ? right : null);
            else
            {
                settled = Time.timeSinceLevelLoad + Settles;
                locks.Clear();
                FactionHQ hq = craft.NetworkHQ; Vector3 own = Speed(craft);
                for (int i = all.Count - 1; i >= 0; i--)
                {
                    Unit u = all[i];
                    if (!Hostile(u)) continue;
                    GlobalPosition known = default;
                    var k = new TritonSplit.Lock { Unit = u, Alive = true, Known = hq == null || hq.TryGetKnownPosition(u, out known) };
                    if (k.Known)
                    {
                        // near enough for the choice; where the head really looks comes from the solver
                        Vector3 place = hq == null ? u.transform.position : known.ToLocalPosition(), from = transform.position, speed = Speed(u);
                        float t0 = (place - from).magnitude / Laser.info.muzzleVelocity;
                        Vector3 meets = place + (speed - own) * t0; Vector2 r = sides[0].To(meets), l = sides[1].To(meets);
                        k.Metres = (place + speed * t0 - from).magnitude; k.Yaw = r.x;
                        k.Right = Lost(0) ? -999f : sides[0].Inside(r); k.Left = Lost(1) ? -999f : sides[1].Inside(l);
                    }
                    locks.Add(k);
                }
                if (split.Choose(Time.timeSinceLevelLoadAsDouble, locks)) { right = (Unit)split.Right; left = (Unit)split.Left; }
            }
            bool same = ReferenceEquals(right, left);
            // a mark goes with its target, so that a head that takes over the other one's goes on at the same part of a ship
            if (!ReferenceEquals(marks[0].Unit, right) && (ReferenceEquals(marks[1].Unit, right) || !same && ReferenceEquals(marks[0].Unit, left))) { Mark m = marks[0]; marks[0] = marks[1]; marks[1] = m; }
            marks[0].Set(right); if (!same) marks[1].Set(left);
            sides[0].Mark = marks[0]; sides[1].Mark = same ? marks[0] : marks[1];
            // the reticle comes from the turret. When no head has its target it takes one that a head has, from the next step on and on this machine only; the game's next word about the targets puts the newest there again
            if (ReferenceEquals(t, right) || ReferenceEquals(t, left)) return;
            Unit to = aimLeft ? left : right;
            turret.SetTarget(to != null ? to.persistentID : PersistentID.None, station.Number); settled = Time.timeSinceLevelLoad + Settles;
        }

        private bool Hostile(Unit u) => u != null && !u.disabled && (craft.NetworkHQ == null || u.NetworkHQ != craft.NetworkHQ);
        private bool Held => TritonLaser.Now - pullStep <= 1 || Time.frameCount - pullFrame <= 1;

        /// <summary>For Meant: does a head have an enemy that a bolt can reach, and was that so since the trigger was pulled? One that flies out of reach stays one, as with a single target always.</summary>
        private void Fight()
        {
            foe = false;
            foreach (Side s in sides)
            {
                Mark m = s.Mark;
                m.Reached |= m.Aim == Aim.Target && (m.Point - s.Lens.position).magnitude <= TritonFlight.End;
                foe |= m.Reached && Hostile(m.Unit);
            }
            fought = Held && (fought || foe);
        }

        /// <summary>
        /// May a bolt leave as far as the pilot's wish goes? He has pulled the trigger for an enemy. When the last one that is locked and within reach is gone and the trigger still held, the burst is over and the heads wait where they are: along the view, along the nose,
        /// at a friend or at somebody too far away the gun fires only after he has let go and pulled anew. Computer pilots know when to stop.
        /// </summary>
        internal bool Meant => foe || !fought || craft.Player == null;

        private void Look(bool aims)
        {
            Look(sides[0], aims);
            if (!ReferenceEquals(sides[1].Mark, sides[0].Mark)) Look(sides[1], aims);
        }

        /// <summary>
        /// The point a head looks at: where the target will be when the bolt is there. With one target the game's invisible turret has just worked that out (Turret.aimVector), with the bolt's speed, ours and the target's. With more <see cref="TritonLead"/> does it for both heads:
        /// the turret is put on the newest and back whenever any unit on the HUD is gone, and begins anew each time. It looks in every step, so that it knows the target's acceleration when a second one is locked.
        /// aims: the turret was awake in this step, else the vector is an old one. An answer of nothing means that our side does not know where the target is (GunBay.Looking). No target: along the pilot's view, as with every turret of the game, and from outside along the nose.
        /// </summary>
        private void Look(Side s, bool aims)
        {
            Mark m = s.Mark; Unit t = m.Unit;
            m.Aim = Aim.None;
            if (t == null)
            {
                if (!Stock.Manual(turret)) return;
                Vector3 view = Sight();
                m.Point = set.aim.position + view.normalized * TritonFlight.End;
                m.Aim = Aim.View;
                return;
            }
            if (t.disabled) return;
            FactionHQ hq = craft.NetworkHQ;
            Vector3 place = t.transform.position;
            bool seen = hq == null || hq.IsTargetBeingTracked(t);
            if (!seen)
            {
                if (!hq.TryGetKnownPosition(t, out GlobalPosition known)) return;
                place = known.ToLocalPosition();
            }
            Vector3 way = m.Lead.To(Time.timeSinceLevelLoadAsDouble, Time.fixedDeltaTime, place - s.Lens.position, Speed(t), Speed(craft), Laser.info.muzzleVelocity);
            if (aims && Time.timeSinceLevelLoad < settled) place = s.Lens.position + way;
            else if (aims && turret.enabled)
            {
                Vector3 lead = Stock.Aim(turret);
                if (lead.sqrMagnitude <= 1f) return;
                place = Laser.transform.position + lead;
            }
            m.Point = seen && t is Ship ? place + m.Beside() : place;
            m.Aim = Aim.Target;
        }

        /// <summary>
        /// Where the pilot looks. The game takes that from the cockpit view only. From outside it keeps the last one, a fixed direction in the world, or nothing at all if there was none yet, and the trigger would do nothing. There the nose aims.
        /// The pilot's machine tells the others as the game does with the view (Turret.FixedUpdate), five times a second. Who has been told nothing yet takes the nose as well.
        /// </summary>
        private Vector3 Sight()
        {
            Vector3 view = Stock.View(turret), nose = craft.transform.forward;
            CameraStateManager camera = SceneSingleton<CameraStateManager>.i;
            if (!craft.LocalSim || camera == null || camera.currentState == camera.cockpitState) return view.sqrMagnitude < .01f ? nose : view;
            turret.SetVector(nose);
            if (Ready && Time.timeSinceLevelLoad > noseSent + .2f) { noseSent = Time.timeSinceLevelLoad; craft.SetTurretVector(station.Number, nose); }
            return nose;
        }

        /// <summary>aimed: the point is one that the turret has looked at since the heads came out. In the step before that it is the target itself, without the lead, and a bolt let go then would pass behind it.</summary>
        private void Follow(bool ready, bool aimed, float dt)
        {
            for (int i = 0; i < 2; i++)
            {
                Side s = sides[i]; Mark m = s.Mark;
                if (ready && !Meant) { s.Free = false; continue; }                                             // the burst is over: the heads wait where they are, and a bolt that still leaves comes from one that was on the target
                Vector2 to = m.Aim != Aim.None ? s.To(m.Point) : Vector2.zero;
                s.InField = m.Aim != Aim.None && s.Inside(to) >= 0f;
                bool lost = Lost(i), stays = ready && (lost || m.Unit != null && m.Aim == Aim.None);           // a head that is lost hangs still; one whose target has just been destroyed waits where it is for the next
                if (!stays) s.Turn(ready ? to : Vector2.zero, set.yawRate * dt, set.pitchRate * dt);
                s.On = !lost && s.InField && Vector3.Angle(s.Lens.forward, m.Point - s.Lens.position) < Gate;
                s.Free = craft.LocalSim && aimed && s.On && !Blocked(s);
            }
            Part(sides[0].Mark);
            if (!ReferenceEquals(sides[1].Mark, sides[0].Mark)) Part(sides[1].Mark);
        }

        /// <summary>The choice goes by a ship's middle, the head looks at one of her parts. When that lies beside the field of every head that is to shoot at her and her middle does not, the next step takes another part: no bolt leaves, and else only bolts change it.</summary>
        private void Part(Mark m)
        {
            if (m.Aim != Aim.Target || !(m.Unit is Ship)) return;
            bool middle = false;
            for (int i = 0; i < 2; i++)
            {
                if (!ReferenceEquals(sides[i].Mark, m) || Lost(i)) continue;
                if (sides[i].InField) return;
                middle |= sides[i].Inside(sides[i].To(m.Unit.transform.position)) >= 0f;
            }
            if (middle) m.Another();
        }

        /// <summary>The first thing in the way, up to 200 m, is our own aircraft. The disc of a turning propeller is a trigger and nothing that can be hit: one looks through it, at the nacelle and the wing behind it.</summary>
        private bool Blocked(Side s)
        {
            Vector3 from = s.Lens.position, way = s.Mark.Point - from;
            if (!Physics.Raycast(from, way, out RaycastHit hit, Mathf.Min(Hull, way.magnitude), ~(int)PhysicsLayers.ExclusionZonesMask, QueryTriggerInteraction.Ignore)) return false;
            IDamageable d = hit.collider.GetComponent<IDamageable>();
            return d != null ? ReferenceEquals(d.GetUnit(), craft) : hit.collider.transform.IsChildOf(craft.transform);
        }

        /// <summary>Puts the invisible turret to the head that has its target. Both have it: to the one on whose side the point lies, but not at the middle, where it would jump to and fro.</summary>
        private void Stand()
        {
            Mark m = sides[0].Mark;
            if (!ReferenceEquals(m, sides[1].Mark)) { if (ReferenceEquals(m.Unit, turret.GetTarget()) != aimLeft) return; }
            else
            {
                if (m.Aim == Aim.None) return;
                Vector3 d = transform.InverseTransformDirection(m.Point - transform.position);
                float angle = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                if (aimLeft ? angle < Over : angle > -Over) return;
            }
            aimLeft = !aimLeft;
            set.aim.localPosition = new Vector3(aimLeft ? -aimRest.x : aimRest.x, aimRest.y, aimRest.z);
        }

        // ------------------------------------------------------------------------------------------------ for TritonLaser

        /// <summary>s: a burst that begins sooner after the last bolt goes on in turn. The others do not always see the trigger let go for so short a time, and count one burst where this machine counts two; the heads must be the same for both.</summary>
        private const float Again = .45f;

        /// <summary>The first bolt of a burst: after a pause every burst begins on the right and at the top of the window.</summary>
        internal void Begin()
        {
            float quiet = Time.timeSinceLevelLoad - Laser.LastBolt;
            if (quiet > Again) { next = 0; foreach (Side s in sides) s.Begin(); }
            tell |= quiet > 3f;
        }

        /// <summary>Which head sends this bolt. In turn; the other takes it when this one may not, or cannot get there. The machine that flies knows what a head sees; the others look only whether it stands on its point.</summary>
        internal int Take(bool flies)
        {
            int side = next, other = 1 - side;
            next = other;
            if (Lost(side) || !Lost(other) && Can(other, flies) > Can(side, flies)) side = other;
            Mark m = sides[side].Mark;
            m.Shot();
            Unit at = Meant ? m.Unit : null;                  // the last bolt of a burst that is over, already counted: it goes where the last target was
            for (int i = 0; i < shotAt.Count; i++) if (ReferenceEquals(shotAt[i].unit, at)) { shotAt[i] = (at, shotAt[i].bolts + 1); return side; }
            shotAt.Add((at, 1));
            return side;
        }

        private int Can(int side, bool flies) => (flies ? sides[side].Free : sides[side].On) ? 2 : sides[side].InField ? 1 : 0;

        /// <summary>For the log line of a burst that is over: how many bolts went to which target.</summary>
        internal string Shots()
        {
            string s = string.Join(";", shotAt.Select(x => NameOf(x.unit) + ":" + x.bolts));
            shotAt.Clear();
            return s;
        }

        private static string NameOf(Unit u) => u is null ? "none" : (u.definition != null ? u.definition.jsonKey : "unknown") + "#" + u.persistentID.Id;

        /// <summary>One bolt out of this head, along the line it looks. False: kept back, our own aircraft is in its way.</summary>
        internal bool Shoot(int side)
        {
            Side s = sides[side]; Transform outlet = s.Outlet();
            if (bolts == null) bolts = TritonBolts.Make(craft, Laser.info);
            return bolts.Fire(outlet, s.Lens.forward, side);
        }

        /// <summary>Where the next bolt comes from, for the server's record.</summary>
        internal Vector3 Mouth => sides[next].Lens.position;

        internal void Emptied() { if (GameManager.IsLocalAircraft(craft)) Hud?.Emptied(); }

        /// <summary>The aircraft is gone, or the part the mount hangs on. What is outside stays there, and the doors do not close through it. No light, no sound; bolts on their way fly on.</summary>
        private void Gone()
        {
            gone = true; Ready = held = false; drag = 0f;
            Laser.Off();
            if (Sounds != null) Sounds.Off();
            if (bolts != null) bolts.Finish();
            GunBay.Eyes.Remove(eye);
            if (way > 0f) doors.Hold(600f);
            Log.Event("triton_gone", "id", craft.persistentID.Id, "share", Share);
            enabled = false;
        }

        // ------------------------------------------------------------------------------------------------ patches

        /// <summary>The trigger, also while the heads are folded: then the station is not ready and the game goes no further than this.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
        private static class Pulled
        {
            private static void Prefix(WeaponManager __instance)
            {
                if (Live.Count == 0) return;
                TritonLaser laser = TritonLaser.Of(__instance.currentWeaponStation);
                if (laser is null || laser.Bay is null) return;
                laser.Bay.asked = Time.timeSinceLevelLoad; laser.Bay.pullStep = TritonLaser.Now; laser.Bay.pullFrame = Time.frameCount;
            }
        }

        /// <summary>
        /// The game says "this station fires" whenever the trigger is through, also when the weapon does nothing. The others would count bolts that never left. So with no burst running, and a first bolt not possible, the game gets no further.
        /// </summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.Fire))]
        private static class Trigger
        {
            private static bool Prefix(WeaponStation __instance, Unit owner)
            {
                if (Live.Count == 0) return true;
                TritonLaser laser = TritonLaser.Of(__instance);
                if (laser is null || owner == null || !owner.LocalSim) return true;
                try { return laser.May(); }
                catch (Exception e) { Guard.Caught("triton_trigger", e); return false; }
            }
        }

        // ------------------------------------------------------------------------------------------------ for the stores panel

        /// <summary>For the box of one head: LOST, CHARGING while the bank is locked, READY when it is full, else the percent.</summary>
        internal string WordOf(int side) => gone || Lost(side) ? "LOST" : Power.Locked ? "CHARGING" : Hud != null && Hud.Percent < 100 ? Hud.PercentWord : "READY";

        /// <summary>What the invisible turret has, and with it the reticle.</summary>
        internal Unit Shown => turret.GetTarget();

        /// <summary>Above it: while the heads have different targets the short word that stands at the head's own in the HUD, else null.</summary>
        internal string TargetOf(int side)
        {
            if (gone || !Ready || ReferenceEquals(sides[0].Mark, sides[1].Mark)) return null;
            Unit u = sides[side].Mark.Unit;
            return u != null && u.definition != null ? u.definition.code : null;
        }

        // ------------------------------------------------------------------------------------------------ test calls

        private static float Ahead(Mark m) => m.Unit != null && m.Aim == Aim.Target ? (m.Point - m.Unit.transform.position).magnitude : 0f;

        /// <summary>
        /// For Plugin.TestCall. "triton" describes; "triton out" holds the heads outside for pictures, also on the ground, but does not unlock them, "triton in" lets them in again; "triton set" bank and store as shares of 0 to 1; "triton lose" one side;
        /// "triton bolt" n real bolts of one side; "triton colour" of all bolts from now on: set A, B or C, or r, g, b, and size and flash. Of the given aircraft, or with "other" of the newest one that is not flown here.
        /// </summary>
        public static string Test(Aircraft craft, string call, Newtonsoft.Json.Linq.JObject a)
        {
            TritonBay b = (bool?)a["other"] ?? false ? Live.LastOrDefault(x => x.craft != null && !GameManager.IsLocalAircraft(x.craft)) : craft != null ? craft.GetComponentInChildren<TritonBay>(true) : null;
            if (b == null) return "no triton on board";
            if (b.craft == null) return "triton not ready";
            int i = (string)a["side"] == "L" ? 1 : 0;
            switch (call)
            {
                case "triton out": b.held = true; break;
                case "triton in": b.held = false; break;
                case "triton set": b.Power.Set((double?)a["bank"], (double?)a["store"]); break;
                case "triton lose": b.lose[i] = true; break;
                case "triton bolt": b.Laser.Show(i, (int?)a["n"] ?? 1); break;
                case "triton colour":
                    switch ((string)a["set"]) { case "A": TritonBolts.Colour = new Color(20f, 62f, 150f, 1f); break; case "B": TritonBolts.Colour = new Color(8f, 46f, 170f, 1f); break; case "C": TritonBolts.Colour = new Color(10f, 31f, 75f, 1f); break; }
                    if (a["r"] != null) TritonBolts.Colour = new Color((float)a["r"], (float)a["g"], (float)a["b"], 1f);
                    TritonBolts.Size = (float?)a["size"] ?? TritonBolts.Size; TritonFlash.Muzzle = (float?)a["flash"] ?? TritonFlash.Muzzle;
                    break;
            }
            if ((bool?)a["night_vision"] ?? false) NightVision.Toggle();
            if (a["hud_weapons"] != null) PlayerSettings.hudWeapons = (int)a["hud_weapons"];                 // in memory only, the setting is not saved: 0 shows the weapon in the HUD, 1 (the game's default) in the panel
            TritonPower p = b.Power; Side r = b.sides[0], l = b.sides[1]; Mark m = (b.aimLeft ? l : r).Mark; TritonBolts n = b.bolts; Color c = TritonBolts.Colour;
            return FormattableString.Invariant($"triton share={b.Share:0.00} ready={(b.Ready ? 1 : 0)} chosen={(b.Chosen ? 1 : 0)} locked={(p.Locked ? 1 : 0)} bank={p.Bank:0} store={p.Cell:0} full_in_s={p.SecondsToFull():0.0} bolts={b.Laser.Sent} bolts_R={r.Bolts} bolts_L={l.Bolts} outlets={r.Outlets} free_R={(r.Free ? 1 : 0)} free_L={(l.Free ? 1 : 0)} yaw_R={r.Yaw:0.00} pitch_R={r.Pitch:0.00} yaw_L={l.Yaw:0.00} pitch_L={l.Pitch:0.00} drag_kN={b.drag / 1000f:0.0} target={(b.aimAt != null && b.aimAt.definition != null ? b.aimAt.definition.jsonKey : "none")} aiming={m.Aim} lead_m={Ahead(m):0.0} split={(ReferenceEquals(r.Mark, l.Mark) ? 0 : 1)} target_R={NameOf(r.Mark.Unit)} target_L={NameOf(l.Mark.Unit)} lead_R={Ahead(r.Mark):0.0} lead_L={Ahead(l.Mark):0.0} locked_targets={b.craft.weaponManager?.GetTargetList().Count ?? 0} fired={n?.Fired ?? 0} hits={n?.Hits ?? 0} faded={n?.Faded ?? 0} held_back={n?.Held ?? 0} flying={n?.Flying ?? 0} last_end_m={n?.LastEnd ?? 0f:0.00} last_hit_m={n?.LastHit ?? 0f:0.0} claims_yes={b.Laser.Record.Yes} claims_no={b.Laser.Record.No} claims_waited={b.Laser.Waited} entries={b.Laser.Record.Entries} entries_left={b.Laser.Record.Left} burst={(b.Laser.Clock.Burst ? 1 : 0)} aim={(b.aimLeft ? "L" : "R")} lost_R={(b.Lost(0) ? 1 : 0)} lost_L={(b.Lost(1) ? 1 : 0)} colour={c.r:0};{c.g:0};{c.b:0} size={TritonBolts.Size:0.00} flash={TritonFlash.Muzzle:0.00} supply_kJ={b.craft.GetPowerSupply()?.GetChargeKJ() ?? -1f:0} visibility={b.craft.GetVisibility():0} last_bolt_s={Time.timeSinceLevelLoad - b.Laser.LastBolt:0.0} readout=\"{b.Hud?.Card ?? "none"}\" hud_3d=\"{HelionHud.Physical()}\" said=\"{HelionHud.Said()}\" doors={b.doors} held={(b.held ? 1 : 0)}");
        }
    }
}
