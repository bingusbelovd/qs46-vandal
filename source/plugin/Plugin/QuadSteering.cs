using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    [HarmonyPatch(typeof(Missile), "Steering")]
    internal static class QuadSteering
    {
        static readonly AccessTools.FieldRef<IRSeeker, bool> Guided =
            AccessTools.FieldRefAccess<IRSeeker, bool>("guidance");
        static readonly AccessTools.FieldRef<IRSeeker, IRSource> Source =
            AccessTools.FieldRefAccess<IRSeeker, IRSource>("IRTarget");
        static readonly AccessTools.FieldRef<MissileSeeker, Unit> Target =
            AccessTools.FieldRefAccess<MissileSeeker, Unit>("targetUnit");
        static bool reported;
        sealed class Launch
        {
            internal Vector3 carry;
            internal bool logged;
        }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Missile,Launch> launches =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Missile,Launch>();

        static Launch Capture(Missile quad, Missile target)
        {
            var data = new Launch();
            var plane = quad.owner;

            if (plane.rb != null && target != null)
            {
                var flight = plane.rb.linearVelocity;
                var offset = target.transform.position - plane.transform.position;
                float side = Vector3.ProjectOnPlane(flight, offset.normalized).magnitude;
                if (side > 75f) data.carry = flight;
            }
            return data;
        }

        [HarmonyPrepare]
        static void PrepareFields()
        {
            if (Guided == null || Source == null || Target == null)
                throw new System.MissingFieldException("Incompatible Nuclear Option seeker");
        }

        // ServerFixedUpdate calls Seek before Steering. The game still handles
        // drag, hit checks and the fuze. Crossing shots also get relative cruise assist.
        static void Prefix(Missile __instance, MissileSeeker ___seeker, ref GlobalPosition ___aimPoint)
        {
            const float rate = 210f;
            if (!(___seeker is IRSeeker ir) || ir == null) return;
            Missile quad = __instance;
            if (!quad.LocalSim || quad.GetWeaponInfo() == null ||
                quad.GetWeaponInfo().weaponName != SlowLaunch.Round) return;
            var owner = quad.owner;
            if (owner == null || !(owner is Aircraft) ||
                (owner.unitName != "QS-46 Vandal" &&
                 (owner.definition == null || owner.definition.unitName != "QS-46 Vandal"))) return;
            if (!Guided(ir) || !(Target(ir) is Missile target) || target == null || target.disabled) return;
            var source = Source(ir);
            if (source == null || source.flare || source.transform == null) return;
            var body = quad.rb;
            if (body == null || body.isKinematic) return;
            if (!launches.TryGetValue(quad, out Launch launch))
            {
                launch = Capture(quad, target);
                launches.Add(quad, launch);
            }
            var carry = target.rb != null ? launch.carry : Vector3.zero;
            Vector3 movement = body.linearVelocity - carry;
            if (carry != Vector3.zero)
            {
                // Treat the quad as moving on a scrolling playfield. Use the
                // game's lead helper in that frame, then restore world motion.
                var here = quad.GlobalPosition();
                var there = target.GlobalPosition();
                var relative = target.rb.linearVelocity - carry;
                var cruise = (there - here).normalized * quad.GetWeaponInfo().GetMaxSpeed();
                ___aimPoint = there + TargetCalc.GetLeadVector(there, here, relative, cruise, 8f);
                if (!launch.logged)
                {
                    launch.logged = true;
                    Log.Event("quad_crossing", "id", quad.persistentID.Id, "target", target.unitName);
                }
            }
            Vector3 aim = ___aimPoint - quad.GlobalPosition();
            if (!(movement.sqrMagnitude > 0.01f) || !(aim.sqrMagnitude > 0.01f)) return;
            Vector3 turn = Vector3.RotateTowards(movement.normalized, aim.normalized,
                rate * Mathf.Deg2Rad * Time.fixedDeltaTime, 0f);
            if (!(turn.sqrMagnitude > 0.9f && turn.sqrMagnitude < 1.1f)) return;
            float speed = movement.magnitude;
            if (carry != Vector3.zero && quad.EngineOn())
                speed = Mathf.MoveTowards(speed, quad.GetWeaponInfo().GetMaxSpeed(), 180f * Time.fixedDeltaTime);
            body.linearVelocity = carry + turn.normalized * speed;
            if (!reported)
            {
                reported = true;
                Log.Info("quad_steering", "active", true);
            }
        }
    }
}
