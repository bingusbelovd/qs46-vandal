using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The wings of an aircraft that has just left the hold of a C-75: folded, in the air, 1.6 s to open. Runs on every machine from the moment the aircraft appears; WingFold drives it.
    /// While they open the aircraft stays one rigid body, so nothing hangs on a joint that could tear; the game would take it apart after a tenth of a second.
    /// The game takes the angle of attack of a part from the flow across its own axes but multiplies with the full speed: a wing folded along the flow gets the force of one that stands across it, several g at 200 m/s.
    /// So the folded parts have no wing area, and it comes back over the last degrees, together with the thrust, whose nozzles point down until then.
    /// </summary>
    internal sealed class Unfold
    {
        private const float Open = 30f, Whole = 5f;                 // degrees of the hinge between which area and thrust come back
        private const float Late = 3f, Settle = 1f;                 // s: a hinge that is shot off never arrives; one body so long after the wings are open
        private static readonly string[] outboard = { "wing2_L", "wing2_R", "flaperon_L", "flaperon_R", "engine_L", "engine_R" };

        private readonly Aircraft craft;
        private readonly List<(AeroPart part, float area)> parts = new List<(AeroPart, float)>();
        private readonly float damping;
        private float since, open = -1f, last = -1f;
        public bool Done { get; private set; }
        /// <summary>The aircraft must stay one body.</summary>
        public bool Holds => !Done || since < open + Settle;
        /// <summary>0..1 of the jets' thrust.</summary>
        public float Thrust { get; private set; }

        public Unfold(AircraftDriver d)
        {
            craft = d.Aircraft;
            foreach (AeroPart p in d.All<AeroPart>()) if (System.Array.IndexOf(outboard, p.name) >= 0) parts.Add((p, p.GetWingArea()));
            if (parts.Count != outboard.Length) Log.Error("unfold_parts", "found", parts.Count, "of", outboard.Length);
            damping = craft.rb.angularDamping;
            Areas(0f);
        }

        /// <summary>Degrees a second for this step: quick, and gently into the stop.</summary>
        public float Speed(float hinge) => Mathf.Min(10f + 300f * since, 20f + 80f * Mathf.Clamp01(hinge / 25f));

        /// <summary>After the hinges have been told; hinge = the slower one, degrees from open.</summary>
        public void Step(float hinge, float dt)
        {
            since += dt;
            if (Done) return;
            float share = Mathf.SmoothStep(0f, 1f, (Open - hinge) / (Open - Whole));
            bool late = since > Late;
            Thrust = late ? 1f : share;
            if (hinge <= 0f || late)
            {
                Done = true; open = since;
                foreach ((AeroPart part, float area) in parts) if (part != null) part.SetWingArea(area);        // exactly what it was, or it would fly with too little wing for good
                craft.rb.angularDamping = damping;
                if (craft.simplePhysics) craft.RecalcInertiaTensor();
                Log.Event("wings_spread", "unit", craft.persistentID.Id, "took", since, "late", late, "v", craft.speed, "h", craft.radarAlt, "vy", craft.rb.linearVelocity.y, "local", craft.LocalSim);
                return;
            }
            Areas(share);
            craft.rb.angularDamping = 2f * Mathf.Clamp01(hinge / WingFold.Angle);
            if (hinge != last && craft.simplePhysics) craft.RecalcInertiaTensor();                               // the balance moves forward by 70 cm
            last = hinge;
        }

        private void Areas(float share) { foreach ((AeroPart part, float area) in parts) if (part != null) part.SetWingArea(area * share); }

        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SetPhysicsMode))]
        private static class OneBody
        {
            // the game asks again with its next slow update
            private static bool Prefix(Aircraft __instance, bool simplePhysics, ref Cysharp.Threading.Tasks.UniTask __result)
            {
                if (simplePhysics || Conversion.Live.Count == 0) return true;
                Unfold u = Conversion.Of(__instance)?.Wings?.Quick;
                if (u == null || !u.Holds) return true;
                __result = Cysharp.Threading.Tasks.UniTask.CompletedTask;
                return false;
            }
        }
    }

    /// <summary>
    /// The first seconds of a launched aircraft, on the server, in place of the game's own pilot: he would fly to the middle of the map until his first look round, five seconds later. It sinks forty metres below the C-75 and turns
    /// aside, because with full thrust it catches up with it within ten seconds. Then the plane AI of the game takes over.
    /// </summary>
    internal sealed class LaunchState : PilotBaseState
    {
        private const float Below = 40f, Sink = -8f, TurnDeg = 25f, TurnS = 4f, Handover = 140f, Longest = 12f;
        private readonly AircraftDriver driver;
        private float since, spreadAt = -1f, from;

        internal LaunchState(AircraftDriver driver) { this.driver = driver; stateDisplayName = "launched"; }

        public override void EnterState(Pilot pilot)
        {
            this.pilot = pilot;
            Initialize(pilot);
            aircraft.SetFlightAssist(true);                         // also tells the flight computer which aircraft it flies
            aircraft.GetControlsFilter()?.GetFlyByWire()?.SetControlsLocked(false);
            from = aircraft.GlobalPosition().y;
            Log.Event("launch_state", "unit", aircraft.persistentID.Id, "v", aircraft.speed, "h", aircraft.radarAlt, "mass", aircraft.GetMass());
        }

        public override void UpdateState(Pilot pilot) { }
        public override void LeaveState() { }

        public override void FixedUpdateState(Pilot pilot) => Guard.Run("launch_state", Fly);

        private void Fly()
        {
            if (aircraft == null || aircraft.disabled || aircraft.rb == null) return;
            float dt = Time.fixedDeltaTime;
            since += dt;
            Conversion c = Conversion.Of(aircraft);
            if (spreadAt < 0f && (c == null || c.Wings.Spread || since > 4f)) spreadAt = since;
            Transform t = aircraft.transform;
            Vector3 v = aircraft.rb.linearVelocity, along = t.InverseTransformDirection(v);
            float speed = Mathf.Max(v.magnitude, 1f), alpha = Mathf.Atan2(-along.y, along.z) * Mathf.Rad2Deg;
            float climb = from - aircraft.GlobalPosition().y < Below && aircraft.radarAlt > 120f ? Sink : 0f;
            float up = Mathf.Clamp((climb - v.y) * 0.6f, -8f, 14f);
            float bank = Mathf.Atan2(t.right.y, t.up.y), turn = spreadAt >= 0f && since < spreadAt + TurnS ? TurnDeg * Mathf.Deg2Rad : 0f;
            controlInputs.pitch = -Mathf.Clamp(up / speed * Mathf.Max(speed, 120f) / 78.5f, -0.3f, 0.35f * Mathf.Clamp01((14f - alpha) / 6f));
            controlInputs.roll = Mathf.Clamp((bank + turn) * 0.5f, -0.3f, 0.3f);
            controlInputs.yaw = 0f; controlInputs.brake = 0f; controlInputs.throttle = 1f;
            aircraft.FilterInputs();
            if (spreadAt < 0f || since < spreadAt + TurnS) return;
            if ((speed > Handover && Mathf.Abs(bank) < 0.35f) || since > Longest) HandOver();
        }

        private void HandOver()
        {
            Log.Event("launch_done", "unit", aircraft.persistentID.Id, "s", since, "lost", from - aircraft.GlobalPosition().y, "v", aircraft.speed, "h", aircraft.radarAlt);
            Guard.Run("ai_arm", () => AiWeapons.Arm(driver));
            pilot.AICombatState = new AIPilotCombatModes(aircraft);          // a new one: only the constructor listens to the missile warning, and leaving the first one has ended that
            pilot.SwitchState(pilot.AICombatState);
        }

        /// <summary>The prefab's pilot type has no AI of the game, on purpose. Only this one aircraft gets that of a jet.</summary>
        [HarmonyPatch(typeof(Pilot), "SetStartingAiState")]
        private static class Take
        {
            private static AircraftDriver Ours(Pilot p) => p.aircraft != null && p.aircraft.TryGetComponent(out AircraftDriver d) && d.Launched ? d : null;

            private static void Prefix(Pilot __instance) { if (Ours(__instance) != null) __instance.pilotType = Pilot.PilotType.Plane; }

            private static void Postfix(Pilot __instance) => Guard.Run("launch_take", () =>
            {
                AircraftDriver d = Ours(__instance);
                if (d == null || __instance.aircraft.NetworkHQ == null) return;
                __instance.AILandingState = new HomeState(d);
                __instance.SwitchState(new LaunchState(d));
            });
        }
    }
}
