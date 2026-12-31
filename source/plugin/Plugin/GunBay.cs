using System;
using System.Collections.Generic;
using HarmonyLib;
using QS46Vandal.Runtime;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The gun of the Combined bay lies on an arm behind the right doors, that of the twin version has a mirror image behind the left ones. The arm turns about the vertical and carries it out, a second joint turns back by the same angle, so the gun looks at the nose all the way, and
    /// at the end a sled runs gun and barrel forward. This component sits on the mount's prefab and runs on every machine from things the game already sends round: the selected station, the turret's target, gear,
    /// ammunition and the shots themselves. So it needs no messages of its own.
    /// Order out: doors, arm, sled, then the turret may aim, then the trigger works. Order in: trigger off, barrel to the middle, sled and arm, doors.
    /// It also takes care of the recoil: the push goes through the middle of the aircraft instead of the gun a metre and a half to the side, so the nose stays where it points; the counter-mass runs against the barrel.
    /// Two guns: for the game they are one Gun with one Turret, the right one. The barrels take turns. Each machine in a network game keeps its own turn: the count of rounds left would do as well, but the server
    /// corrects it after every burst, and the same barrel would then fire twice. The left gun follows the turret and points at the same spot.
    /// </summary>
    [DefaultExecutionOrder(50)]     // after Turret, Gun and BayDoor of the same physics step
    internal sealed class GunBay : MonoBehaviour
    {
        internal static readonly Dictionary<Gun, GunBay> Live = new Dictionary<Gun, GunBay>();
        /// <summary>Seconds since this aircraft's gun last fired, on every machine.</summary>
        internal static float Quiet(Aircraft a)
        {
            float s = float.MaxValue;
            foreach (GunBay b in Live.Values) if (b.craft == a) s = Mathf.Min(s, Time.timeSinceLevelLoad - b.lastShot);
            return s;
        }
        /// <summary>N: how hard the guns outside hold this aircraft back now, on the machine that flies it.</summary>
        internal static float Braking(Aircraft a)
        {
            foreach (GunBay b in Live.Values) if (b.craft == a) return b.drag;
            return 0f;
        }

        /// <summary>Private members of the game, apart, so that a renamed one throws inside Guard.Run, with its name.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<Weapon, Hardpoint> Hardpoint = AccessTools.FieldRefAccess<Weapon, Hardpoint>(Game.Need(typeof(Weapon), "hardpoint"));
            public static readonly AccessTools.FieldRef<Turret, Weapon> AimSafety = AccessTools.FieldRefAccess<Turret, Weapon>(Game.Need(typeof(Turret), "aimSafetyWeapon"));
            public static readonly AccessTools.FieldRef<Turret, float> Traverse = AccessTools.FieldRefAccess<Turret, float>(Game.Need(typeof(Turret), "traverseAngle")), Elevation = AccessTools.FieldRefAccess<Turret, float>(Game.Need(typeof(Turret), "elevationAngle"));
            public static readonly AccessTools.FieldRef<Turret, Vector3> Aim = AccessTools.FieldRefAccess<Turret, Vector3>(Game.Need(typeof(Turret), "aimVector"));
            public static readonly AccessTools.FieldRef<Turret, AimSolver> Solver = AccessTools.FieldRefAccess<Turret, AimSolver>(Game.Need(typeof(Turret), "aimSolver"));
            public static readonly AccessTools.FieldRef<Turret, Transform> Elevator = AccessTools.FieldRefAccess<Turret, Transform>(Game.Need(typeof(Turret), "elevationTransform"));
            public static readonly AccessTools.FieldRef<Turret, float> TraverseRate = AccessTools.FieldRefAccess<Turret, float>(Game.Need(typeof(Turret), "traverseRate")), ElevationRate = AccessTools.FieldRefAccess<Turret, float>(Game.Need(typeof(Turret), "elevationRate")),
                Lowest = AccessTools.FieldRefAccess<Turret, float>(Game.Need(typeof(Turret), "minElevation")), Highest = AccessTools.FieldRefAccess<Turret, float>(Game.Need(typeof(Turret), "maxElevation"));
            public static readonly AccessTools.FieldRef<Gun, Transform> Barrel = AccessTools.FieldRefAccess<Gun, Transform>(Game.Need(typeof(Gun), "recoilTransform"));
            public static readonly AccessTools.FieldRef<Gun, Transform[]> Muzzles = AccessTools.FieldRefAccess<Gun, Transform[]>(Game.Need(typeof(Gun), "muzzles"));
            public static readonly AccessTools.FieldRef<Gun, ParticleSystem[]> Flash = AccessTools.FieldRefAccess<Gun, ParticleSystem[]>(Game.Need(typeof(Gun), "muzzleParticles"));
            public static readonly AccessTools.FieldRef<Gun, float> Impulse = Number("recoilImpulse"), Stroke = Number("recoilTravel"), Back = Number("recoilRate"), Forth = Number("recoilReturnRate");
            public static readonly AccessTools.FieldRef<Gun, int> Loaded = AccessTools.FieldRefAccess<Gun, int>(Game.Need(typeof(Gun), "bulletsLoaded")), Magazines = AccessTools.FieldRefAccess<Gun, int>(Game.Need(typeof(Gun), "maxMagazines"));

            private static AccessTools.FieldRef<Gun, float> Number(string name) => AccessTools.FieldRefAccess<Gun, float>(Game.Need(typeof(Gun), name));
        }

        /// <summary>One gun with everything that moves it.</summary>
        private sealed class Side
        {
            private readonly Transform arm, level, sled, mass, barrel;
            private readonly Quaternion armRest, levelRest;
            private readonly Vector3 sledRest, sledWay, massRest, massWay, barrelRest, barrelWay;
            private readonly float swing;
            public readonly Transform Muzzle;
            /// <summary>how the muzzle sits on its gun in the model</summary>
            public readonly Quaternion MuzzleRest;
            public readonly ParticleSystem[] Flash;
            private bool kicked;
            private float drawn = -1f;
            /// <summary>0 barrel in front, 1 at the end of its way back</summary>
            public float Recoil { get; private set; }
            public int Shots { get; private set; }

            public Side(Transform arm, Transform level, Transform sled, Transform mass, Transform barrel, Transform muzzle, ParticleSystem[] flash, GunBaySettings set, float swing, float stroke)
            {
                this.arm = arm; this.level = level; this.sled = sled; this.mass = mass; this.barrel = barrel; this.swing = swing; Muzzle = muzzle; Flash = flash; MuzzleRest = muzzle.localRotation;
                if (arm != null) armRest = arm.localRotation;
                if (level != null) levelRest = level.localRotation;
                if (sled != null) { sledRest = sled.localPosition; sledWay = sled.localRotation * Vector3.forward * set.sledTravel; }
                if (mass != null) { massRest = mass.localPosition; massWay = mass.localRotation * Vector3.forward * set.countermassTravel; }
                if (barrel != null) { barrelRest = barrel.localPosition; barrelWay = barrel.localRotation * Vector3.back * stroke; }
            }

            /// <summary>turned: 0 to 1 of the swing; run: 0 to 1 of the sled's way</summary>
            public void Pose(float turned, float run)
            {
                if (arm != null) arm.localRotation = armRest * Quaternion.Euler(0f, turned * swing, 0f);
                if (level != null) level.localRotation = levelRest * Quaternion.Euler(0f, -turned * swing, 0f);
                if (sled != null) sled.localPosition = sledRest + sledWay * run;
            }

            public void Kick() { kicked = true; Shots++; }

            /// <summary>The same way as in Gun.FixedUpdate; barrel back, counter-mass forward.</summary>
            public void Run(float back, float forth, float dt)
            {
                if (kicked || Recoil > 0f) Recoil = Mathf.Clamp01(Recoil + (kicked ? back : -forth) * dt);
                if (Recoil >= 1f) kicked = false;
                if (Recoil == drawn) return;
                drawn = Recoil;
                if (barrel != null) barrel.localPosition = barrelRest + barrelWay * Recoil;
                if (mass != null) mass.localPosition = massRest + massWay * Recoil;
            }
        }

        /// <summary>m: with nothing selected both barrels point at a spot so far ahead</summary>
        private const float Far = 1000f, Near = 20f;
        /// <summary>degrees: so close to the solver's line both barrels must be before a round leaves; the round itself then goes exactly along it (Lay)</summary>
        private const float Gate = .3f;

        private GunBaySettings set;
        private Gun gun;
        private Turret turret;
        private Side[] sides = new Side[0];
        private int next;                                   // the barrel whose turn it is
        private float yaw, pitch, astray;                    // of the second gun, degrees as in localEulerAngles; how far it still is from where it should look
        private Aircraft craft;
        private Hardpoint hardpoint;
        private WeaponStation station;
        private SideDoors doors;
        private Action step;
        private float way, wayEnd, until = -1f, push;       // s along the way out; the way in is the same backwards
        private float drawn = -1f;
        private bool held;                                   // test call "gun out"
        private bool chosen, tell;                           // see Tell
        private readonly Latecomers latecomers = new Latecomers();
        private float lastShot = -9f;
        private float drag;                                  // N, see OutsideDrag
        private float asked = -9f;                           // trigger pulled, also while folded
        private bool refused;                                // the player has been told that it is too fast
        private float refusedAt = -9f;
        private Unit seen;                                   // see FirstLook
        private float looked = -9f;
        private string word;

        /// <summary>0 folded, 1 out; Ready = out, unlocked, may shoot when on target</summary>
        internal float Share => wayEnd > 0f ? way / wayEnd : 0f;
        internal bool Ready { get; private set; }
        /// <summary>For the stores panel.</summary>
        internal int Rounds => gun != null ? gun.GetAmmoLoaded() : 0;
        internal bool Twin => sides.Length > 1;
        /// <summary>What is left for the right (0) and the left (1) barrel of two; the one whose turn it is has the odd round.</summary>
        internal int RoundsOf(int side) => (Rounds + (side == next ? 1 : 0)) / 2;
        /// <summary>The machine that shoots counts in the gun: its station is set back by the server's late answer to every shot (Unit.RpcSingleRemoteFire), so an empty one would seem to have a round again. The others know only the station's count. In automatic fire the server's count after a burst sets back both; Trigger below keeps it from coming at the start of one.</summary>
        private int Left => craft.LocalSim ? gun.ammo : station.Ammo;
        internal string Fuze => GunFuze.Word(station?.GetStationTarget());

        private void Awake()
        {
            step = Step;
            Guard.Run("gun_awake", () =>
            {
                set = GetComponent<GunBaySettings>(); gun = GetComponentInChildren<Gun>(true); turret = GetComponentInChildren<Turret>(true);
                if (gun != null) gun.Safety = true;
                Transform muzzle = Stock.Muzzles(gun)[0];
                float stroke = Stock.Stroke(gun);
                var right = new Side(set.arm, set.level, set.sled, set.countermass, Stock.Barrel(gun), muzzle, Stock.Flash(gun), set, set.swingDegrees, stroke);
                sides = set.arm2 == null || set.muzzle2 == null || set.turret2 == null || set.elevation2 == null ? new[] { right } :
                    new[] { right, new Side(set.arm2, set.level2, set.sled2, set.countermass2, set.recoil2, set.muzzle2, Copy(Stock.Flash(gun), muzzle, set.muzzle2), set, -set.swingDegrees, stroke) };
                Stock.Barrel(gun) = null;               // the game would move only this one barrel, and push at the gun, to the side of the aircraft; Fired and Side.Run below do both instead
                wayEnd = Mathf.Max(set.swing, set.sled != null ? set.sledStart * set.swing + set.sledTime : 0f, .05f);
            });
        }

        /// <summary>The flash of the first muzzle once more at the second, with the game's component that keeps the smoke in the air behind; the systems in the same order.</summary>
        private static ParticleSystem[] Copy(ParticleSystem[] flash, Transform from, Transform to)
        {
            GameObject g = Instantiate(from.gameObject, to, false);
            g.name = "flash";
            g.transform.localPosition = Vector3.zero;
            g.transform.localRotation = Quaternion.identity;
            ParticleSystem[] old = from.GetComponentsInChildren<ParticleSystem>(true), copied = g.GetComponentsInChildren<ParticleSystem>(true);
            var found = new List<ParticleSystem>();
            foreach (ParticleSystem p in flash)
            {
                int i = Array.IndexOf(old, p);
                if (i >= 0 && i < copied.Length) found.Add(copied[i]);
            }
            return found.ToArray();
        }

        private void OnDestroy() { if (!ReferenceEquals(gun, null)) Live.Remove(gun); }

        private void FixedUpdate() => Guard.Run("gun_bay", step);

        /// <summary>The hangar's copy gets a station too, but it stands on its legs, so there the gun stays locked and folded.</summary>
        private bool Attached()
        {
            if (gun == null || turret == null || set == null) { enabled = false; return false; }
            hardpoint = Stock.Hardpoint(gun);
            if (hardpoint == null || !(gun.attachedUnit is Aircraft a) || a == null) return false;
            station = turret.GetWeaponStation();
            if (station == null || !a.weaponStations.Contains(station)) return false;
            doors = new SideDoors(hardpoint);
            Stock.AimSafety(turret) = null;         // from here on only this component writes Gun.Safety; Turret.GetWeapon then answers with the same gun
            push = Stock.Impulse(gun);
            Live[gun] = this;
            craft = a;
            return true;
        }

        private void Step()
        {
            if (craft == null && !Attached()) return;
            if (turret == null || craft.disabled || hardpoint.part == null || hardpoint.part.IsDetached()) { Lost(); return; }

            float now = Time.timeSinceLevelLoad, dt = Time.fixedDeltaTime;
            bool locked = SideDoors.Grounded(craft) || station.SafetyIsOn(craft) || Left <= 0;      // gear down, on the ground, or empty
            if (!locked && Wanted()) until = now + set.lingering;
            bool want = !locked && now < until, open = doors.Open;

            Move(want || held, dt);
            drag = OutsideDrag.Push(craft, hardpoint, Share);

            bool ready = want && way >= wayEnd && open;
            Follow(ready, dt);
            bool aimed = ready && Ready;                             // aimed: ready a step ago already, so the turret has looked at its target since; until then its answer is the one from before it was folded
            if (ready != Ready)
            {
                Ready = ready;
                Log.Event("gun_bay", "ready", ready, "share", Share, "id", craft.persistentID.Id, "local", craft.LocalSim, "ammo", Left);
            }
            turret.SetStowed(!ready);                                                                       // stowed: does not aim, engage-at-will does not fire, barrel goes to the middle
            // The machine that flies the aircraft decides whether the barrel points at the target. The others only show and count its shots, so neither their own small aim error nor a swing that began a little later may swallow any.
            gun.Safety = craft.LocalSim ? !(aimed && Looking() && turret.IsOnTarget() && turret.GetAimError() < Gate && astray < Gate) : Share < .5f;
            if (station.Reloading == ready) { station.Reloading = !ready; station.Updated(); }               // "Ready()" is false while it swings: no trigger, no network traffic, the game's own reload bar shows the way

            Count();
            Tell();
            float back = Stock.Back(gun), forth = Stock.Forth(gun);
            foreach (Side s in sides) s.Run(back, forth, dt);

            if (!GameManager.IsLocalAircraft(craft)) return;
            string w = GunFuze.Word(station.GetStationTarget());
            if (!ReferenceEquals(w, word)) { word = w; station.Updated(); }                                  // the weapon panels read the text again
        }

        /// <summary>
        /// Sends the player's targets round again, the way the game does when they change. Not selected, the turret picks targets by itself, and the game then writes them over the player's list on every machine but the player's own (Unit.RpcSetStationTargets).
        /// So when the player takes the gun, the others would aim at something else, and the host's rounds, which do the damage, would miss. At the start of a burst it is for those who joined later: nobody tells them the target.
        /// </summary>
        private void Tell()
        {
            if (!GameManager.IsLocalAircraft(craft) || craft.weaponManager == null) return;
            bool mine = craft.weaponManager.currentWeaponStation == station;
            if (latecomers.Tell(craft) || mine && (tell || !chosen)) craft.weaponManager.TargetListChanged();
            chosen = mine; tell = false;
        }

        /// <summary>m/s: faster than this, guns the player has not selected stay folded; out they would brake from 180 to 126 unasked. The AI has no selection, its guns always come out for a target.</summary>
        private const float Unasked = 125f;
        /// <summary>m/s: faster than this, guns that are the only weapon aboard, so always selected, fold in while there is nothing to shoot at; a mark or the trigger brings them out.</summary>
        private const float Alone = 100f;
        /// <summary>m/s: faster than this no gun swings out, not even one the player has selected. Only a burner gets there, or a dive; the arm would come out into 3 to 5 g of wind.</summary>
        private const float Fastest = 236f;

        private bool Wanted()
        {
            bool player = craft.Player != null && craft.weaponManager != null, selected = player && craft.weaponManager.currentWeaponStation == station;
            float more = craft.LocalSim ? 0f : 10f;           // the others measure the speed a little differently; guns folded only there would swallow the shots, guns out only there do no harm
            if (player && way <= 0f && craft.speed > Fastest + more)
            {
                if (selected && (!refused || asked > refusedAt + 3f)) { refused = true; refusedAt = Time.timeSinceLevelLoad; Hud.Say(Conversion.Of(craft), "SLOW TO " + Hud.Speed(Fastest) + " FOR GUN"); }      // once, and again when the trigger is pulled
                refused &= selected;
                return false;
            }
            refused = false;
            if (selected && (craft.weaponStations.Count > 1 || craft.speed < Alone + more || station.GetStationTarget() != null || Time.timeSinceLevelLoad - Mathf.Max(lastShot, asked) < set.lingering)) return true;
            if (player && !selected && way <= 0f && craft.speed > Unasked + more) return false;
            Unit t = turret.GetTarget();                                                                     // not selected: the game's "engage at will"
            if (t != null && !ReferenceEquals(t, pick)) { pick = t; picked = Aimed; }
            if (t == null || t.disabled || t.NetworkHQ == craft.NetworkHQ) return false;
            if (GameManager.IsLocalAircraft(craft) && SceneSingleton<CombatHUD>.i != null && !SceneSingleton<CombatHUD>.i.turretAutoControl) return false;    // "hold fire"
            float reach = station.WeaponInfo.targetRequirements.maxRange * 1.1f;
            return (t.transform.position - transform.position).sqrMagnitude < reach * reach;
        }

        // ------------------------------------------------------------------------------------------------ the way out and in

        private void Move(bool outward, float dt)
        {
            if (outward)
            {
                doors.Hold(Mathf.Max(.1f, 3f * dt));
                if (way < wayEnd && doors.AsAfter(set.doorLead + Mathf.Min(way, set.swing))) way = Mathf.Min(way + dt, wayEnd);
            }
            else if (way > 0f)
            {
                if (Mathf.SmoothStep(0f, 1f, way / set.swing) > set.closeShare) doors.Hold(Mathf.Max(.1f, 3f * dt));       // later they may shut behind it
                bool centred = Mathf.Abs(Stock.Traverse(turret)) < 1f && Mathf.Abs(Stock.Elevation(turret)) < 1f && Mathf.Abs(yaw) < 1f && Mathf.Abs(pitch) < 1f, still = true;
                foreach (Side s in sides) still &= s.Recoil < .02f;
                if ((centred || way < wayEnd) && still) way = Mathf.Max(way - dt, 0f);
            }
            if (way != drawn) Pose();
        }

        private void Pose()
        {
            drawn = way;
            float turned = Mathf.SmoothStep(0f, 1f, way / Mathf.Max(set.swing, .01f)), run = Mathf.SmoothStep(0f, 1f, (way - set.sledStart * set.swing) / Mathf.Max(set.sledTime, .01f));
            foreach (Side s in sides) s.Pose(turned, run);
        }

        /// <summary>
        /// The second gun looks at the spot the first one points at, as far away as the target is; lead, drop and the game's own corrections are all in the way the first one points. Not ready: back to the middle, like Turret.StowForward.
        /// </summary>
        private void Follow(bool aim, float dt)
        {
            if (sides.Length < 2) return;
            float wantYaw = 0f, wantPitch = 0f;
            if (aim)
            {
                Transform first = Stock.Elevator(turret);
                Unit t = turret.GetTarget();
                float range = t != null ? Mathf.Max((t.transform.position - first.position).magnitude, Near) : Far;
                Vector3 to = set.turret2.parent.InverseTransformDirection(first.position + first.forward * range - set.elevation2.position);
                wantYaw = Mathf.Clamp(Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg, -set.traverse2, set.traverse2);
                wantPitch = Mathf.Clamp(-Mathf.Atan2(to.y, Mathf.Sqrt(to.x * to.x + to.z * to.z)) * Mathf.Rad2Deg, -Stock.Highest(turret), -Stock.Lowest(turret));
            }
            // twice as fast as the first, which it follows: it then never lags behind
            float newYaw = Mathf.MoveTowards(yaw, wantYaw, 2f * Stock.TraverseRate(turret) * dt), newPitch = Mathf.MoveTowards(pitch, wantPitch, 2f * Stock.ElevationRate(turret) * dt);
            astray = Mathf.Abs(newYaw - wantYaw) + Mathf.Abs(newPitch - wantPitch);
            if (newYaw != yaw) set.turret2.localEulerAngles = new Vector3(0f, newYaw, 0f);
            if (newPitch != pitch) set.elevation2.localEulerAngles = new Vector3(newPitch, 0f, 0f);
            yaw = newYaw; pitch = newPitch;
        }

        // ------------------------------------------------------------------------------------------------ recoil, rounds

        /// <summary>Just before a round leaves: which barrel, its flash, its recoil.</summary>
        private void Fired()
        {
            float now = Time.timeSinceLevelLoad;
            tell |= now - lastShot > 3f;
            lastShot = now;
            int side = next == 1 && Walled() ? 0 : next;
            Side s = sides[side];
            next = (next + 1) % sides.Length;
            Transform[] muzzles = Stock.Muzzles(gun);
            if (!ReferenceEquals(muzzles[0], s.Muzzle)) { muzzles[0] = s.Muzzle; Stock.Flash(gun) = s.Flash; }
            Lay(s, side);
            s.Kick();
            if (craft.LocalSim && push > 0f && craft.rb != null) craft.rb.AddForce(-push * s.Muzzle.forward, ForceMode.Impulse);       // at the centre of mass: no turning
        }

        /// <summary>
        /// A target whose place our side does not know (any more): the solver then answers with nothing at all, the game leaves the barrel where it was and "on target" as it was, and the angle to an empty line is 0. The gun would fire at where
        /// the nose happens to point.
        /// </summary>
        private bool Looking() => turret.GetTarget() == null || Stock.Aim(turret).sqrMagnitude > 1f;

        /// <summary>
        /// Turns the muzzle, not the barrel, onto the solver's line for this one round, by at most the gate. It takes out the small steps in which the turret turns and, for the left gun, the physics step by which it is late.
        /// </summary>
        private void Lay(Side s, int side)
        {
            Transform first = Stock.Elevator(turret), barrel = side == 0 ? first : set.elevation2;
            s.Muzzle.localRotation = s.MuzzleRest;
            Vector3 to = Stock.Aim(turret);
            Unit t = turret.GetTarget();
            if (!Ready || t == null || to.sqrMagnitude < 1e-6f) return;
            if (side == 1) to = first.position + to.normalized * Mathf.Max((t.transform.position - first.position).magnitude, Near) - barrel.position;
            Vector3 way = Vector3.RotateTowards(barrel.forward, to.normalized, Gate * Mathf.Deg2Rad, 0f);
            s.Muzzle.rotation = Quaternion.FromToRotation(barrel.forward, way) * s.Muzzle.rotation;
        }

        /// <summary>The solver of another turret of ours that shall have the same first look, and what it saw last.</summary>
        internal sealed class Eye { public AimSolver Solver; public Unit Seen; public float Looked = -9f; }
        internal static readonly List<Eye> Eyes = new List<Eye>();

        /// <summary>
        /// The game takes the target's acceleration from its speed one physics step ago, and keeps that speed when the target changes or while the turret was folded. The first step then sees a jump, and the lead is far off for about a second
        /// and a half, the more the longer the round flies: with a helicopter crossing at 60 m/s, 2 km away, up to 200 m. At its first look at a target our solver starts from the target's own speed. All other turrets of the game stay as they are.
        /// The Triton's turret has the same trouble and hands in its solver as an <see cref="Eye"/>.
        /// </summary>
        [HarmonyPatch(typeof(AimSolver), nameof(AimSolver.GetAimVector))]
        private static class FirstLook
        {
            private static void Prefix(AimSolver __instance, Unit ___currentTarget, ref Vector3 ___targetVelPrev, ref Vector3 ___targetAccelSmoothed, ref Vector3 ___targetAccelSmoothingVel, ref float ___lastSim)
            {
                if (Live.Count == 0 && Eyes.Count == 0 || ___currentTarget == null) return;
                try
                {
                    foreach (Eye e in Eyes)
                    {
                        if (!ReferenceEquals(e.Solver, __instance)) continue;
                        if (ReferenceEquals(e.Seen, ___currentTarget) && Time.timeSinceLevelLoad - e.Looked <= .1f) return;
                        ___targetVelPrev = ___currentTarget.rb != null && ___currentTarget.speed >= 1f ? ___currentTarget.rb.linearVelocity : Vector3.zero;
                        ___targetAccelSmoothed = ___targetAccelSmoothingVel = Vector3.zero;
                        ___lastSim = -100f;
                        return;
                    }
                    foreach (GunBay b in Live.Values)
                    {
                        if (b.turret == null || !ReferenceEquals(Stock.Solver(b.turret), __instance)) continue;
                        if (ReferenceEquals(b.seen, ___currentTarget) && Time.timeSinceLevelLoad - b.looked <= .1f) return;
                        ___targetVelPrev = ___currentTarget.rb != null && ___currentTarget.speed >= 1f ? ___currentTarget.rb.linearVelocity : Vector3.zero;      // the solver's own rule
                        ___targetAccelSmoothed = ___targetAccelSmoothingVel = Vector3.zero;
                        ___lastSim = -100f;
                        return;
                    }
                }
                catch (Exception e) { Guard.Caught("gun_first_look", e); }
            }

            // An empty answer: our side does not know where the target is, the solver has not looked at it. Its first look is still to come.
            private static void Postfix(AimSolver __instance, Unit ___currentTarget, Vector3 __result)
            {
                if (Live.Count == 0 && Eyes.Count == 0 || __result == Vector3.zero) return;
                foreach (Eye e in Eyes) if (ReferenceEquals(e.Solver, __instance)) { e.Seen = ___currentTarget; e.Looked = Time.timeSinceLevelLoad; return; }
                foreach (GunBay b in Live.Values)
                    if (b.turret != null && ReferenceEquals(Stock.Solver(b.turret), __instance)) { b.seen = ___currentTarget; b.looked = Time.timeSinceLevelLoad; return; }
            }
        }

        /// <summary>Something stands close in front of the left gun only. The game looks along the right one (Turret, "engage at will"; the same ray here), so the right barrel then takes this round too.</summary>
        private bool Walled()
        {
            Unit t = turret.GetTarget();
            if (t == null) return false;
            Transform e = set.elevation2;
            return Physics.Linecast(e.position, e.position + e.forward * 200f, out RaycastHit hit, ~(int)PhysicsLayers.ExclusionZonesMask) && hit.distance < (t.transform.position - e.position).magnitude - (t.maxRadius + 50f);
        }

        private void Count()
        {
            int full = gun.GetFullAmmo();
            if (gun.ammo > full)
            {
                // The host says "so many more" and not "so many now". In automatic fire a joined player's count may be one ahead of the host's when the burst ends, and the refill then goes over the top.
                gun.RebuildAmmoState(full);
                station.AccountAmmo();
                station.Updated();
            }
            // Refilled from empty, the game puts a whole magazine into the gun, whatever was delivered (Gun.Rearm), and would count on below nothing.
            if (Stock.Magazines(gun) == 0 && Stock.Loaded(gun) != gun.ammo) Stock.Loaded(gun) = Mathf.Max(gun.ammo, 0);
            if (craft.LocalSim) return;
            if (craft.NetworkremoteWeaponStates.Get(station.Number)) until = Time.timeSinceLevelLoad + set.lingering;       // from 300 rounds a minute on the game sends "fires" and "stops" instead of single shots
            if (station.Ammo >= 0 && station.Ammo < gun.ammo)
            {
                // Single shots that come over the network lower only the count of the station (Unit.RpcSingleRemoteFire). The host rearms and weighs by the count of the gun: without this line it would never refill a client's gun.
                gun.ammo = station.Ammo;
                if (Stock.Magazines(gun) == 0) Stock.Loaded(gun) = station.Ammo;
                until = Time.timeSinceLevelLoad + set.lingering;        // a gun that shoots is out. Who joined later was never told which station is selected; without this the gun would stay folded there and its shots unseen
            }
        }

        /// <summary>The trigger, also while the gun is folded: then the station is not ready and the game goes no further than this.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
        private static class Pulled
        {
            private static void Prefix(WeaponManager __instance)
            {
                if (Live.Count == 0) return;
                WeaponStation s = __instance.currentWeaponStation;
                if (s != null && s.Weapons.Count > 0 && s.Weapons[0] is Gun gun && Live.TryGetValue(gun, out GunBay bay)) bay.asked = Time.timeSinceLevelLoad;
            }
        }

        [HarmonyPatch(typeof(Gun), "SpawnBullet")]
        private static class Shot
        {
            private static void Prefix(Gun __instance)
            {
                if (Live.Count == 0 || !Live.TryGetValue(__instance, out GunBay bay)) return;
                try { bay.Fired(); }
                catch (Exception e) { Guard.Caught("gun_shot", e); }
            }
        }

        /// <summary>
        /// Automatic fire, on the machine of whoever shoots. The game says "fires" when the trigger is pulled, not when a round leaves. Pulled while the gun may not shoot (still swinging, target out of reach), that would be "fires, stops, fires, stops" in every frame,
        /// and the others, the host with real rounds, would shoot. And before the first round of a burst "stops" would follow at once, and the host's answer to that brings back a count from before the burst.
        /// </summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.Fire))]
        private static class Trigger
        {
            private static bool Prefix(WeaponStation __instance, Unit owner)
            {
                if (Live.Count == 0 || __instance.Weapons.Count == 0 || !(__instance.Weapons[0] is Gun gun) || !Live.ContainsKey(gun)) return true;
                if (__instance.WeaponInfo.fireInterval > 0f || owner == null || !owner.LocalSim) return true;
                if (gun.Safety) return false;
                if (Time.timeSinceLevelLoad - __instance.LastFiredTime > .2f) __instance.LastFiredTime = Time.timeSinceLevelLoad;
                return true;
            }
        }

        /// <summary>
        /// The turret goes on listening to the last target it picked by itself, also when the player has taken it since. When that one is destroyed, by whomever, the game lets it pick again and take the player's target away in the middle of a burst. In the player's hands it picks nothing.
        /// </summary>
        [HarmonyPatch(typeof(Turret), "Turret_OnTargetDisabled")]
        private static class Picked
        {
            private static bool Prefix(Turret __instance, bool ___manual) => Live.Count == 0 || !___manual || !(__instance.GetWeapon() is Gun gun) || !Live.ContainsKey(gun);
        }

        /// <summary>The aircraft is gone. A gun that hangs outside stays there, and the doors do not close through it.</summary>
        private void Lost()
        {
            gun.Safety = true;
            Ready = held = false; drag = 0f;
            foreach (Side s in sides) s.Run(-1f, 1f, 1f);         // the barrel does not stop half way back
            if (way > 0f) doors.Hold(600f);
            enabled = false;
        }

        // ------------------------------------------------------------------------------------------------ patch, test calls

        /// <summary>The way still to go counts as the gun's reload: the readiness circle at the crosshair and the bar in the weapon panel show it.</summary>
        [HarmonyPatch(typeof(Gun), nameof(Gun.GetReloadProgress))]
        private static class Progress
        {
            private static void Postfix(Gun __instance, ref float __result)
            {
                if (Live.Count > 0 && Live.TryGetValue(__instance, out GunBay bay) && !bay.Ready) __result = Mathf.Clamp(1f - bay.Share, .01f, 1f);
            }
        }

        /// <summary>For Plugin.TestCall. out: true holds the gun outside for pictures, also on the ground, but does not unlock it; false lets it in again; null only describes.</summary>
        public static string Test(Aircraft craft, bool? hold)
        {
            GunBay b = craft != null ? craft.GetComponentInChildren<GunBay>(true) : null;
            if (b == null) return "no gun bay on board";
            if (b.craft == null) return "gun bay not ready";
            if (hold.HasValue) b.held = hold.Value;
            return FormattableString.Invariant($"gun share={b.Share:0.00} ready={(b.Ready ? 1 : 0)} safety={(b.gun.Safety ? 1 : 0)} drag_kN={b.drag / 1000f:0.0} on_target={(b.turret != null && b.turret.IsOnTarget() ? 1 : 0)} yaw={(b.turret != null ? Stock.Traverse(b.turret) : 0f):0.0} pitch={(b.turret != null ? -Stock.Elevation(b.turret) : 0f):0.0} ammo={b.station.Ammo} gun_ammo={b.gun.ammo} readout=\"{b.station.GetAmmoReadout().Replace("<size=50%>", "").Replace("</size>", "")}\" guns={b.sides.Length} shots={string.Join("/", Array.ConvertAll(b.sides, s => s.Shots))} yaw2={b.yaw:0.0} pitch2={-b.pitch:0.0} apart={b.Apart():0.00} recoil={string.Join("/", Array.ConvertAll(b.sides, s => s.Recoil.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))} push={b.push:0} bursts={GunFuze.Bursts} direct={GunFuze.Direct} doors={b.doors} held={(b.held ? 1 : 0)} target={b.Aimed} picked={b.picked}");
        }

        private string Aimed => turret != null && turret.GetTarget() is Unit t && t != null && t.definition != null ? t.definition.jsonKey : "none";
        private string picked = "none";                      // the last target the turret took while the gun was not selected
        private Unit pick;

        /// <summary>Takes the last target the turret picked by itself out of the game, as if somebody else had destroyed it.</summary>
        public static string TestGone(Aircraft craft)
        {
            GunBay b = craft != null ? craft.GetComponentInChildren<GunBay>(true) : null;
            if (b == null || b.pick == null) return "nothing picked";
            if (!b.pick.disabled) b.pick.DisableUnit();               // else its own last rounds were quicker
            return "gone " + b.picked;
        }

        /// <summary>m between the two lines of fire where the target is, or at Far; -1 with one gun.</summary>
        private float Apart()
        {
            if (sides.Length < 2) return -1f;
            Unit t = turret.GetTarget();
            float range = t != null ? (t.transform.position - gun.transform.position).magnitude : Far;
            Transform one = Stock.Elevator(turret), two = set.elevation2;
            return (one.position + one.forward * range - two.position - two.forward * range).magnitude;
        }

        /// <summary>From GunFuze.OnBundleReady: things in the mount's data that the game answers with silent faults.</summary>
        internal static void Check(WeaponMount mount)
        {
            Gun gun = mount.prefab.GetComponentInChildren<Gun>(true);
            Turret turret = mount.prefab.GetComponentInChildren<Turret>(true);
            GunBaySettings set = mount.prefab.GetComponent<GunBaySettings>();
            if (gun == null || turret == null) { Log.Error("gun_mount", "gun", gun != null, "turret", turret != null); return; }
            float rate = AccessTools.FieldRefAccess<Gun, float>(Game.Need(typeof(Gun), "fireRate"))(gun);
            if (rate < 300f && mount.info.fireInterval <= 0f) Log.Error("gun_mount", "note", "below 300 rounds a minute the game sends every shot by itself; WeaponInfo.fireInterval must then be above 0, or the other machines fire each round twice");
            if (rate >= 300f && mount.info.fireInterval > 0f) Log.Error("gun_mount", "note", "from 300 rounds a minute on the game sends only 'fires' and 'stops'; WeaponInfo.fireInterval must then be 0, or the other machines see nothing");
            int second = Array.FindAll(new[] { set.arm2, set.level2, set.sled2, set.countermass2, set.turret2, set.elevation2, set.recoil2, set.muzzle2 }, t => t != null).Length;
            if (second != 0 && second != 8) Log.Error("gun_mount", "note", "the second gun has only some of its parts", "found", second);
            if (set.arm == null || set.level == null || set.sled == null || set.countermass == null) Log.Error("gun_mount", "arm", set.arm != null, "level", set.level != null, "sled", set.sled != null, "countermass", set.countermass != null);
        }
    }
}
