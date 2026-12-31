using System;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The way home of an aircraft that was launched in flight, in place of the game's landing state, which knows runways and the game's own hovering planes but no rotors that have to come back first. Server only: the game runs the states of
    /// its AI pilots nowhere else, and the other machines follow through ConvertNet and the inputs the game sends anyway.
    /// This class looks at the game and carries out; what is done when, and how it is flown, stands in <see cref="HomePlan"/>.
    /// </summary>
    internal sealed class HomeState : AIPilotLandingState
    {
        private const float LookS = 1f, FindS = 10f, GroundS = 0.5f, FlareS = 2f;           // s between two looks at the place, two searches, two looks at the ground ahead, two flares
        private const float SmallDeck = 15000f, InUse = 5000f, Inside = 15f, Clear = 15f;   // m: a detour a large place is worth, and a free one; so far inside the base, or the game does not count it as home; no other aircraft so near the place
        private const float Column = 260f, ColumnWide = 18f, ColumnSlow = 12f;               // m, m, m/s: nor one that hangs in the air over it: an aircraft that starts there goes straight up, turns, and may have to come down again
        private const float LostParts = 0.12f, HighEnough = 40f, StillMost = 10f;           // as the game's own AI; s standing somewhere else
        private const int Looks = 6;                                                        // points on the stretch ahead at which the ground is looked at
        private const int FaultsMost = 20;                                                  // Guard gives a site up after so many: then nobody would fly

        /// <summary>One place to land on: a pad of a base or a spot on a deck.</summary>
        internal sealed class Home { public Airbase Base; public Airbase.VerticalLandingPoint Point; }

        private readonly AircraftDriver driver;
        private Conversion c;
        private HomePlan plan;
        private Home home, queued;
        private bool blocked, broken;
        private float nextLook, nextFind, nextGround, nextFlare, ground, still, friend;
        private Vector3 away;
        private int faults;

        internal HomeState(AircraftDriver driver) { this.driver = driver; }

        // The base class listens to the game's slow checks from its own EnterState on and would end the sortie where there is no runway: none of its versions is called.
        public override void EnterState(Pilot pilot)
        {
            this.pilot = pilot;
            Initialize(pilot);
            bool hovers = aircraft.IsAutoHoverEnabled();                                    // from DepartState: it has just left its pad and cannot go back to it
            if (!hovers) aircraft.SetFlightAssist(true);                                    // also tells the flight computer which aircraft it flies
            // low on fuel the fighting state goes home in the middle of an evasion too, with its trigger still down: nobody else would let it go, and all flares would leave at once
            if (aircraft.countermeasureTrigger) aircraft.Countermeasures(false, aircraft.countermeasureManager.activeIndex);
            c = Conversion.Of(driver.Aircraft);
            plan = new HomePlan();
            if (hovers) plan.FromHover(aircraft.rb.linearVelocity);
            stateDisplayName = "home: cruise";
            home = queued = null; blocked = broken = false; faults = 0;
            nextLook = nextFind = nextGround = nextFlare = still = 0f;
            Log.Event("home", "unit", aircraft.persistentID.Id, "fuel", aircraft.GetFuelQuantity(), "v", aircraft.speed, "h", aircraft.radarAlt, "mass", aircraft.GetMass());
        }

        public override void UpdateState(Pilot pilot) { }
        public override void LeaveState() { }

        public override void FixedUpdateState(Pilot pilot)
        {
            // Not Guard.Run: that gives up after 20 faults, and an aircraft whose state does nothing any more never ends its sortie.
            try { if (!broken) Fly(); }
            catch (Exception e)
            {
                Guard.Caught("home", e);
                if (++faults < FaultsMost) return;
                broken = true;
                aircraft.StartEjectionSequence();
            }
        }

        private void Fly()
        {
            if (aircraft == null || aircraft.disabled || aircraft.rb == null) return;
            if (c == null) { End("no_conversion"); return; }
            float now = Time.timeSinceLevelLoad;
            if (now >= nextLook) { nextLook = now + LookS; if (Look(now)) return; }
            if (now >= nextGround) { nextGround = now + GroundS; ground = Ahead(); }
            HomeStep was = plan.Step;
            HomeOrder o = plan.Next(Sense());
            if (plan.Step != was) Changed(was, now);
            if (o.End) { End(plan.Why); return; }
            Obey(o);
        }

        // ---- looking -------------------------------------------------------------------------------------------------

        /// <summary>Once a second. True: this state is over.</summary>
        private bool Look(float now)
        {
            Vector3 at = aircraft.transform.position;
            if (WaterManager.IsUnderWater(aircraft.cockpit.xform.position)) return End("under_water");
            // the game's own AI also ends the flight when it flies backwards; from a hover that is normal
            if (aircraft.radarAlt > HighEnough && aircraft.partDamageTracker.GetDetachedRatio() > LostParts) return End("parts_lost");
            still = plan.Step != HomeStep.Settle && aircraft.speed < 1f && aircraft.radarAlt < 1f ? still + LookS : 0f;
            if (still > StillMost) return End("down_elsewhere");

            bool chased = missileWarningSystem != null && missileWarningSystem.knownMissiles.Count > 0;
            if (chased && plan.Step == HomeStep.Cruise && aircraft.radarAlt > 30f && fuelChecker.HasEnoughFuel())
            {
                Log.Event("home_left", "unit", aircraft.persistentID.Id, "why", "missile");
                pilot.AICombatState = new AIPilotCombatModes(aircraft);                      // a new one: only its constructor listens to the missile warning
                pilot.SwitchState(pilot.AICombatState);
                return true;
            }
            if (chased && now >= nextFlare) { nextFlare = now + FlareS; aircraft.countermeasureManager.PopFlares(); }

            // not in the list: captured, or its ship has gone down. The end of the sortie would count as away from home there
            if (home != null && (!Stands(home) || !aircraft.NetworkHQ.GetAirbases().Contains(home.Base))) { Log.Event("home_lost", "unit", aircraft.persistentID.Id); home = null; nextFind = 0f; }
            // slowed down it only takes what auto hover can reach, and another place only for a good reason; on the last metres nothing is looked for any more
            bool near = plan.Step >= HomeStep.Slow, other = blocked || plan.Step == HomeStep.Again;
            if (now >= nextFind && plan.Step != HomeStep.Descend && plan.Step != HomeStep.Settle && plan.Step != HomeStep.Away && (home == null || !near || other))
            {
                nextFind = now + FindS;
                Home found = Find(aircraft, near && other ? home : null, near ? HomePlan.HoverReach : float.MaxValue);
                if (found != null && (home == null || found.Point != home.Point && !(near && Blocked(aircraft, found.Point))))
                {
                    home = found;
                    Log.Event("home_found", "unit", aircraft.persistentID.Id, "base", home.Base.name, "size", home.Point.size, "ship", home.Point.unitPart != null, "d", Flat(home.Point.point.position - at).magnitude, "in_use", home.Point.IsOccupied(aircraft));
                }
            }
            // once for each place: the queue takes a second entry of the same aircraft, and gives an aircraft up only when it is gone
            if (home != null && queued?.Point != home.Point && plan.Step >= HomeStep.Approach && plan.Step <= HomeStep.Descend) { home.Point.RegisterLanding(aircraft); queued = home; }
            blocked = home != null && Blocked(aircraft, home.Point);
            if (plan.Step == HomeStep.Away) Friends(at);
            return false;
        }

        private static bool Blocked(Aircraft a, Airbase.VerticalLandingPoint p)
        {
            if (p.IsOccupied(a)) return true;
            // the queue only knows those who asked: a player's helicopter may stand there
            foreach (PersistentID id in a.NetworkHQ.factionUnits)
                if (UnitRegistry.TryGetUnit((PersistentID?)id, out Unit u) && u is Aircraft other && other != a && !other.disabled && OnIt(other, p)) return true;
            return false;
        }

        private static bool OnIt(Aircraft other, Airbase.VerticalLandingPoint p)
        {
            Vector3 d = other.transform.position - p.point.position;
            if (d.sqrMagnitude < Clear * Clear) return true;
            return d.y > 0f && d.y < Column && Flat(d).sqrMagnitude < ColumnWide * ColumnWide && other.rb != null && Flat(other.rb.linearVelocity - p.GetVelocity()).sqrMagnitude < ColumnSlow * ColumnSlow;
        }

        /// <summary>Which way is away from everything of our own, and how far the nearest of it is.</summary>
        private void Friends(Vector3 at)
        {
            Vector3 sum = Vector3.zero;
            friend = float.MaxValue;
            void Count(Vector3 p)
            {
                Vector3 d = Flat(at - p);
                float m = Mathf.Max(d.magnitude, 1f);
                friend = Mathf.Min(friend, m);
                sum += d / (m * m);
            }
            foreach (Airbase b in aircraft.NetworkHQ.GetAirbases()) if (b.center != null) Count(b.center.position);
            foreach (PersistentID id in aircraft.NetworkHQ.factionUnits)
                if (UnitRegistry.TryGetUnit((PersistentID?)id, out Unit u) && u != aircraft && !u.disabled) Count(u.transform.position);
            if (sum.sqrMagnitude > 0f) away = sum.normalized;
        }

        /// <summary>
        /// How high the ground, a ship or the sea is below and on the next stretch, seen from the wheels: below 0. The autopilot's own look ahead (TerrainWaypoint) wants to see the ground at the far end and adds 120 m and more
        /// where a roof stands before it; low over a base that would send the aircraft up again and again.
        /// </summary>
        private float Ahead()
        {
            Vector3 at = aircraft.transform.position, way = Flat(aircraft.rb.linearVelocity) * HomePlan.LookAheadS;
            float highest = -aircraft.radarAlt;
            if (way.magnitude < 70f) return highest;
            for (int i = 1; i <= Looks; i++)
            {
                Vector3 p = at + way * ((float)i / Looks);
                if (Physics.Linecast(p + Vector3.up * 500f, p + Vector3.down * 2000f, out RaycastHit hit, (int)PhysicsLayers.StaticsMask | (int)PhysicsLayers.ShipsMask | (int)PhysicsLayers.WaterMask))
                    highest = Mathf.Max(highest, hit.point.y - at.y + aircraft.definition.spawnOffset.y);
            }
            return highest;
        }

        private HomeSense Sense()
        {
            Transform t = aircraft.transform;
            Vector3 v = aircraft.rb.linearVelocity, along = t.InverseTransformDirection(v), wheels = t.position + Vector3.down * aircraft.definition.spawnOffset.y;
            var s = new HomeSense
            {
                Dt = Time.fixedDeltaTime, Speed = aircraft.speed, Velocity = v, Forward = t.forward, Height = aircraft.radarAlt, Ground = ground - Time.fixedDeltaTime * v.y,
                Nose = Mathf.Asin(Mathf.Clamp(t.forward.y, -1f, 1f)) * Mathf.Rad2Deg, Bank = Mathf.Atan2(-t.right.y, t.up.y) * Mathf.Rad2Deg,
                Alpha = v.sqrMagnitude > 100f ? Mathf.Atan2(-along.y, along.z) * Mathf.Rad2Deg : 0f,
                JetLaw = c.Law.Share, OnRotors = c.Seq.Stage == Stage.Rotor, OnJets = c.Seq.JetOpen >= 1f && c.Seq.Stage != Stage.Load, Jammed = !c.Rotors.All(r => r.CanFold) || c.Seq.TimedOut,
                Fuel = aircraft.GetFuelLevel(), Hovers = aircraft.IsAutoHoverEnabled(), Landed = aircraft.IsLanded(), HasPlace = home != null, Blocked = blocked, Away = away, Friend = friend,
            };
            ground = s.Ground;                                                              // between two looks our own climb goes on changing it
            if (home != null)
            {
                s.ToPlace = home.Point.point.position - wheels;
                s.ToApproach = home.Point.GetApproachPoint(aircraft).ToLocalPosition() - wheels;
                s.Deck = home.Point.GetVelocity();
            }
            return s;
        }

        // ---- doing ---------------------------------------------------------------------------------------------------

        private void Obey(in HomeOrder o)
        {
            c.AiWish = o.Wish;
            LandingGear.GearState gear = aircraft.gearState;
            if (o.Gear ? gear == LandingGear.GearState.LockedRetracted : gear == LandingGear.GearState.LockedExtended) aircraft.SetGear(o.Gear);      // on the way it would not listen
            controlInputs.brake = o.Brake;
            if (o.Autopilot)
            {
                // aimed with the way it flies, not with the nose: else the autopilot would point the gun, if that is the weapon in hand, and not the aircraft
                aircraft.autopilot.AutoAim(aircraft.GlobalPosition() + o.Aim, true, false, false, 0.5f, 90f, true, o.AimHeight, Vector3.zero);
                controlInputs.throttle = o.Lever;                                            // after it: near a closed zone it pushes the lever itself
                return;
            }
            ControlsFilter filter = aircraft.GetControlsFilter();
            if (o.Hover != filter.IsAutoHoverEnabled())
            {
                controlInputs.throttle = o.Lever;
                if (o.Hover) filter.ToggleAutoHover(); else filter.SetAutoHover(false);      // only Toggle goes on with the lever where it is
            }
            if (filter.IsAutoHoverEnabled())
            {
                object hover = Game.AutoHover.GetValue(filter);
                Hovering.Speed.SetValue(hover, o.Hold);
                Hovering.Looked.SetValue(hover, Time.timeSinceLevelLoad);                    // it has just looked for a ship: this speed stays
            }
            controlInputs.pitch = o.Pitch; controlInputs.yaw = o.Yaw; controlInputs.roll = o.Roll; controlInputs.throttle = o.Lever;
            aircraft.FilterInputs();
        }

        /// <summary>The game's auto hover brings the aircraft to the speed of a ship nearby. That speed is ours to write, and so it flies wherever we want.</summary>
        private static class Hovering
        {
            public static readonly System.Reflection.FieldInfo Speed = Game.Need(Game.AutoHover.FieldType, "surfaceVelocity"), Looked = Game.Need(Game.AutoHover.FieldType, "lastShipCheck");
        }

        private void Changed(HomeStep was, float now)
        {
            stateDisplayName = "home: " + plan.Step.ToString().ToLowerInvariant();
            Log.Event("home_step", "unit", aircraft.persistentID.Id, "to", plan.Step, "from", was, "why", plan.Why, "d", home != null ? Flat(home.Point.point.position - aircraft.transform.position).magnitude : -1f, "h", aircraft.radarAlt, "v", aircraft.speed, "vy", aircraft.rb.linearVelocity.y);
            if (plan.Step == HomeStep.Again) nextFind = now;
            if (plan.Step == HomeStep.Away) { away = Flat(aircraft.transform.forward).normalized; Friends(aircraft.transform.position); }
        }

        /// <summary>The one way out: Unmanned.EndOfSortie takes it back into the inventory at home and blows it up anywhere else, and takes the pilot's state away.</summary>
        private bool End(string why)
        {
            Log.Event("home_end", "unit", aircraft.persistentID.Id, "why", why, "step", plan.Step, "landed", aircraft.IsLanded(), "friend", friend, "h", aircraft.radarAlt, "v", aircraft.speed);
            broken = true;                                                                   // nothing more from here, whatever comes of it
            controlInputs.pitch = controlInputs.yaw = controlInputs.roll = 0f;
            if (plan.Step == HomeStep.Settle) controlInputs.throttle = 0f;
            aircraft.StartEjectionSequence();
            return true;
        }

        // ---- the place -----------------------------------------------------------------------------------------------

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        private static bool Stands(Home h) =>
            h.Base != null && !h.Base.disabled && h.Point.point != null && h.Point.IsAvailable() && h.Base.center != null && h.Base.GetRadius() > Inside
            && FastMath.InRange(h.Point.point.position, h.Base.center.position, h.Base.GetRadius() - Inside);

        /// <summary>
        /// Where this aircraft can land upright: the nearest place it has fuel for, where a small deck and one that is in use count as further away; null = nowhere. Looks at every place of every base, because the game's own request looks at
        /// one place of each base only and does not say whether that one can be used.
        /// </summary>
        internal static Home Find(Aircraft a, Home except = null, float reach = float.MaxValue)
        {
            if (a == null || a.NetworkHQ == null) return null;
            AircraftDriver driver = Airframe.DriverOf(a);
            reach = Mathf.Min(reach, a.GetFuelQuantity() * EngineTuning.Of(driver != null ? driver.Engine : EngineKind.Standard).KmPerKg * 1000f);
            var large = new RunwayQuery { RunwayType = RunwayQueryType.Vertical, MinSize = 2f * a.maxRadius + 1f };
            var any = new RunwayQuery { RunwayType = RunwayQueryType.Vertical, MinSize = a.maxRadius };
            Home best = null;
            float least = float.MaxValue;
            foreach (Airbase b in a.NetworkHQ.GetAirbases())
            {
                if (!b.IsSuitable(any)) continue;
                foreach (Airbase.VerticalLandingPoint p in b.verticalLandingPoints)
                {
                    if (!p.IsSuitable(any) || except != null && except.Point == p) continue;
                    var h = new Home { Base = b, Point = p };
                    if (!Stands(h)) continue;
                    float d = Flat(p.point.position - a.transform.position).magnitude;
                    if (d > reach) continue;
                    if (!p.IsSuitable(large)) d += SmallDeck;
                    if (d < least && Blocked(a, p)) d += InUse;                              // asked last, it looks at every aircraft of ours
                    if (d < least) { least = d; best = h; }
                }
            }
            return best;
        }

        /// <summary>The game's fighting state asks for the nearest runway, long enough for a jet. Ours needs none: it goes back towards the place it will land on, and goes home at all where there are only pads.</summary>
        [HarmonyPatch(typeof(AIPilotCombatModes), "FindNearestAirbase")]
        private static class Nearest
        {
            private static bool Prefix(Aircraft ___aircraft, ref Airbase ___nearestAirbase)
            {
                AircraftDriver d = ___aircraft != null && Conversion.Live.Count > 0 ? Conversion.Of(___aircraft)?.Driver : null;
                if (d == null || !d.AiFlown) return true;
                Airbase found = null;
                Guard.Run("home_find", () => found = Find(d.Aircraft)?.Base);
                ___nearestAirbase = found;
                return false;
            }
        }

        // ---- tests ---------------------------------------------------------------------------------------------------

        /// <summary>For the test harness: where the way home of this aircraft stands.</summary>
        internal static string Describe(Aircraft a)
        {
            if (a == null || a.pilots == null || a.pilots.Length == 0) return "home none";
            if (!(a.pilots[0].currentState is HomeState s) || s.plan == null) return "home none pilot=" + (a.pilots[0].currentState?.GetType().Name ?? "none") + (a.disabled ? " disabled" : "");
            Vector3 to = s.home != null ? s.home.Point.point.position - a.transform.position : Vector3.zero;
            return string.Format(CultureInfo.InvariantCulture, "home state={0} in_state={1:0.0} since_slow={2:0.0} distance={3:0.0} above_place={4:0.0} height={5:0.00} speed={6:0.0} vy={7:0.00} stage={8} wish={9} hover={10} blocked={11} again={12} fuel={13:0} place={14} why={15}",
                s.plan.Step, s.plan.InStep, s.plan.Watch, s.home != null ? Flat(to).magnitude : -1f, s.home != null ? -to.y - a.definition.spawnOffset.y : -1f, a.radarAlt, a.speed, a.rb.linearVelocity.y,
                s.c != null ? s.c.Seq.Stage.ToString() : "none", s.c != null ? s.c.AiWish : -1, a.IsAutoHoverEnabled(), s.blocked, s.plan.Failed, a.GetFuelQuantity(), s.home != null ? s.home.Base.name.Replace(' ', '_') : "none", s.plan.Why);
        }
    }

    // <plan> the part between these two marks is what the offline check in v14/work/home compiles and flies

    /// <summary>In the order of the way home; from Change on the rotors are wanted.</summary>
    internal enum HomeStep { Cruise, Slow, Change, Brake, Approach, Wait, Descend, Settle, Again, Away }

    /// <summary>What the plan has to know in each physics step. m, m/s, degrees; vectors in world axes.</summary>
    internal struct HomeSense
    {
        public float Dt, Speed, Nose, Bank, Alpha;      // nose up, right wing down, air from below are positive
        public float Height, Ground;                     // wheels above what is below them; the highest ground below and ahead, seen from the wheels (negative = below)
        public float JetLaw, Fuel, Friend;               // 0..1 share of the jet law; 0..1 of the tanks; to the nearest friend
        public Vector3 Velocity, Forward, ToPlace, ToApproach, Deck, Away;
        public bool OnRotors, OnJets, Jammed, Hovers, Landed, HasPlace, Blocked;
    }

    /// <summary>What is to be done in this step.</summary>
    internal struct HomeOrder
    {
        public int Wish;                                 // 2 jet, 1 aeroplane on rotors, 0 hover
        public bool Gear, Autopilot, Hover, End;         // Autopilot = the game's own flies towards Aim at AimHeight; Hover = auto hover on, holding the speed Hold
        public float Pitch, Roll, Yaw, Lever, Brake, AimHeight;
        public Vector3 Aim, Hold;
    }

    /// <summary>
    /// The way home as a sequence of steps, each with a time after which it is given up, so that every flight ends: on the pad, or in the air away from friends. No game types in here.
    /// The jet part flies the game's autopilot, everything below 45 m/s the game's auto hover. Between them, from 125 to 45 m/s, nothing of the game fits: there it flies itself (Level).
    /// </summary>
    internal sealed class HomePlan
    {
        // distances in m, speeds in m/s, times in s, angles in degrees
        public static float SlowFrom = 6500f, TurnRoom = 1500f;                               // slowing begins so far from the approach point, 500 m before the place; begun nearer, it first flies out so much further
        public static float CruiseSpeed = 165f, CruiseHeight = 250f, SlowHeight = 150f, ChangeBelow = 125f;
        public static float SlowCeiling = 450f;                                                // higher above the ground ahead it does not begin to slow down: a dive keeps the speed, and on rotors it sinks at 3 to 5 m/s only
        public static float LeastChange = 100f;                                               // the lever holds this speed while the rotors come back
        public static float LeanBelow = 88f;                                                  // only then the nacelles may lean back: the faster it is, the more of the stick that takes (recorded: .86 at 98 m/s, .56 at 87)
        public static float LevelHeight = 60f, HoverBelow = 45f, HoverCan = 58f;              // the plugin allows auto hover below 60
        public static float PlaceHeight = 45f, GroundHeight = 25f, GearBelow = 60f, HoverReach = 6000f, LookAheadS = 7f;

        // Level: the nose holds the height as long as it may rise; then the rotors carry, the nose brakes with their pull and the lever holds the height
        public static float HeightGain = 0.25f, SinkMost = 5f, ClimbMost = 8f, ClimbChange = 1.5f; // m/s of climb per m; m/s2, twice that upwards
        public static float PathGain = 1.2f, PathDamp = 1f, PathTrim = 0.15f, TrimMost = 0.04f, NoseCatch = 1.2f, AlphaMost = 16f, NoseLeast = -8f; // 1/s, -, 1/s2, rad/s: the trim keeps up with the nacelles, whose turning wants ever more stick
        public static float NoseFast = 9f, NoseSlow = 17f, NoseFastV = 95f, NoseSlowV = 60f;   // how far the nose may rise
        public static float CarryBelow = 75f, CarryS = 3f;                                     // from here on the rotors may carry; s until they do it alone
        public static float LeverGain = 0.05f, LeverDamp = 0.05f, LeverBack = 0.2f, LeverStart = 0.12f;          // per second and m/s; per second and m/s2; per second
        public static float BankMost = 20f, BankGain = 0.6f, RollGain = 1f;
        public static float RotorPitch = 0.7f, JetPitch = 0.35f, RotorRoll = 1.2f, JetRoll = 3f, RotorYaw = 0.8f;      // rad/s at full stick, both laws (Laws.MaxRate; ControlsFilter.FlyByWire at 110 m/s)

        // auto hover as steering
        public static float HoverFast = 30f, HoverSlow = 1f, HoverGain = 0.25f, HoverChange = 2.5f, HoverBegin = 7f;     // m/s; m/s2 of the last stretch; 1/s; m/s2 of the wish; m/s
        public static float DriftGain = 0.02f, DriftMost = 2f, DriftNear = 15f, YawGain = 0.03f, YawMost = 0.5f;
        public static float SinkFast = 2.4f, SinkSlow = 1f, SlowBelow = 6f, OffMost = 4f, HoldAbove = 5f, Over = 3f, OverSpeed = 2f;
        public static float StandOff = 75f, InLine = 150f, OffLine = 35f;                       // where it waits; where it turns in if it comes from the closed side; degrees

        public static float CruiseMost = 900f, LostMost = 25f, SlowMost = 40f, ChangeMost = 20f, BrakeMost = 60f, BrakeLast = 90f, HoverMost = 60f, WaitMost = 120f, DescendMost = 60f, SettleMost = 10f, AgainMost = 15f, AwayMost = 60f;
        public static float WatchMost = 480f, LandedFor = 1.5f, AwayFar = 1500f, AwayHeight = 300f, FuelLeast = 0.04f;

        public HomeStep Step { get; private set; } = HomeStep.Cruise;
        /// <summary>s in this step, and since slowing began.</summary>
        public float InStep { get; private set; }
        public float Watch { get; private set; }
        public int Failed { get; private set; }
        public string Why { get; private set; } = "start";

        private bool outbound, begun, leaning, jetAway;
        private float lost, landed, lever, rose, approachMost, dy, pull, climb, trim, carry;
        private Vector3 hold, drift;

        /// <summary>It hovers on its rotors already: nothing to slow down and nothing to change, straight on to the place.</summary>
        public void FromHover(Vector3 velocity)
        {
            Step = HomeStep.Approach; Why = "hovers"; hold = Flat(velocity);
            begun = leaning = true; approachMost = WatchMost;                                // how far it is nobody knows yet
        }

        public HomeOrder Next(in HomeSense s)
        {
            InStep += s.Dt;
            if (Step > HomeStep.Cruise) Watch += s.Dt;
            lost = s.HasPlace ? 0f : lost + s.Dt;
            pull = Mathf.Lerp(pull, (s.Velocity.y - dy) / Mathf.Max(s.Dt, 0.001f), s.Dt / 0.2f);       // m/s2 upwards, without the shaking of the airframe
            dy = s.Velocity.y;
            Choose(s);
            return Fly(s);
        }

        private void Go(HomeStep to, string why, in HomeSense s)
        {
            Step = to; Why = why; InStep = 0f; landed = 0f;
            if (to == HomeStep.Approach) approachMost = HoverMost + Flat(s.ToPlace).magnitude / 10f;
            if (to == HomeStep.Away) jetAway = s.OnJets;
        }

        private void Fail(string why, in HomeSense s) { if (++Failed < 2) Go(HomeStep.Again, why, s); else Go(HomeStep.Away, why, s); }

        // ---- which step ----------------------------------------------------------------------------------------------

        private void Choose(in HomeSense s)
        {
            float far = Flat(s.ToPlace).magnitude, line = Flat(s.ToApproach).magnitude;
            if (Watch > WatchMost && Step != HomeStep.Away && Step != HomeStep.Settle) { Go(HomeStep.Away, "watch", s); return; }
            switch (Step)
            {
                case HomeStep.Cruise:
                    if (s.Jammed) Go(HomeStep.Away, "rotors", s);
                    else if (s.Fuel < FuelLeast) Go(HomeStep.Away, "fuel", s);
                    else if (InStep > CruiseMost) Go(HomeStep.Away, "time", s);
                    else if (lost > LostMost) Go(HomeStep.Away, "no_place", s);
                    else if (s.HasPlace)
                    {
                        if (!begun) { begun = true; outbound = line < 0.9f * SlowFrom; }
                        bool high = -s.Ground > SlowCeiling;                                   // it comes from the height of a C-75
                        if (outbound) outbound = high || line < SlowFrom + TurnRoom;
                        else if (line < SlowFrom)
                        {
                            if (!high && Mathf.Abs(Off(s.Velocity, s.ToApproach)) < 30f) Go(HomeStep.Slow, "near", s);
                            else outbound = high || line < 0.7f * SlowFrom;                    // it came round too close
                        }
                    }
                    break;
                case HomeStep.Slow:
                    if (s.Jammed) Go(HomeStep.Away, "rotors", s);
                    else if (s.Speed <= ChangeBelow) Go(HomeStep.Change, "slow", s);
                    else if (InStep > SlowMost) Go(HomeStep.Away, "time", s);
                    break;
                case HomeStep.Change:
                    if (s.OnRotors) Go(HomeStep.Brake, "rotors", s);
                    else if (s.Jammed || InStep > ChangeMost) Go(HomeStep.Away, "rotors_late", s);
                    break;
                case HomeStep.Brake:
                    if (s.Speed <= HoverBelow || InStep > BrakeMost && s.Speed <= HoverCan) Go(HomeStep.Approach, "slow", s);
                    else if (InStep > BrakeLast) Go(HomeStep.Away, "time", s);
                    break;
                case HomeStep.Approach:
                    if (!s.HasPlace) Fail("no_place", s);
                    else if (s.Blocked && far < 2f * StandOff) Go(HomeStep.Wait, "in_use", s);
                    else if (far < Over && Flat(s.Velocity - s.Deck).magnitude < OverSpeed && -s.ToPlace.y < PlaceHeight + 15f) Go(HomeStep.Descend, "over", s);
                    else if (InStep > approachMost) Fail("time", s);
                    break;
                case HomeStep.Wait:
                    if (!s.HasPlace) Fail("no_place", s);
                    else if (!s.Blocked) Go(HomeStep.Approach, "free", s);
                    else if (InStep > WaitMost) Fail("in_use", s);
                    break;
                case HomeStep.Descend:
                    if (s.Height < 0.2f) Go(HomeStep.Settle, "down", s);
                    else if (!s.HasPlace) Fail("no_place", s);
                    else if (s.Blocked && Above(s) > SlowBelow + 2f) Go(HomeStep.Wait, "in_use", s);
                    else if (InStep > DescendMost) Fail("time", s);
                    break;
                case HomeStep.Settle:
                    landed = s.Landed ? landed + s.Dt : 0f;
                    if (landed <= LandedFor && InStep > 1f && s.Height > HoldAbove) Fail("off_the_deck", s);
                    break;
                case HomeStep.Again:
                    if (InStep > 5f && s.HasPlace && -s.ToPlace.y > PlaceHeight - 5f) Go(HomeStep.Approach, "again", s);
                    else if (InStep > AgainMost) { if (s.HasPlace) Go(HomeStep.Approach, "again", s); else Go(HomeStep.Away, "no_place", s); }
                    break;
            }
        }

        // ---- how it flies --------------------------------------------------------------------------------------------

        private HomeOrder Fly(in HomeSense s)
        {
            leaning |= Step == HomeStep.Brake && s.Speed < LeanBelow;
            var o = new HomeOrder { Wish = Step == HomeStep.Away ? (jetAway ? 2 : 0) : Step < HomeStep.Change ? 2 : Step == HomeStep.Change || Step == HomeStep.Brake && !leaning ? 1 : 0 };
            o.Gear = o.Wish == 0 && Step != HomeStep.Again && Step != HomeStep.Away && s.Speed < GearBelow;
            switch (Step)
            {
                case HomeStep.Cruise:
                    Autopilot(ref o, s, !s.HasPlace ? Flat(s.Velocity) : outbound ? -Flat(s.ToPlace) : s.ToApproach, CruiseHeight, CruiseSpeed);
                    break;
                case HomeStep.Slow:
                    Autopilot(ref o, s, s.ToApproach, SlowHeight, 0f);
                    break;
                case HomeStep.Change:
                    // begun height, held: it goes down once the rotors carry
                    if (rose == 0f) rose = Mathf.Max(-s.Ground, LevelHeight);
                    Level(ref o, s, s.Ground + rose, s.ToApproach);
                    o.Lever = Mathf.Clamp01((LeastChange - s.Speed) * 0.08f);
                    lever = o.Lever;
                    break;
                case HomeStep.Brake:
                    Level(ref o, s, s.Ground + LevelHeight, s.ToApproach);
                    break;
                case HomeStep.Approach: { Vector3 to = Lead(s); Steer(ref o, s, to, HoverFast, Rise(s, PlaceHeight), Flat(to).magnitude > 60f ? to : Face(s)); break; }
                case HomeStep.Wait: { Vector3 to = Flat(s.ToPlace) + Bow(s) * StandOff; Steer(ref o, s, to, HoverFast, Rise(s, PlaceHeight), s.ToPlace); break; }
                case HomeStep.Descend:
                {
                    float above = Above(s);
                    bool off = above > HoldAbove && Flat(s.ToPlace).magnitude > OffMost;
                    Steer(ref o, s, s.ToPlace, HoverFast, 0f, Face(s));
                    o.Lever = Climb(off ? 0f : above > SlowBelow ? -SinkFast : -SinkSlow);
                    break;
                }
                case HomeStep.Settle:
                    o.Brake = 1f;
                    o.End = landed > LandedFor || InStep > SettleMost;
                    if (o.End) Why = landed > LandedFor ? "home" : "not_still";
                    break;
                case HomeStep.Again:
                    Steer(ref o, s, Vector3.zero, 0f, Rise(s, PlaceHeight + 15f), s.Forward);
                    break;
                case HomeStep.Away:
                    o.End = InStep > AwayMost || InStep > 5f && s.Friend > AwayFar;
                    if (jetAway) Autopilot(ref o, s, s.Away * 10000f, AwayHeight, CruiseSpeed);
                    else Steer(ref o, s, s.Away * 10000f, HoverFast, s.Ground + AwayHeight * 0.5f, s.Away);
                    break;
            }
            return o;
        }

        private static void Autopilot(ref HomeOrder o, in HomeSense s, Vector3 to, float height, float speed)
        {
            o.Autopilot = true; o.AimHeight = height;
            to.y = 0f;
            o.Aim = to.sqrMagnitude > 1f ? to.normalized * Mathf.Max(to.magnitude, 3000f) : Flat(s.Forward).normalized * 3000f;      // near the point it would turn round it
            o.Aim.y = s.Ground + height;
            o.Lever = speed > 0f ? Mathf.Clamp(0.3f + (speed - s.Speed) * 0.03f, 0.05f, 1f) : 0f;      // at exactly 0 the split flaps open
        }

        /// <summary>Level flight without the game: from the jet's last speed down to where auto hover may take over. rise = m to climb.</summary>
        private void Level(ref HomeOrder o, in HomeSense s, float rise, Vector3 to)
        {
            climb = Mathf.MoveTowards(climb, Mathf.Clamp(HeightGain * rise, -SinkMost, ClimbMost), (rise > 0f ? 2f : 1f) * ClimbChange * s.Dt);
            float v = Mathf.Max(s.Speed, 20f), miss = climb - s.Velocity.y;
            float most = Mathf.Min(Mathf.Lerp(NoseSlow, NoseFast, (v - NoseSlowV) / (NoseFastV - NoseSlowV)) - s.Nose, AlphaMost - s.Alpha);
            float bank = s.Bank * Mathf.Deg2Rad;
            float down = (NoseLeast - s.Nose) * Mathf.Deg2Rad * NoseCatch, up = most * Mathf.Deg2Rad * NoseCatch;
            float turn = (PathGain * miss - PathDamp * pull) / v + trim + 9.81f / v * Mathf.Tan(bank) * Mathf.Sin(bank);      // rad/s; the last part is what a turn takes
            if (turn > down && turn < up) trim = Mathf.Clamp(trim + PathTrim * PathGain * Mathf.Clamp(miss, -3f, 3f) / v * s.Dt, -TrimMost, TrimMost);
            carry = Mathf.MoveTowards(carry, lever > 0f && v < CarryBelow ? 1f : 0f, s.Dt / CarryS);
            turn = Mathf.Lerp(Mathf.Clamp(turn, down, up), up, carry);
            o.Pitch = Mathf.Clamp(-turn / Mathf.Lerp(RotorPitch, JetPitch, s.JetLaw), -1f, 1f);

            float wishBank = Mathf.Clamp(Off(s.Velocity, to) * BankGain, -BankMost, BankMost);
            if (!s.HasPlace || Flat(to).magnitude < 600f) wishBank = 0f;                             // no tight turn round a point it is about to pass
            o.Roll = Mathf.Clamp((wishBank - s.Bank) * Mathf.Deg2Rad * RollGain / Mathf.Lerp(RotorRoll, JetRoll, s.JetLaw), -0.4f, 0.4f);
            o.Yaw = Mathf.Clamp(9.81f * Mathf.Tan(bank) / v / RotorYaw, -0.3f, 0.3f) * (1f - s.JetLaw);

            // Exactly 0 as long as the nose does it alone: only there the split flaps are open. Fast, with room left for the nose, it goes back to 0: the nacelles still point forward, and it would only gain speed again.
            float rate = LeverGain * miss - LeverDamp * pull;
            if (v > CarryBelow && most > 3f && miss < 3f) rate = Mathf.Min(rate, -LeverBack);
            if (lever > 0f || most < 3f && miss > 0.5f || miss > 3f) lever = Mathf.Clamp01((lever > 0f ? lever : LeverStart) + rate * s.Dt);
            o.Lever = lever;
        }

        /// <summary>Auto hover as steering: it takes the aircraft to the speed Hold. to = the way there, rise = m to climb, look = where the nose turns.</summary>
        private void Steer(ref HomeOrder o, in HomeSense s, Vector3 to, float most, float rise, Vector3 look)
        {
            Vector3 flat = Flat(to), v = Flat(s.Velocity);
            if (!s.Hovers && (!s.OnRotors || s.Speed > HoverCan || s.Height < 1.5f))
            {
                Level(ref o, s, Mathf.Max(rise, s.Ground + GroundHeight), s.Velocity);       // still too fast for it, or sent here out of the change
                hold = v;
                return;
            }
            // it leans by the root of what it is too fast: begun with this much less, the nose stays about where it was while braking
            if (!s.Hovers) { hold = Vector3.MoveTowards(v, Vector3.zero, s.Nose > 5f ? HoverBegin : 0f); drift = Vector3.zero; }
            float far = flat.magnitude;
            // the wind leaves it a little beside the point
            if (far < DriftNear) drift = Vector3.ClampMagnitude(drift + flat * (DriftGain * s.Dt), DriftMost); else drift = Vector3.MoveTowards(drift, Vector3.zero, s.Dt);
            Vector3 wish = Flat(s.Deck) + drift + (far > 0.01f ? flat / far * Mathf.Min(most, Mathf.Min(HoverGain * far, Mathf.Sqrt(2f * HoverSlow * far))) : Vector3.zero);
            hold = Vector3.MoveTowards(hold, wish, HoverChange * s.Dt);
            o.Hover = true; o.Hold = hold;
            if (Flat(look).sqrMagnitude > 0.01f) o.Yaw = Mathf.Clamp(Off(s.Forward, look) * YawGain, -YawMost, YawMost);
            lever = o.Lever = s.Hovers ? Climb(Mathf.Clamp(HeightGain * 1.6f * rise, -3f, 3f)) : lever;
        }

        /// <summary>The lever for a climb of auto hover: 8 m/s for the whole way, nothing within a tenth of the middle.</summary>
        private static float Climb(float v) => Mathf.Clamp01(0.5f + v / 8f);
        /// <summary>m to climb to be so high above the place, and clear of the ground around it.</summary>
        private static float Rise(in HomeSense s, float above) => Mathf.Max(s.ToPlace.y + above, s.Ground + GroundHeight);
        /// <summary>Wheels above the place; beside a deck the height below them is that of the sea.</summary>
        private static float Above(in HomeSense s) => Mathf.Min(s.Height, Mathf.Max(-s.ToPlace.y, 0f));
        /// <summary>From the place towards the side it may be approached from.</summary>
        private static Vector3 Bow(in HomeSense s) => Flat(s.ToApproach - s.ToPlace).normalized;
        /// <summary>Where the nose points on the last metres: in from the approach side. Over the place itself that direction turns round with every metre of drift (a pad on land may be approached from all sides), so there the nose stays where it is.</summary>
        private static Vector3 Face(in HomeSense s) => Flat(s.ToPlace).magnitude > DriftNear ? -Bow(s) : Vector3.zero;

        /// <summary>Straight to the place, or first to a point before it when it comes from the closed side: on a ship the bridge stands there.</summary>
        private static Vector3 Lead(in HomeSense s)
        {
            Vector3 bow = Bow(s), from = -Flat(s.ToPlace);
            return from.magnitude > 40f && Mathf.Abs(Off(bow, from)) > OffLine ? s.ToPlace + bow * InLine : s.ToPlace;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
        /// <summary>Degrees from the direction a to the direction b seen from above, right is positive.</summary>
        private static float Off(Vector3 a, Vector3 b)
        {
            float d = (Mathf.Atan2(b.x, b.z) - Mathf.Atan2(a.x, a.z)) * Mathf.Rad2Deg;
            return d > 180f ? d - 360f : d < -180f ? d + 360f : d;
        }
    }
    // </plan>
}
