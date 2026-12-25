using System.Linq;
using System.Reflection;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using UnityEngine;
using QS46Vandal.Runtime;

namespace QS46Vandal
{
    /// <summary>
    /// Rules for aircraft whose AirframeSettings say unmanned. The game still needs its Pilot component (it is the flight computer
    /// there), but nobody feels g and nobody climbs out. Every patch asks for this mod's own aircraft first.
    /// </summary>
    internal static class Unmanned
    {
        private static AirframeSettings Of(Unit unit)
        {
            AircraftDriver driver = Airframe.DriverOf(unit);
            return driver != null && driver.Settings != null && driver.Settings.unmanned ? driver.Settings : null;
        }

        /// <summary>
        /// No g damage below a crash. It is skipped as a whole: scaling the g value instead makes the damage negative, and hard turns would heal.
        /// Above CrashG (16 m/s lost in one physics step) the game's own rule stays: it is the only thing that ends an aircraft flown into the
        /// ground. Without it the wreck counts as alive, nobody gets the kill and the player sits in it.
        /// </summary>
        [HarmonyPatch(typeof(Pilot), nameof(Pilot.TakeGForceDamage))]
        private static class NoGDamage
        {
            private const float CrashG = 100f;
            private static bool Prefix(Pilot __instance, float sqrGForces) => sqrGForces > CrashG * CrashG || Of(__instance.aircraft) == null;
        }

        /// <summary>No grey-out, and the stick keeps its full strength (PilotPlayerState fades it with the returned blood pressure).</summary>
        [HarmonyPatch(typeof(GLOC), nameof(GLOC.SimulateGLOC))]
        private static class NoBlackout
        {
            private static bool Prefix(GLOC __instance, ref float __result)
            {
                Pilot pilot = __instance.GetComponent<Pilot>();
                if (pilot == null || Of(pilot.aircraft) == null) return true;
                __result = 1f;
                return false;
            }
        }

        [HarmonyPatch(typeof(GameplayUI), nameof(GameplayUI.FlashHurt))]
        private static class NoHurtFlash { private static bool Prefix() => !(GameManager.GetLocalAircraft(out Aircraft local) && Of(local) != null); }

        /// <summary>
        /// Every other part tears off when its hit points are gone; the root has no joint, so it would only leak and fly on. On a crewed aircraft
        /// the crew in or before it does not survive that. Here the flight computer goes down with the root: the server deals the damage, the
        /// game's own message carries it to every machine, and Aircraft.ServerDisableUnit reports the kill from the damage recorded so far.
        /// </summary>
        public static void WatchRoot(AircraftDriver driver)
        {
            AirframeSettings settings = Of(driver.Aircraft);
            UnitPart root = driver.GetComponent<UnitPart>();
            if (settings == null || !settings.endWithRoot || root == null) return;
            root.onApplyDamage += hit =>
            {
                if (hit.hitPoints <= 0f) Guard.Run("root_lost", () => RootLost(driver.Aircraft));
            };
        }

        private static void RootLost(Aircraft a)
        {
            if (a == null || !a.IsServer || a.disabled || a.pilots.Length == 0 || a.pilots[0].dead || a.pilots[0].ejected) return;
            Log.Event("root_lost", "unit", a.persistentID.Id, "by", Culprits(a));
            a.pilots[0].TakeDamage(0f, 0f, 0f, 0f, 1000f, PersistentID.None);
        }

        /// <summary>who did the damage so far, for the log: "name#id:points", the most first</summary>
        private static string Culprits(Unit u)
        {
            if (!(AccessTools.Field(typeof(Unit), "damageCredit")?.GetValue(u) is System.Collections.Generic.Dictionary<PersistentID, float> credit)) return "nobody";
            return string.Join(",", credit.OrderByDescending(c => c.Value).Take(4).Select(c => (UnitRegistry.TryGetUnit(c.Key, out Unit by) ? by.name.Replace(' ', '_') : "gone") + "#" + c.Key.Id + ":" + c.Value.ToString("0")));
        }

        /// <summary>Stopped on the ground, or on a deck, of a friendly airbase.</summary>
        private static bool AtHome(Aircraft a) =>
            a.IsLanded() && a.NetworkHQ != null && a.NetworkHQ.AnyNearAirbase(a.transform.position, out _) && a.transform.position.y > Datum.LocalSeaY;

        /// <summary>
        /// "Eject" is also how AI pilots end every normal sortie: at home the aircraft goes back into the inventory, anywhere else it
        /// destroys itself. Runs on the server. The virtual pilot is not killed, which would play the death music and could end the mission.
        /// </summary>
        [HarmonyPatch(typeof(Aircraft), "EjectionSequence")]
        private static class EndOfSortie
        {
            private static bool Prefix(Aircraft __instance, ref UniTask __result)
            {
                if (Of(__instance) == null) return true;
                __result = End(__instance);
                return false;
            }

            private static async UniTask End(Aircraft a)
            {
                await UniTask.Yield();                          // the caller is often a state of the pilot that is switched off here
                if (a == null || a.disabled) return;
                foreach (Pilot pilot in a.pilots)
                    if (!(pilot.currentState is PilotPlayerState)) pilot.SwitchState(null);
                bool home = AtHome(a);
                Log.Event("sortie_end", "unit", a.persistentID.Id, "recovered", home);
                a.RpcJettisonCanopy();                          // reaches every player's machine: EveryMachine below
                if (home)
                {
                    a.NetworkunitState = Unit.UnitState.Abandoned;
                    a.ReturnToInventory();
                }
                else a.DisableUnit();
            }
        }

        /// <summary>
        /// The game's "canopy off" message, used as the signal that the sortie is over: an unmanned aircraft has no canopy. The game's
        /// own handler ends the mission for a player who may not respawn. Shockwave does damage on the server only.
        /// </summary>
        [HarmonyPatch]
        private static class EveryMachine
        {
            private static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(Aircraft)).Single(m => m.Name.StartsWith("UserCode_RpcJettisonCanopy"));

            private static void Postfix(Aircraft __instance)
            {
                AirframeSettings settings = Of(__instance);
                if (settings == null) return;
                Guard.Run("sortie_end", () =>
                {
                    if (!AtHome(__instance)) Explode(__instance, settings);
                    if (!GameManager.IsLocalAircraft(__instance)) return;
                    SceneSingleton<CameraStateManager>.i.SetFollowingUnit(null);
                    SceneSingleton<CombatHUD>.i.RemoveAircraft();
                    if (__instance.Player == null) return;
                    __instance.Player.ShowMap(2f);
                    __instance.Player.RemoveAircraft(__instance);
                });
            }
        }

        private static GameObject effect;

        private static void Explode(Aircraft a, AirframeSettings settings)
        {
            if (effect == null || effect.name != settings.selfDestructEffect)
                effect = Resources.FindObjectsOfTypeAll<GameObject>().FirstOrDefault(g => g.name == settings.selfDestructEffect && g.transform.parent == null && !g.scene.IsValid());
            if (effect == null) { Log.Error("self_destruct_effect_missing", "name", settings.selfDestructEffect); return; }
            GameObject blast = Object.Instantiate(effect, Datum.origin);
            blast.transform.SetPositionAndRotation(a.transform.position, a.rb != null && a.rb.linearVelocity.sqrMagnitude > 1f ? Quaternion.LookRotation(a.rb.linearVelocity) : a.transform.rotation);
            Shockwave wave = blast.GetComponentInChildren<Shockwave>();
            if (wave != null) wave.SetOwner(a.persistentID, settings.selfDestructYield);
        }
    }
}
