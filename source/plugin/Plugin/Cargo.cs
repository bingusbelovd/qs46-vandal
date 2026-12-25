using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using NuclearOption.Networking;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Crates in the side bays and loads on the hook. The game's cargo code is made for a ramp at the tail: it waits for one door and pushes the load up to 5 m along the hold,
    /// here into the nacelle. For this mod's aircraft both leaves open first, and a crate leaves with a short slide to the side. Who decides stays as in the game: the machine that
    /// flies asks, the server lets go and creates the unit, the others only show the slide.
    /// </summary>
    internal static class Cargo
    {
        /// <summary>m/s; the server adds Slack, its picture of a client's aircraft is a little old</summary>
        private const float Limit = 60f, Again = 57f, Slack = 8f;
        /// <summary>m above ground: higher up the crate gets the game's parachute, as in every transport</summary>
        private const float DropHeight = 5f;
        /// <summary>m between hold and crate when it lets go: past the open sill (x 1.385 m)</summary>
        private const float Clear = .77f;
        /// <summary>m/s of the slide. In flight faster: the air takes a light crate back at once, towards the main gear</summary>
        private const float DropSpeed = 4f, SetSpeed = 2f;
        /// <summary>m from the place of release to which a crate set down is pushed: out of the way of the wheels, short of the nacelles</summary>
        private const float Beside = 2.2f;

        private static readonly ConditionalWeakTable<WeaponStation, object> locked = new ConditionalWeakTable<WeaponStation, object>();

        private static bool Ours(Unit unit) => Airframe.DriverOf(unit) != null;

        /// <summary>Why no crate may leave now; null = it may.</summary>
        private static string Refuse(Conversion c, float limit)
        {
            if (c.Wings.Wanted) return "SPREAD WINGS FIRST";
            if (c.Seq.Stage != Stage.Rotor || c.Seq.WantJet) return "CARGO NEEDS ROTORS";
            return c.Craft.speed > limit ? "TOO FAST FOR CARGO, " + Hud.Speed(Limit) : null;
        }

        /// <summary>The hook with something on it, or null.</summary>
        private static SlingloadHook Hook(Aircraft a) =>
            a.weaponStations.Where(s => s.WeaponInfo != null && s.WeaponInfo.sling).SelectMany(s => s.Weapons).OfType<SlingloadHook>().FirstOrDefault();

        /// <summary>Something hangs below: no jet, its speed would tear at rope and load.</summary>
        public static bool Slung(Aircraft a)
        {
            SlingloadHook hook = Hook(a);
            return hook != null && (hook.deployState == SlingloadHook.DeployState.Connected || hook.deployState == SlingloadHook.DeployState.RescuePilot);
        }

        /// <summary>The game's own weapon safety: display and trigger follow it.</summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.SafetyIsOn))]
        private static class Safety
        {
            private static void Postfix(WeaponStation __instance, Aircraft aircraft, ref bool __result)
            {
                if (__instance.WeaponInfo == null || !__instance.WeaponInfo.cargo || aircraft == null) return;
                Conversion c = Conversion.Of(aircraft);
                if (c == null) return;
                bool was = locked.TryGetValue(__instance, out _), now = Refuse(c, was ? Again : Limit) != null;
                if (now != was) { if (now) locked.Add(__instance, null); else locked.Remove(__instance); }
                if (now) __result = true;
            }
        }

        /// <summary>The trigger with the safety on: say why.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
        private static class Trigger
        {
            private static void Prefix(WeaponManager __instance, Aircraft ___aircraft)
            {
                WeaponStation s = __instance.currentWeaponStation;
                if (s == null || s.WeaponInfo == null || !s.WeaponInfo.cargo || s.Ammo <= 0 || ___aircraft == null) return;
                Conversion c = Conversion.Of(___aircraft);
                if (c != null && Refuse(c, locked.TryGetValue(s, out _) ? Again : Limit) is string no) Hud.Say(c, no);
            }
        }

        /// <summary>Host and server: a client's wish counts only within the same limits.</summary>
        [HarmonyPatch(typeof(UnitCargo), nameof(UnitCargo.ServerCargoDrop))]
        private static class Server
        {
            private static bool Prefix(UnitCargo __instance)
            {
                Aircraft a = __instance.GetAircraft();
                Conversion c = a != null ? Conversion.Of(a) : null;
                string no = c != null ? Refuse(c, Limit + Slack) : null;
                if (no != null) Log.Info("cargo_refused", "unit", a.persistentID.Id, "why", no, "v", a.speed);
                return no == null;
            }
        }

        /// <summary>The game asks the first door only; the crate slides over the sill.</summary>
        [HarmonyPatch(typeof(UnitCargo), "DoorsOpenOrDestroyed")]
        private static class Doors
        {
            private static void Postfix(UnitCargo __instance, Hardpoint ___hardpoint, ref bool __result)
            {
                if (!__result || !Ours(__instance.GetAircraft())) return;
                bool open = true;
                Guard.Run("cargo_doors", () => { foreach (BayDoor d in Game.HardpointDoors(___hardpoint)) open &= d == null || d.IsOpen(); });
                __result = open;
            }
        }

        /// <summary>
        /// The game sorts holds by how far forward they are and then sends only their number to the other machines. Our two are side by side: rounding decided which was first, and
        /// the pilot could open the right bay while the crate left through the other one. By name the order is the same everywhere.
        /// </summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.SortWeapons))]
        private static class Order
        {
            private static void Postfix(WeaponStation __instance, Aircraft aircraft)
            {
                if (!__instance.Cargo || __instance.Weapons.Count < 2 || !Ours(aircraft)) return;
                Guard.Run("cargo_order", () => __instance.Weapons.Sort((x, y) => string.CompareOrdinal(Place(x), Place(y))));
            }

            private static string Place(Weapon w) => w.transform.parent != null ? w.transform.parent.name : "";
        }

        [HarmonyPatch(typeof(CarriedUnit), nameof(CarriedUnit.Deploy))]
        private static class Leave
        {
            private static bool Prefix(CarriedUnit __instance, UnitPart ___part, ref UniTask __result)
            {
                if (___part == null || !(__instance.GetUnit() is Aircraft a) || !Ours(a)) return true;
                __result = Slide(__instance, ___part, a);
                return false;
            }
        }

        /// <summary>As CarriedUnit.Deploy of the game, on every machine: slide, then the server puts the real unit in the place of the picture.</summary>
        private static async UniTask Slide(CarriedUnit crate, UnitPart part, Aircraft craft)
        {
            CancellationToken gone = crate.destroyCancellationToken;
            Transform t = crate.transform;
            UnitDefinition what = crate.GetDefinition();
            UnitCargo hold = t.parent.GetComponent<UnitCargo>();
            bool drop = craft.radarAlt > DropHeight;
            float end = -(.5f * hold.CargoLimits.dimensions.z + .5f * what.length + Clear), v = 0f;
            while (t.localPosition.z > end)
            {
                v = Mathf.Min(v + 9.81f * Time.deltaTime, drop ? DropSpeed : SetSpeed);
                t.localPosition += v * Time.deltaTime * Vector3.back;
                await UniTask.Yield();
                if (gone.IsCancellationRequested) return;
            }
            await UniTask.WaitForFixedUpdate();
            if (gone.IsCancellationRequested) return;
            if (craft.IsServer)
            {
                Vector3 velocity = part.rb.GetPointVelocity(t.position) - v * t.forward;
                crate.gameObject.SetActive(false);                      // takes its mass off the aircraft
                Unit unit = NetworkSceneSingleton<Spawner>.i.SpawnUnit(what, t.position, t.rotation, velocity, craft, craft.GetPlayer());
                if (unit.rb != null) unit.rb.linearVelocity = velocity;
                if (unit is Container box) { if (drop) box.RpcAirdrop(craft); else box.DeployFromRamp(craft); }
                else if (unit is GroundVehicle car) { if (drop) car.RpcAirdrop(craft); else car.DeployFromRamp(craft); }
                unit.gameObject.AddComponent<ImpactDetector>().Initialize(what.impactTolerance, removeWhenSlow: true);
                Log.Event("cargo_out", "unit", craft.persistentID.Id, "crate", unit.persistentID.Id, "what", what.jsonKey, "chute", drop, "h", craft.radarAlt, "v", craft.speed, "left", hold.GetAmmoLoaded());
                if (drop) Soften(unit).Forget();
                await Away(unit, part, craft, t, drop, gone);
                if (gone.IsCancellationRequested) return;
            }
            UnityEngine.Object.Destroy(crate.gameObject);
        }

        /// <summary>
        /// The game's parachute opens after a second and needs about 28 m to slow a load, and a crate breaks at 9 m/s. So the last metres are braked, just as much as it takes to touch
        /// the ground at Touch m/s: from hover height the crate now arrives whole, and from higher up the parachute alone does it. Server only, it moves the crate for everyone.
        /// </summary>
        private static async UniTask Soften(Unit unit)
        {
            const float Touch = 5f, Start = 4f, Most = 60f;
            CancellationToken gone = unit.destroyCancellationToken;
            for (float left = 90f; left > 0f && !gone.IsCancellationRequested && unit.rb != null && !unit.rb.isKinematic; left -= Time.fixedDeltaTime)
            {
                unit.CheckRadarAlt();
                Vector3 v = unit.rb.linearVelocity;
                if (unit.radarAlt < .5f && v.y > -1f) return;
                float need = (v.y * v.y - Touch * Touch) / (2f * Mathf.Max(unit.radarAlt - .4f, .1f));
                if (v.y < -Touch && need > Start)
                    unit.rb.AddForce(Mathf.Min(9.81f + need, Most) * Vector3.up - Vector3.ClampMagnitude(new Vector3(v.x, 0f, v.z), 15f), ForceMode.Acceleration);
                await UniTask.WaitForFixedUpdate();
            }
        }

        /// <summary>Until it is well beside the aircraft the two do not touch; a crate that was set down is pushed there. The picture, now hidden, still moves with the aircraft: it marks the place of release.</summary>
        private static async UniTask Away(Unit unit, UnitPart part, Aircraft craft, Transform mark, bool drop, CancellationToken gone)
        {
            List<Collider> hull = Airframe.DriverOf(craft).All<Collider>().Where(c => c != null && !c.isTrigger).ToList(), box = unit.GetComponentsInChildren<Collider>(true).Where(c => !c.isTrigger).ToList();
            void Pass(bool on) { foreach (Collider a in hull) foreach (Collider b in box) if (a != null && b != null) Physics.IgnoreCollision(a, b, on); }
            Pass(true);
            for (float left = 4f; left > 0f && unit != null && unit.rb != null && !unit.rb.isKinematic; left -= Time.fixedDeltaTime)
            {
                Vector3 way = unit.transform.position - mark.position, side = Vector3.ProjectOnPlane(-mark.forward, Vector3.up).normalized;
                if (drop ? way.sqrMagnitude > 64f : Vector3.Dot(way, side) > Beside) break;
                if (!drop) unit.rb.AddForce(Mathf.Clamp(5f * (SetSpeed - Vector3.Dot(unit.rb.linearVelocity - part.rb.linearVelocity, side)), 0f, 12f) * side, ForceMode.Acceleration);
                await UniTask.WaitForFixedUpdate();
                if (gone.IsCancellationRequested) return;
            }
            Pass(false);
        }

        // ---- for the test harness: { "do": "mod_call", "type": "QS46Vandal.Cargo", "name": ... } ------------------------------

        /// <summary>What the game compares with the rope let out so far: hook to load plus winch to load.</summary>
        private static string Reach(Aircraft a, SlingloadHook hook)
        {
            Unit u = a.weaponManager.GetTargetList().FirstOrDefault();
            if (u == null || hook == null) return "none";
            Vector3 top = u.transform.position + 0.5f * u.definition.height * u.transform.up, from = hook.transform.position;
            Vector3 low = from + Vector3.down * Mathf.Min(hook.GetLineLength(), a.radarAlt);
            return FormattableString.Invariant($"{u.definition.jsonKey},needs={Vector3.Distance(low, top) + Vector3.Distance(from, top):0.0},beside={new Vector2(top.x - from.x, top.z - from.z).magnitude:0.0},below={from.y - top.y:0.0}");
        }

        /// <summary>
        /// "state": holds, safety, hook. "spend": empties the launchers of the nearest friendly vehicle within {"range":300} m and lets it ask for ammunition, server only; "supply": its rounds, the crates around, and whether one that this mod's aircraft dropped gave some.
        /// </summary>
        private static string TestCall(string name, string argsJson)
        {
            if (!GameManager.GetLocalAircraft(out Aircraft a) || !Ours(a)) return "no aircraft";
            switch (name)
            {
                case "state":
                {
                    Conversion c = Conversion.Of(a);
                    SlingloadHook hook = Hook(a);
                    string holds = string.Join(",", a.weaponStations.SelectMany(s => s.Weapons).OfType<UnitCargo>().Select(h => $"{h.GetAmmoLoaded()}x{(h.shownDefinition != null ? h.shownDefinition.jsonKey : "-")}"));
                    return FormattableString.Invariant($"ok holds=[{holds}] order={string.Join(",", a.weaponStations.SelectMany(w => w.Weapons).OfType<UnitCargo>().Select(h => h.transform.parent != null ? h.transform.parent.name : "?"))} may={(c != null ? Refuse(c, Limit) : "no conversion") ?? "yes"} hook={(hook != null ? hook.deployState.ToString() : "none")} slung={Slung(a)} load_kN={(hook != null ? hook.loadForce / 1000f : 0f):0.0} v={a.speed:0.0} h={a.radarAlt:0.0} mass={a.GetMass():0} rope={(hook != null ? hook.GetLineLength() : 0f):0.0}/{(hook != null ? hook.GetLineMaxLength() : 0f):0} target={Reach(a, hook)}");
                }
                case "spend":
                case "supply":
                {
                    float range = argsJson.Length > 0 ? (float?)JObject.Parse(argsJson)["range"] ?? 300f : 300f;
                    float Far(Unit u) => Vector3.Distance(u.transform.position, a.transform.position);
                    GroundVehicle car = UnitRegistry.allUnits.OfType<GroundVehicle>().Where(u => !u.disabled && u.NetworkHQ == a.NetworkHQ && u.weaponStations.Count > 0 && Far(u) < range).OrderBy(Far).FirstOrDefault();
                    if (car == null) return "no vehicle";
                    if (name == "spend")
                    {
                        if (!car.IsServer) return "not the server";
                        foreach (WeaponStation s in car.weaponStations) { foreach (Weapon w in s.Weapons) w.SetAmmoLevel(0f); s.AccountAmmo(); }
                        car.RequestRearm();
                    }
                    string boxes = string.Join(",", UnitRegistry.allUnits.OfType<Container>().Where(u => !u.disabled && Far(u) < range).Select(u => FormattableString.Invariant($"{u.definition.jsonKey}:{(u.TryGetComponent(out Rearmer r) ? r.Capacity : 0f):0}kg@{Vector3.Distance(u.transform.position, car.transform.position):0}m")));
                    bool used = UnitRegistry.allUnits.OfType<Container>().Any(u => Far(u) < range && Conversion.Of(u.TryGetComponent(out Rearmer r) && r.Capacity < r.GetMaxCapacity() && UnitRegistry.TryGetUnit(u.ownerID, out Unit from) ? from as Aircraft : null) != null);
                    return $"ok {car.definition.jsonKey} crate_used={used} rounds={car.weaponStations.Sum(s => s.GetAmmoTotal())}/{car.weaponStations.Sum(s => s.FullAmmo)} full={car.weaponStations.All(s => s.GetAmmoTotal() == s.FullAmmo)} crates=[{boxes}]";
                }
            }
            return "unknown call " + name;
        }
    }
}
