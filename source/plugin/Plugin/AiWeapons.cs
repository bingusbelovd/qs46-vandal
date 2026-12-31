using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using NuclearOption;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What the game's plane AI lacks for an aircraft that was launched out of a C-75. One on each such aircraft, on the server only, put there by <see cref="Arm"/>; without one every patch below lets the game go on as it is.
    /// The game's AI goes on choosing targets, weapons and ways. This class
    /// - fires the nose interceptors at missiles, which the game's AI never does, and hides them from its choice of weapons: it would circle a target it cannot shoot at, and never go home;
    /// - keeps the aircraft slow enough for them while they are needed, and fast enough to fly;
    /// - lets it make passes with the 50 mm guns;
    /// - lets it wait near its C-75 instead of flying home 15 s after the last target.
    /// Who writes what: the game's state writes its goal, height and lever once a second and, while it evades or shoots, in every step. Here goal and height are written before the game's step and only while it has no target, so evading wins, but for the one turn in <see cref="TurnAside"/>;
    /// the lever is written after the game's step, so this class wins. In every other state of the pilot (launch, way home) nothing is steered here, only the interceptors go on.
    /// </summary>
    internal sealed class AiWeapons : MonoBehaviour
    {
        private const float Tick = .25f;                            // s between two looks round; a step in between only writes what the last look has found

        // ---- speeds, m/s
        private const float Slow = 146f, Opens = 148f;              // the lock of the interceptors closes at 152.8 and opens at 148.6 (SlowLaunch)
        private const float Fast = 400f, Least = 115f;              // more than it can fly: full thrust; and the slowest it falls back with
        private const float Safe = 1.25f, Bare = 1.05f;             // times the lowest speed: the floor, and the floor in thin air, where the first one would lie above the lock
        private const float Brake = 2.05e-4f;                       // 1/m, slowing down with the lever at 0 is this times the square of the speed (telemetry of 1.3.0: 4.3 m/s2 at 146, 10.7 at 228)

        // ---- the interceptor's way. Recorded, launched in a hover (runs v14quad0_2 and _3): 725 m at 5.68 s of its age, 1040 m at 7.70, 1444 m at 9.97. The game's own missile code, calculated (v14/work/weapons/reach.py), gives 717, 1055
        // and 1439; launched at 146 m/s it is 1.4 s better straight ahead, .5 s worse to the side and 2.8 s worse to the rear (fit.py). That part is calculated, not flown.
        private const float Pace = 169f, Dead = 1.97f;              // m/s; s from the order on that are missing, .55 of them in the tube
        private const float Turn = .65f, Lean = 2.1f;               // s at the launch speed: to the side, and how much of it the way ahead saves
        private const float Longest = 16f;                          // s from the order to the meeting. Its motor burns for 32; recorded are 10. Straight ahead it wins only 23 m/s on us and needs the time to get clear
        private const float Clear = 100f;                           // m from the one it is aimed at
        private const float Aside = 120f, Rate = 12f;               // degrees from the missile, and a second: where it turns to when a round could not meet the missile otherwise (plan2.py: at 494 m/s from ahead the difference between none and two)
        private const int InAirMost = 4, AtOneMost = 4, AtCraftMost = 2, Spared = 6;    // rounds; the last six are kept for missiles
        private const float Friends = 4000f, Slowly = 100f, CraftNear = 300f, CraftFar = 3000f;     // m, m/s, m

        // ---- waiting
        private const float Patience = 180f, FuelWait = .35f, FuelEscort = .2f;                     // s; shares of the tanks, the second is where the game itself goes home
        private const float Beside = 400f, Under = 100f, Ring = 2000f, RingPlace = 3000f, Lead = 3000f, Lowest = 300f;    // m
        private const float Behind = 1500f, Before = 1000f, Lost = 4000f;                           // m along the way of the C-75
        private const float Leash = 10000f;                         // m from the C-75: what an escort goes for; its longest missile reaches as far
        private const string EscortMount = "IRMS1_internalx2";      // only the Escort package has it (v14/DECISIONS.md)
        private const string EscortLaser = "qs46_helion";           // the laser package stays with its C-75 too, to keep missiles off it

        // ---- passes with the guns
        private const float Spare = 120f, PullsUp = 30f, Reacts = .5f;                             // m that stay below it; m/s2 it was seen to pull out with, 31 to 39; s until it does
        private const float Inside = 1500f, Wide = 45f, Standing = 30f;                            // m, degrees, m/s: a slow target so near and so far off the nose lies inside our turning circle, half a kilometre wide each way
        private const float RunOut = 3000f, RunOutHeight = 600f, RunOutS = 25f;                     // m from the target, m, s

        private sealed class Sent { public Unit At; public PersistentID Id; public float When; public Missile Body; public bool Left; }

        private static readonly List<AiWeapons> Live = new List<AiWeapons>();
        /// <summary>The one whose combat state runs in this very moment.</summary>
        private static AiWeapons flying;

        private Aircraft craft, carrier;
        private Pilot pilot;
        private Conversion conversion;
        private AIPilotCombatModes mode;
        private WeaponStation quads, gun;
        private WeaponInfo strafe;
        private readonly List<Sent> sent = new List<Sent>();
        private Action look, before, after;
        private bool escort, slow, waits, waited, sprint, zone, fuelled, loaded, errand;
        private Vector3 aside;                                      // zero, or the way to fly so that a round can still meet the missile
        private bool runsOut;                                       // away from the target of its guns, for a new pass
        private float runsOutUntil;
        private Vector3 runsTo;
        private GlobalPosition passedFrom;
        private Missile fled;                                       // the last one it had to turn away from
        private float next, nextSeldom, floor, idle, pace, height;
        private GlobalPosition place, goal;

        private static AiWeapons Of(Unit u)
        {
            foreach (AiWeapons w in Live) if (ReferenceEquals(w.craft, u)) return w;
            return null;
        }

        /// <summary>Once, when the game's AI takes over from LaunchState.</summary>
        internal static void Arm(AircraftDriver driver)
        {
            Aircraft a = driver != null ? driver.Aircraft : null;
            if (a == null || !a.IsServer || !driver.AiFlown || a.Player != null || Of(a) != null) return;
            a.gameObject.AddComponent<AiWeapons>().Begin(a);
        }

        private void Begin(Aircraft a)
        {
            craft = a; pilot = a.pilots[0]; conversion = Conversion.Of(a);
            place = a.GlobalPosition();
            look = Look; before = BeforeStep; after = AfterStep;                                      // made once: Guard.Run with a new one in every step would be garbage
            foreach (WeaponStation s in a.weaponStations)
            {
                if (s.WeaponInfo == null) continue;
                if (s.WeaponInfo.weaponName == SlowLaunch.Round) quads = s;
                else if (s.WeaponInfo.gun && s.HasTurret()) gun = s;
            }
            if (gun != null) strafe = Strafe(gun.WeaponInfo);
            foreach (HardpointSet set in a.weaponManager.hardpointSets) escort |= set.mount.WeaponMount != null && (set.mount.WeaponMount.jsonKey == EscortMount || set.mount.WeaponMount.jsonKey == EscortLaser);
            a.onRegisterMissile += Leaves;
            Live.Add(this);
            Steered.PutBefore(this);
            Seldom();
            Log.Event("ai_armed", "unit", a.persistentID.Id, "quads", quads != null ? quads.Ammo : 0, "gun", gun != null, "escort", escort, "c75", carrier != null, "stations", a.weaponStations.Count);
        }

        private void OnDestroy()
        {
            Live.Remove(this);
            if (craft != null) craft.onRegisterMissile -= Leaves;
        }

        private void FixedUpdate()
        {
            if (craft == null || craft.disabled || Time.timeSinceLevelLoad < next) return;
            next = Time.timeSinceLevelLoad + Tick;
            waited = waits;
            slow = waits = false; aside = Vector3.zero;                                         // here and not in the look: when that one fails, the aircraft is the game's again
            Guard.Run("ai_weapons", look);
        }

        private void Look()
        {
            if (gun != null && !ReferenceEquals(gun.WeaponInfo, strafe)) gun.WeaponInfo = strafe;             // the game takes it from the gun again when a turret counts its ammunition
            if (Time.timeSinceLevelLoad >= nextSeldom) Seldom();
            Watch();
            Wait();
        }

        /// <summary>Once a second: what changes slowly or costs more.</summary>
        private void Seldom()
        {
            nextSeldom = Time.timeSinceLevelLoad + 1f;
            carrier = CarriedVandal.CarrierOf(craft);
            if (carrier != null && carrier.disabled) carrier = null;
            float lowest = conversion != null ? conversion.LowestSpeed : Conversion.MinSpeed;
            floor = Mathf.Max(Bare * lowest, Mathf.Min(Safe * lowest, Slow - 6f));
            bool along = escort && carrier != null;
            fuelled = craft.GetFuelLevel() > (along ? FuelEscort : FuelWait);
            loaded = false;
            foreach (WeaponStation s in craft.weaponStations) loaded |= s.Ammo > 0 && (along || s != quads);
            // Before its first target the game sends it to where the mission wants something done, and that is the better place. An escort has its place; the flag also keeps the game from sending it home from there.
            if (along) pilot.flightInfo.EnemyContact = true;
            errand = !pilot.flightInfo.EnemyContact && MissionPosition.TryGetClosestPosition(craft, out _);
            // the autopilot flees from such a place with full thrust, by the same rule
            zone = false;
            GlobalPosition here = craft.GlobalPosition();
            foreach (ExclusionZone z in craft.NetworkHQ.GetExclusionZones())
                zone |= FastMath.InRange(here, z.position, z.radius) || FastMath.InRange(here + craft.rb.linearVelocity * 10f, z.position, z.radius * 1.1f);
        }

        // ------------------------------------------------------------------------------------------------ the interceptors

        /// <summary>
        /// A missile that comes for us, for our C-75, for a friend nearby: in this order, and among equals the one that arrives first. What the weapon's data ask of a target (speed, heat, height) is read by the game's choice of targets only,
        /// which never comes here; what the round itself needs is in IRSeeker.Initialize: a heat source, a place known to our side, and a free line. A missile has a heat source from the start of its motor to its end; a falling bomb never.
        /// </summary>
        private void Watch()
        {
            for (int i = sent.Count - 1; i >= 0; i--) if (Gone(sent[i].At) && !Flies(sent[i])) sent.RemoveAt(i);
            FactionHQ hq = craft.NetworkHQ;
            if (quads == null || quads.Ammo <= 0 || hq == null || craft.radarAlt < 1f) return;
            bool locked = quads.SafetyIsOn(craft);
            if (locked && floor > Opens) return;                                                // so high up it cannot fly slowly enough
            float wait = !locked ? 0f : craft.speed > Opens ? (1f / Opens - 1f / craft.speed) / Brake + Tick : Tick;
            Vector3 here = craft.transform.position, ahead = craft.rb.linearVelocity.normalized;
            Missile first = null; Aircraft prey = null;
            int rank = 3; float soonest = float.MaxValue, nearest = CraftFar;
            foreach (KeyValuePair<PersistentID, TrackingInfo> known in hq.trackingDatabase)
            {
                if (!known.Value.TryGetUnit(out Unit u) || u.disabled || u.NetworkHQ == null || u.NetworkHQ == hq) continue;
                if (u is Missile m)
                {
                    if (!UnitRegistry.TryGetUnit((PersistentID?)m.targetID, out Unit victim) || victim.disabled) continue;
                    int order = victim == craft ? 0 : victim == carrier ? 1 : 2;
                    // the game's own measure whether the missile is worth a round
                    if (order == 2 && (victim.NetworkHQ != hq || !FastMath.InRange(here, victim.transform.position, Friends) || m.InterceptPriority(craft, 5000f, quads.WeaponInfo.costPerRound) <= 0f)) continue;
                    if (!m.HasIRSignature() || !hq.IsTargetPositionAccurate(m, 100f) || Missed(m, victim)) continue;
                    int onTheWay = 0, used = 0;
                    // all launched aircraft together, or each of them would answer the same missile
                    foreach (AiWeapons w in Live) foreach (Sent s in w.sent) if (s.At == m) { used++; if (Closes(s)) onTheWay++; }
                    // For a friend it does not slow down, it only helps while it is slow. The slow speed stays while a round is under way: another may have to follow.
                    if (order < 2 && onTheWay > 0) slow = true;
                    if (order == 0 && onTheWay > 0 && ReferenceEquals(fled, m)) aside = Away(m, ahead);          // the round counts on that way until it is there
                    if (used >= AtOneMost) continue;
                    if (!Meets(m, victim, ahead, wait, out _, out float hit))
                    {
                        if (order == 0 && onTheWay == 0 && aside == Vector3.zero && Fights) TurnAside(m, ahead, wait);
                        continue;
                    }
                    if (order < 2) slow = true;
                    if (locked || onTheWay >= (m.speed > 900f ? 3 : 2) || order > rank || order == rank && hit >= soonest) continue;
                    if (!m.LineOfSight(here, 1000f)) continue;                                  // asked of each one: a missile behind a hill must not hide the next
                    first = m; rank = order; soonest = hit;
                }
                else if (!locked && quads.Ammo > Spared && u is Aircraft a && a.speed < Slowly && a.radarAlt > 5f && a.definition.armorTier <= quads.WeaponInfo.armorTierEffectiveness)
                {
                    // helicopters and slow drones, one round after the other
                    float d = Vector3.Distance(here, a.transform.position);
                    if (d < CraftNear || d >= nearest || !a.HasIRSignature() || !hq.IsTargetPositionAccurate(a, 100f)) continue;
                    int used = 0; bool busy = false;
                    foreach (AiWeapons w in Live) foreach (Sent s in w.sent) if (s.At == a) { used++; busy |= Closes(s); }
                    if (busy || used >= AtCraftMost || !a.LineOfSight(here, 1000f)) continue;
                    prey = a; nearest = d;
                }
            }
            Unit target = first != null ? first : slow ? null : prey;
            if (target == null || !quads.Ready()) return;
            int air = 0;
            foreach (Sent s in sent) if (Flies(s)) air++;
            if (air < InAirMost) Send(target, first == null ? "craft" : rank == 0 ? "self" : rank == 1 ? "c75" : "friend", first == null ? -1f : soonest);
        }

        /// <summary>
        /// Whether a round ordered in 'wait' seconds (until the lock opens), while we fly 'ahead', can still meet the missile clear of the one it is aimed at. All ways are taken as straight, the missile's to where its target will be.
        /// spare = s between the meeting and the hit, hit = s until the hit.
        /// </summary>
        private bool Meets(Missile m, Unit victim, Vector3 ahead, float wait, out float spare, out float hit)
        {
            float now = craft.speed, then = wait > 0f ? Mathf.Min(now, Slow) : now, share = then / Slow;
            Vector3 start = craft.transform.position + ahead * ((now + then) * .5f * wait);
            Vector3 from = m.transform.position, to = victim.transform.position, drift = victim.rb != null ? victim.rb.linearVelocity : Vector3.zero;
            if (victim == craft) { drift = ahead * then; to = start - drift * wait; }           // we are the ones who slow down and turn until then
            float speed = Mathf.Max(m.speed, 50f);
            if (m.EngineOn()) speed = Mathf.Max(speed, .67f * m.GetWeaponInfo().GetMaxSpeed());                // it still gets faster; the game's own AI reckons with the same share
            hit = (to - from).magnitude / speed; spare = 0f;
            for (int i = 0; i < 3; i++) hit = (to + drift * hit - from).magnitude / speed;
            float last = Mathf.Min(hit - Mathf.Max(Clear / speed, .2f), wait + Longest);
            if (last < wait) return false;
            Vector3 way = (to + drift * hit - from) / Mathf.Max(hit, .01f);
            for (float t = wait; t <= last; t += .1f)
            {
                Vector3 path = from + way * t - start;
                float d = Mathf.Max(path.magnitude, 1f);
                if (t - wait < Dead + d / Pace + share * (Turn - Lean * Vector3.Dot(path, ahead) / d)) continue;
                spare = hit - t;
                return true;
            }
            return false;
        }

        /// <summary>
        /// A round is hardly faster than we are. With a missile from ahead it does not get clear of us in time, and against a heat seeker the game only takes the lever back. So the aircraft turns away from it, to the nearer side, if a round
        /// can meet the missile after that.
        /// </summary>
        private void TurnAside(Missile m, Vector3 ahead, float wait)
        {
            Vector3 way = Away(m, ahead);
            if (!Meets(m, craft, way, Mathf.Max(wait, Vector3.Angle(ahead, way) / Rate), out _, out _)) return;
            aside = way; slow = true; fled = m;
        }

        private Vector3 Away(Missile m, Vector3 ahead)
        {
            Vector3 to = Flat(m.transform.position - craft.transform.position).normalized, one = Quaternion.AngleAxis(Aside, Vector3.up) * to, other = Quaternion.AngleAxis(-Aside, Vector3.up) * to;
            return Vector3.Dot(one, ahead) >= Vector3.Dot(other, ahead) ? one : other;
        }

        private void Send(Unit target, string why, float hit)
        {
            int had = quads.Ammo;
            quads.LaunchMount(craft, target, default);                                          // sends itself to every machine; above the limit SlowLaunch refuses it, whatever is decided here
            if (quads.Ammo == had) return;
            sent.Add(new Sent { At = target, Id = target.persistentID, When = Time.timeSinceLevelLoad });
            int at = 0;
            foreach (Sent s in sent) if (s.At == target) at++;
            Log.Event("ai_quad", "unit", craft.persistentID.Id, "for", why, "at", target.definition.unitName, "id", target.persistentID.Id, "n", at, "d", Vector3.Distance(craft.transform.position, target.transform.position), "its_v", target.speed, "hit_s", hit, "v", craft.speed, "left", quads.Ammo);
        }

        /// <summary>The game's own count of missiles at a target holds those of friends too, so ours are followed one by one. A round appears half a second after its order; in the order in which they were given.</summary>
        private void Leaves(Missile m) => Guard.Run("ai_quad_leaves", () =>
        {
            if (m.GetWeaponInfo() == null || m.GetWeaponInfo().weaponName != SlowLaunch.Round) return;
            Sent s = sent.Find(x => !x.Left && x.Id == m.targetID) ?? sent.Find(x => !x.Left);
            if (s != null) { s.Body = m; s.Left = true; }
        });

        /// <summary>It has flown past. In its first seconds it may still turn to its target.</summary>
        private static bool Missed(Missile m, Unit victim) =>
            m.timeSinceSpawn > 3f && m.rb != null && Vector3.Dot(victim.transform.position - m.transform.position, m.rb.linearVelocity - (victim.rb != null ? victim.rb.linearVelocity : Vector3.zero)) < 0f;

        private static bool Gone(Unit u) => u == null || u.disabled;

        /// <summary>In the tube after its order, or in the air. An order that nothing came of (the nose is shot off) runs out.</summary>
        private static bool Flies(Sent s) => s.Left ? !Gone(s.Body) : Time.timeSinceLevelLoad - s.When < 1.5f;

        /// <summary>It flies and can still hit: it has not lost its target and has not passed it.</summary>
        private static bool Closes(Sent s)
        {
            if (Gone(s.At) || !Flies(s)) return false;
            if (!s.Left) return true;
            if (s.Body.targetID != s.Id) return false;
            if (s.Body.timeSinceSpawn < 2f || s.Body.rb == null || s.At.rb == null) return true;            // it still turns to its target
            return Vector3.Dot(s.At.transform.position - s.Body.transform.position, s.At.rb.linearVelocity - s.Body.rb.linearVelocity) < 0f;
        }

        // ------------------------------------------------------------------------------------------------ waiting

        private bool Fights => mode != null && pilot.currentState == mode;

        /// <summary>Without a target, instead of flying home after 15 s: with the C-75 while it lives, else round the place where the AI took over, a kilometre or two from the drop. An escort does nothing else as long as its fuel lasts.</summary>
        private void Wait()
        {
            if (!Fights) return;
            if (!Gone(Combat.Target(mode))) { idle = 0f; return; }                              // only a target starts the time anew, not the way back from HomeState when a missile comes
            bool along = escort && carrier != null;
            if (Combat.Attack(mode) != Combat.NoTarget || !fuelled || !loaded || errand || !along && idle >= Patience) return;
            if (!along) idle += Tick;
            waits = true;
            Vector3 way = carrier != null && carrier.rb != null ? Flat(carrier.rb.linearVelocity) : Vector3.zero;
            if (way.magnitude > Least) Accompany(way); else Circle();
            float up = (carrier != null ? carrier.GlobalPosition().y - Under : place.y) - craft.GlobalPosition().y;
            height = Mathf.Clamp(craft.radarAlt + up, Lowest, 6000f);                           // the game counts it from the ground
            if (!waited) Log.Event("ai_wait", "unit", craft.persistentID.Id, "with", carrier != null ? "c75" : "place", "escort", along, "fuel", craft.GetFuelLevel(), "waited", idle, "d", Flat(craft.GlobalPosition() - Centre).magnitude);
        }

        private GlobalPosition Centre => carrier != null ? carrier.GlobalPosition() : place;
        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>
        /// Beside a C-75 that is under way, on the side on which it is. A C-75 is faster than the launch limit of the interceptors. So it lets itself fall back at the speed at which they launch, until it is 1.5 km behind, and then flies ahead with
        /// full thrust until it is 1 km in front: about half of the time they are ready, and it never needs more than a few seconds of braking.
        /// </summary>
        private void Accompany(Vector3 way)
        {
            float itsPace = way.magnitude;
            Vector3 along = way / itsPace, me = Flat(craft.GlobalPosition() - carrier.GlobalPosition()), right = Vector3.Cross(Vector3.up, along);
            float behind = -Vector3.Dot(me, along), side = Vector3.Dot(me, right) < 0f ? -Beside : Beside;
            if (behind < -Lost) { goal = carrier.GlobalPosition() + right * side; sprint = false; pace = Slow; return; }      // far in front: back to it, and past it
            goal = carrier.GlobalPosition() + right * side + along * (Lead - behind);
            if (behind > Behind) sprint = true;
            else if (behind < (itsPace > Slow ? -Before : 0f)) sprint = false;
            pace = sprint ? Fast : Mathf.Clamp(itsPace + behind * .05f, Mathf.Max(Least, floor + 3f), Slow);
        }

        /// <summary>Round a slow or landed C-75, or round the place: always to a point on the circle an eighth of a turn ahead, in the direction in which it already goes round.</summary>
        private void Circle()
        {
            Vector3 me = Flat(craft.GlobalPosition() - Centre);
            float radius = carrier != null ? Ring : RingPlace, far = me.magnitude;
            Vector3 outward = far > 1f ? me / far : Flat(craft.transform.forward).normalized;
            float sense = Vector3.Cross(me, craft.rb.linearVelocity).y < 0f ? -50f : 50f;
            goal = Centre + Quaternion.AngleAxis(sense, Vector3.up) * outward * radius;
            if (far > 3f * radius) sprint = true; else if (far < 1.5f * radius) sprint = false;
            pace = sprint ? Fast : Slow;
        }

        // ------------------------------------------------------------------------------------------------ the game's combat state

        /// <summary>Before its step. In the same second in which the game finds a target it also writes its own goal, so this asks again.</summary>
        private void BeforeStep()
        {
            if (!waits) return;
            if (Combat.Attack(mode) != Combat.NoTarget) { waits = false; return; }
            Combat.Goal(mode) = goal;
            Combat.Height(mode) = height;
            Combat.Terrain(mode) = true;
            Combat.WayNotNose(mode) = true;
            Combat.Idle(mode) = 0f;
        }

        /// <summary>
        /// After its step. Never below the floor; else slow while the interceptors have something to do, also in the middle of an evasion, which keeps its turns: a round stops a missile more surely than flying fast does. Else the pace of waiting,
        /// else the game's lever stays. At a lever of exactly 0 the air brakes open, so near the wanted speed it stays above.
        /// Waiting ends for the lever when a missile comes: with rounds left it gets ready for them, without any the game's evasion has it.
        /// </summary>
        private void AfterStep()
        {
            ControlInputs inputs = craft.GetInputs();
            bool warned = craft.GetMissileWarningSystem().IsWarning(), rounds = quads != null && quads.Ammo > 0;
            float v = craft.speed, want = zone ? 0f : slow ? Slow : !waits ? 0f : !warned ? pace : rounds ? Slow : 0f;
            if (want > 0f) want = Mathf.Max(want, floor + 3f);                                  // high up the floor lies above the launch speed: the lever would jump between 0 and 1
            if (v < floor) inputs.throttle = 1f;
            else if (want > 0f) inputs.throttle = v > want + 4f ? 0f : Mathf.Clamp(.2f + (want - v) * .1f, .05f, 1f);
        }

        private void Enter(AIPilotCombatModes state)
        {
            mode = state;
            Combat.Parameters(state) = Own(craft.definition.aircraftParameters);
            if (Combat.Goal(state) != default) return;
            // a new state would fly to the middle of the map, without looking at the ground, until its first look round up to a second later
            Combat.Goal(state) = craft.GlobalPosition() + Flat(craft.rb.linearVelocity).normalized * 10000f;
            Combat.Terrain(state) = true;
        }

        /// <summary>Private fields of the game's combat state. Used inside Guard.Run only: a renamed one then switches this class off and leaves the aircraft to the game.</summary>
        private static class Combat
        {
            public static readonly AccessTools.FieldRef<AIPilotCombatModes, AircraftParameters> Parameters = Ref<AircraftParameters>("aircraftParameters");
            public static readonly AccessTools.FieldRef<AIPilotCombatModes, Unit> Target = Ref<Unit>("currentTarget");
            public static readonly AccessTools.FieldRef<AIPilotCombatModes, float> Idle = Ref<float>("timeWithoutTarget"), Height = Ref<float>("targetHeight");
            public static readonly AccessTools.FieldRef<AIPilotCombatModes, bool> Terrain = Ref<bool>("followTerrain"), WayNotNose = Ref<bool>("aimVelocity");
            public static readonly AccessTools.FieldRef<PilotBaseState, GlobalPosition> Goal = AccessTools.FieldRefAccess<PilotBaseState, GlobalPosition>(Game.Need(typeof(PilotBaseState), "destination"));
            /// <summary>a private enum of the game, read as the number behind it</summary>
            public static readonly AccessTools.FieldRef<AIPilotCombatModes, int> Attack = Ref<int>("attackMode");
            public static readonly int NoTarget = (int)Enum.Parse(Game.Need(typeof(AIPilotCombatModes), "attackMode").FieldType, "NoTarget");

            private static AccessTools.FieldRef<AIPilotCombatModes, F> Ref<F>(string name) => AccessTools.FieldRefAccess<AIPilotCombatModes, F>(Game.Need(typeof(AIPilotCombatModes), name));
        }

        /// <summary>The state takes the values that all aircraft of this type share, in every EnterState.</summary>
        [HarmonyPatch(typeof(AIPilotCombatModes), nameof(AIPilotCombatModes.EnterState))]
        private static class Entered
        {
            private static void Postfix(AIPilotCombatModes __instance, Pilot pilot)
            {
                AiWeapons w = Of(pilot.aircraft);
                if (w != null) Guard.Run("ai_enter", () => w.Enter(__instance));
            }
        }

        [HarmonyPatch(typeof(AIPilotCombatModes), nameof(AIPilotCombatModes.FixedUpdateState))]
        private static class Step
        {
            private static void Prefix(AIPilotCombatModes __instance, Pilot pilot)
            {
                flying = Of(pilot.aircraft);
                if (flying is null) return;
                flying.mode = __instance;
                Guard.Run("ai_before", flying.before);
            }

            private static void Postfix()
            {
                if (flying is null) return;
                Guard.Run("ai_after", flying.after);
                flying = null;
            }
        }

        /// <summary>
        /// The last word on where to: the turn that lets a round meet a missile. The height stays the game's, so it still goes low before a radar missile.
        /// And with a gun in hand the game's autopilot steers the barrel to its goal, not the aircraft. Ours is in a turret and is there already, so the aircraft would fly on as it is and drift off in height. Then its way is steered, as in the modes
        /// without a gun.
        /// It stands before the game's autopilot on this one aircraft and hands everything on. A patch on AutopilotPlane.AutoAim would change that method for the aircraft of all mods, some of which patch it themselves.
        /// </summary>
        private sealed class Steered : Autopilot
        {
            private Autopilot game;
            private AiWeapons w;

            public override void Awake() { }                        // the base would sign itself in at the aircraft and start controllers that have no values here

            internal static void PutBefore(AiWeapons w)
            {
                Autopilot game = w.craft.autopilot;
                if (game == null || game is Steered) return;
                Steered s = w.gameObject.AddComponent<Steered>();
                s.game = game; s.w = w; s.aircraft = w.craft; s.terrainWarning = game.GetTerrainWarningSystem();
                w.craft.autopilot = s;
            }

            private void OnDestroy() { if (aircraft != null && ReferenceEquals(aircraft.autopilot, this)) aircraft.autopilot = game; }

            public override void AutoAim(GlobalPosition to, bool aimVelocity, bool ignoreCollisions, bool runwayAlign, float effort, float bankAllowed, bool followTerrain, float altitudeHold, Vector3 targetVelocity)
            {
                if (ReferenceEquals(flying, w) && w.Fights) Steer(ref to, ref aimVelocity, ref followTerrain, ref altitudeHold);
                game.AutoAim(to, aimVelocity, ignoreCollisions, runwayAlign, effort, bankAllowed, followTerrain, altitudeHold, targetVelocity);
                destination = game.GetDestination();
            }

            private void Steer(ref GlobalPosition to, ref bool aimVelocity, ref bool followTerrain, ref float altitudeHold)
            {
                if (w.aside != Vector3.zero)
                {
                    to = w.craft.GlobalPosition() + w.aside * 10000f;
                    aimVelocity = true;
                }
                else if (w.gun != null && w.craft.weaponManager.currentWeaponStation == w.gun)
                {
                    aimVelocity = true;
                    try
                    {
                        if (!w.RunsOut()) return;
                        to = w.craft.GlobalPosition() + w.runsTo * 10000f;
                        followTerrain = true;
                        altitudeHold = RunOutHeight;
                    }
                    catch (Exception e) { Guard.Caught("ai_pass", e); }
                }
                else w.runsOut = false;
            }

            public override void AutoAim(GlobalPosition to, float altitudeHold, Vector3 aimDirection, Vector3 targetVelocity, bool followTerrain) => game.AutoAim(to, altitudeHold, aimDirection, targetVelocity, followTerrain);
            public override void BoresightAim(GlobalPosition to, float desiredHeight) => game.BoresightAim(to, desiredHeight);
            public override void Hover(GlobalPosition to, float altitudeHold, Vector3 aimDirection) => game.Hover(to, altitudeHold, aimDirection);
            public override void AutoLand(GlobalPosition to, float heightAboveGlideslope, float touchdownDist, float altitudeHold) => game.AutoLand(to, heightAboveGlideslope, touchdownDist, altitudeHold);
        }

        /// <summary>
        /// The game looks here for a target and a weapon every five seconds, for planes, helicopters and transports. The list of a launched aircraft goes in without the interceptors: with nothing else left there is then no target, and it goes home.
        /// An escort does not follow a target far away from its C-75.
        /// </summary>
        [HarmonyPatch(typeof(CombatAI), nameof(CombatAI.ChooseHQTarget))]
        private static class Choice
        {
            private static readonly List<WeaponStation> shown = new List<WeaponStation>(8);         // read by the game only while the call lasts

            private static void Prefix(Unit searcher, ref List<WeaponStation> stationList)
            {
                AiWeapons w = Of(searcher);
                if (w is null || w.quads == null) return;
                shown.Clear();
                foreach (WeaponStation s in stationList) if (s != w.quads) shown.Add(s);
                stationList = shown;
            }

            private static void Postfix(Unit searcher, ref CombatAI.TargetSearchResults __result)
            {
                AiWeapons w = Of(searcher);
                if (w is null || !w.escort || w.carrier == null || __result.target == null || FastMath.InRange(w.carrier.transform.position, __result.target.transform.position, Leash)) return;
                __result = new CombatAI.TargetSearchResults(null, null, 0f, __result.outOfAmmo, __result.waitingForAlliedAttacks);
            }
        }

        /// <summary>
        /// The end of a pass with the guns. The game breaks off two seconds before the target, for a fixed gun in a shallow dive; from the 40 to 50 degrees in which it comes here that left 57 m of height. And it turns towards a target that lies
        /// inside the turning circle without end: 70 s round a truck. So it pulls out in time, or gives up the turn, flies straight on for 3 km and comes again. The turret goes on firing on the way out.
        /// </summary>
        private bool RunsOut()
        {
            if (aside != Vector3.zero) return runsOut = false;                                   // our own steering has the way; IR warnings do not steer
            if (runsOut) return runsOut = Time.timeSinceLevelLoad < runsOutUntil && FastMath.InRange(craft.GlobalPosition(), passedFrom, RunOut);
            Unit target = Combat.Target(mode);
            if (Gone(target) || craft.rb == null) return false;
            Vector3 v = craft.rb.linearVelocity, to = target.GlobalPosition() - craft.GlobalPosition();
            float speed = Mathf.Max(v.magnitude, 1f);
            bool low = v.y < -5f && craft.radarAlt < Spare + speed * speed * (1f - Flat(v).magnitude / speed) / PullsUp - Reacts * v.y;
            if (!low && !(target.speed < Standing && Flat(to).magnitude < Inside && Vector3.Angle(v, to) > Wide)) return false;
            runsOut = true;
            runsOutUntil = Time.timeSinceLevelLoad + RunOutS;
            runsTo = Flat(v).normalized;
            passedFrom = craft.GlobalPosition();
            Log.Event("ai_pass", "unit", craft.persistentID.Id, "why", low ? "low" : "inside", "h", craft.radarAlt, "vy", v.y, "d", to.magnitude, "ammo", gun.Ammo);
            return true;
        }

        // ------------------------------------------------------------------------------------------------ copies of shared data

        private static AircraftParameters own, ownOf;

        /// <summary>
        /// For the combat state of a launched aircraft only; the shared one stays as it is. Below twice the landing speed the game pulls the wanted height down to 100 m within seconds. Ours is 95.8, so an aircraft that keeps to the launch speed of
        /// the interceptors would leave its C-75 downwards. With 50 that begins at 100 m/s, below the floor, where height for speed is right; the state reads this value for nothing else. 1200 m is the shortest runway it may look for.
        /// </summary>
        private static AircraftParameters Own(AircraftParameters shared)
        {
            if (own != null && ownOf == shared) return own;
            ownOf = shared;
            own = Instantiate(shared);
            own.name = shared.name;
            own.hideFlags = HideFlags.DontUnloadUnusedAsset;
            own.landingSpeed = 50f; own.takeoffDistance = 1200f; own.cruiseThrottle = .9f;
            return own;
        }

        private static WeaponInfo pass, passOf;

        /// <summary>
        /// The AI flies at a target with a gun only if its data say that it points ahead. The copy goes to the weapon station alone, which is where the AI reads it. The gun keeps its own data and gives them to its rounds, so GunFuze knows them as before
        /// and the shared ones, which tell a player's sight that this is a turret, stay as they are.
        /// </summary>
        private static WeaponInfo Strafe(WeaponInfo shared)
        {
            if (pass != null && (passOf == shared || pass == shared)) return pass;
            passOf = shared;
            pass = Instantiate(shared);
            pass.name = shared.name;
            pass.hideFlags = HideFlags.DontUnloadUnusedAsset;
            pass.boresight = true;
            return pass;
        }

        // ------------------------------------------------------------------------------------------------ for tests

        /// <summary>One line: what it is doing, its target, the rounds in the air.</summary>
        internal static string Describe(Aircraft a)
        {
            AiWeapons w = Of(a);
            if (w is null || Gone(a)) return "no ai weapons";
            Unit target = w.Fights ? Combat.Target(w.mode) : null;
            WeaponStation station = a.weaponManager.currentWeaponStation;
            int air = 0, closing = 0;
            foreach (Sent s in w.sent) { if (Flies(s)) air++; if (Closes(s)) closing++; }
            string N(float x) => x.ToString("0.##", CultureInfo.InvariantCulture);
            return $"state=\"{w.pilot.GetCurrentState()}\" fights={w.Fights} target={(Gone(target) ? "none" : target.definition.jsonKey + "#" + target.persistentID.Id)} weapon=\"{(station != null && station.WeaponInfo != null ? station.WeaponInfo.weaponName : "none")}\""
                + $" quads={(w.quads != null ? w.quads.Ammo : 0)} air={air} closing={closing} slow={w.slow} aside={w.aside != Vector3.zero} waits={w.waits} waited={N(w.idle)} sprint={w.sprint} v={N(a.speed)} pace={N(w.slow ? Slow : w.waits ? w.pace : 0f)} floor={N(w.floor)} throttle={N(a.GetInputs().throttle)}"
                + $" h={N(a.radarAlt)} fuel={N(a.GetFuelLevel())} escort={w.escort} c75={(w.carrier != null ? N(Vector3.Distance(a.transform.position, w.carrier.transform.position)) : "none")}";
        }
    }
}
