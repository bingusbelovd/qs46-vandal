using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using QS46Vandal.Runtime;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The Helion's two heads: how they come out of the side doors and go back, where they look, and when they may fire. The pattern is <see cref="GunBay"/>: it sits on the mount's prefab, runs on every machine and reads only what the game already sends round, the
    /// selected station, the turret's target, the gear, "this station fires". So it needs no messages of its own.
    /// The game's Turret aims a chain of empty nodes that nobody sees; the station, the reticle and the computer pilots live from it. That chain stands at the head that has the target in its field. Each of the two visible heads turns by itself towards the same point.
    /// Only the machine that flies asks whether a head is on its target and has a free way. A small error of the others must not swallow a pulse.
    /// </summary>
    [DefaultExecutionOrder(50)]     // after Turret and BayDoor of the same physics step, before HelionLaser
    internal sealed class HelionBay : MonoBehaviour
    {
        internal static readonly List<HelionBay> Live = new List<HelionBay>();

        /// <summary>N: how hard the heads outside hold this aircraft back now, on the machine that flies it.</summary>
        internal static float Braking(Aircraft a)
        {
            foreach (HelionBay b in Live) if (b.craft == a) return b.drag;
            return 0f;
        }

        /// <summary>The Helion of an aircraft, or null.</summary>
        internal static HelionBay Of(Unit u)
        {
            foreach (HelionBay b in Live) if (ReferenceEquals(b.craft, u)) return b;
            return null;
        }

        /// <summary>Private members of the game, apart, so that a renamed one throws inside Guard.Run, with its name.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<Weapon, Hardpoint> Hardpoint = AccessTools.FieldRefAccess<Weapon, Hardpoint>(Game.Need(typeof(Weapon), "hardpoint"));
            public static readonly AccessTools.FieldRef<Turret, Weapon> AimSafety = AccessTools.FieldRefAccess<Turret, Weapon>(Game.Need(typeof(Turret), "aimSafetyWeapon"));
            public static readonly AccessTools.FieldRef<Turret, bool> Manual = AccessTools.FieldRefAccess<Turret, bool>(Game.Need(typeof(Turret), "manual"));
            public static readonly AccessTools.FieldRef<Turret, Vector3> View = AccessTools.FieldRefAccess<Turret, Vector3>(Game.Need(typeof(Turret), "manualVector"));
        }

        /// <summary>One arm with its head.</summary>
        private sealed class Side
        {
            private readonly Transform arm, level, yoke, head;
            private readonly Quaternion armRest, levelRest, yokeRest, headRest;
            private readonly float swing, inboard, outboard, stop, nod;
            private readonly int out_;
            public readonly Transform Lens;
            /// <summary>degrees from straight ahead, right and up are positive</summary>
            public float Yaw, Pitch;
            /// <summary>InField: the point lies where this head may fire at all. Near: there or a hair beside it. Free: the head looks at it and nothing of our own is in the way.</summary>
            public bool InField, Near, Free;
            public int Pulses;

            public Side(bool right, Transform arm, Transform level, Transform yoke, Transform head, Transform lens, HelionSettings set)
            {
                this.arm = arm; this.level = level; this.yoke = yoke; this.head = head; Lens = lens; out_ = right ? 1 : -1;
                armRest = arm.localRotation; levelRest = level.localRotation; yokeRest = yoke.localRotation; headRest = head.localRotation;
                swing = out_ * set.swingDegrees; inboard = set.inboard; outboard = set.outboard; stop = set.stop; nod = set.pitch;
            }

            /// <summary>turned: 0 to 1 of the swing. The second joint turns back by the same angle, so the head looks at the nose all the way.</summary>
            public void Pose(float turned)
            {
                arm.localRotation = armRest * Quaternion.Euler(0f, turned * swing, 0f);
                level.localRotation = levelRest * Quaternion.Euler(0f, -turned * swing, 0f);
            }

            /// <summary>The way to a point as seen from this head. Lens and both axes lie on one line, so its angles are those of the head. Says also whether the point is in the field.</summary>
            public Vector2 To(Vector3 point)
            {
                Vector3 d = Quaternion.Inverse(level.rotation * yokeRest) * (point - head.position);
                var a = new Vector2(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, Mathf.Atan2(d.y, Mathf.Sqrt(d.x * d.x + d.z * d.z)) * Mathf.Rad2Deg);
                float side = a.x * out_;
                InField = side >= -inboard && side <= outboard && Mathf.Abs(a.y) <= nod;
                Near = side >= -inboard - Beside && side <= outboard + Beside && Mathf.Abs(a.y) <= nod + Beside;
                return a;
            }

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

        /// <summary>degrees: so close to the line a head must be before a pulse leaves</summary>
        private const float Gate = .3f;
        /// <summary>degrees outside its field to which a head still sends a pulse that was committed: a small error of aim, on the host too, must not swallow a good one</summary>
        private const float Beside = 3f;
        /// <summary>degrees past the middle before the invisible turret goes over to the other head; s after a pulse in which it stays</summary>
        private const float Over = 5f, Still = .11f;
        /// <summary>m: so far ahead our own aircraft may not be in the way</summary>
        private const float Hull = 200f;
        /// <summary>m behind the face of our own propeller's disc from where one looks on, see Meets</summary>
        private const float Skin = .01f;
        /// <summary>of the twin guns' drag</summary>
        private const float Drag = .65f;

        private HelionSettings set;
        private Turret turret;
        private Side[] sides = new Side[0];
        private readonly HelionBeam[] beams = new HelionBeam[2];
        private int next;                                    // the head whose turn it is
        private Aircraft craft;
        private Hardpoint hardpoint;
        private WeaponStation station;
        private SideDoors doors;
        private Action step, draw, think, tellPlayer;
        private float way, until = -1f, drawn = -1f;          // s along the way out; the way in is the same backwards
        private bool held;                                    // test call "helion out"
        private bool chosen, tell;                            // see Tell
        private readonly Latecomers latecomers = new Latecomers();
        private float drag, asked = -9f, refusedAt = -9f;     // N, see OutsideDrag; trigger pulled, also while folded
        private bool refused, gone;
        private Vector3 aimRest;
        private bool aimLeft;
        private Aim aim;
        private Vector3 point;
        private Unit aimAt;                                   // what the turret has; the part of it the beam is on, and the pulses sent there
        private Transform part;
        private UnitPart partOf;
        private int atPart;
        private readonly bool[] lose = new bool[2], hasWing = new bool[2];      // test call "helion lose"
        private readonly UnitPart[] wings = new UnitPart[2];
        internal HelionAi Ai { get; private set; }

        internal HelionLaser Laser { get; private set; }
        internal HelionSounds Sounds { get; private set; }
        internal HelionHud Hud { get; private set; }
        internal Aircraft Craft => craft;
        internal WeaponStation Station => station;
        internal Turret Turret => turret;
        internal HelionSettings Set => set;
        internal HelionPower Power => Laser.Power;
        /// <summary>0 folded, 1 out; Ready = out, unlocked, may fire when on target</summary>
        internal float Share => set != null && set.swing > 0f ? way / set.swing : 0f;
        internal bool Ready { get; private set; }
        internal bool Runs => craft != null && !gone;
        internal bool Free(int side) => sides[side].Free;
        /// <summary>Can this head send a pulse to the point at all? Not to a target the player has just picked beside or behind the aircraft.</summary>
        internal bool Reaches(int side) => sides[side].Near;
        /// <summary>This side is gone for good: the inner wing part beside it is off, and the head with it dark.</summary>
        internal bool Lost(int side) => lose[side] || hasWing[side] && (wings[side] == null || wings[side].IsDetached());
        internal Transform LensOf(int side) => sides[side].Lens;
        internal HelionBeam BeamOf(int side) => beams[side] ??= new HelionBeam(sides[side].Lens);

        // ------------------------------------------------------------------------------------------------ the mount

        /// <summary>
        /// From Plugin.OnBundleReady, before the first aircraft exists: every mount with HelionSettings gets its laser. The mount kit can only build a turret with a Gun; that one never fires and goes here, with what came with it. Light needs no lead, but the kit
        /// does not let through a muzzle velocity that says so, so it is set here too.
        /// </summary>
        internal static void Install()
        {
            int done = 0;
            foreach (WeaponMount mount in ModAssets.Mounts)
            {
                if (mount.prefab == null || !mount.prefab.TryGetComponent(out HelionSettings set)) continue;
                GameObject prefab = mount.prefab;
                Turret turret = prefab.GetComponentInChildren<Turret>(true);
                HelionLaser laser = prefab.GetComponentInChildren<HelionLaser>(true);
                Gun old = prefab.GetComponentInChildren<Gun>(true);
                string[] missing = Missing(set);
                WeaponStation[] stations = turret != null ? turret.GetWeaponStations() : null;
                if (missing.Length > 0 || mount.info == null || stations == null || stations.Length == 0 || stations[0] == null || old == null && laser == null || prefab.GetComponent<GunBaySettings>() != null || !mount.turret)
                {
                    Log.Error("helion_mount", "id", mount.jsonKey, "note", "not usable, the Helion stays off", "missing", missing.Length > 0 ? string.Join(";", missing) : "nothing", "info", mount.info != null, "turret", turret != null, "is_turret", mount.turret,
                        "stations", stations?.Length ?? 0, "gun", old != null, "gun_settings", prefab.GetComponent<GunBaySettings>() != null);
                    continue;
                }
                if (laser == null)
                {
                    GameObject node = old.gameObject; int priority = old.priority;
                    DestroyImmediate(old, true);
                    foreach (AudioSource s in prefab.GetComponentsInChildren<AudioSource>(true)) DestroyImmediate(s, true);
                    foreach (ParticleSystem p in prefab.GetComponentsInChildren<ParticleSystem>(true)) DestroyImmediate(p, true);
                    laser = node.AddComponent<HelionLaser>();
                    laser.priority = priority;
                }
                laser.info = mount.info; laser.ammo = 1; laser.Rearmable = true; laser.RequestRearmLevel = 0f;
                if (stations[0].Weapons == null) stations[0].Weapons = new List<Weapon>();
                stations[0].Weapons.Clear(); stations[0].Weapons.Add(laser);
                stations[0].WeaponInfo = mount.info;
                Stock.AimSafety(turret) = null;
                mount.info.muzzleVelocity = 3e8f;
                mount.mountName = mount.info.weaponName; mount.ammo = 1;            // the kit writes "(1 rounds)" behind it
                if (!mount.info.energy || mount.info.gun || mount.info.fireInterval != 0f) Log.Error("helion_mount", "id", mount.jsonKey, "note", "energy must be on, gun off, fireInterval 0", "energy", mount.info.energy, "gun", mount.info.gun, "interval", mount.info.fireInterval);
                if (prefab.GetComponent<HelionBay>() == null) prefab.AddComponent<HelionBay>();
                done++;
            }
            if (done == 0) Log.Warn("helion_missing", "mounts", ModAssets.Mounts.Count); else Log.Event("helion_installed", "mounts", done);
        }

        private static string[] Missing(HelionSettings s) => new (string name, Transform node)[]
        {
            ("arm", s.arm), ("level", s.level), ("yoke", s.yoke), ("head", s.head), ("lens", s.lens), ("arm2", s.arm2), ("level2", s.level2), ("yoke2", s.yoke2), ("head2", s.head2), ("lens2", s.lens2), ("aim", s.aim),
        }.Where(x => x.node == null).Select(x => x.name).Concat(s.doors == null || s.doors.Length == 0 ? new[] { "doors" } : new string[0]).Concat(s.swing <= 0f ? new[] { "swing" } : new string[0]).ToArray();

        private void Awake()
        {
            step = Step; draw = Draw;
            Guard.Run("helion_awake", () =>
            {
                set = GetComponent<HelionSettings>(); Laser = GetComponentInChildren<HelionLaser>(true); turret = GetComponentInChildren<Turret>(true);
                sides = new[] { new Side(true, set.arm, set.level, set.yoke, set.head, set.lens, set), new Side(false, set.arm2, set.level2, set.yoke2, set.head2, set.lens2, set) };
                aimRest = set.aim.localPosition;
            });
        }

        private void OnDestroy()
        {
            Live.Remove(this);
            if (!ReferenceEquals(craft, null)) craft.OnRearmUnit -= Refilled;
            foreach (HelionBeam b in beams) b?.Destroy();
        }

        private void FixedUpdate() => Guard.Run("helion_bay", step);

        private void LateUpdate() { if (craft != null) Guard.Run("helion_draw", draw); }

        private void Draw()
        {
            float now = Time.timeSinceLevelLoad;
            foreach (HelionBeam b in beams) b?.Draw(now);
            Sounds?.Frame(gone || Laser.Clock.Burst ? 0f : Power.Flow);
        }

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
            if (!a.IsServer && a.TryGetComponent(out ConvertNet net)) net.Learn(Laser.Power);
            a.OnRearmUnit += Refilled;
            Guard.Run("helion_wings", Wings);
            if (a.networked) Guard.Run("helion_sounds", () => Sounds = HelionSounds.Make(a, transform, set.lens, set.lens2));      // not the one on show in the loadout menu: it is silent and has no engine sound to follow
            Guard.Run("helion_ai", () => { Ai = new HelionAi(this); think = Ai.Step; });
            Guard.Run("helion_hud", () => { Hud = new HelionHud(this); tellPlayer = Hud.Step; });
            return true;
        }

        /// <summary>Mounts have no hit points in this game. What stands for "one arm is shot off" is the inner wing part beside it, whose loss every machine sees.</summary>
        private void Wings()
        {
            AircraftDriver driver = Airframe.DriverOf(craft);
            IEnumerable<UnitPart> all = driver != null ? driver.All<UnitPart>() : craft.GetComponentsInChildren<UnitPart>(true).ToList();
            foreach (UnitPart p in all)
                if (p != null && (p.name == "wing1_R" || p.name == "wing1_L")) { int i = p.name == "wing1_R" ? 0 : 1; wings[i] = p; hasWing[i] = true; }
            if (!hasWing[0] || !hasWing[1]) Log.Warn("helion_wings", "note", "part not found, that head cannot be lost", "right", hasWing[0], "left", hasWing[1]);
        }

        /// <summary>The event of a finished rearming comes on every machine. Nothing is put in that has a mass or a price: capacitors charged, the cell hot again.</summary>
        private void Refilled() => Guard.Run("helion_rearm", () =>
        {
            Laser.ammo = 1; Power.Fill();
            Log.Event("helion_rearmed", "id", craft.persistentID.Id, "bank", Power.Bank, "store", Power.Cell);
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

            bool ready = want && way >= set.swing && open;
            if (ready != Ready)
            {
                Ready = ready;
                Log.Event("helion_bay", "ready", ready, "share", Share, "id", craft.persistentID.Id, "local", craft.LocalSim, "bank", Power.Bank, "store", Power.Cell);
                if (ready) Sounds?.Charge();
            }
            turret.SetStowed(!ready);                                                                       // stowed: does not aim, and engage-at-will does not fire
            Look();
            Follow(ready, dt);
            Stand();
            bool reloading = !ready || Power.Locked;
            if (station.Reloading != reloading) { station.Reloading = reloading; station.Updated(); }        // the game's own reload circle and bar show the way out and the lock; set anew in every step, a rearming clears it

            Tell();
            if (craft.LocalSim && think != null) Guard.Run("helion_ai", think);
            if (tellPlayer != null && GameManager.IsLocalAircraft(craft)) Guard.Run("helion_hud", tellPlayer);
        }

        /// <summary>
        /// Sends the player's targets round again, the way the game does when they change. Not selected, the heads get their targets from HelionAi. So when the player takes the Helion, the others would go on aiming at that, and the host's pulses, which do the
        /// damage, would miss. At the start of a burst it is for those who joined later: nobody tells them the target.
        /// </summary>
        private void Tell()
        {
            if (!GameManager.IsLocalAircraft(craft) || craft.weaponManager == null) return;
            bool mine = craft.weaponManager.currentWeaponStation == station;
            if (latecomers.Tell(craft) || mine && (tell || !chosen)) craft.weaponManager.TargetListChanged();
            chosen = mine; tell = false;
        }

        /// <summary>m/s, the limits of the twin guns, for the same reasons (GunBay.Unasked, Alone, Fastest).</summary>
        private const float Unasked = 125f, Alone = 100f, Fastest = 236f;

        private bool Wanted()
        {
            bool player = craft.Player != null && craft.weaponManager != null, selected = player && craft.weaponManager.currentWeaponStation == station;
            float more = craft.LocalSim ? 0f : 10f;           // the others measure the speed a little differently; heads folded only there would swallow the pulses, heads out only there do no harm
            if (player && way <= 0f && craft.speed > Fastest + more)
            {
                if (selected && (!refused || asked > refusedAt + 3f)) { refused = true; refusedAt = Time.timeSinceLevelLoad; HelionHud.Say(craft, "SLOW TO " + QS46Vandal.Hud.Speed(Fastest) + " FOR LASER"); }      // once, and again when the trigger is pulled
                refused &= selected;
                return false;
            }
            refused = false;
            Unit t = turret.GetTarget();
            if (selected && (craft.weaponStations.Count > 1 || craft.speed < Alone + more || t != null || Time.timeSinceLevelLoad - Mathf.Max(Laser.LastPulse, asked) < set.lingering)) return true;
            if (t == null || t.disabled || t.NetworkHQ == craft.NetworkHQ) return false;
            if (player)
            {
                if (!(t is Missile) || way <= 0f && craft.speed > Unasked + more) return false;               // it brakes, and nobody has asked for a brake: not selected, only a missile brings it out
                if (GameManager.IsLocalAircraft(craft) && SceneSingleton<CombatHUD>.i != null && !SceneSingleton<CombatHUD>.i.turretAutoControl) return false;    // "hold fire"
            }
            return (t.transform.position - transform.position).sqrMagnitude < HelionPower.End * HelionPower.End;
        }

        // ------------------------------------------------------------------------------------------------ the way out and in

        private void Move(bool outward, float dt)
        {
            if (outward)
            {
                doors.Hold(Mathf.Max(.1f, 3f * dt));
                if (way < set.swing && doors.AsAfter(set.doorLead + way)) { if (way <= 0f) Sounds?.Arm(); way = Mathf.Min(way + dt, set.swing); }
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

        /// <summary>
        /// The point both heads look at. A missile: its middle. Everything else: one of its parts, another one after every nine pulses; the count goes on from burst to burst and begins anew only with a new target. A target our side does not see any more:
        /// where it was last known. No target: along the pilot's view, as with every turret of the game.
        /// </summary>
        private void Look()
        {
            Unit t = turret.GetTarget();
            if (!ReferenceEquals(t, aimAt))
            {
                if (Laser.Clock.Burst && t != null && !ReferenceEquals(aimAt, null)) Laser.Switched();       // not for a first target: that is how one who joined late learns it
                aimAt = t; part = null; atPart = 0; Laser.SetTarget(t);
            }
            aim = Aim.None;
            if (t == null)
            {
                Vector3 view = Stock.View(turret);
                if (!Stock.Manual(turret) || view.sqrMagnitude < .01f) return;
                point = set.aim.position + view.normalized * HelionPower.Far;
                aim = Aim.View;
                return;
            }
            if (t.disabled) return;
            FactionHQ hq = craft.NetworkHQ;
            if (hq != null && !hq.IsTargetBeingTracked(t))
            {
                if (!hq.TryGetKnownPosition(t, out GlobalPosition known)) return;
                point = known.ToLocalPosition();
            }
            else if (t is Missile) point = t.transform.position;
            else
            {
                if (part == null || atPart >= HelionLaser.AtOnePart || partOf != null && partOf.IsDetached())
                {
                    part = t.partLookup != null && t.partLookup.Count > 0 ? t.GetRandomPart() : t.transform;
                    partOf = part.GetComponent<UnitPart>(); atPart = 0;
                }
                point = part.position;
            }
            aim = Aim.Target;
        }

        /// <summary>Is there something to look at, and where? A place in the world as it stands now.</summary>
        internal bool Point(out Vector3 at) { at = point; return aim != Aim.None; }

        private void Follow(bool ready, float dt)
        {
            for (int i = 0; i < 2; i++)
            {
                Side s = sides[i];
                Vector2 to = aim != Aim.None ? s.To(point) : Vector2.zero;
                if (aim == Aim.None) s.InField = s.Near = false;
                bool lost = Lost(i), stays = ready && (lost || aimAt != null && aim == Aim.None);           // a head that is lost hangs still; one whose target has just been destroyed waits where it is for the next
                if (!stays) s.Turn(ready ? to : Vector2.zero, set.yawRate * dt, set.pitchRate * dt);
                s.Free = craft.LocalSim && ready && !lost && s.InField && Vector3.Angle(s.Lens.forward, point - s.Lens.position) < Gate && !Blocked(s);
            }
        }

        /// <summary>The first thing in the way, up to 200 m, is our own aircraft.</summary>
        private bool Blocked(Side s)
        {
            Vector3 from = s.Lens.position;
            if (!Meets(from, (point - from).normalized, Mathf.Min(Hull, (point - from).magnitude), out RaycastHit hit)) return false;
            IDamageable d = hit.collider.GetComponent<IDamageable>();
            return d != null ? ReferenceEquals(d.GetUnit(), craft) : hit.collider.transform.IsChildOf(craft.transform);
        }

        /// <summary>
        /// What a pulse meets first. In slow flight, the nacelles half way, our own propeller turns between a lens and a target far to the side. The game has a disc there, a trigger, that stops every ray and is no part that could be hit.
        /// The pulse goes through between the blades to what is behind: nacelle, wing or target.
        /// </summary>
        internal bool Meets(Vector3 from, Vector3 dir, float far, out RaycastHit hit)
        {
            float past = 0f;
            for (int discs = 0; ; discs++)
            {
                if (!Physics.Raycast(from + dir * past, dir, out hit, far - past, ~(int)PhysicsLayers.ExclusionZonesMask)) return false;
                hit.distance += past;
                if (discs == 8 || hit.distance + Skin >= far || !OwnDisc(hit.collider)) return true;
                past = hit.distance + Skin;            // from inside, a ray does not meet the disc again
            }
        }

        private bool OwnDisc(Collider c)
        {
            Conversion v = c.isTrigger ? Conversion.Of(craft) : null;
            if (v != null) foreach (RotorUnit r in v.Rotors) if (r.Prop != null && ReferenceEquals(Game.PropDisc(r.Prop), c)) return true;
            return false;
        }

        /// <summary>Puts the invisible turret to the head on whose side the point lies. Not at the middle, where it would jump to and fro, and not during a pulse.</summary>
        private void Stand()
        {
            if (aim == Aim.None || Time.timeSinceLevelLoad - Laser.LastPulse < Still) return;
            Vector3 d = transform.InverseTransformDirection(point - transform.position);
            float angle = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            if (aimLeft ? angle < Over : angle > -Over) return;
            aimLeft = !aimLeft;
            set.aim.localPosition = new Vector3(aimLeft ? -aimRest.x : aimRest.x, aimRest.y, aimRest.z);
        }

        // ------------------------------------------------------------------------------------------------ for HelionLaser

        /// <summary>s: a burst that begins sooner after the last pulse goes on in turn. The others do not always see the trigger let go for so short a time, and count one burst where this machine counts two; the heads must be the same for both.</summary>
        private const float Again = .45f;

        /// <summary>The first pulse of a burst: every burst begins on the right, after a pause.</summary>
        internal void Begin()
        {
            if (Time.timeSinceLevelLoad - Laser.LastPulse > Again) next = 0;
            tell |= Time.timeSinceLevelLoad - Laser.LastPulse > 3f;
        }

        /// <summary>Which head sends this pulse. In turn; the other takes it when this one may not. The machine that flies knows what a head sees; the others look only at the field.</summary>
        internal int Take(bool flies)
        {
            int side = next, other = 1 - side;
            next = other;
            if (Lost(side) || !Lost(other) && (flies ? !sides[side].Free && sides[other].Free : !sides[side].InField && sides[other].InField)) side = other;
            if (aim == Aim.Target) atPart++;
            sides[side].Pulses++;
            return side;
        }

        internal void Emptied() { if (GameManager.IsLocalAircraft(craft)) Hud?.Emptied(); }

        /// <summary>The aircraft is gone, or the part the mount hangs on. What is outside stays there, and the doors do not close through it. No light, no sound.</summary>
        private void Gone()
        {
            gone = true; Ready = held = false; drag = 0f; aim = Aim.None;
            Laser.Off();
            foreach (HelionBeam b in beams) b?.Off();
            Sounds?.Off();
            if (way > 0f) doors.Hold(600f);
            Log.Event("helion_gone", "id", craft.persistentID.Id, "share", Share);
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
                HelionLaser laser = HelionLaser.Of(__instance.currentWeaponStation);
                if (laser is null || laser.Bay is null) return;
                laser.Bay.asked = Time.timeSinceLevelLoad;
            }
        }

        /// <summary>
        /// The game says "this station fires" whenever the trigger is through, also when the weapon does nothing. The others would count pulses that never left. So with no burst running, and a first pulse not possible, the game gets no further.
        /// </summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.Fire))]
        private static class Trigger
        {
            private static bool Prefix(WeaponStation __instance, Unit owner)
            {
                if (Live.Count == 0) return true;
                HelionLaser laser = HelionLaser.Of(__instance);
                if (laser is null || owner == null || !owner.LocalSim) return true;
                try { return laser.May(); }
                catch (Exception e) { Guard.Caught("helion_trigger", e); return false; }
            }
        }

        // ------------------------------------------------------------------------------------------------ for the stores panel

        /// <summary>For the box of one head: LOST, CHARGING while the bank is locked, READY when it is full, else the percent.</summary>
        internal string WordOf(int side) => gone || Lost(side) ? "LOST" : Power.Locked ? "CHARGING" : Hud != null && Hud.Percent < 100 ? Hud.PercentWord : "READY";

        // ------------------------------------------------------------------------------------------------ test calls

        /// <summary>
        /// For Plugin.TestCall. "helion" describes; "helion out" holds the heads outside for pictures, also on the ground, but does not unlock them, "helion in" lets them in again; "helion set" bank and store as shares of 0 to 1; "helion lose" one side;
        /// "helion pulse" n pulses of one side for pictures, without damage. Of the given aircraft, or with "other" of the newest one that is not flown here. "night_vision" switches that over, for pictures as well.
        /// </summary>
        public static string Test(Aircraft craft, string call, Newtonsoft.Json.Linq.JObject a)
        {
            HelionBay b = (bool?)a["other"] ?? false ? Live.LastOrDefault(x => x.craft != null && !GameManager.IsLocalAircraft(x.craft)) : craft != null ? craft.GetComponentInChildren<HelionBay>(true) : null;
            if (b == null) return "no helion on board";
            if (b.craft == null) return "helion not ready";
            int i = (string)a["side"] == "L" ? 1 : 0;
            switch (call)
            {
                case "helion out": b.held = true; break;
                case "helion in": b.held = false; break;
                case "helion set": b.Power.Set((double?)a["bank"], (double?)a["store"]); break;
                case "helion lose": b.lose[i] = true; break;
                case "helion pulse": b.Laser.Show(i, (int?)a["n"] ?? 1); break;
            }
            if ((bool?)a["night_vision"] ?? false) NightVision.Toggle();
            if (a["hud_weapons"] != null) PlayerSettings.hudWeapons = (int)a["hud_weapons"];                 // in memory only, the setting is not saved: 0 shows the weapon in the HUD, 1 (the game's default) in the panel
            HelionPower p = b.Power; Side r = b.sides[0], l = b.sides[1];
            return FormattableString.Invariant($"helion share={b.Share:0.00} ready={(b.Ready ? 1 : 0)} locked={(p.Locked ? 1 : 0)} bank={p.Bank:0} store={p.Cell:0} full_in_s={p.SecondsToFull():0.0} side={(b.next == 0 ? "R" : "L")} pulses_R={r.Pulses} pulses_L={l.Pulses} free_R={(r.Free ? 1 : 0)} free_L={(l.Free ? 1 : 0)} yaw_R={r.Yaw:0.0} pitch_R={r.Pitch:0.0} yaw_L={l.Yaw:0.0} pitch_L={l.Pitch:0.0} drag_kN={b.drag / 1000f:0.0} target={(b.aimAt != null && b.aimAt.definition != null ? b.aimAt.definition.jsonKey : "none")} hits={b.Laser.Hits} own_hits={b.Laser.Own} fire_dealt={b.Laser.Dealt:0.00} burst={(b.Laser.Clock.Burst ? 1 : 0)} aim={(b.aimLeft ? "L" : "R")} lost_R={(b.Lost(0) ? 1 : 0)} lost_L={(b.Lost(1) ? 1 : 0)} supply_kJ={b.craft.GetPowerSupply()?.GetChargeKJ() ?? -1f:0} visibility={b.craft.GetVisibility():0} struck={b.Laser.Struck} last_pulse_s={Time.timeSinceLevelLoad - b.Laser.LastPulse:0.0} readout=\"{b.Hud?.Card ?? "none"}\" hud_3d=\"{HelionHud.Physical()}\" said=\"{HelionHud.Said()}\" doors={b.doors} held={(b.held ? 1 : 0)}");
        }
    }
}
