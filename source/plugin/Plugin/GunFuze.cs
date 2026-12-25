using System;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;
using QS46Vandal.Runtime;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The fuze of the Combined bay's gun. Aircraft, missiles and drones: the game's own proximity timer (mount JSON, "proximityTimer"). Armour, buildings, ships and shots without a target: the game's own hit.
    /// Only one case is missing in the game: at a soft target on the ground its bullets look 1.5 steps (about 20 m) ahead and meet target or ground before the timer is asked. This class adds that case.
    /// A round that will strike the soft target itself is left alone: its hit does more than a burst 2 m before. And half of the rounds at a missile go off too early, of the twin gun, which fires twice as many, three quarters, or they would beat the real anti-aircraft guns there.
    /// Every machine decides from the target's definition alone, so all of them burst the same rounds; only the server deals damage, exactly as in BulletSim.
    /// </summary>
    internal static class GunFuze
    {
        /// <summary>m before the middle of the target, along the way of the round (which comes from above); beyond Miss the round flies on, it could not hurt anything there</summary>
        private const float Lead = 2f, Miss = 6f;
        /// <summary>share of the rounds at a missile that go off before they reach it</summary>
        private const float Duds = .5f, DudsTwin = .75f;

        /// <summary>The WeaponInfo of every mount with GunBaySettings on it. Empty = no such mount in the bundle, and nothing below does anything.</summary>
        private static WeaponInfo[] infos = new WeaponInfo[0];
        private static float[] duds = new float[0];

        private static bool Ours(WeaponInfo info)
        {
            foreach (WeaponInfo i in infos) if (ReferenceEquals(i, info)) return true;
            return false;
        }

        private static float DudsOf(WeaponInfo info) => duds[Array.IndexOf(infos, info)];

        internal static int Bursts { get; private set; }
        /// <summary>rounds that went on into the soft target itself</summary>
        internal static int Direct { get; private set; }

        /// <summary>From Plugin.OnBundleReady: the guns are the mounts with GunBaySettings on them.</summary>
        internal static void OnBundleReady()
        {
            WeaponMount[] guns = ModAssets.Mounts.Where(m => m.prefab != null && m.info != null && m.prefab.GetComponent<GunBaySettings>() != null).ToArray();
            if (guns.Length == 0) { Log.Warn("gun_missing", "mounts", ModAssets.Mounts.Count); return; }
            foreach (WeaponMount mount in guns)
            {
                if (mount.prefab.GetComponent<GunBay>() == null) mount.prefab.AddComponent<GunBay>();
                GunBay.Check(mount);
            }
            duds = guns.Select(m => m.prefab.GetComponent<GunBaySettings>().turret2 != null ? DudsTwin : Duds).ToArray();
            infos = guns.Select(m => m.info).ToArray();
        }

        /// <summary>People, trucks, trailers, light cars, small ground drones, containers. 2 is the light car with missiles, which the game itself calls armoured enough for a hit.</summary>
        private static bool Soft(Unit u) => u != null && u.definition != null && u.definition.armorTier <= 2f && !(u is Aircraft || u is Missile || u is Building || u is Ship || u is Scenery);

        /// <summary>As BulletSim.AddBullet: only below 2 does the game arm the timer.</summary>
        private static bool Air(Unit u) => u != null && u.definition != null && u.definition.armorTier < 2f && (u is Aircraft || u is Missile);

        internal static string Word(Unit target) => Air(target) || Soft(target) ? "AIRBURST" : "HE";

        /// <summary>Runs for every round of every gun in the game, 50 times a second: the first line sends all but ours back, and nothing here makes garbage.</summary>
        [HarmonyPatch(typeof(BulletSim.Bullet), nameof(BulletSim.Bullet.TrajectoryTrace))]
        private static class Above
        {
            private static bool Prefix(BulletSim.Bullet __instance, Transform muzzle, WeaponInfo info, Unit owner, ParticleEffectManager.PrefabEffect[] impactEffects, float deltaTime, bool hasTargetPos, GlobalPosition targetPos)
            {
                if (!hasTargetPos || !(muzzle is null) || !Ours(info)) return true;
                if (__instance.target is Missile && __instance.reliability < DudsOf(info)) __instance.reliability = 0f;                     // the game wastes such a round itself, beyond 500 m
                try { return !Burst(__instance, info, owner, impactEffects, deltaTime, targetPos); }
                catch (Exception e) { Guard.Caught("gun_fuze", e); return true; }
            }

            private static bool Burst(BulletSim.Bullet bullet, WeaponInfo info, Unit owner, ParticleEffectManager.PrefabEffect[] effects, float dt, GlobalPosition target)
            {
                if (bullet.impacted || !Soft(bullet.target)) return false;                                                              // impacted: a splinter that bounced off the ground
                Vector3 v = bullet.velocity, to = target - bullet.position;
                float speed = v.magnitude;
                if (speed < 1f) return false;
                Vector3 dir = v / speed;
                float way = Vector3.Dot(to, dir);
                if (way < 0f || way - Lead > 1.5f * speed * dt || (to - dir * way).sqrMagnitude > Miss * Miss) return false;           // the reach of the game's own look ahead
                Vector3 from = bullet.position.ToLocalPosition(), at = from + dir * Mathf.Max(way - Lead, 0f);
                if (Physics.Linecast(from, from + dir * (way + bullet.target.maxRadius), out RaycastHit hit, ~(int)PhysicsLayers.ExclusionZonesMask) && hit.collider.TryGetComponent(out IDamageable part) && ReferenceEquals(part.GetUnit(), bullet.target))
                {
                    if (hit.distance <= 1.5f * speed * dt) Direct++;                                                                // this very step the game itself lets it hit
                    return false;
                }
                if (Physics.Linecast(from, at, ~(int)PhysicsLayers.ExclusionZonesMask)) return false;                                  // something is in between: a hit like any other
                bullet.position = at.ToGlobalPosition();
                bullet.active = false;
                Bursts++;
                if (NetworkManagerNuclearOption.i.Server.Active && owner != null) DamageEffects.BlastFrag(info.blastDamage, at, owner.persistentID, PersistentID.None);
                effects[4]?.Play(at, Quaternion.LookRotation(v));
                return true;
            }
        }

        /// <summary>"137 AIRBURST" or "137 HE" in the weapon panel, on the tactical screen and in the weapon wheel.</summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.GetAmmoReadout))]
        private static class Readout
        {
            private static void Postfix(WeaponStation __instance, ref string __result)
            {
                if (!Ours(__instance.WeaponInfo)) return;
                // On a client that shoots, the count of the station jumps back and forth with the server's late answers; the gun's own count does not.
                if (__instance.OwnerUnit != null && __instance.OwnerUnit.LocalSim) __result = __instance.GetAmmoLoaded().ToString(System.Globalization.CultureInfo.InvariantCulture);
                __result += "<size=50%> " + Word(__instance.GetStationTarget()) + "</size>";            // larger, "150 AIRBURST" runs over the frame of the weapon card
            }
        }
    }
}
