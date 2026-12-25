using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Fixes every many-part aircraft needs sooner or later; each was found and measured in game. AirframeSettings on the prefab
    /// switches them. They touch only this mod's aircraft.
    /// </summary>
    internal static class Airframe
    {
        public static AircraftDriver DriverOf(Unit unit) => unit is Aircraft a && a != null ? a.GetComponent<AircraftDriver>() : null;

        /// <summary>The one method every many-body copy passes: mission, hangar preview and encyclopedia, and again each time a distant
        /// aircraft is split into its parts.</summary>
        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SetComplexPhysics))]
        private static class OwnCollisions
        {
            private static void Postfix(Aircraft __instance) => Guard.Run("own_collisions", () =>
            {
                AircraftDriver driver = DriverOf(__instance);
                if (driver != null && driver.Settings != null && driver.Settings.ignoreOwnCollisions) IgnoreOwnCollisions(driver);
            });
        }

        /// <summary>Stores bring colliders of their own, after the parts were set up. A load of the Combined bay also brings the names of its doors.</summary>
        [HarmonyPatch(typeof(Hardpoint), nameof(Hardpoint.SpawnMount))]
        private static class StoreCollisions
        {
            /// <summary>s; a side leaf needs .455 s to swing out. Some mounts of the game let go after 0 or .1 s, made for doors in the belly: here they wait for the leaf, on every client alike.</summary>
            private const float DoorTime = .5f;

            private static void Postfix(Hardpoint __instance, Aircraft aircraft) => Guard.Run("store_collisions", () =>
            {
                AircraftDriver driver = DriverOf(aircraft);
                GameObject store = __instance.GetSpawnedPrefab();
                if (driver != null && store != null) Guard.Run("side_doors", () => SideDoors.Give(driver, __instance, store));
                if (driver != null && store != null && Game.HardpointDoors(__instance) is { Length: > 0 })
                    foreach (MountedMissile m in store.GetComponentsInChildren<MountedMissile>(true)) Game.RailDelay(m) = Mathf.Max(Game.RailDelay(m), DoorTime);
                if (driver != null && driver.Settings != null && driver.Settings.ignoreOwnCollisions) IgnoreOwnCollisions(driver);
            });
        }

        /// <summary>
        /// Unity ignores collisions only between bodies joined directly. Overlapping convex colliders of parts two joints apart push
        /// each other: the aircraft shakes, takes damage, or falls apart on the encyclopedia's runway.
        /// </summary>
        private static void IgnoreOwnCollisions(AircraftDriver driver)
        {
            var colliders = driver.All<Collider>().Where(c => c != null && !c.isTrigger).Select(c => (c, part: c.GetComponentInParent<UnitPart>())).ToList();
            for (int i = 0; i < colliders.Count; i++)
                for (int k = i + 1; k < colliders.Count; k++)
                    if (colliders[i].part == null || colliders[i].part != colliders[k].part) Physics.IgnoreCollision(colliders[i].c, colliders[k].c, true);
        }

        /// <summary>
        /// The encyclopedia's copy is simulated like a real aircraft but never initialized: it settles onto its belly, and its parts
        /// take damage right after it appears, which the skin shader draws as holes. Bodies are frozen, hit points held.
        /// </summary>
        public static IEnumerator DisplayCopy(AircraftDriver driver)
        {
            if (!driver.Settings.protectDisplayCopy) yield break;
            yield return null;
            if (driver == null) yield break;
            IgnoreOwnCollisions(driver);
            foreach (Rigidbody body in driver.All<Rigidbody>()) body.isKinematic = true;
            Log.Event("display_copy_protected", "key", driver.Aircraft.definition.jsonKey);
            while (driver != null && GameManager.gameState == GameState.Encyclopedia)
            {
                foreach (UnitPart p in driver.Aircraft.partLookup.Where(p => p != null && p.hitPoints < 100f))
                {
                    p.hitPoints = 100f;
                    DamageMaterial skin = Traverse.Create(p).Field("damageMaterial").GetValue<DamageMaterial>();
                    if (skin == null || skin.renderers == null) continue;
                    foreach (Renderer r in skin.renderers)
                        if (r != null) r.material.SetFloat("_HitPoints", 100f);
                }
                yield return null;
            }
        }

        /// <summary>
        /// AeroPart.CheckAttachment tears off any part further than 0.5 m from its place, whatever its joint strength. With the game's
        /// 6 position and 1 velocity iterations a heavy outer wing on a light inner one was seen 0.64 m away in a fast roll.
        /// </summary>
        [HarmonyPatch(typeof(AeroPart), nameof(AeroPart.CreateJoints))]
        private static class JointSolver
        {
            private static void Postfix(AeroPart __instance) => Guard.Run("joint_solver", () =>
            {
                AircraftDriver driver = DriverOf(__instance.parentUnit);
                if (driver == null || driver.Settings == null) return;
                foreach (Rigidbody body in new[] { __instance.rb, driver.Aircraft.rb })
                {
                    if (body == null) continue;
                    body.solverIterations = Mathf.Max(body.solverIterations, driver.Settings.solverIterations);
                    body.solverVelocityIterations = Mathf.Max(body.solverVelocityIterations, driver.Settings.solverVelocityIterations);
                }
            });
        }

        /// <summary>
        /// FloatingOrigin.OriginShift moves the transforms, which in LateUpdate hold interpolated poses up to one physics step behind
        /// the bodies, and syncs them into physics: the parts jump by different amounts and the joints answer with a 17 to 40 g spike.
        /// Writing each body's true pose into its transform first makes the shift exact.
        /// Rounds that have just left get the same: otherwise a bomb beside the bay falls back by that step, up to 3 m at 185 m/s, while the aircraft keeps its place.
        /// </summary>
        [HarmonyPatch(typeof(FloatingOrigin), nameof(FloatingOrigin.OriginShift))]
        private static class OriginShift
        {
            private static void Prefix(Vector3 cameraPosition, float ___threshold)
            {
                if (Mathf.Abs(cameraPosition.x) <= ___threshold && Mathf.Abs(cameraPosition.y) <= ___threshold && Mathf.Abs(cameraPosition.z) <= ___threshold) return;
                Guard.Run("origin_shift", () =>
                {
                    foreach (AircraftDriver driver in AircraftDriver.Live)
                    {
                        if (driver.Aircraft == null || driver.Aircraft.partLookup == null || !driver.Settings.smoothOriginShift) continue;
                        foreach (Rigidbody body in driver.Aircraft.partLookup.Where(p => p != null && p.rb != null).Select(p => p.rb).Distinct())
                            if (!body.isKinematic) body.transform.SetPositionAndRotation(body.position, body.rotation);
                        Vector3 here = driver.Aircraft.transform.position;
                        foreach (Unit unit in UnitRegistry.allUnits)
                            if (unit is Missile && unit.rb != null && !unit.rb.isKinematic && unit.rb.interpolation != RigidbodyInterpolation.None && (unit.rb.position - here).sqrMagnitude < 100f * 100f)
                                unit.rb.transform.SetPositionAndRotation(unit.rb.position, unit.rb.rotation);
                    }
                });
            }
        }
    }
}
