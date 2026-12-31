using System;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The Helion as the game's weapon station sees it: one weapon that is always loaded. What it really has left is in <see cref="Power"/>, when a pulse leaves is decided by <see cref="Clock"/>, and which head sends it, and whereto, by <see cref="HelionBay"/>.
    /// It takes the place of a stand-in Gun on the mount, before the first aircraft exists (HelionBay.Install). The game's own Laser is a beam that never lets go and draws on the aircraft's supply, so none of it is used here.
    /// The machine that flies counts bank and pulses and says "fires"; all others count the pulses by themselves while that is on; damage is done by the server alone.
    /// </summary>
    [DefaultExecutionOrder(51)]      // after HelionBay of the same step: the heads look where they should before a pulse leaves
    internal sealed class HelionLaser : Weapon
    {
        /// <summary>m before the lens where the ray begins</summary>
        private const float Ahead = 1f;
        /// <summary>degrees between the head's line and the point: up to there a pulse still goes to the point</summary>
        private const float OffLine = 5f;
        /// <summary>s after another target in a burst: up to there a pulse may leave that was committed for the last one. The time between two pulses and a little for the network</summary>
        private const float Committed = .3f;
        /// <summary>pulses at one spot, then the beam goes to another part. Nine break nothing by themselves; so an aircraft has a chance, see HELION.md, chapter 1</summary>
        internal const int AtOnePart = 9;

        internal readonly HelionPower Power = new HelionPower();
        internal readonly HelionClock Clock = new HelionClock();
        internal HelionBay Bay;
        internal WeaponStation Station;
        internal Aircraft Craft;

        private Action step;
        private Func<bool> able;
        private bool flies, known;                          // see Hands
        private int sent, right, left, met;                  // of this burst
        private float askedRearm = -99f, switched = -9f;

        /// <summary>For the test calls: pulses that met a unit since the start, and the fire damage dealt here.</summary>
        internal int Hits { get; private set; }
        /// <summary>Pulses that met our own aircraft: none in a test that has gone well.</summary>
        internal int Own { get; private set; }
        internal float Dealt { get; private set; }
        internal float LastPulse { get; private set; } = -9f;
        /// <summary>What the last pulse met, also ground and houses, and how far away.</summary>
        internal string Struck => struckAt <= 0f ? "nothing" : FormattableString.Invariant($"{(struckWhat != null ? struckWhat.transform.root.name.Replace(' ', '_') : "gone")}@{struckAt:0}");
        private Collider struckWhat;
        private float struckAt;

        // test call "helion pulse": so many pulses of one head, for pictures
        private int shows, showSide;
        private double showNext;

        private void Awake() { step = Step; able = Able; ammo = 1; }

        /// <summary>The Helion of a station, or null. Cheap enough for patches that run for every station of the game.</summary>
        internal static HelionLaser Of(WeaponStation s) => s != null && s.Weapons != null && s.Weapons.Count > 0 ? s.Weapons[0] as HelionLaser : null;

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
            return Power.Locked ? Mathf.Clamp(1f - (float)(Power.Bank / HelionPower.Free), .01f, 1f) : 0f;
        }

        /// <summary>The trigger, once in every step or frame while it is held. On the other machines the game calls this too while the station fires; there the clock looks at that state itself.</summary>
        public override void Fire(Unit owner, Unit target, Vector3 inheritedVelocity, WeaponStation weaponStation, GlobalPosition aimpoint)
        {
            if (Craft == null || !Craft.LocalSim) return;
            Clock.Fire(Time.timeSinceLevelLoadAsDouble, Now, Time.frameCount);
            weaponStation.LastFiredTime = (float)Clock.LastFired;                            // a little back: with "now" the station would not be ready for the rest of the step
        }

        /// <summary>Before WeaponStation.Fire. false = the game shall not even say that the station fires: the others would count a pulse.</summary>
        internal bool May() => Clock.May(able);

        private bool Able() => Power.Can && Bay != null && Bay.Ready && (Bay.Free(0) || Bay.Free(1));

        private static int Now => (int)(Time.fixedTimeAsDouble / Time.fixedDeltaTime + .5);

        // ------------------------------------------------------------------------------------------------ the clock

        private void FixedUpdate() => Guard.Run("helion_laser", step);

        private void Step()
        {
            if (Craft == null || Bay == null || !Bay.Runs) return;
            Hands();
            double now = Time.timeSinceLevelLoadAsDouble; float dt = Time.fixedDeltaTime;
            bool was = Clock.Burst, pulse;
            Clock.Gap = Bay.Lost(0) || Bay.Lost(1) ? HelionClock.One : HelionClock.Both;
            if (flies)
            {
                pulse = Clock.Physics(now, Now, Time.frameCount, able);
                if (was) Station.LastFiredTime = (float)Clock.LastFired;
            }
            else pulse = Clock.Watch(now, Craft.NetworkremoteWeaponStates.Get(Station.Number));
            if (pulse) Pulse((float)now);
            if (Clock.Burst) Power.Fire(dt);
            else if (Power.Rest(dt))      // the bay's next step sees it and tells the station
            {
                Log.Event("helion_free", "id", Craft.persistentID.Id, "bank", Power.Bank, "store", Power.Cell, "local", flies);
                Bay.Sounds?.Free();
            }
            if (was && !Clock.Burst) Ended();
            if (shows > 0 && now >= showNext) { shows--; showNext = now + HelionClock.Both; Send(showSide, true); }
            // free of charge, like every laser of the game; the game asks nobody else as long as this has not been answered
            if (Craft.IsServer && Power.CellShare < .5f && now > askedRearm + 5f) { askedRearm = (float)now; Craft.RequestRearm(); }
        }

        /// <summary>A pilot takes over an aircraft of the computer, or leaves it: the clock begins anew. The host goes on with the count of his own copy; whoever joined him gets a full one.</summary>
        private void Hands()
        {
            if (known && flies == Craft.LocalSim) return;
            if (known) { Clock.Stop(); if (Craft.LocalSim && !Craft.IsServer) Power.Fill(); }
            flies = Craft.LocalSim; known = true;
        }

        private void Pulse(float now)
        {
            if (sent == 0) { right = left = met = 0; Bay.Begin(); }
            bool seen = flies || Bay.Share >= .5f;             // heads that are less than half way out on this machine show nothing and hurt nobody; the pulse counts all the same
            bool empty = Power.Shoot();
            sent++; LastPulse = now;
            int side = Bay.Take(flies);
            if (side == 0) right++; else left++;
            TrackFiringVisibility().Forget();                 // looks at lastFired: in this order, and with every pulse, or it would end in the middle of a long burst
            lastFired = now;
            if (seen) Send(side, false);
            if (!empty) { Station.Updated(); return; }
            Log.Event("helion_locked", "id", Craft.persistentID.Id, "bank", Power.Bank, "store", Power.Cell, "full_in_s", Power.SecondsToFull(), "local", flies);
            Bay.Emptied(); Bay.Sounds?.Locked();
        }

        private void Ended()
        {
            Log.Event("helion_burst", "id", Craft.persistentID.Id, "pulses", sent, "right", right, "left", left, "hits", met, "bank", Power.Bank, "store", Power.Cell, "local", flies);
            sent = 0;
            Bay.Sounds?.End();
        }

        // ------------------------------------------------------------------------------------------------ one pulse

        /// <summary>From HelionBay: another target while a burst runs.</summary>
        internal void Switched() => switched = Time.timeSinceLevelLoad;

        /// <summary>
        /// One pulse from a lens to where the head should look: ray, damage, light, sound. A pulse that was committed leaves whatever happens; if the target has changed since, and the head cannot be on the new one yet, it goes along the head's own line.
        /// Only the machine that flies asks for the angle every time: on the others the heads may still be on their way out while pulses already count. They ask only for the one pulse that may still be on its way when the target changes in a burst; the server
        /// would else hit the new target with it, while the pilot sees it go past.
        /// </summary>
        private void Send(int side, bool harmless)
        {
            Transform lens = Bay.LensOf(side);
            Vector3 from = lens.position, dir = lens.forward;
            if (Bay.Reaches(side) && Bay.Point(out Vector3 to) && (to - from).sqrMagnitude > 1f && (!flies && Time.timeSinceLevelLoad - switched > Committed || Vector3.Angle(dir, to - from) < OffLine)) dir = (to - from).normalized;
            bool struck = Bay.Meets(from + dir * Ahead, dir, HelionPower.End - Ahead, out RaycastHit hit);
            float density = LevelInfo.GetAirDensity((struck ? hit.point : from + dir * HelionPower.Far).ToGlobalPosition().y);
            struckWhat = struck ? hit.collider : null; struckAt = struck ? hit.distance + Ahead : 0f;
            Transform spot = struck ? hit.collider.transform : null; Vector3 at = hit.point;
            Guard.Run("helion_beam", () => Bay.BeamOf(side).Flash(dir, spot, at, density));               // before the damage: that may take away what was hit
            if (struck && !harmless) Burn(hit, density);
            Bay.Sounds?.Pulse(side);
        }

        /// <summary>
        /// Fire damage and nothing else, on the server. Buildings, platforms, nets and the houses of the map have no body and take nothing, as under the game's own lasers; a parked truck does. Our own aircraft takes nothing either: the way was free when the pulse
        /// was committed, and now it costs that pulse.
        /// </summary>
        private void Burn(RaycastHit hit, float density)
        {
            IDamageable what = hit.collider.GetComponent<IDamageable>();
            Unit unit = what?.GetUnit();
            if (ReferenceEquals(unit, Craft)) Own++;
            if (unit == null || ReferenceEquals(unit, Craft)) return;
            met++; Hits++;
            float fire = HelionPower.Burn * HelionPower.Arrives(hit.distance + Ahead, density);
            if (!Craft.IsServer || unit.rb == null || fire <= 0f) return;
            Dealt += fire;
            what.TakeDamage(0f, 0f, 1f, fire, 0f, attachedUnit.persistentID);
        }

        /// <summary>Test call: n pulses of one head, a quarter of a second apart. Also on the ground, and without damage.</summary>
        internal void Show(int side, int n) { showSide = side; shows = n; showNext = 0; }

        /// <summary>The aircraft is gone, or what the mount hangs on.</summary>
        internal void Off() { Clock.Stop(); shows = 0; if (sent > 0) Ended(); }
    }
}
