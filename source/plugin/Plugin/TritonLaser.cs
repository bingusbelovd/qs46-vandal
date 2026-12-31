using System;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using Mirage;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The Triton as the game's weapon station sees it: one weapon that is always loaded. What it really has left is in <see cref="Power"/>, when a bolt leaves is decided by <see cref="Clock"/>, which head sends it by <see cref="TritonBay"/>, and how it flies and hits by
    /// <see cref="TritonBolts"/>, with the game's own bullets. It takes the place of a stand-in Gun on the mount, before the first aircraft exists (TritonBay.Install).
    /// Not a Gun: that one rounds its rhythm to 3 and 4 steps in turn, fires all muzzles at once and counts magazines.
    /// The machine that flies counts bank and bolts, finds the hits and says "fires"; all others count the bolts by themselves while that is on, and draw them. Damage is done by the server, as with every gun of the game.
    /// </summary>
    [DefaultExecutionOrder(51)]      // after TritonBay of the same step: the heads look where they should before a bolt leaves
    public sealed class TritonLaser : Weapon
    {
        internal readonly TritonPower Power = new TritonPower();
        internal readonly TritonClock Clock = new TritonClock();
        internal readonly TritonRecord Record = new TritonRecord();      // server
        internal TritonBay Bay;
        internal WeaponStation Station;
        internal Aircraft Craft;

        private Action step, still;
        private Func<bool> able;
        private bool flies, known;                          // see Hands
        private int number;                                 // of all bolts, for the sound
        private int sent, right, left, lastStep, gapLeast, gapMost;                  // of this burst
        private float askedRearm = -99f;
        private int shows, showSide;                         // test call "triton bolt"

        internal float LastBolt { get; private set; } = -9f;
        /// <summary>For the test calls: all bolts of this aircraft since the start.</summary>
        internal int Sent => number;

        private void Awake() { step = Step; still = Still; able = Able; ammo = 1; }

        /// <summary>The Triton of a station, or null. Cheap enough for patches that run for every station of the game.</summary>
        internal static TritonLaser Of(WeaponStation s) => s != null && s.Weapons != null && s.Weapons.Count > 0 ? s.Weapons[0] as TritonLaser : null;

        // ------------------------------------------------------------------------------------------------ what the game asks a weapon

        // The station adds up the field and not a method; with 0 no trigger works any more. So it is 1, whatever anybody does.
        public override void Rearm(int ammoToRearm, WeaponStation weaponStation) => ammo = 1;
        public override void SetAmmoLevel(float ratio) => ammo = 1;
        public override int GetAmmoLoaded() => 1;
        public override int GetAmmoTotal() => 1;
        public override int GetFullAmmo() => 1;
        public override float GetMass() => 0f;
        public override void SetTarget(Unit unit) => currentTarget = unit;

        /// <summary>For the reload circle and bar: the way the heads still have to go, or what the locked bank still wants.</summary>
        public override float GetReloadProgress()
        {
            if (Bay == null || !Bay.Ready) return Mathf.Clamp(1f - (Bay != null ? Bay.Share : 0f), .01f, 1f);
            return Power.Locked ? Mathf.Clamp(1f - (float)(Power.Bank / TritonPower.Free), .01f, 1f) : 0f;
        }

        /// <summary>The trigger, once in every step or frame while it is held. On the other machines the game calls this too while the station fires; there the clock looks at that state itself.</summary>
        public override void Fire(Unit owner, Unit target, Vector3 inheritedVelocity, WeaponStation weaponStation, GlobalPosition aimpoint)
        {
            if (Craft == null || !Craft.LocalSim) return;
            Clock.Fire(Time.timeSinceLevelLoadAsDouble, Now, Time.frameCount);
            weaponStation.LastFiredTime = (float)Clock.LastFired;                            // a little back: with "now" the station would not be ready for the rest of the step
        }

        /// <summary>Before WeaponStation.Fire. false = the game shall not even say that the station fires: the others would count a bolt.</summary>
        internal bool May() => Clock.May(able);

        /// <summary>Selected as well: the game's turret goes on firing at its target by itself when the pilot takes another weapon, and the heads are still out then.</summary>
        private bool Able() => Power.Can && Bay != null && Bay.Ready && Bay.Chosen && Bay.Meant && (Bay.Free(0) || Bay.Free(1));

        internal static int Now => (int)(Time.fixedTimeAsDouble / Time.fixedDeltaTime + .5);

        // ------------------------------------------------------------------------------------------------ the clock

        private void FixedUpdate() => Guard.Run("triton_laser", step);

        private void Step()
        {
            if (Craft == null || Bay == null || !Bay.Runs) return;
            Hands();
            double now = Time.timeSinceLevelLoadAsDouble; float dt = Time.fixedDeltaTime;
            bool was = Clock.Burst, bolt;
            Clock.Gap = Bay.Lost(0) || Bay.Lost(1) ? TritonClock.One : TritonClock.Both;
            if (flies)
            {
                bolt = Clock.Physics(now, Now, Time.frameCount, able);
                if (was) Station.LastFiredTime = (float)Clock.LastFired;
            }
            else
            {
                bolt = Clock.Watch(now, Craft.NetworkremoteWeaponStates.Get(Station.Number));
                if (bolt && Craft.IsServer && !Clock.WasRaised) Enter(now);              // before the bank pays; the first bolt of a signal stands in the record already
            }
            if (bolt) Leave((float)now);
            if (Clock.Burst) Power.Fire(dt);
            else if (Power.Rest(dt)) Log.Event("triton_free", "id", Craft.persistentID.Id, "bank", Power.Bank, "store", Power.Cell, "local", flies);      // the bay's next step sees it and tells the station
            if (was && !Clock.Burst) Ended();
            if (shows > 0 && Now % 4 == 0) { shows--; Send(showSide); }
            // free of charge, like every laser of the game; the game asks nobody else as long as this has not been answered
            if (Craft.IsServer && Power.CellShare < .5f && now > askedRearm + 5f) { askedRearm = (float)now; Craft.RequestRearm(); }
        }

        /// <summary>
        /// The aircraft is flown by another machine from now on: clock and record begin anew. In 0.35.4 that happens only on the machine of a joined pilot who loses his aircraft (Aircraft.OnAuthorityChanged); the game never hands a flying one to a player. Should it do so one day, he gets a full bank,
        /// on his machine and in the server's copy, for the record looks at that; an aircraft that comes back to the server goes on with what his copy has.
        /// </summary>
        private void Hands()
        {
            if (known && flies == Craft.LocalSim) return;
            if (known) { Clock.Stop(); Record.Clear(); if (Craft.IsServer ? !Craft.LocalSim : Craft.LocalSim) Power.Fill(); }
            flies = Craft.LocalSim; known = true;
        }

        // ------------------------------------------------------------------------------------------------ the signal, and the hits of a joined pilot

        /// <summary>Private members of the game, apart, so that a renamed one throws inside a patch that catches it, with its name.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<NetworkBehaviour, double> NextSync = AccessTools.FieldRefAccess<NetworkBehaviour, double>(Game.Need(typeof(NetworkBehaviour), "_nextSyncTime"));
        }

        /// <summary>
        /// "This station fires" has changed: on the server when the pilot's machine says so, on all others when the server does. The clock has to know of every one, for a single bolt keeps the signal up for three steps only and up and down may come in one frame.
        /// The server passes it on in this frame, not up to .1 s later, or a tap looks like two bolts to third machines; and it enters the first bolt before the claim that comes right behind on the same channel.
        /// </summary>
        private void Told(bool fires)
        {
            double now = Time.timeSinceLevelLoadAsDouble;
            if (!Craft.LocalSim)
            {
                if (Craft.IsServer) Lag(true);                                                // the signal was up in the frame before, or is now
                if (fires) { Clock.Raise(); if (Craft.IsServer) Enter(now); }
                else if (Craft.IsServer) { while (Enter(now)) { } Record.Even(); }            // what is left in store, for bolts that were not counted here: three at most, and those of a standstill
            }
            if (Craft.IsServer && Pass(now)) Stock.NextSync(Craft) = 0.0;
        }

        private double passes = 4.0, passedAt;

        /// <summary>Two pulls at once and then ten a second are passed on at once, more than a finger can do. Beyond that the others get the signal every .1 s, as the game does it: a changed game that flips it all the time shall not make the server send in every frame.</summary>
        private bool Pass(double now)
        {
            passes = Math.Min(4.0, passes + (now - passedAt) * 20.0); passedAt = now;
            if (passes < 1.0) return false;
            passes -= 1.0;
            return true;
        }

        private int lagFrame = -1;

        /// <summary>Server, once in a frame: Unity lets no frame count for more than .1 s, so after a standstill the game's time lacks the rest. A joined pilot's machine has fired on all the while.</summary>
        private void Lag(bool fires)
        {
            if (lagFrame == Time.frameCount) return;
            lagFrame = Time.frameCount;
            float lost = Time.unscaledDeltaTime - Time.maximumDeltaTime;
            if (lost > 0f) Record.Missed(lost, Clock.Gap, fires);
        }

        private void Update() { if (!ReferenceEquals(Craft, null)) Guard.Run("triton_still", still); }

        private void Still()
        {
            if (Craft == null || !Craft.IsServer || Craft.LocalSim || Bay == null || !Bay.Runs) return;
            bool fires = Craft.NetworkremoteWeaponStates.Get(Station.Number);
            Lag(fires);
            if (!fires) return;
            double now = Time.timeSinceLevelLoadAsDouble;
            while (Enter(now, true)) { }
        }

        private bool Enter(double now, bool missed = false) => Record.Enter(now, Clock.Gap, Power.Bank, Bay.Mouth - Datum.origin.position, Craft.transform.forward, missed);

        /// <summary>Claims that were not paid for at once, but later.</summary>
        internal int Waited { get; private set; }

        /// <summary>Server: a joined pilot's machine says that his bolt has hit. Nearly always paid for in the first step; one that comes before its bolt was counted here is asked again for a second. The rest is the game's own (Unit.HitOnPhysicsFrame).</summary>
        private async UniTask Claim(Unit from, Unit hitUnit, Vector3 relativePos, Vector3 way)
        {
            try
            {
                for (int i = 0; i < 60; i++)
                {
                    await UniTask.WaitForFixedUpdate();
                    if (hitUnit == null) return;
                    Vector3 at = hitUnit.transform.TransformPoint(relativePos);
                    if (!Record.Pays(Time.timeSinceLevelLoadAsDouble, at - Datum.origin.position, way, hitUnit.speed)) continue;
                    if (i > 0) Waited++;
                    DamageEffects.ArmorPenetrate(at, Vector3.ClampMagnitude(way, 1.1f * info.muzzleVelocity), info.muzzleVelocity, info.pierceDamage, info.blastDamage, from.persistentID);
                    return;
                }
                Record.Refused();
            }
            catch (Exception e) { Guard.Caught("triton_claim", e); }
        }

        [HarmonyPatch(typeof(Unit), "OnFiringStateUpdated")]
        private static class Signal
        {
            private static void Prefix(Unit __instance, WeaponMask oldMask, WeaponMask newMask)
            {
                if (TritonBay.Live.Count == 0) return;
                try
                {
                    TritonBay b = TritonBay.Of(__instance);
                    if (b is null || !b.Runs || b.Station == null || newMask.Get(b.Station.Number) == oldMask.Get(b.Station.Number)) return;
                    b.Laser.Told(newMask.Get(b.Station.Number));
                }
                catch (Exception e) { Guard.Caught("triton_signal", e); }
            }
        }

        /// <summary>Every other weapon goes on to the game untouched. A Triton does not, not even when its record says no: the game's own check lets everything within 3 km through.</summary>
        [HarmonyPatch(typeof(Unit), "HitOnPhysicsFrame")]
        private static class Claimed
        {
            private static bool Prefix(Unit __instance, Unit hitUnit, Vector3 relativePos, Vector3 hitVelocity, byte weaponStationIndex, ref UniTask __result)
            {
                TritonLaser laser = weaponStationIndex < __instance.weaponStations.Count ? Of(__instance.weaponStations[weaponStationIndex]) : null;
                if (laser is null) return true;
                __result = laser.Claim(__instance, hitUnit, relativePos, hitVelocity);
                return false;
            }
        }

        // ------------------------------------------------------------------------------------------------ a bolt

        private void Leave(float now)
        {
            int at = Now;
            if (sent == 0) { right = left = 0; gapLeast = 99; gapMost = 0; Bay.Begin(); }
            else { gapLeast = Math.Min(gapLeast, at - lastStep); gapMost = Math.Max(gapMost, at - lastStep); }
            lastStep = at;
            bool empty = Power.Shoot();
            sent++; LastBolt = now;
            int side = Bay.Take(flies);
            if (side == 0) right++; else left++;
            TrackFiringVisibility().Forget();                 // looks at lastFired: in this order, and with every bolt, or it would end in the middle of a long burst
            lastFired = now;
            // heads that are less than half way out on this machine show nothing; the bolt counts all the same. What our copy of the bank says is no reason not to draw it: the pilot's machine has asked its own
            if (flies || Bay.Share >= .5f) Send(side);
            if (!empty) { Station.Updated(); return; }
            Log.Event("triton_locked", "id", Craft.persistentID.Id, "bank", Power.Bank, "store", Power.Cell, "full_in_s", Power.SecondsToFull(), "local", flies);
            Bay.Emptied();
        }

        private void Send(int side)
        {
            if (Bay.Shoot(side)) Bay.Sounds?.Bolt(number, side == 0, 0); else Bay.Sounds?.Held(number, side == 0);
            number++;
        }

        private void Ended()
        {
            Log.Event("triton_burst", "id", Craft.persistentID.Id, "bolts", sent, "right", right, "left", left, "gap_least", sent > 1 ? gapLeast : 0, "gap_most", gapMost, "bank", Power.Bank, "store", Power.Cell, "local", flies, "on", Bay.Shots());
            sent = 0;
            Bay.Sounds?.Ended();
        }

        /// <summary>Test call: n bolts of one head, also on the ground and with an empty bank. They are real ones and hurt.</summary>
        internal void Show(int side, int n) { showSide = side; shows = n; }

        /// <summary>The aircraft is gone, or what the mount hangs on. The record stays: bolts that are on their way may still hit.</summary>
        internal void Off() { Clock.Stop(); shows = 0; if (sent > 0) Ended(); }
    }
}
