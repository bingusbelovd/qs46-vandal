using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The start of an aircraft that one of the game's own pilots gets on the ground: placed there by a mission, or put out of the stock by FactionHQ.DeployAIAircraft (which PlayersOnly allows only while <see cref="Installed"/>). The
    /// prefab's pilot type has no AI of the game, so up to 1.5.2 a placed one had no state at all and stood where it was for ever. Here it goes straight up, turns to open air, becomes a jet, and from there on it is what the C-75 drops:
    /// AiWeapons, the game's fighting state, HomeState. Server only, like every state of an AI pilot.
    /// This class looks at the game and carries out; what is done when, and how it is flown, stands in <see cref="DepartPlan"/>.
    /// </summary>
    internal sealed class DepartState : PilotBaseState, IDepartWorld
    {
        private const float LookS = 0.5f, StandMost = 60f, AttachMost = 10f;               // s between two looks; s on the ground, whatever the plan thinks; s until our own parts must be there
        private const float HalfWide = 8.2f, HalfLong = 7.5f, Low = 3f, High = 60f;        // m: the column over the pad that must be empty: the aircraft with half a metre round it, from above the walls of a revetment on
        private const float Above = 120f, Coming = 75f, ComingFast = 2f, Lander = 400f;    // m, m/s: how high over the pad another aircraft still counts; one that flies towards it; one that has asked for a landing place here
        private const float Together = 45f, HangsOver = 40f, Hole = 4f, Down = 14f;            // m: of two of ours so close one waits; an aircraft so far overhead stops the climb; the lift is away; how deep one may stand on it
        private const float Patience = 20f, Margin = 0.6f;                                  // s after which it also goes up close beside another one that stands, without the half metre round it
        private const float BandHigh = 30f, Traffic = 500f, Room = 20f;                    // m: the way out is looked at so high above its lowest line; other aircraft on its first stretch, so far to the side
        private const float LostParts = 0.12f;                                              // as the game's own AI
        private const int FaultsMost = 20;
        private static readonly int solid = (int)PhysicsLayers.StaticsMask | (int)PhysicsLayers.ShipsMask;
        private static readonly Collider[] touched = new Collider[4];

        private readonly AircraftDriver driver;
        private Conversion c;
        private DepartPlan plan;
        private Hangar hangar;
        private Rigidbody deck;                                                             // of the ship it stands on; null on land
        private Vector3 spot;                                                               // where the wheels stood, seen from the deck
        private GlobalPosition place;                                                       // the same on land
        private DepartWay way;
        private string sky;
        private bool sound, over, handed, waits, overhead, taken;
        private float since, nextLook, stood, ground, tops;
        private int faults;

        internal DepartState(AircraftDriver driver) { this.driver = driver; stateDisplayName = "departing"; }

        public override void EnterState(Pilot pilot)
        {
            this.pilot = pilot;
            Initialize(pilot);
            aircraft.SetFlightAssist(true);                                                 // also tells the flight computer which aircraft it flies
            aircraft.GetControlsFilter()?.GetFlyByWire()?.SetControlsLocked(false);
            hangar = aircraft.NetworkspawningHangar;
            plan = new DepartPlan();
            way = new DepartWay();
            sky = "not_looked";
            place = Wheels.ToGlobalPosition();
            Log.Event("depart", "unit", aircraft.persistentID.Id, "from", hangar != null ? hangar.name : "ground", "mass", aircraft.GetMass(), "fuel", aircraft.GetFuelLevel(), "mission", !string.IsNullOrEmpty(aircraft.UniqueName));
        }

        public override void UpdateState(Pilot pilot) { }

        /// <summary>Somebody else flies from here on. Only the fighting state and HomeState know the change of our aircraft; anyone else (the test harness) must find it as it was before.</summary>
        public override void LeaveState()
        {
            if (!handed) driver.Departs = false;
            if (!handed && aircraft != null && aircraft.IsAutoHoverEnabled()) aircraft.GetControlsFilter().SetAutoHover(false);      // HomeState goes on with it
        }

        public override void FixedUpdateState(Pilot pilot)
        {
            // not Guard.Run: that gives up after 20 faults, and an aircraft whose state does nothing any more is just what this class is there to end
            try { if (!over) Fly(); }
            catch (Exception e)
            {
                Guard.Caught("depart", e);
                if (++faults >= FaultsMost) End("faults");
            }
        }

        private void Fly()
        {
            if (aircraft == null || aircraft.disabled || aircraft.rb == null) return;
            since += Time.fixedDeltaTime;
            if (c == null)
            {
                c = Conversion.Of(aircraft);                                                // it comes with the same event of the game as this state, before or after it
                if (c == null) { if (since > AttachMost) End("no_conversion"); return; }
                c.AiWish = 0;                                                               // before anybody listens to it: 2 would stop the rotors on the pad
                driver.Departs = true;
            }
            if (since >= nextLook) { nextLook = since + LookS; if (Look()) return; }
            DepartStep was = plan.Step;
            DepartOrder o = plan.Next(Sense());
            if (plan.Step != was)
            {
                stateDisplayName = "departing: " + plan.Step.ToString().ToLowerInvariant();
                if (plan.Step == DepartStep.Lift) tops = Tops();
                Log.Event("depart_step", "unit", aircraft.persistentID.Id, "to", plan.Step, "from", was, "why", plan.Why, "s", since, "up", Over, "h", aircraft.radarAlt, "v", aircraft.speed, "vy", aircraft.rb.linearVelocity.y, "tops", tops, "turn", way.Open ? Vector3.SignedAngle(Flat(aircraft.transform.forward), way.Dir, Vector3.up) : 0f);
                if (plan.Step == DepartStep.Back) Places.Pause(hangar, plan.Why);           // from now on, not only when it stands again: the game looks every five seconds
            }
            if (o.End) { End(plan.Why); return; }
            if (o.Leave || o.Home) { HandOver(o.Home); return; }
            Obey(o);
        }

        // ---- looking -------------------------------------------------------------------------------------------------

        /// <summary>Twice a second. True: this state is over.</summary>
        private bool Look()
        {
            bool down = aircraft.radarAlt < 1f;
            if (WaterManager.IsUnderWater(aircraft.cockpit.xform.position)) return End("under_water");
            if (aircraft.partDamageTracker.GetDetachedRatio() > (down ? 0f : LostParts)) return End("parts_lost");
            if (plan.Step <= DepartStep.Lift && down) Stand();
            waits = plan.Step == DepartStep.Ready && Queue();
            stood = down && !waits && Flat(aircraft.rb.linearVelocity - Deck).magnitude < 1.5f ? stood + LookS : 0f;
            if (stood > StandMost) return End("stood");
            sound = c.Rotors.All(r => r.CanFold);
            if (plan.Step == DepartStep.Ready) sky = Sky(Wheels, aircraft.transform.rotation, Deck, aircraft, plan.InStep > Patience ? Margin : 0f);
            overhead = (plan.Step == DepartStep.Lift || plan.Step == DepartStep.Turn) && Overhead();
            taken = plan.Step == DepartStep.Back && Taken();
            if (plan.Step == DepartStep.Turn) way.Look(this, Map(Wheels), aircraft.transform.forward, aircraft.rb.linearVelocity);
            if (plan.Step == DepartStep.Go || plan.Step == DepartStep.Jet) { way.See(this, Map(Wheels), Flat(aircraft.rb.linearVelocity).magnitude); ground = way.Highest; }
            else ground = -aircraft.radarAlt;
            return false;
        }

        /// <summary>The way out counts from a fixed point of the map: the game moves its own origin along with the camera.</summary>
        private static Vector3 Map(Vector3 local) => local.ToGlobalPosition().AsVector3();
        private static Vector3 Local(Vector3 map) => new GlobalPosition(map).ToLocalPosition();

        private Vector3 Wheels => aircraft.transform.position + Vector3.down * aircraft.definition.spawnOffset.y;
        private Vector3 Spot => deck != null ? deck.transform.TransformPoint(spot) : place.ToLocalPosition();
        private Vector3 Deck => deck != null ? deck.GetPointVelocity(Spot) : Vector3.zero;
        /// <summary>m above the pad, wherever that has gone meanwhile.</summary>
        private float Over => Wheels.y - Spot.y;

        /// <summary>What it stands on. Asked of the ground itself: an aircraft of a mission has no hangar, and the lift of a ship goes down again as soon as the aircraft is 30 m away.</summary>
        private void Stand()
        {
            Vector3 at = aircraft.transform.position, wheels = Wheels;
            deck = Physics.Linecast(at, wheels + Vector3.down * 2f, out RaycastHit hit, solid) ? hit.rigidbody : null;
            if (deck != null) spot = deck.transform.InverseTransformPoint(wheels);
            place = wheels.ToGlobalPosition();
        }

        /// <summary>What stands or hangs over a place, or null: a roof, the bridge of a ship, another aircraft, or one that is just coming in. The same question before the game puts one of ours there and before it lifts off.</summary>
        internal static string Sky(Vector3 at, Quaternion heading, Vector3 deck, Aircraft self, float less = 0f)
        {
            var half = new Vector3(HalfWide, (High - Low) / 2f, HalfLong);
            if (Physics.OverlapBoxNonAlloc(at + Vector3.up * (Low + half.y), half, touched, Quaternion.Euler(0f, heading.eulerAngles.y, 0f), solid, QueryTriggerInteraction.Ignore) > 0) return touched[0].name;
            foreach (Aircraft a in UnitRegistry.allAircraft)
            {
                if (a == null || a == self || a.disabled) continue;
                Vector3 d = a.transform.position - at, to = Flat(d);
                if (d.y < -5f || d.y > Above) continue;
                if (a.radarAlt < 1f) { if (Beside(a, to, heading, less)) return "aircraft"; continue; }
                if (to.magnitude < HalfWide + a.maxRadius) return "aircraft";
                // one that waits beside the pad for ours to leave stands still: that is HomeState, and it would wait for ever
                if (to.magnitude < Coming && a.rb != null && Vector3.Dot(a.rb.linearVelocity - deck, to) < -ComingFast * to.magnitude) return "landing";
            }
            return null;
        }

        /// <summary>Another aircraft on the ground stands so close that going straight up is not safe. By the size of both: two of ours fit side by side with 16 m between them, a large one needs more, a small one less.</summary>
        private static bool Beside(Aircraft a, Vector3 to, Quaternion heading, float less) =>
            to.magnitude < Reach(to, heading, HalfWide - less, HalfLong - less) + Reach(to, a.transform.rotation, a.definition.width / 2f, a.definition.length / 2f);

        /// <summary>m from the middle of a rectangle to its edge in one direction.</summary>
        private static float Reach(Vector3 to, Quaternion heading, float wide, float ahead)
        {
            if (to.sqrMagnitude < 0.01f) return Mathf.Max(wide, ahead);
            Vector3 d = Quaternion.Euler(0f, -heading.eulerAngles.y, 0f) * to.normalized;
            return Mathf.Min(wide / Mathf.Max(Mathf.Abs(d.x), 0.001f), ahead / Mathf.Max(Mathf.Abs(d.z), 0.001f));
        }

        /// <summary>Another of ours close by goes first: the one that is up already, else the one that was there earlier. Else two that stand together would both wait for the other, or meet in the air.</summary>
        private bool Queue()
        {
            foreach (AircraftDriver d in AircraftDriver.Live)
            {
                Aircraft a = d.Aircraft;
                if (d == driver || !d.Departs || a == null || a.disabled || !(a.pilots[0].currentState is DepartState s) || s.over) continue;
                if (s.plan.Step == DepartStep.Go || s.plan.Step == DepartStep.Jet || Flat(a.transform.position - aircraft.transform.position).sqrMagnitude > Together * Together) continue;
                if (s.plan.Step != DepartStep.Ready || a.persistentID.Id < aircraft.persistentID.Id) return true;
            }
            return false;
        }

        /// <summary>Somebody is over it on the way up.</summary>
        private bool Overhead()
        {
            foreach (Aircraft a in UnitRegistry.allAircraft)
            {
                if (a == null || a == aircraft || a.disabled) continue;
                Vector3 d = a.transform.position - aircraft.transform.position;
                if (d.y > 2f && d.y < HangsOver && Flat(d).magnitude < HalfWide + a.maxRadius) return true;
            }
            return false;
        }

        /// <summary>On the way down again: the pad is not free any more. The game gives it to the next aircraft, a player's too, as soon as ours is 30 m away, and the lift of a ship goes down to fetch that one.</summary>
        private bool Taken()
        {
            Vector3 at = Spot;
            if (aircraft.radarAlt - Over > Hole && Flat(at - Wheels).magnitude < 3f) return true;
            foreach (Aircraft a in UnitRegistry.allAircraft)
            {
                if (a == null || a == aircraft || a.disabled) continue;
                Vector3 d = a.transform.position - at, to = Flat(d);
                if (d.y < -Down || a.transform.position.y > aircraft.transform.position.y + 2f) continue;
                if (a.radarAlt < 1f ? Beside(a, to, aircraft.transform.rotation, 0f) : to.magnitude < HalfWide + a.maxRadius) return true;
            }
            return false;
        }

        /// <summary>m of the highest thing round the pad above it: it turns and leaves over all of that. Looked at once, from above, with a ball as wide as the gap between two masts that must not be missed.</summary>
        private float Tops()
        {
            Vector3 at = Spot;
            float highest = 0f;
            for (int i = 0; i < 24; i++)
            {
                Vector3 from = at + Quaternion.Euler(0f, i % 8 * 45f, 0f) * Vector3.forward * (20f + i / 8 * 20f) + Vector3.up * 300f;
                if (Physics.SphereCast(from, 8f, Vector3.down, out RaycastHit hit, 300f, solid, QueryTriggerInteraction.Ignore)) highest = Mathf.Max(highest, hit.point.y - at.y);
            }
            return highest;
        }

        float IDepartWorld.Ground(Vector3 at)
        {
            Vector3 p = Local(at);
            return Physics.Linecast(p + Vector3.up * 500f, p + Vector3.down * 2000f, out RaycastHit hit, solid | (int)PhysicsLayers.WaterMask) ? at.y + hit.point.y - p.y : at.y - 2000f;
        }

        bool IDepartWorld.Free(Vector3 from, Vector3 to, float wide)
        {
            Vector3 a = Local(from) + Vector3.up * (BandHigh / 2f), line = to - from;
            var half = new Vector3(wide, BandHigh / 2f, 1f);
            Quaternion along = Quaternion.LookRotation(line);
            // the cast does not see what it begins in
            if (Physics.CheckBox(a, half, along, solid, QueryTriggerInteraction.Ignore) || Physics.BoxCast(a, half, line.normalized, along, line.magnitude, solid, QueryTriggerInteraction.Ignore)) return false;
            foreach (Aircraft other in UnitRegistry.allAircraft)
            {
                if (other == null || other == aircraft || other.disabled) continue;
                Vector3 d = other.transform.position - a;
                float far = Vector3.Dot(d, line.normalized);
                if (far > 0f && far < line.magnitude && (other.transform.position - aircraft.transform.position).sqrMagnitude < Traffic * Traffic && (d - line.normalized * far).sqrMagnitude < Room * Room) return false;
            }
            return true;
        }

        private DepartSense Sense()
        {
            Transform t = aircraft.transform;
            Vector3 v = aircraft.rb.linearVelocity, along = t.InverseTransformDirection(v), air = t.InverseTransformDirection(v - aircraft.GetWindVelocity());
            ground -= Time.fixedDeltaTime * v.y;                                            // between two looks our own climb goes on changing it
            Vector3 wheels = Wheels;
            return new DepartSense
            {
                Dt = Time.fixedDeltaTime, Speed = aircraft.speed, Velocity = v, Forward = t.forward, Height = aircraft.radarAlt, Over = Over, Ground = ground, Need = way.Need, Aside = way.Aside(Map(wheels)), Slip = air.z > 10f ? Mathf.Atan2(air.x, air.z) * Mathf.Rad2Deg : 0f, Tops = tops,
                Nose = Mathf.Asin(Mathf.Clamp(t.forward.y, -1f, 1f)) * Mathf.Rad2Deg, Bank = Mathf.Atan2(-t.right.y, t.up.y) * Mathf.Rad2Deg,
                Alpha = v.sqrMagnitude > 100f ? Mathf.Atan2(-along.y, along.z) * Mathf.Rad2Deg : 0f,
                JetLaw = c.Law.Share, Lever = controlInputs.throttle, Lowest = c.LowestSpeed, Short = c.Tilt.Angle,
                Deck = Deck, ToSpot = Spot - wheels, Way = way.Dir, Open = way.Open, Clear = sky == null, Wait = waits, Overhead = overhead, Taken = taken, Sound = sound, Drives = Alive(c.Jets[0]) && Alive(c.Jets[1]),
                Spun = c.Seq.Stage == Stage.Rotor && c.Wings.Spread && c.Rotors[0].Ratio > DepartPlan.SpunUp && c.Rotors[1].Ratio > DepartPlan.SpunUp,
                Still = (v - Deck).magnitude < 0.3f && Settled(),
                OnJets = c.Seq.JetOpen >= 1f && c.Seq.Stage == Stage.Jet, Jammed = !sound || c.Seq.TimedOut,
                Hovers = aircraft.IsAutoHoverEnabled(), GearUp = aircraft.gearState == LandingGear.GearState.LockedRetracted,
            };
        }

        /// <summary>Doors and lift have come to rest: the lift of a ship takes the aircraft up from below the deck and would still be moving under its wheels.</summary>
        private bool Settled()
        {
            if (hangar == null) return true;
            Hangar.DoorState d = hangar.NetworkdoorState;
            return d.opening ? d.openAmount >= 1f : d.openAmount <= 0f;
        }

        /// <summary>As Conversion asks before it lets a player stop the rotors.</summary>
        private static bool Alive(JetUnit j) => !j.Dead && j.Jet != null && j.Jet.GetRPM() > 0.5f * j.Jet.GetMinRPM();

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        // ---- doing ---------------------------------------------------------------------------------------------------

        private void Obey(in DepartOrder o)
        {
            c.AiWish = o.Wish;
            LandingGear.GearState gear = aircraft.gearState;
            if (o.Gear ? gear == LandingGear.GearState.LockedRetracted : gear == LandingGear.GearState.LockedExtended) aircraft.SetGear(o.Gear);      // on the way it would not listen
            controlInputs.brake = o.Brake;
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

        /// <summary>The game's auto hover brings the aircraft to the speed of a ship nearby. As in HomeState that speed is ours to write.</summary>
        private static class Hovering
        {
            public static readonly System.Reflection.FieldInfo Speed = Game.Need(Game.AutoHover.FieldType, "surfaceVelocity"), Looked = Game.Need(Game.AutoHover.FieldType, "lastShipCheck");
        }

        /// <summary>As LaunchState does it. home = it does not get away and cannot go back to its pad either: HomeState looks for another place, from the hover too, or ends it away from friends.</summary>
        private void HandOver(bool home)
        {
            over = handed = true;
            Guard.Run("ai_arm", () => AiWeapons.Arm(driver));
            if (!home) pilot.AICombatState = new AIPilotCombatModes(aircraft);               // a new one: only the constructor listens to the missile warning, and leaving the first one has ended that
            pilot.SwitchState(home ? pilot.AILandingState : pilot.AICombatState);
            Log.Event("depart_end", "unit", aircraft.persistentID.Id, "why", home ? plan.Why : "away", "step", plan.Step, "s", since, "h", aircraft.radarAlt, "v", aircraft.speed, "stage", c.Seq.Stage, "now", pilot.currentState?.GetType().Name ?? "none");
        }

        /// <summary>It does not get away from here: back into stock, and none of ours is put on this place again for some minutes, or the game would do it with its next look five seconds later.</summary>
        private bool End(string why)
        {
            if (over) return true;
            over = true;
            Log.Event("depart_end", "unit", aircraft.persistentID.Id, "why", why, "step", plan.Step, "s", since, "h", aircraft.radarAlt, "v", aircraft.speed, "sky", sky ?? "free");
            Places.Pause(hangar, why);
            controlInputs.pitch = controlInputs.yaw = controlInputs.roll = 0f;
            if (aircraft.radarAlt < 1f) controlInputs.throttle = 0f;
            aircraft.StartEjectionSequence();                                                // on a ship under way too: Aircraft.speed counts from the deck it stands on
            return true;
        }

        /// <summary>Our patch on the method that gives an AI pilot its first state really is in place. Without it (game update, another mod) a Vandal of the AI would stand for ever, so the AI must get none.</summary>
        internal static bool Installed
        {
            get
            {
                HarmonyLib.Patches on = Harmony.GetPatchInfo(AccessTools.Method(typeof(Pilot), "SetStartingAiState"));
                return on != null && on.Prefixes.Any(p => p.PatchMethod?.DeclaringType == typeof(Take)) && on.Postfixes.Any(p => p.PatchMethod?.DeclaringType == typeof(Take));
            }
        }

        /// <summary>The aircraft that come into being on the ground with a pilot of the game. In the air (a mission may place them there) they stay what they were: nothing of ours has flown that yet.</summary>
        [HarmonyPatch(typeof(Pilot), "SetStartingAiState")]
        private static class Take
        {
            private static AircraftDriver Ours(Pilot p)
            {
                Aircraft a = p.aircraft;
                if (a == null || !a.TryGetComponent(out AircraftDriver d) || d.Launched || d.IsDisplayCopy) return null;
                return a.NetworkHQ != null && !a.playerRef.Valid() && (a.NetworkspawningHangar != null || a.radarAlt <= a.definition.spawnOffset.y + 1f) ? d : null;       // the game's own line between taxiing and fighting
            }

            private static void Prefix(Pilot __instance, out AircraftDriver __state)
            {
                __state = Ours(__instance);
                if (__state != null) __instance.pilotType = Pilot.PilotType.Plane;
            }

            private static void Postfix(Pilot __instance, AircraftDriver __state)
            {
                if (__state == null) return;
                Guard.Run("depart_take", () =>
                {
                    __instance.AILandingState = new HomeState(__state);
                    __instance.SwitchState(new DepartState(__state));
                });
            }
        }

        // ---- where the game may put one ------------------------------------------------------------------------------

        /// <summary>The places the game's AI may not use for ours: for some minutes where a start has failed, and always where there is no open sky. Players and all other types are not asked.</summary>
        private static class Places
        {
            private const float PauseS = 300f, SayS = 60f;
            private sealed class Known { public Hangar At; public float Until, Said = -SayS; public string Why; }
            private static readonly List<Known> known = new List<Known>();

            private static Known Of(Hangar h)
            {
                known.RemoveAll(k => k.At == null);                                          // of the last mission
                Known one = known.Find(k => k.At == h);
                if (one == null) known.Add(one = new Known { At = h });
                return one;
            }

            public static void Pause(Hangar h, string why)
            {
                if (h == null) return;
                Known k = Of(h);
                k.Until = Time.time + PauseS; k.Why = why;
            }

            public static bool May(Hangar h)
            {
                Known k = Of(h);
                Transform t = h.GetSpawnTransform();
                string why = Time.time < k.Until ? "paused_" + k.Why : t != null ? Sky(t.position, t.rotation, h.GetVelocity(), null) ?? Landing(h, t.position) : null;
                if (why == null) return true;
                if (Time.time - k.Said >= SayS) { k.Said = Time.time; Log.Event("depart_refused", "at", h.name, "base", h.parentAirbase != null ? h.parentAirbase.name : "none", "why", why); }
                return false;
            }

            /// <summary>Somebody has asked to land just here and is on the way in: it would come down on the one the game puts there now, helicopters of the game do not look.</summary>
            private static string Landing(Hangar h, Vector3 at)
            {
                if (h.parentAirbase == null || h.parentAirbase.verticalLandingPoints == null) return null;
                foreach (Airbase.VerticalLandingPoint p in h.parentAirbase.verticalLandingPoints)
                    if (p.point != null && Flat(p.point.position - at).magnitude < Room && p.GetLandingQueue().TryPeek(out Aircraft a) && a != null && !a.disabled && Flat(a.transform.position - at).magnitude < Lander) return "landing";
                return null;
            }

            public static string Describe() => string.Join(" ", known.Where(k => k.At != null && Time.time < k.Until).Select(k => k.At.name.Replace(' ', '_') + "=" + k.Why + "/" + Mathf.RoundToInt(k.Until - Time.time) + "s"));
        }

        /// <summary>
        /// FactionHQ.DeployAIAircraft asks one base after the other and each base its hangars, until one says yes. No player = the AI asks: then the place must be one that ours can leave straight up. A "no" here sends the game on to the next.
        /// </summary>
        [HarmonyPatch(typeof(Hangar), nameof(Hangar.TrySpawnAircraft))]
        private static class Deploy
        {
            private static bool Prefix(Hangar __instance, Player player, AircraftDefinition definition)
            {
                if (!ReferenceEquals(player, null) || definition == null || definition.jsonKey != ModInfo.Id || !__instance.CanSpawnAircraft(definition)) return true;
                bool may = true;
                Guard.Run("depart_deploy", () => may = Places.May(__instance));
                return may;                                                                  // the game's own result for "no" is the empty one
            }
        }

        // ---- tests ---------------------------------------------------------------------------------------------------

        /// <summary>TestCall("stock", {"n":2}): so many in the stock of the player's side, whatever was there (a start from a hangar without a player takes one off, also below 0), room for them among the AI's aircraft, and nothing else in stock (Free Flight has 99 of each type, and the game draws lots). The game puts them out by itself, one with each look, five seconds apart. n = 0 only makes room for one, for what is still to come home.</summary>
        internal static string Stock(int n)
        {
            AircraftDefinition ours = ModAssets.Aircraft.FirstOrDefault(a => a.jsonKey == ModInfo.Id);
            if (ours == null || !GameManager.GetLocalHQ(out FactionHQ hq) || !hq.IsServer) return "refused: no side, or not the server";
            int players = hq.GetPlayers(false).Count, flying = Counted(hq);
            foreach (AircraftDefinition other in Encyclopedia.i.aircraft) if (other != ours && hq.GetUnitSupply(other) > 0) hq.ModifyUnitSupply(other, -hq.GetUnitSupply(other));
            hq.ModifyUnitSupply(ours, n - hq.GetUnitSupply(ours));
            hq.reserveAirframes = 0; hq.extraReservesPerPlayer = 0;                          // what the game would keep back for players
            hq.AIAircraftLimit = Mathf.Max(hq.AIAircraftLimit, flying + Mathf.Max(n, 1) + Mathf.CeilToInt(players * hq.reduceAIPerFriendlyPlayer));
            return Seen(hq, ours);
        }

        /// <summary>How many the game itself counts against its limit. It forgets one only when it is disabled: what the test harness takes away stays in this list for good, and with the limit reached the game no longer looks at the stock at all.</summary>
        private static int Counted(FactionHQ hq) => (AccessTools.Field(typeof(FactionHQ), "activeAIAircraft")?.GetValue(hq) as List<Aircraft>)?.Count ?? 0;

        private static string Seen(FactionHQ hq, AircraftDefinition ours) =>
            FormattableString.Invariant($"stock={(hq.AircraftSupply.TryGetValue(ours, out FactionHQ.RuntimeSupply s) ? s.Count : 0)} limit={hq.AIAircraftLimit} counted={Counted(hq)} flown={AircraftDriver.Live.Count(d => d.AiFlown)}");

        /// <summary>TestCall("depart"): what the newest Vandal of an AI pilot is doing, the stock, and the places that are closed for now.</summary>
        internal static string Describe()
        {
            AircraftDefinition ours = ModAssets.Aircraft.FirstOrDefault(a => a.jsonKey == ModInfo.Id);
            string stock = (ours != null && GameManager.GetLocalHQ(out FactionHQ hq) ? Seen(hq, ours) : "stock=none") + " paused=" + (Places.Describe() is string p && p.Length > 0 ? p : "none");
            Aircraft a = AircraftDriver.Live.LastOrDefault(d => !d.IsDisplayCopy && d.Aircraft.Player == null)?.Aircraft;
            if (a == null || a.pilots == null || a.pilots.Length == 0) return "depart none " + stock;
            if (!(a.pilots[0].currentState is DepartState s) || s.c == null) return "depart none unit=" + a.persistentID.Id + " pilot=" + (a.pilots[0].currentState?.GetType().Name ?? "none") + (a.disabled ? " disabled " : " ") + stock;
            return string.Format(CultureInfo.InvariantCulture, "depart state={0} unit={1} in_state={2:0.0} s={3:0.0} up={4:0.0} tops={5:0.0} height={6:0.0} speed={7:0.0} vy={8:0.00} stage={9} wish={10} hover={11} lever={12:0.00} rpm={13:0.00} sky={14} settled={15} open={16} why={17} waits={19} taken={20} {18}",
                s.plan.Step, a.persistentID.Id, s.plan.InStep, s.since, s.Over, s.tops, a.radarAlt, a.speed, a.rb.linearVelocity.y, s.c.Seq.Stage, s.c.AiWish, a.IsAutoHoverEnabled(), s.controlInputs.throttle, s.c.Rotors.Min(r => r.Ratio), s.sky ?? "free", s.Settled(), s.way.Open, s.plan.Why, stock, s.waits, s.taken);
        }
    }

    // <plan> the part between these two marks is what the offline check in v22/takeoff compiles and flies

    /// <summary>In the order of the start; Back = down again on the pad.</summary>
    internal enum DepartStep { Ready, Lift, Turn, Go, Jet, Back }

    /// <summary>What the plan has to know in each physics step. m, m/s, degrees; vectors in world axes.</summary>
    internal struct DepartSense
    {
        public float Dt, Speed, Nose, Bank, Alpha;      // nose up, right wing down, air from below are positive
        public float Height, Over, Ground, Tops;         // wheels above what is below them, and above the pad; the highest ground below and ahead, seen from the wheels (negative = below); the highest thing round the pad, seen from the pad
        public float Need, Aside, Slip;                  // m/s of climb that take it over everything ahead; m to the right of the line it looked along; degrees, air from the right is positive
        public float JetLaw, Lever, Lowest, Short;       // 0..1 share of the jet law; the lever as the drives have it; m/s the wing carries at; degrees the nacelles are short of forward
        public Vector3 Velocity, Forward, Deck, ToSpot, Way;
        public bool Spun, Still, Clear, Sound, Drives, Open, OnJets, Jammed, Hovers, GearUp;      // Sound = both rotors whole, Drives = both engines alive
        public bool Wait, Overhead, Taken;               // another of ours goes first; somebody over it; somebody on the pad below, or the lift away
    }

    /// <summary>What is to be done in this step.</summary>
    internal struct DepartOrder
    {
        public int Wish;                                 // 2 jet, 1 aeroplane on rotors, 0 hover
        public bool Gear, Hover, End, Leave, Home;       // Hover = auto hover on, holding the speed Hold; End = into stock; Leave = the fighting state takes over; Home = HomeState does
        public float Pitch, Roll, Yaw, Lever, Brake;
        public Vector3 Hold;
    }

    /// <summary>What the way out has to know of the world: the game's answers stand in DepartState, those of the offline check in v22/takeoff. Places count from a fixed point.</summary>
    internal interface IDepartWorld
    {
        /// <summary>How high what is under a place lies: ground, house, ship or sea.</summary>
        float Ground(Vector3 at);
        /// <summary>Nothing stands in a band that leads from one point to the other, so wide to each side and from the line upwards.</summary>
        bool Free(Vector3 from, Vector3 to, float wide);
    }

    /// <summary>
    /// The way out: a straight line, looked at before the start over the whole length that a start can take, and no higher than the heaviest aircraft really is there (v22/takeoff measures that). Once it flies it keeps to this line, in a wind from the
    /// side too, and climbs in time for what lies ahead. So nothing has to be flown round.
    /// </summary>
    internal sealed class DepartWay
    {
        public static int Ways = 16, AtOnce = 4;                                             // directions; so many with each look, a look at one of them costs the game five long casts
        public static float Level = 1000f, Slope = 0.04f, Under = 12f;                       // m without any gain of height that counts; the climb after that; m that it may be lower than where it begins
        public static float[] Ends = { 10f, 300f, 1000f, 2500f, 4000f }, Wide = { 12f, 25f, 40f, 50f };       // m along the way, and to each side of it between two of them
        public static float Carried = 0.18f;                                                 // s2/m: how far the speed of a ship carries it off the line before it has leaned against that
        public static float LookAheadS = 7f, LookLeast = 200f, See1 = 1200f, SeeFar = 3000f, SeeStep = 100f, Lane = 20f;
        public static float ClearNear = 10f, ClearFar = 40f, SpeedLeast = 60f;               // m over what lies ahead, close by and from Level on; m/s: it goes on gaining speed

        public Vector3 Dir { get; private set; } = Vector3.forward;
        public bool Open { get; private set; }
        /// <summary>m: the highest below and on the next stretch, seen from the wheels, below 0. m/s: the climb that takes it over everything as far as it looks.</summary>
        public float Highest { get; private set; }
        public float Need { get; private set; }
        private Vector3 from;
        private int next;

        /// <summary>The lowest that the wheels are after so many metres, seen from where they begin.</summary>
        public static float Lowest(float far) => Mathf.Max(far - Level, 0f) * Slope - Under;

        /// <summary>From the hover: the open direction nearest to the nose. One that was open is looked at again, a ship takes it along sideways.</summary>
        public void Look(IDepartWorld w, Vector3 wheels, Vector3 nose, Vector3 velocity)
        {
            from = wheels;
            if (Open) { if (Free(w, wheels, velocity)) return; Open = false; next = 0; }
            for (int i = 0; i < AtOnce && !Open; i++, next = (next + 1) % Ways)
            {
                float a = Mathf.Atan2(nose.x, nose.z) + (next + 1) / 2 * (next % 2 == 0 ? -2f : 2f) * Mathf.PI / Ways;
                Dir = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                Open = Free(w, wheels, velocity);
            }
        }

        private bool Free(IDepartWorld w, Vector3 wheels, Vector3 velocity)
        {
            float across = Vector3.Dot(velocity, Right);
            for (int i = 0; i < Wide.Length; i++)
                if (!w.Free(wheels + Dir * Ends[i] + Vector3.up * Lowest(Ends[i]), wheels + Dir * Ends[i + 1] + Vector3.up * Lowest(Ends[i + 1]), Mathf.Max(Wide[i], Wide[0] + Carried * across * across))) return false;
            return true;
        }

        /// <summary>In flight.</summary>
        public void See(IDepartWorld w, Vector3 wheels, float speed)
        {
            float near = Mathf.Max(speed * LookAheadS, LookLeast);
            Highest = w.Ground(wheels) - wheels.y; Need = -100f;
            int n = 0;
            for (float far = SeeStep; far <= SeeFar; far += far < See1 ? SeeStep : 2f * SeeStep)
            {
                float h = w.Ground(wheels + Dir * far + Right * ((n++ % 3 - 1) * Lane)) - wheels.y;
                if (far <= near) Highest = Mathf.Max(Highest, h);
                Need = Mathf.Max(Need, (h + Mathf.Lerp(ClearNear, ClearFar, far / Level)) * Mathf.Max(speed, SpeedLeast) / far);
            }
        }

        private Vector3 Right => new Vector3(Dir.z, 0f, -Dir.x);
        /// <summary>m to the right of the line.</summary>
        public float Aside(Vector3 wheels) => Vector3.Dot(wheels - from, Right);
    }

    /// <summary>
    /// The start as a sequence of steps, each with a time after which it is given up, so that every start ends: away, or in stock. No game types in here.
    /// Up to the turn it flies with the game's auto hover. From there to the speed of the jets nothing of the game fits, as on the way home: there it flies itself (Away).
    /// </summary>
    internal sealed class DepartPlan
    {
        // distances in m, speeds in m/s, times in s, angles in degrees
        public static float ReadyMost = 50f, StillFor = 1f, SpunUp = 0.95f;
        public static float LeverRise = 0.35f, HoverFrom = 1.3f, NoLift = 10f, LiftMost = 60f, SlowBelow = 8f;                       // the game's auto hover does not come on below 1 m
        public static float PadHeight = 45f, TopClear = 12f, HighMost = 150f, GearUpAt = 12f, Higher = 25f, HigherMost = 100f, HigherS = 6f;
        public static float ClimbFast = 4f, ClimbGain = 0.4f, HoldGain = 0.25f, HoldMost = 2f, HoldChange = 2.5f;                    // 4 m/s is all that auto hover climbs
        public static float YawGain = 0.03f, YawMost = 0.5f, Lined = 8f, TurnMost = 25f;
        public static float WaitMost = 240f;                                                 // for others of ours that go first
        public static float JetFrom = 1.12f, JetLeast = 1.02f, JetFor = 1f, GoMost = 75f, JetMost = 30f, Handover = 140f, AwayFar = 1500f;            // times the lowest speed: where the jets are asked for, and with what it is content when time is up
        public static float SinkFast = 2.4f, SinkSlow = 1f, DownFor = 1.5f, BackMost = 40f, BackSlack = 1.3f;                         // s, and so much more than the way down takes: that may be 240 m
        public static float TakenFor = 0.6f, LetGo = 1f, AsideOver = 5f, LowMost = 60f;       // s that somebody must be on the pad; m over it, below that it is down anyway; m below the height at which it turns, from there it may go sideways; s more if it is lower

        // Away: slow, the lever holds the climb and the nose stays a little down; fast, the lever is forward and the nose holds the climb
        public static float FlyHeight = 120f, HeightGain = 0.25f, ClimbMost = 8f, ClimbFastest = 15f, ClimbFrom = 90f, ClimbAll = 110f, ClimbLeast = 0.5f, ClimbChange = 2f;      // the jets climb better
        public static float NoseGo = -8f, NoseHelp = 2f, NoseCatch = 1.2f, NoseMost = 12f, NoseLeast = -10f, AlphaMost = 12f, WingFrom = 50f, WingAll = 75f;
        public static float PathGain = 1.2f, PathDamp = 1f, PathTrim = 0.15f, TrimMost = 0.04f;
        public static float LeverGain = 0.08f, LeverDamp = 0.08f, LeverLeast = 0.2f;
        public static float BankMost = 20f, RollGain = 2f;
        public static float DriftGain = 0.55f, AsideGain = 0.1f, AsideMost = 40f, LeanMost = 8f, SlipGain = 0.05f, SlipMost = 0.4f, RollTrim = 0.25f, RollTrimMost = 0.9f;      // on the line: m/s2 per m/s to the side and per m beside it; m; degrees while slow; stick per degree of air from the side; 1/s2, rad/s
        public static float RotorPitch = 0.7f, JetPitch = 0.35f, RotorRoll = 1.2f, JetRoll = 3f, RotorYaw = 0.8f;                    // rad/s at full stick, both laws; as in HomePlan

        public DepartStep Step { get; private set; } = DepartStep.Ready;
        /// <summary>s in this step.</summary>
        public float InStep { get; private set; }
        public string Why { get; private set; } = "start";

        private float good, lever, climb, trim, pull, dy, more, asked, waited, taken, backMost, rollTrim;
        private Vector3 hold;

        public DepartOrder Next(in DepartSense s)
        {
            InStep += s.Dt;
            pull = Mathf.Lerp(pull, (s.Velocity.y - dy) / Mathf.Max(s.Dt, 0.001f), s.Dt / 0.2f);       // m/s2 upwards, without the shaking of the airframe
            dy = s.Velocity.y;
            var o = new DepartOrder { Gear = true };
            switch (Step)
            {
                case DepartStep.Ready: Ready(ref o, s); break;
                case DepartStep.Lift: Lift(ref o, s); break;
                case DepartStep.Turn: Turn(ref o, s); break;
                case DepartStep.Go: Go(ref o, s); break;
                case DepartStep.Jet: Jet(ref o, s); break;
                case DepartStep.Back: Back(ref o, s); break;
            }
            return o;
        }

        private void To(DepartStep step, string why) { Step = step; Why = why; InStep = 0f; good = 0f; }

        /// <summary>True once something has been so for a time.</summary>
        private bool Lasts(bool so, float dt, float time) { good = so ? good + dt : 0f; return good >= time; }

        /// <summary>On the wheels, lever closed: rotors at full speed, deck at rest, nothing overhead.</summary>
        private void Ready(ref DepartOrder o, in DepartSense s)
        {
            o.Brake = 1f;
            if (!s.Sound) { Why = "rotor_damaged"; o.End = true; }
            else if (s.Wait)
            {
                InStep = good = 0f; waited += s.Dt;                                          // its own time begins when the other has gone
                if (waited > WaitMost) { Why = "queue"; o.End = true; }
            }
            else if (Lasts(s.Spun && s.Drives && s.Still && s.Clear, s.Dt, StillFor)) { To(DepartStep.Lift, "ready"); lever = 0f; }
            else if (InStep > ReadyMost) { Why = !s.Drives ? "engine_out" : !s.Spun ? "rotors_slow" : !s.Still ? "deck_moves" : "blocked"; o.End = true; }
        }

        private void Lift(ref DepartOrder o, in DepartSense s)
        {
            float rise = Mathf.Clamp(s.Tops + TopClear, PadHeight, HighMost) - s.Over;
            o.Gear = s.Over < GearUpAt;
            if (!s.Hovers && s.Height < HoverFrom)
            {
                // stick still, brakes on until the wheels are off: the lever alone takes it over the first metre
                lever = Mathf.Min(lever + LeverRise * s.Dt, 1f);
                o.Lever = lever; o.Brake = 1f;
                hold = Flat(s.Velocity);
                if (InStep > NoLift && s.Height < 0.5f || InStep > LiftMost) { Why = "no_lift"; o.End = true; }
                return;
            }
            Hover(ref o, s, s.ToSpot, s.Overhead ? 0f : Mathf.Min(ClimbGain * rise, ClimbFast), Vector3.zero);
            if (!s.Sound || !s.Drives) To(DepartStep.Back, s.Sound ? "engine_out" : "rotor_damaged");
            else if (rise < 3f) To(DepartStep.Turn, "up");
            else if (InStep > LiftMost) To(DepartStep.Back, "no_climb");
        }

        private void Turn(ref DepartOrder o, in DepartSense s)
        {
            float rise = Mathf.Clamp(s.Tops + TopClear, PadHeight, HighMost) + more - s.Over, off = s.Open ? Off(s.Forward, s.Way) : 180f;
            o.Gear = false;
            // still with the ship: over a deck under way everything it could hit goes along
            Hover(ref o, s, Vector3.zero, Mathf.Clamp(ClimbGain * rise, -2f, s.Overhead ? 0f : ClimbFast), s.Open ? s.Way : Vector3.zero);
            if (!s.Sound || !s.Drives) { To(DepartStep.Back, s.Sound ? "engine_out" : "rotor_damaged"); return; }
            if (!s.Open)
            {
                asked += s.Dt;
                if (asked < HigherS) return;
                asked = 0f; more += Higher; InStep = 0f;                                     // from higher up more is open
                if (more > HigherMost) To(DepartStep.Back, "no_way");
                return;
            }
            if (Lasts(Mathf.Abs(off) < Lined && s.GearUp, s.Dt, 0.5f)) { To(DepartStep.Go, "lined_up"); lever = s.Lever; climb = Mathf.Max(s.Velocity.y, 0f); }
            else if (InStep > TurnMost) To(DepartStep.Back, s.GearUp ? "no_turn" : "gear");
        }

        private void Go(ref DepartOrder o, in DepartSense s)
        {
            o.Gear = false; o.Wish = 1;
            Away(ref o, s);
            if (s.Jammed) { Why = "rotor_damaged"; o.Home = true; }
            // On one engine it flies, but it must not stop the rotors, and HomeState begins with the jets: it goes on until it is far from the pad, and ends there.
            else if (!s.Drives) { if (InStep > GoMost || Flat(s.ToSpot).magnitude > AwayFar) { Why = "engine_out"; o.End = true; } }
            else if (Lasts(s.Speed > JetFrom * s.Lowest && s.Short < 2f && s.GearUp && Mathf.Abs(s.Bank) < 15f, s.Dt, JetFor)) To(DepartStep.Jet, "fast");
            else if (InStep > GoMost) { if (s.Speed > JetLeast * s.Lowest && s.Short < 2f) To(DepartStep.Jet, "time"); else { Why = "too_slow"; o.End = true; } }
        }

        private void Jet(ref DepartOrder o, in DepartSense s)
        {
            o.Gear = false; o.Wish = 2;
            Away(ref o, s);
            if (s.Jammed) { Why = "rotors"; o.Home = true; }
            else if (s.OnJets && (s.Speed > Handover && Mathf.Abs(s.Bank) < 20f || InStep > JetMost)) { Why = "away"; o.Leave = true; }
            else if (InStep > 2f * JetMost) { Why = "jets_late"; o.Home = true; }
        }

        /// <summary>It does not get away from up here: down on the pad again, and into stock. If somebody else has got the pad meanwhile, or it takes too long: HomeState finds another place, or waits beside it.</summary>
        private void Back(ref DepartOrder o, in DepartSense s)
        {
            if (backMost == 0f) backMost = BackMost + BackSlack * Mathf.Max(s.Over, 0f) / SinkFast;
            // over everything round the pad first: HomeState goes sideways at once
            float up = Mathf.Clamp(s.Tops + TopClear, PadHeight, HighMost) - s.Over;
            bool off = s.Height > SlowBelow && Flat(s.ToSpot).magnitude > 4f, blocked = s.Taken && s.Over > LetGo, low = up > AsideOver;
            taken = blocked ? taken + s.Dt : 0f;
            if (s.Height < 0.2f) o.Brake = 1f;                                               // auto hover has let go by itself: lever closed
            else Hover(ref o, s, s.ToSpot, blocked ? Mathf.Clamp(ClimbGain * up, 0f, ClimbFast) : off ? 0f : s.Height > SlowBelow ? -SinkFast : -SinkSlow, Vector3.zero);
            o.End = Lasts(s.Height < 0.2f, s.Dt, DownFor);
            if (o.End) return;
            if (s.Height < HoverFrom) { o.End = InStep > backMost; return; }                 // so low HomeState could not hover either; it is down in a moment
            if (taken >= TakenFor + (low ? LowMost : 0f)) { Why = "pad_taken"; o.Home = true; }
            else if (InStep > backMost + (low ? LowMost : 0f)) { Why = "back_late"; o.Home = true; }
        }

        // ---- how it flies --------------------------------------------------------------------------------------------

        /// <summary>Auto hover as steering: it takes the aircraft to the speed Hold. to = the way to where it should be, up = m/s, look = where the nose turns.</summary>
        private void Hover(ref DepartOrder o, in DepartSense s, Vector3 to, float up, Vector3 look)
        {
            hold = Vector3.MoveTowards(hold, Flat(s.Deck) + Vector3.ClampMagnitude(Flat(to) * HoldGain, HoldMost), HoldChange * s.Dt);
            o.Hover = true; o.Hold = hold;
            // it goes on with the lever where it is, and only then the lever means a climb
            if (s.Hovers) lever = Mathf.Clamp01(0.5f + up / 8f);
            o.Lever = lever;
            if (look.sqrMagnitude > 0.01f) o.Yaw = Mathf.Clamp(Off(s.Forward, look) * YawGain, -YawMost, YawMost);
        }

        /// <summary>From standing in the air to the speed of the jets, climbing a little.</summary>
        private void Away(ref DepartOrder o, in DepartSense s)
        {
            float v = Mathf.Max(s.Speed, 40f), wing = Mathf.InverseLerp(WingFrom, WingAll, s.Speed), bank = s.Bank * Mathf.Deg2Rad;
            float most = Mathf.Lerp(ClimbMost, ClimbFastest, Mathf.InverseLerp(ClimbFrom, ClimbAll, s.Speed));
            climb = Mathf.MoveTowards(climb, Mathf.Clamp(Mathf.Max(HeightGain * (s.Ground + FlyHeight), s.Need), ClimbLeast, most), ClimbChange * s.Dt);
            float miss = climb - s.Velocity.y;

            // rad/s, up. On the rotors a nose a little down gains speed; with the lever at its end it has to help them.
            float help = lever > 0.95f ? Mathf.Clamp(miss * NoseHelp, 0f, NoseMost - NoseGo) : 0f;
            float slow = (NoseGo + help - s.Nose) * Mathf.Deg2Rad * NoseCatch;
            float down = (NoseLeast - s.Nose) * Mathf.Deg2Rad * NoseCatch, up = Mathf.Min(NoseMost - s.Nose, AlphaMost - s.Alpha) * Mathf.Deg2Rad * NoseCatch;
            float path = (PathGain * miss - PathDamp * pull) / v + trim + 9.81f / v * Mathf.Tan(bank) * Mathf.Sin(bank);      // the last part is what a turn takes
            if (wing > 0.5f && path > down && path < up) trim = Mathf.Clamp(trim + PathTrim * PathGain * Mathf.Clamp(miss, -3f, 3f) / v * s.Dt, -TrimMost, TrimMost);
            path = Mathf.Max(Mathf.Min(path, up), down);
            o.Pitch = Mathf.Clamp(-Mathf.Lerp(slow, path, wing) / Mathf.Lerp(RotorPitch, JetPitch, s.JetLaw), -1f, 1f);

            // It stays on the line that was looked at, in a wind from the side too: leaning a little while it is slow, like any aeroplane once it is fast. Slow it points along the line, fast into the air it flies through; a drive less on one side wants trim.
            float round = Mathf.InverseLerp(30f, 50f, s.Speed), drift = s.Velocity.x * s.Way.z - s.Velocity.z * s.Way.x, limit = Mathf.Lerp(LeanMost, BankMost, round);
            float wish = Mathf.Clamp(-(DriftGain * drift + AsideGain * Mathf.Clamp(s.Aside, -AsideMost, AsideMost)) / 9.81f * Mathf.Rad2Deg, -limit, limit);
            rollTrim = Mathf.Clamp(rollTrim + RollTrim * (wish - s.Bank) * Mathf.Deg2Rad * round * s.Dt, -RollTrimMost, RollTrimMost);
            o.Roll = Mathf.Clamp(((wish - s.Bank) * Mathf.Deg2Rad * RollGain + rollTrim) / Mathf.Lerp(RotorRoll, JetRoll, s.JetLaw), -0.4f, 0.4f);
            o.Yaw = Mathf.Lerp(Mathf.Clamp(Off(s.Forward, s.Way) * YawGain, -YawMost, YawMost), Mathf.Clamp(9.81f * Mathf.Tan(bank) / v / RotorYaw + SlipGain * s.Slip, -SlipMost, SlipMost) * (1f - s.JetLaw), round);

            lever = Mathf.Clamp(lever + ((1f - wing) * (LeverGain * miss - LeverDamp * pull) + wing * LeverRise) * s.Dt, LeverLeast, 1f);
            o.Lever = lever;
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
