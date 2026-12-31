using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// One per aircraft in a mission: rotor, stop, fold, jet and back. Runs before the engines and the tilt (execution order). Every machine runs the same sequence on its own copy;
    /// only the machine that flies decides, the others get the wish and the stage through ConvertNet.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    internal sealed class Conversion : MonoBehaviour
    {
        public static readonly List<Conversion> Live = new List<Conversion>();
        public static Conversion Of(Aircraft a) { foreach (Conversion c in Live) if (c.Craft == a) return c; return null; }

        // m/s. The lowest speed belongs to MinMass at sea level and grows with the root of mass over air density.
        public static float MinSpeed = 82f, MinMass = 9034f, MaxBackSpeed = 130f, MaxG = 2.5f, HoverMax = 60f;

        public readonly ConvertSequencer Seq = new ConvertSequencer(new ConvertConfig());
        public Aircraft Craft { get; private set; }
        public AircraftDriver Driver { get; private set; }
        /// <summary>What the game's pilot wants (HomeState, DepartState): 2 jet, 1 aeroplane on rotors, 0 hover.</summary>
        public int AiWish = 2;
        public RotorUnit[] Rotors { get; private set; }
        public JetUnit[] Jets { get; private set; }
        /// <summary>The engine of the loadout, as far as flying is concerned.</summary>
        public EngineTuning Engine { get; private set; } = EngineTuning.Standard;
        /// <summary>The lever may light the burner now.</summary>
        public bool BurnerReady { get; private set; }
        public ConvertNet Net { get; private set; }
        public Nacelles Tilt { get; private set; }
        public WingFold Wings { get; private set; }
        public Laws Law { get; } = new Laws();
        private Braces pins;
        /// <summary>One step of the change: 0 hover, 1 aeroplane on rotors, 2 jet. What the player asked for last.</summary>
        public int Wish { get; private set; }
        /// <summary>The angle the player has set by holding the key or with a lever, -20 back, 0 upright .. 90 forward; null = the automatic has them. The flight assist key, auto hover and the jet give them back to it.</summary>
        public float? Hand { get; private set; }
        /// <summary>From here on "by hand" counts as forward: the next step is the jet.</summary>
        private const float HandForward = Nacelles.Forward - 2f, UprightRest = 0.6f;
        private float inFront = -9f, behind = -9f;
        /// <summary>By hand a short press moves them by so much.</summary>
        private const float Nudge = 5f;
        private float pushed, topSince, slowSince;
        private float? pressedAt;
        private bool limitSaid, leverAsked, lowSaid, gearWas;
        /// <summary>The way into the hover: ordered by a tap down, or by the gear for as long as it is down. Until the aircraft is slow, nothing but the player turns the nacelles forward again, whatever the lever does.</summary>
        private enum Slowing { No, Ordered, Gear }
        private Slowing slowing;
        public bool Slows => Wish == 0 && slowing != Slowing.No && !Hand.HasValue && !OnGround && !Craft.IsAutoHoverEnabled();
        /// <summary>Forward because the player has set them so. Led there by the speed is not the same: then a tap up asks for the jet, but the automatic does not take it.</summary>
        private bool HeldForward => Hand.HasValue && Hand.Value >= HandForward;
        private readonly TapReader keys = new TapReader();
        private float entryThrust, entryLever, autoSince, lateSince = -1f, mass;
        private bool placed, jamSaid, timeoutSaid;
        /// <summary>The player's tap stands against the automatic jet, and against the hover for a lowered gear, until none of their conditions holds any more.</summary>
        private bool held;
        private Stage said = Stage.Rotor;

        public static Conversion Attach(AircraftDriver driver)
        {
            Aircraft a = driver.Aircraft;
            var props = driver.All<ConstantSpeedProp>(); var jets = driver.All<Turbofan>(); var motors = driver.All<TurbineEngine>();
            if (props.Count != 2 || jets.Count != 2) { Log.Error("conversion_off", "props", props.Count, "jets", jets.Count); return null; }
            Conversion c = a.gameObject.AddComponent<Conversion>();
            c.Craft = a; c.Driver = driver;
            float X(Component t) => a.transform.InverseTransformPoint(t.transform.position).x;
            c.Rotors = props.OrderBy(X).Select(p => new RotorUnit(p, X(p) > 0f)).ToArray();
            c.Jets = jets.OrderBy(X).Select(j => new JetUnit(j, motors.OrderBy(m => Mathf.Abs(X(m) - X(j))).FirstOrDefault(), X(j) > 0f)).ToArray();
            c.Net = a.GetComponent<ConvertNet>();
            c.Tilt = new Nacelles(driver);
            c.Wings = new WingFold(driver);
            bool dropped = driver.JustLaunched;
            c.pins = new Braces(driver);
            float v = Mathf.Max(a.speed, a.rb.linearVelocity.magnitude);
            c.Wish = v > AirStart ? 1 : 0;
            if (dropped)
            {
                // a jet with folded blades from its first moment, on every machine
                c.Wish = 2; c.Seq.Snap(true, Stage.Jet, 1f); c.said = Stage.Jet; c.placed = true;
                a.GetInputs().customAxis1 = 1f;
            }
            else if (c.Wish == 1 && a.LocalSim)
            {
                if (v > JetStart && c.Tilt.Angle < 1f) { c.Wish = 2; c.Seq.Snap(true, Stage.Jet, 1f); c.said = Stage.Jet; }
                else foreach (RotorUnit r in c.Rotors) r.AtSpeed(a);
                a.GetInputs().customAxis1 = 1f - c.Tilt.Angle / 90f;
            }
            // a late joiner learns the height only with the first position
            if (!a.LocalSim) a.onSpawnedInPosition += c.InAir;
            Live.Add(c);
            Log.Event("conversion", "unit", a.persistentID.Id, "rotors", c.Rotors.Length, "can_fold", c.Rotors.All(r => r.CanFold), "motors", motors.Count, "net", c.Net != null, "local", a.LocalSim);
            return c;
        }

        /// <summary>m/s. A craft that comes into being faster than this flies: nacelles forward; faster than the second, as a jet.</summary>
        public const float AirStart = 60f, JetStart = 140f;

        /// <summary>The last moment in which the aircraft is still one body and can be put into another pose without turning its hinges.</summary>
        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SetLocalSim))]
        private static class Before
        {
            private static void Prefix(Aircraft __instance, bool ___initializedLocalSim)
            {
                if (___initializedLocalSim) return;
                TiltDriver tilt = __instance.GetComponent<TiltDriver>();
                if (tilt == null || Mathf.Max(__instance.startingVelocity.magnitude, __instance.rb.linearVelocity.magnitude) < AirStart) return;
                Guard.Run("air_start", () =>
                {
                    AircraftDriver d = __instance.GetComponent<AircraftDriver>();
                    if (d != null) d.LookAtSpawn();
                    bool forward = Nacelles.Place(tilt, Nacelles.Forward), folded = d != null && d.JustLaunched && WingFold.Place(tilt);
                    Log.Event("air_start", "forward", forward, "folded", folded, "launched", d != null && d.Launched);
                });
            }
        }

        private void OnDestroy() => Live.Remove(this);

        /// <summary>Another engine in both nacelles (AircraftDriver.SetEngine). Both or none: with a burner on one side only the aircraft would roll over. False: it could not be done, and the standard engines are in.</summary>
        public bool Fit(EngineTuning e)
        {
            bool done = false;
            Guard.Run("engine_fit", () => { foreach (JetUnit j in Jets) j.Fit(e); done = true; });
            if (!done)
            {
                e = EngineTuning.Standard;
                Guard.Run("engine_standard", () => { foreach (JetUnit j in Jets) j.Fit(e); });
                Log.Error("engine_not_fitted", "unit", Craft.persistentID.Id);
            }
            Engine = e;
            Seq.Cfg.JetLeverMax = e.Burner ? EngineTuning.DryEnd : 1f;
            return done;
        }

        /// <summary>The game measures the height from the wheels, not from the middle of the aircraft.</summary>
        public bool OnGround => Craft.radarAlt < 0.6f && Craft.speed < 60f;
        /// <summary>Rolling backwards on the wheels the full brake would throw it on its tail.</summary>
        private bool RollsBack => Craft.LocalSim && OnGround && Craft.rb != null && Vector3.Dot(Craft.rb.linearVelocity, Craft.transform.forward) < -1f;
        private const float BackBrake = 0.4f;
        public float LowestSpeed => MinSpeed * Mathf.Sqrt(Mathf.Max(mass, 1f) / MinMass * 1.225f / Mathf.Max(Craft.airDensity, 0.2f));
        /// <summary>The lever reaches the drives only while the wings are spread and locked.</summary>
        private float Lever(ControlInputs pilot) => Wings.Spread || Wings.Quick != null ? pilot.throttle : 0f;

        private void FixedUpdate() => Guard.Run("conversion", Step);

        private void Step()
        {
            if (Craft == null) return;
            if (Craft.disabled) { Abandoned(); return; }
            ControlInputs pilot = Craft.GetInputs();
            float dt = Time.fixedDeltaTime;
            mass = Craft.GetMass();
            if (Craft.LocalSim) Decide(pilot, dt); else Follow();
            if (RollsBack) pilot.brake = Mathf.Min(pilot.brake, BackBrake);
            float lever = Lever(pilot), thrust = Rotors.Sum(r => r.Thrust) + Jets.Sum(j => j.Thrust);
            if (Seq.Stage == Stage.Rotor) { entryThrust = thrust; entryLever = Mathf.Max(lever, 0.05f); }
            Seq.Step(dt, new ConvertSense
            {
                // the pilot's machine may wait for speed; the others wait with it
                MayStop = Craft.LocalSim ? OnGround || Craft.speed >= LowestSpeed : Net == null || Net.Now.Stage != (byte)Stage.Spool,
                Rpm = Rotors.Max(r => r.Ratio), SlowRpm = Rotors.Min(r => r.Ratio), Thrust = thrust, Needed = entryThrust * Mathf.Min(lever / entryLever, 1f), G = Craft.gForce,
                Parked = OnGround && !Craft.Ignition,
                MayFold = Tilt.Least >= Nacelles.FoldLeast,
                FoldJammed = !Rotors.All(r => r.CanFold) || !Craft.LocalSim && Net != null && (Net.Now.Flags & (byte)ConvertNet.Bits.Jammed) != 0,       // only the pilot's machine knows of a strike
            });
            Together();
            // way back: the jets hold the speed under the limit of the turning blades. On the ground they never push
            float jetLever = OnGround ? 0f : Seq.WantJet ? lever : lever * Mathf.Clamp((MaxBackSpeed + 15f - Craft.speed) / 25f, 0.1f, 1f);
            foreach (RotorUnit r in Rotors) r.Write(Seq, pilot, Craft, lever);
            // Only with folded blades, with both jets, and for players: the game's AI holds the lever at the end nearly all the time and would be dry after five minutes. Whether a player flies it is sent with the aircraft, so all machines agree.
            bool both = Runs(Jets[0]) && Runs(Jets[1]);
            BurnerReady = Engine.Burner && Seq.BurnerFree && both && !OnGround && Jets[0].Sound && Jets[1].Sound && Craft.playerRef.Valid();
            bool light = BurnerReady && Jets[0].Turning && Jets[1].Turning;                                  // both at once, or none
            foreach (JetUnit j in Jets) { j.Limit = OneJet(j); j.Gate = Wings.Quick != null ? Wings.Quick.Thrust : 1f; j.Write(Seq, jetLever, pilot, Craft, light, both); }
            TellEngines();
            if (GameManager.IsLocalAircraft(Craft)) BurnerMarks.Show(BurnerReady);
            Tilt.Step(this, pilot, dt);
            Wings.Step(this, dt);
            pins.Step(Wings.Spread, dt);
            Law.Hub(this, pilot);
            Wall();
            if (Craft.LocalSim) Net?.Tell(State());
            Report();
        }

        /// <summary>For the picture and the sound of the engines, on every machine.</summary>
        private void TellEngines() { for (int i = 0; i < Jets.Length; i++) Jets[i].Tell(Driver.Engines[i]); }

        /// <summary>Destroyed, or left by its pilot. The game keeps such an aircraft for half a minute, and its engines run on: the flame must not stand behind a wreck.</summary>
        private void Abandoned()
        {
            BurnerReady = false;
            foreach (JetUnit j in Jets) j.Abandon();
            TellEngines();
        }

        private void Update() => Guard.Run("conversion_pose", () => { if (Craft != null) foreach (RotorUnit r in Rotors) r.Pose(Seq); });

        /// <summary>As if a shaft joined the rotors: they stop and start in step, and while they carry neither falls far behind the other, or the aircraft would roll over.</summary>
        private void Together()
        {
            if (Seq.Stopped || Rotors.Any(r => r.Broken)) return;
            if (Seq.Stage == Stage.Rotor || Seq.Stage == Stage.Spool)
            {
                float apart = Rotors[0].Spin - Rotors[1].Spin, most = Apart * Rotors[0].FullSpin, over = apart - Mathf.Clamp(apart, -most, most);
                if (over != 0f) { Rotors[0].Spin -= 0.5f * over; Rotors[1].Spin += 0.5f * over; }
                return;
            }
            float mean = Rotors.Average(r => r.Spin);
            foreach (RotorUnit r in Rotors) r.Spin = mean;
        }

        /// <summary>Share of full speed by which one rotor may turn slower than the other.</summary>
        public static float Apart = 0.15f;

        /// <summary>
        /// Thick wings and round nacelles: with the standard engines the drag climbs steeply from Mach .6 on, so that not even a dive from height reaches the speed of sound (v18/dive.py: at most .91, loaded and straight down).
        /// Level flight ends before that and does not feel it. An engine with a burner is made to go through it: there the wall stands behind its top speed. Only on the machine that flies.
        /// </summary>
        private void Wall()
        {
            if (!Craft.LocalSim || Craft.speed < 150f) return;
            Vector3 air = Craft.rb.linearVelocity - Craft.GetWindVelocity();
            float v = air.magnitude, x = Mathf.InverseLerp(Engine.WallFrom, Engine.WallFull, v / LevelInfo.GetSpeedOfSound(Craft.GlobalPosition().y));
            if (x > 0f) Craft.rb.AddForce(-0.5f * Craft.airDensity * v * WallArea * x * x * air);
        }
        public static float WallArea = 7f;                         // m2, drag coefficient x area, all of it

        /// <summary>One live jet far out on the wing: no more thrust than the tail can hold straight.</summary>
        private float OneJet(JetUnit j)
        {
            JetUnit other = Jets[0] == j ? Jets[1] : Jets[0];
            if (Seq.Stage == Stage.Rotor || (other.Jet != null && other.Jet.enabled && Alive(other))) return 1f;
            float q = 0.5f * Craft.airDensity * Craft.speed * Craft.speed;
            return Mathf.Clamp01(YawHold * q / Mathf.Max(j.Jet.staticThrust, 1f));
        }
        public static float YawHold = 1.7f;                        // N of one-sided thrust per Pa of dynamic pressure; from the flight page
        private static bool Alive(JetUnit j) => j.Jet.GetRPM() > 0.5f * j.Jet.GetMinRPM();
        /// <summary>Known in the moment of the hit; the revolutions take a second or two to tell, and the other burner would push alone that long.</summary>
        private static bool Runs(JetUnit j) => !j.Dead && j.Jet.enabled && Alive(j);

        // ---- the machine that flies ----------------------------------------------------------------------------------

        private void Decide(ControlInputs pilot, float dt)
        {
            Vector3 now = Craft.rb.linearVelocity;
            smooth = Vector3.Lerp(smooth, (now - lastVelocity) / dt, 0.1f); lastVelocity = now;             // every step: kept from an earlier jet leg it would look like hard braking
            bool local = GameManager.IsLocalAircraft(Craft);
            if (local && keys.Testing) keys.Read();
            int tap = local ? keys.Take() : 0, cross = local ? keys.TakeCross() : 0; float push = local ? keys.Push : 0f;
            if (Craft.Player == null)
            {
                Hand = null;
                if (!Driver.AiFlown) { Seq.WantJet = false; return; }                                      // no AI pilot flies the change, but for those that LaunchState or DepartState has started
                Wish = AiWish;
                Seq.WantJet = AiWish == 2 || Seq.WantJet && Seq.Stage == Stage.Jet && Craft.speed > MaxBackSpeed;
                return;
            }
            bool ground = OnGround;
            if (tap != 0) Log.Event("wish_key", "tap", tap, "wish", Wish, "ground", ground, "v", Craft.speed);
            if (ground)
            {
                if (tap != 0) { keys.LeaveLever(); if (Hand.HasValue) { tap = 0; Automatically(); } }
                else if (cross < 0 && Wings.Spread && Craft.IsLanded() && pilot.throttle <= 0.1f || cross > 0 && Wings.Wanted) tap = cross;                // a lever has no taps: pulled down it folds the wings, pushed up it spreads them
                if (tap < 0 && Wings.Ask(true, this, pilot) || tap > 0 && Wings.Ask(false, this, pilot)) return;
                if (Wings.Wanted && pilot.throttle > 0.15f) Wings.Ask(false, this, pilot);
                Wish = 0; slowing = Slowing.No; pressedAt = null;
                Seq.WantJet = Wings.NeedsRotorsStowed || Seq.WantJet && Seq.FoldShare > 0f && Mathf.Abs(Tilt.Upright - Nacelles.FoldLean) > 1.5f;      // blades open only at the angle at which they pass the wing
                ByHand(push, dt, true);
                return;
            }
            if (tap != 0) keys.LeaveLever();
            bool nudge = tap != 0 && Hand.HasValue;
            if (local && Hand.HasValue) push = keys.Down;                                                    // by hand they turn at once; only the automatic has to wait and see whether it is a tap
            ByHand(push, dt, false, nudge);
            if (nudge) { if (Hand.HasValue) Short(tap); tap = 0; }
            Warn();
            if (tap > 0) Up(); else if (tap < 0) Down();
            if (gearWas && !Craft.gearDeployed) held = false;                                                // raising the gear ends what was asked for with the gear down
            gearWas = Craft.gearDeployed;
            if (slowing == Slowing.Gear && !Craft.gearDeployed) slowing = Slowing.No;
            if (slowing == Slowing.No || Craft.speed > 12f) slowSince = Time.time; else if (Time.time - slowSince > 1f) slowing = Slowing.No;
            if (Craft.flightAssist) Automatic(pilot, dt);
            if (Seq.TimedOut && Seq.WantJet) { Hud.Say(this, Seq.Stage == Stage.Spool ? "TOO SLOW FOR JET" : "ROTORS DID NOT STOP"); Seq.WantJet = false; Wish = 1; }
            // kept until slow enough
            if (Wish < 2 && Seq.WantJet)
            {
                if (Craft.speed <= MaxBackSpeed || Seq.Stage != Stage.Jet) Seq.WantJet = false;
                else if (lateSince < 0f || Time.time - lateSince > 3.5f) { lateSince = Time.time; Hud.Say(this, "SLOW TO " + Hud.Speed(MaxBackSpeed) + " FOR ROTORS"); }
            }
            if (!Seq.WantJet || Wish == 2) lateSince = -1f;
        }

        private void Up()
        {
            if (Craft.IsAutoHoverEnabled()) { Hud.Say(this, "AUTO HOVER IS ON"); return; }
            slowing = Slowing.No;
            if (Wish == 0) { Wish = 1; held = Craft.gearDeployed; return; }          // gear up nothing pulls the wish back, and held would only keep the automatic from the jet
            if (Wish == 2 && Seq.WantJet) return;
            string no = Refuse();
            if (no != null) { Hud.Say(this, no); Log.Event("jet_refused", "why", no, "v", Craft.speed); return; }
            Wish = 2; Seq.WantJet = true;
        }

        private void Down()
        {
            if (Wish > 0) { Wish--; held = true; }
            if (Wish == 0) slowing = Slowing.Ordered;
        }
        public void HoverWish() { Wish = 0; Hand = null; slowing = Slowing.No; }

        /// <summary>By hand: a short press moves them a little, never across upright; begun fully forward it asks for the jet.</summary>
        private void Short(int way)
        {
            float now = Tilt.Commanded, from = pressedAt ?? now, to = Mathf.Clamp(from + way * Nudge, Nacelles.Back, Nacelles.Forward);
            pressedAt = null;
            if (way > 0 && from >= HandForward) { Wish = 1; Up(); if (Seq.WantJet) Hand = null; return; }               // a refused jet leaves the nacelles where the player has put them
            if (from * to < 0f) to = 0f;
            Hand = way > 0 ? Mathf.Max(now, to) : Mathf.Min(now, to);
            Wish = HeldForward ? 1 : 0; held |= way < 0;
            SayHand();
        }

        /// <summary>The flight assist key while the player holds the angle: the automatic has the nacelles again, and goes on with what they were doing.</summary>
        public bool GiveBack()
        {
            if (!Hand.HasValue) return false;
            keys.LeaveLever(); pressedAt = null;
            bool on = Craft.speed > 15f && Tilt.Leans(Craft);
            Wish = on ? 1 : 0; slowing = on || Craft.speed <= 15f ? Slowing.No : Slowing.Ordered; held = on && Craft.gearDeployed;
            Automatically();
            return true;
        }

        private void SayHand() => Hud.Say(this, Hand >= HandForward ? "NACELLES FORWARD" : Mathf.Abs(Hand.Value) <= 0.5f ? "NACELLES UPRIGHT" : "TILT " + Mathf.RoundToInt(Hand.Value) + "\u00b0 BY HAND");

        /// <summary>Only a word, no stop: fully forward the blades reach below the wheels.</summary>
        private void Warn()
        {
            bool low = Hand.HasValue && Craft.gearDeployed && Seq.Stage == Stage.Rotor && Tilt.Commanded > 70f && Craft.radarAlt < 15f && Craft.rb.linearVelocity.y < -0.5f;
            if (low && !lowSaid) Hud.Say(this, "BLADES LOW, TILT BACK TO LAND");
            if (low || Craft.radarAlt > 25f) lowSaid = low;
        }

        private void Automatically()
        {
            Hand = null;
            Hud.Say(this, "TILT AUTO");
            Log.Event("hand_tilt", "deg", "auto", "wish", Wish, "v", Craft.speed);
        }

        /// <summary>
        /// Key held: the nacelles turn as long as it is held and stay where they are when it is let go; a lever sets the angle by its place, as on the tiltwing of the game. Any angle at any speed and height is the
        /// pilot's to choose, also a foolish one. Only on the wheels they stop before the blades would reach the ground (Nacelles.Most).
        /// </summary>
        private void ByHand(float push, float dt, bool ground, bool nudge = false)
        {
            bool begins = push != 0f && pushed != push, ends = push == 0f && pushed != 0f, pulled = keys.TakePulled();
            pushed = push;
            if (push == 0f) limitSaid = false;
            if (begins) pressedAt = Tilt.Commanded;
            if (Craft.IsAutoHoverEnabled()) { Hand = null; keys.LeaveLever(); if (begins) Hud.Say(this, "AUTO HOVER IS ON"); return; }
            if (Seq.WantJet || Seq.Stage != Stage.Rotor || !Wings.Spread)
            {
                Hand = null;
                if (!Wings.Spread) keys.LeaveLever();
                if (ground || !Seq.WantJet) return;
                if (Wish == 1 && keys.LeverInCharge && keys.Place >= 0.97f) Wish = 2;                      // pushed up again before the rotors were back
                if (Wish == 2) { if (begins && push < 0f || pulled) { Down(); if (Craft.speed <= MaxBackSpeed) Hud.Say(this, "ROTORS FIRST, THEN TILT"); } else keys.LeaveLever(); }       // out of the jet first; still held when the rotors turn again, the key goes on tilting, and the lever counts from then on
                return;
            }
            float now = Tilt.Commanded;
            float most = Tilt.Most(this);
            if (keys.LeverInCharge) { Hand = keys.Place >= 0f ? Mathf.Clamp01(keys.Place) * Nacelles.Forward : Mathf.InverseLerp(-0.05f, -1f, keys.Place) * Nacelles.Back; held = false; }      // the middle of a lever with two halves is upright
            else if (push != 0f)
            {
                float next = Mathf.Clamp(now + push * Nacelles.Rate * dt, Nacelles.Back, Mathf.Max(most, now));
                if (now > 0.5f) inFront = Time.time; else if (now < -0.5f) behind = Time.time;
                if (push < 0f && next < 0f && Time.time - inFront < UprightRest || push > 0f && next > 0f && Time.time - behind < UprightRest) next = 0f;      // from both sides a long pull rests at upright for a moment: that is where the hover is
                Hand = next;
                held = push < 0f;                                                                          // pulling back is also a no to the automatic jet
                if (begins) Log.Event("hand_tilt", "from", now, "push", push, "v", Craft.speed, "h", Craft.radarAlt);
                if (!limitSaid && push > 0f && most < Nacelles.Forward && now >= most - 0.1f) { limitSaid = true; Hud.Say(this, "45\u00b0 IS THE MOST ON THE WHEELS"); }
            }
            if (!Hand.HasValue) return;
            if (ends) Hand = now;                                                                          // let go: they stay where they are
            if (ground && Mathf.Abs(Hand.Value) <= 0.5f && push == 0f) { Hand = null; return; }               // upright is where the automatic has them anyway
            if (!ground) Wish = HeldForward ? 1 : 0;
            slowing = Slowing.No;
            if (ends && !nudge)
            {
                pressedAt = null;
                SayHand();
                Log.Event("hand_tilt", "deg", Hand.Value, "v", Craft.speed, "h", Craft.radarAlt);
            }
            // left at the upper end a lever asks for the jet, once; with flight assist that comes by itself
            if (!keys.LeverInCharge || keys.Place < 0.97f) { topSince = Time.time; leverAsked = false; }
            else if (!leverAsked && !ground && !Craft.flightAssist && Tilt.Angle < 2f && Time.time - topSince > 1f) { leverAsked = true; Up(); }
        }

        /// <summary>Why the rotors may not stop now; null = they may.</summary>
        private string Refuse()
        {
            if (Craft.IsAutoHoverEnabled()) return "AUTO HOVER NEEDS ROTORS";
            if (Cargo.Slung(Craft)) return "RELEASE SLUNG LOAD FIRST";
            if (Craft.gearDeployed) return "GEAR UP FIRST";
            if (Tilt.Angle > 3f) return "NACELLES NOT FORWARD";
            if (Craft.speed < 0.88f * LowestSpeed) return "TOO SLOW FOR JET, " + Hud.Speed(LowestSpeed);
            if (Craft.gForce > MaxG) return "TOO MANY G";
            if (!Rotors.All(r => r.CanFold)) return "ROTOR DAMAGED";
            if (!Jets.All(Alive)) return "ENGINE OUT";
            return null;
        }

        private void Automatic(ControlInputs pilot, float dt)
        {
            float v = Craft.speed, low = LowestSpeed;
            if (!Seq.WantJet)
            {
                if (Hand.HasValue && !HeldForward) { autoSince = 0f; return; }                                        // the player holds the angle
                bool level = pilot.throttle >= 0.6f && !Craft.IsAutoHoverEnabled();
                // out of the hover: nose down and go, the nacelles follow; back into it with the gear down
                bool away = level && v > 25f && !Craft.gearDeployed && Craft.radarAlt > 12f && Vector3.Dot(Craft.rb.linearVelocity, Craft.transform.forward) > 25f;
                bool home = Seq.Stage == Stage.Rotor && Craft.gearDeployed && v < 100f;
                away &= slowing == Slowing.No;
                bool ready = Tilt.Angle < 2f && !Craft.gearDeployed && v > 1.16f * low && level;
                if (held && (away || home || ready)) { autoSince = 0f; return; }
                held = false;
                if (Wish == 0 && away) { Wish = 1; Log.Event("auto", "to", "aeroplane", "v", v); }
                if (Wish == 1 && home && !Hand.HasValue) { Wish = 0; slowing = Slowing.Gear; Log.Event("auto", "to", "hover", "v", v); }
                ready &= Wish > 0;
                autoSince = ready ? autoSince + dt : 0f;
                if (autoSince > 1.5f && Refuse() == null) { autoSince = 0f; Wish = 2; Seq.WantJet = true; Log.Event("auto", "to", "jet", "v", v); }
                return;
            }
            if (Wish == 2) held = false;                                                                   // not in the step in which the player has just asked for the rotors
            if (Seq.Stage != Stage.Jet) { autoSince = 0f; return; }
            Vector3 along = Craft.rb.linearVelocity.normalized;
            float losing = Mathf.Clamp(Vector3.Dot(smooth, along) + (GunBay.Braking(Craft) + HelionBay.Braking(Craft) + TritonBay.Braking(Craft)) / mass, -6f, 0f);           // without the part of the guns: that fades before it gets too slow for the wing
            bool land = v < low && pilot.throttle <= 0.35f, save = v + losing * 6.5f < 0.9f * low, gear = Craft.gearDeployed && v < MaxBackSpeed;
            autoSince = land ? autoSince + dt : 0f;
            if (autoSince > 1f || save || gear) { autoSince = 0f; Wish = Math.Min(Wish, 1); Seq.WantJet = false; Log.Event("auto", "to", "rotor", "v", v, "why", save ? "slow" : gear ? "gear" : "landing"); }
        }

        private Vector3 lastVelocity, smooth;

        // ---- the other machines --------------------------------------------------------------------------------------

        private void Follow()
        {
            if (Net == null || !Net.Seen || (Net.Now.Flags & (byte)ConvertNet.Bits.Valid) == 0) return;
            ConvertNet.Data d = Net.Now;
            bool jet = (d.Flags & (byte)ConvertNet.Bits.Jet) != 0;
            Stage stage = (Stage)d.Stage;
            Wings.Remote((d.Flags & (byte)ConvertNet.Bits.Stow) != 0, d.Wing / 250f, !placed);
            if (!placed)
            {
                placed = true;
                Seq.Snap(jet, stage, d.Fold / 250f);
                InAir();
                if (stage == Stage.Jet && Wings.Share <= 0.5f) { Nacelles.Place(Craft.GetComponent<TiltDriver>(), Nacelles.Forward); Craft.GetInputs().customAxis1 = 1f; }       // folded blades beside an upright nacelle would pass through the wing
                Log.Event("remote_placed", "unit", Craft.persistentID.Id, "stage", stage, "jet", jet);
                return;
            }
            Seq.WantJet = jet;
            bool off = stage != Seq.Stage && Mathf.Abs(d.Fold / 250f - Seq.FoldShare) > 0.4f || (stage == Stage.Jet || stage == Stage.Rotor) && stage != Seq.Stage;
            if (!off) { lateSince = -1f; return; }
            if (lateSince < 0f) lateSince = Time.time;
            else if (Time.time - lateSince > (stage == Stage.Rotor ? 4f : 2f)) { lateSince = -1f; Seq.Snap(jet, stage, d.Fold / 250f); if (!Seq.Stopped) foreach (RotorUnit r in Rotors) r.AtSpeed(); }
        }

        /// <summary>
        /// A copy first seen in the air: what drives it runs already. The game starts its engines at 0 rpm, because the height is not known yet; the burners of a jet would stay dark for seven seconds. Called with the first position and with the first state,
        /// whichever comes first; the later one knows both.
        /// </summary>
        private void InAir()
        {
            if (Craft.radarAlt <= 5f) return;
            if (!Seq.Stopped) foreach (RotorUnit r in Rotors) r.AtSpeed();
            if (Seq.JetsRun) foreach (JetUnit j in Jets) j.AtSpeed();
        }

        private ConvertNet.Data State() => new ConvertNet.Data
        {
            Flags = (byte)(ConvertNet.Bits.Valid | (Seq.WantJet ? ConvertNet.Bits.Jet : 0) | (Wings.Wanted ? ConvertNet.Bits.Stow : 0) | (Rotors.All(r => r.CanFold) ? 0 : ConvertNet.Bits.Jammed) | (LampBars.KeyOn(Craft) ? ConvertNet.Bits.Lamps : 0)),
            Stage = (byte)Seq.Stage, Fold = (byte)Mathf.RoundToInt(Seq.FoldShare * 250f), Wing = (byte)Mathf.RoundToInt(Wings.Share * 250f),
        };

        private void Report()
        {
            if (Seq.Stage != said)
            {
                Log.Event("stage", "unit", Craft.persistentID.Id, "to", Seq.Stage, "from", said, "v", Craft.speed, "h", Craft.radarAlt, "rpm", Rotors.Max(r => r.Ratio) * 100f, "g", Craft.gForce, "local", Craft.LocalSim);
                if (Seq.Stage == Stage.Jet && !OnGround) Hud.Say(this, "JET MODE");
                if (Seq.Stage == Stage.Rotor && !OnGround) Hud.Say(this, "ROTOR MODE");
                said = Seq.Stage; timeoutSaid = false;
            }
            if (!jamSaid && !Rotors.All(r => r.CanFold)) { jamSaid = true; Hud.Say(this, "ROTOR DAMAGED"); }
            if (!timeoutSaid && Seq.TimedOut) { timeoutSaid = true; Log.Warn("stage_slow", "stage", Seq.Stage, "s", Seq.InStage); }
        }

        /// <summary>For the test harness: 0 = rotors, 1 = jet; and the wish as the keys would set it.</summary>
        public float Progress => Seq.Stage == Stage.Rotor ? 0f : Seq.Stage == Stage.Jet ? 1f : Mathf.Clamp(Seq.FoldShare, 0.02f, 0.98f);
        public bool Ask(bool jet)
        {
            Hand = null;
            if (jet) { if (Wish == 0) Wish = 1; Up(); return Seq.WantJet; }
            Wish = Math.Min(Wish, 1);
            if (Craft.speed <= MaxBackSpeed || Seq.Stage != Stage.Jet) Seq.WantJet = false;
            return !Seq.WantJet;
        }
        /// <summary>TestCall("tap", {"n":1}): one press of the key.</summary>
        public string Tap(int n) { keys.Press(n); return $"ok stage={Seq.Stage} wish={Wish}"; }
        /// <summary>TestCall("key", {"x":1,"s":1.5}): the raw axis stands at x for s seconds. A step below .5 is a lever, a longer one a key, as with the real axis.</summary>
        public string Key(float x, float seconds, float stall) { keys.Test(x, seconds); if (stall > 0f) System.Threading.Thread.Sleep((int)(stall * 1000f)); return $"ok stage={Seq.Stage} wish={Wish} x={x} s={seconds}"; }
        public string Describe() => string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "ok stage={0} wish={1} fold={2:0.00} wing={3:0.00} v={4:0.0} h={5:0.0} rpm={6:0.00}/{7:0.00} short_of_forward={8:0.0} nacelles={15} thrust_kN={9:0.0}+{10:0.0} pitch={11:0.0} g={12:0.00} ground={13} mass={14:0} hand={16} commanded={17:0.0}",
            Seq.Stage, Wish, Seq.FoldShare, Wings.Share, Craft.speed, Craft.radarAlt, Rotors[0].Ratio, Rotors[1].Ratio, Tilt.Angle, Rotors.Sum(r => r.Thrust) / 1000f, Jets.Sum(j => j.Thrust) / 1000f, Rotors[0].Prop.PropPitch, Craft.gForce, OnGround, mass, Tilt.Seen(), Hand.HasValue ? Hand.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "auto", Tilt.Commanded);
        public void ReadKeys() => keys.Read();
    }

    /// <summary>
    /// "Custom Axis 1", read from the raw axis: the game turns the key into a slow walk of customAxis1, in which a short press is lost.
    /// A key jumps to the end of the axis in one reading: let go within HoldS it is a tap, held longer it pushes. Everything else is a lever, slider or stick: out and back within HoldS is a tap too, else its place is the
    /// angle. What the axis did while nobody read it (menu, pause, first reading, another state of the Axis Modifier) is neither.
    /// </summary>
    internal sealed class TapReader
    {
        public const float HoldS = 0.35f, Fresh = 0.25f;
        private const float Full = 0.99f, KeyStep = 0.25f, Away = 0.1f, Tremble = 0.01f, Top = 0.9f;
        private float last, since, readAt = -1f, from, leverSince = -1f, peak, testX, testUntil = -1f;
        private int side, waiting, crossed;
        private bool modifier, pulled;

        private static float clock, seenAt;
        private static int frame;
        /// <summary>Seconds, but at most a tenth for each picture: when the game stands still for a moment (loading, another program), a key pressed then is neither lost nor taken for a held one.</summary>
        private static float Now
        {
            get
            {
                int pictures = Time.frameCount - frame;
                if (pictures == 0) return clock;
                float t = Time.realtimeSinceStartup;
                clock += Mathf.Clamp(t - seenAt, 0f, 0.1f * Mathf.Abs(pictures)); seenAt = t; frame = Time.frameCount;
                return clock;
            }
        }

        /// <summary>The angle follows the lever; ends with the next key, tap, auto hover or jet, and begins again when the lever has moved by a tenth.</summary>
        public bool LeverInCharge { get; private set; }
        public float Place { get; private set; }
        public bool Testing { get; private set; }

        public void Read()
        {
            float x, t = Now; bool with = modifier;
            if (Testing) { x = t < testUntil ? testX : 0f; Testing = t < testUntil; }
            else
            {
                Rewired.Player p = GameManager.playerInput;
                if (p == null || !Application.isFocused) return;
                with = p.GetButton("Axis Modifier");
                x = Mathf.Clamp(p.GetAxisRaw("Custom Axis 1") + (with ? p.GetAxisRaw("Throttle") : 0f), -1f, 1f);
            }
            bool paused = Time.timeScale == 0f, unseen = paused || t - readAt > Fresh || with != modifier && side == 0 && Mathf.Abs(x) < Full;      // the modifier puts the throttle lever on this axis: neither its coming nor its going is a movement
            readAt = t; modifier = with;
            if (paused) waiting = 0;
            if (unseen)
            {
                if (side == 0 || x * side < Full) { side = 0; Still(x); }                                     // a key still down goes on
                last = x;
                return;
            }
            Take(x, t);
            last = x;
        }

        private void Take(float x, float t)
        {
            float step = Mathf.Abs(x - last);
            if (side != 0)
            {
                if (x * side >= Top) return;
                if (t - since <= HoldS) waiting = side; else if (side > 0 && x > Away) pulled = true;           // the second: a lever slammed to the end had been taken for a key
                side = 0; Still(x);
                if (Mathf.Abs(x) < Full) return;                                                             // else: from one key straight to the other
            }
            if (Mathf.Abs(x) >= Full && step >= KeyStep) { side = Math.Sign(x); since = t; LeverInCharge = false; leverSince = -1f; return; }
            if (last >= Top && x < Top) pulled = true;
            if (last > -0.5f && x <= -0.5f) crossed = -1; else if (last < 0.5f && x >= 0.5f) crossed = 1;
            if (LeverInCharge) { if (Mathf.Abs(x - Place) >= Tremble) Place = x; return; }
            float way = x - from;
            if (leverSince < 0f) { if (Mathf.Abs(way) < Away) return; leverSince = t; peak = 0f; }
            if (Mathf.Abs(way) > Mathf.Abs(peak)) peak = way;
            if (Mathf.Abs(way) < Away) { if (Mathf.Abs(peak) >= 0.5f) waiting = Math.Sign(peak); Still(x); }
            else if (t - leverSince > HoldS) { LeverInCharge = true; Place = x; leverSince = -1f; }
        }

        /// <summary>From here the lever has to move before it counts.</summary>
        private void Still(float x) { from = x; leverSince = -1f; }
        public void LeaveLever() { if (LeverInCharge) { LeverInCharge = false; Still(last); } }

        /// <summary>The key is down, -1 or 1; 0 also while nobody reads the keys, or a key let go in a menu would push for ever.</summary>
        public float Down => side != 0 && Now - readAt < Fresh ? side : 0f;
        /// <summary>The same, but only once it is held too long for a tap.</summary>
        public float Push => side != 0 && Now - readAt < Fresh && Now - since > HoldS ? side : 0f;
        public void Press(int n) => waiting = Math.Sign(n);
        public int Take() { int w = waiting; waiting = 0; return w; }
        /// <summary>The lever has passed the lower (-1) or upper (1) half way point.</summary>
        public int TakeCross() { int c = crossed; crossed = 0; return c; }
        /// <summary>The lever has been pulled back from its upper end.</summary>
        public bool TakePulled() { bool p = pulled; pulled = false; return p; }

        public void Test(float x, float seconds)
        {
            if (Now - readAt > Fresh) { side = 0; last = 0f; Still(0f); modifier = false; }
            readAt = Now;
            Testing = true; testX = x; testUntil = Now + seconds;
        }
    }

    [HarmonyPatch(typeof(PilotPlayerState), "PlayerThrottleAxis1Controls")]
    internal static class LeverPatch
    {
        private static void Postfix(PilotPlayerState __instance) => Guard.Run("lever", () =>
        {
            Aircraft a = Game.PilotOf(__instance)?.aircraft;
            Conversion c = a != null ? Conversion.Of(a) : null;
            if (c == null) return;
            c.ReadKeys();
            c.Tilt.AfterKeys(c, a.GetInputs());
        });
    }

    /// <summary>As on the tiltwing of the game, flight assist takes the tilt over from the hand. Was it on already, the key does only this and leaves it on.</summary>
    [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.TogglePitchLimiter))]
    internal static class AssistPatch
    {
        private static bool Prefix(Aircraft __instance)
        {
            Conversion c = Conversion.Of(__instance);
            bool taken = false;
            if (c != null && GameManager.IsLocalAircraft(__instance)) Guard.Run("give_back", () => taken = c.GiveBack());
            return !taken || !__instance.flightAssist;
        }
    }

    /// <summary>Auto hover would pull the nacelles up at any speed.</summary>
    [HarmonyPatch(typeof(ControlsFilter), nameof(ControlsFilter.ToggleAutoHover))]
    internal static class AutoHoverPatch
    {
        private static bool Prefix(Aircraft ___aircraft)
        {
            Aircraft a = ___aircraft;
            Conversion c = a != null ? Conversion.Of(a) : null;
            if (c == null || a.IsAutoHoverEnabled()) return true;
            if (c.Seq.Stage == Stage.Rotor && !c.Wings.Wanted && a.speed <= Conversion.HoverMax) { if (a.radarAlt >= 1f) c.HoverWish(); return true; }      // lower down the game does not switch it on
            Hud.Say(c, c.Seq.Stage == Stage.Rotor && !c.Wings.Wanted ? "TOO FAST FOR AUTO HOVER" : "AUTO HOVER NEEDS ROTORS");
            return false;
        }
    }
}
