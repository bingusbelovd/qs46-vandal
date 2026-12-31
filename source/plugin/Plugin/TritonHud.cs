using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using NuclearOption.UIStyleSystem;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace QS46Vandal
{
    /// <summary>
    /// What the pilot reads, as with <see cref="HelionHud"/>. The game shows the aircraft's own supply for every energy weapon, which the Triton never touches; for our station, and only for it, the bank stands there: percent, and while it refills the seconds until it
    /// is full. No number of rounds: 150 of them are gone in ten seconds.
    /// The refill changes numbers and lights nothing up: WeaponStation.Updated and InvokeOnStationFired flash, so they are left alone for it.
    /// </summary>
    internal sealed class TritonHud
    {
        private const float Every = .1f;                     // s between two looks at the bank
        private const float CellLow = .30f, CellSpent = .05f, Again = .05f;      // said once below, and again only after it was so much above

        private static class Stock
        {
            public static readonly AccessTools.FieldRef<CombatHUD, WeaponStatus> Card = AccessTools.FieldRefAccess<CombatHUD, WeaponStatus>(Game.Need(typeof(CombatHUD), "weaponStatus"));
        }

        private static WeaponCMStatus panel;                 // the one in the cockpit of this machine's pilot
        private readonly TritonBay bay;
        private float looked = -9f;
        private int seconds = -1, fontSize = -1;
        private bool firing, locked;
        private bool saidLow, saidSpent;
        private string flat = "100";

        internal TritonHud(TritonBay bay) { this.bay = bay; Words(); }

        /// <summary>0 to 100; 100 only when the bank is full</summary>
        internal int Percent { get; private set; } = 100;
        /// <summary>"72%", kept, because the stores panel asks in every frame</summary>
        internal string PercentWord { get; private set; }
        /// <summary>For the weapon card, the small panel and the wheel.</summary>
        internal string Card { get; private set; }
        /// <summary>For the 3D HUD.</summary>
        internal string Three { get; private set; }
        /// <summary>Goes up with every change of a word or colour.</summary>
        internal int Version { get; private set; }

        /// <summary>For the flat HUD. Its text knows no percent in a size, only points.</summary>
        internal string Flat(int size)
        {
            if (size == fontSize) return flat;
            fontSize = size;
            return flat = seconds > 0 ? FormattableString.Invariant($"{Percent} <size={Mathf.Max(1, Mathf.RoundToInt(.55f * size))}>{seconds}s</size>") : Percent.ToString(CultureInfo.InvariantCulture);
        }

        private static int Whole(float s) => Mathf.Max(1, Mathf.CeilToInt(s - .05f));

        /// <summary>The last bolt of the bank is out.</summary>
        internal void Emptied() => HelionHud.Say(bay.Craft, "TRITON RECHARGING, " + Whole(bay.Power.SecondsToFull()).ToString(CultureInfo.InvariantCulture) + " S");

        /// <summary>In every step of the physics, for the aircraft of this machine's pilot.</summary>
        internal void Step()
        {
            float now = Time.timeSinceLevelLoad;
            if (now < looked + Every && now >= looked && firing == bay.Laser.Clock.Burst && locked == bay.Power.Locked) return;
            looked = now;
            float cell = bay.Power.CellShare;
            if (cell < CellSpent) { if (!saidSpent) HelionHud.Say(bay.Craft, "TRITON CELL SPENT, REARM OR WAIT"); saidSpent = saidLow = true; }
            else if (cell < CellLow) { if (!saidLow) HelionHud.Say(bay.Craft, "TRITON CELL LOW, RECHARGE SLOWS"); saidLow = true; if (cell > CellSpent + Again) saidSpent = false; }
            else if (cell > CellLow + Again) saidLow = saidSpent = false;

            bool wasFull = Percent == 100;
            if (!Words()) return;
            WeaponStation station = bay.Station;
            if (Percent == 100 && !wasFull) station.Updated();                      // full: this one may light up
            Aircraft craft = bay.Craft;
            if (craft.weaponManager == null || craft.weaponManager.currentWeaponStation != station) return;
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            WeaponStatus card = hud != null ? Stock.Card(hud) : null;
            if (card != null) card.UpdateDisplay();
            if (panel != null && !firing) Panel.Write(panel);
        }

        /// <summary>New words when anything changed. While it fires the seconds would only say what a pause costs, so there are none.</summary>
        private bool Words()
        {
            TritonPower p = bay.Power;
            bool fires = bay.Laser.Clock.Burst, shut = p.Locked;
            int percent = p.Bank >= TritonPower.FullBank ? 100 : Mathf.Clamp((int)(p.BankShare * 100f + .5f), 0, 99), left = percent == 100 || fires ? 0 : Whole(p.SecondsToFull());
            if (Card != null && percent == Percent && left == seconds && fires == firing && shut == locked) return false;
            Percent = percent; seconds = left; firing = fires; locked = shut; fontSize = -1; Version++;
            string number = percent.ToString(CultureInfo.InvariantCulture), rest = left.ToString(CultureInfo.InvariantCulture);
            PercentWord = number + "%";
            Card = left > 0 ? PercentWord + " <size=50%>" + rest + " S</size>" : PercentWord;
            Three = left > 0 ? number + " <size=55%>" + rest + "s</size>" : number;
            return true;
        }

        private static Color Alarm => ThemeManager.Active.ColorTheme.Alert;

        /// <summary>The Triton a station belongs to, once it runs on an aircraft. Patches ask here first; without a Triton anywhere that is one comparison.</summary>
        private static TritonBay At(WeaponStation s)
        {
            if (TritonBay.Live.Count == 0) return null;
            TritonLaser laser = TritonLaser.Of(s);
            return laser is null || laser.Bay is null || laser.Bay.Hud is null ? null : laser.Bay;
        }

        private static TritonBay Chosen(Aircraft a) => TritonBay.Live.Count == 0 || a == null || a.weaponManager == null ? null : At(a.weaponManager.currentWeaponStation);

        // ------------------------------------------------------------------------------------------------ SHOOT, OUT OF RANGE

        /// <summary>The game says these two of the newest locked target. When that one is out of reach and the heads have others, they are meant for the one that the reticle shows.</summary>
        private static class Hint
        {
            private static readonly List<Unit> one = new List<Unit>(1);

            internal static void Of(Aircraft a, ref List<Unit> targets)
            {
                TritonBay b = Chosen(a);
                if (b is null || targets.Count < 2) return;
                Unit u = b.Shown;
                if (u == null || ReferenceEquals(u, targets[0])) return;
                one.Clear(); one.Add(u); targets = one;
            }
        }

        [HarmonyPatch(typeof(HUDTurretState), nameof(HUDTurretState.UpdateWeaponDisplay))]
        private static class FlatHint { private static void Prefix(Aircraft aircraft, ref List<Unit> targetList) => Hint.Of(aircraft, ref targetList); }

        [HarmonyPatch(typeof(PhysicalHUDTurretState), nameof(PhysicalHUDTurretState.UpdateWeaponDisplay))]
        private static class ThreeHint { private static void Prefix(Aircraft aircraft, ref List<Unit> targetList) => Hint.Of(aircraft, ref targetList); }

        // ------------------------------------------------------------------------------------------------ weapon card, small panel, wheel

        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.GetAmmoReadout))]
        private static class Readout
        {
            private static void Postfix(WeaponStation __instance, ref string __result)
            {
                TritonBay b = At(__instance);
                if (b is null) { if (TritonLaser.Of(__instance) is object) __result = "100%"; return; }          // on the ground before its first step, and in the hangar
                __result = b.Hud.Card;
            }
        }

        /// <summary>The small panel with weapon and flares. It redraws only when a station is changed or fires, and firing lights it up; so for the refill it is written to directly.</summary>
        private static class Panel
        {
            private static readonly Action<WeaponCMStatus> ammo = AccessTools.MethodDelegate<Action<WeaponCMStatus>>(AccessTools.Method(typeof(WeaponCMStatus), "RefreshAmmo")),
                colors = AccessTools.MethodDelegate<Action<WeaponCMStatus>>(AccessTools.Method(typeof(WeaponCMStatus), "RefreshColors"));

            internal static void Write(WeaponCMStatus of) { ammo(of); colors(of); }
        }

        [HarmonyPatch(typeof(WeaponCMStatus), nameof(WeaponCMStatus.Initialize))]
        private static class PanelMade
        {
            private static void Postfix(WeaponCMStatus __instance, Aircraft aircraft) { if (aircraft != null) panel = __instance; }
        }

        [HarmonyPatch(typeof(WeaponCMStatus), "RefreshColors")]
        private static class PanelColors
        {
            private static void Postfix(Aircraft ___aircraft, TextMeshProUGUI ___weaponName, TextMeshProUGUI ___weaponAmmo, Image ___weaponImage)
            {
                TritonBay b = Chosen(___aircraft);
                if (b is null || !b.Power.Locked) return;
                ___weaponName.color = ___weaponAmmo.color = ___weaponImage.color = Alarm;
            }
        }

        // ------------------------------------------------------------------------------------------------ flat HUD

        /// <summary>The game writes text and colours anew in every frame, so this does too.</summary>
        [HarmonyPatch(typeof(WeaponIndicator), nameof(WeaponIndicator.Refresh))]
        private static class FlatHud
        {
            private static void Postfix(Aircraft ___aircraft, Text ___weaponAmmo, Text ___weaponName, Image ___weaponImage, bool ___safetyOn)
            {
                TritonBay b = Chosen(___aircraft);
                if (b is null || PlayerSettings.hudWeapons != 1) return;
                if (!___weaponAmmo.supportRichText) ___weaponAmmo.supportRichText = true;
                if (___weaponAmmo.horizontalOverflow != HorizontalWrapMode.Overflow) ___weaponAmmo.horizontalOverflow = HorizontalWrapMode.Overflow;
                ___weaponAmmo.text = b.Hud.Flat(___weaponAmmo.fontSize);
                if (___safetyOn) return;
                Color c = b.Power.Locked ? Color.red : Color.green;                   // the two this class uses
                ___weaponAmmo.color = ___weaponName.color = ___weaponImage.color = c;
            }
        }

        // ------------------------------------------------------------------------------------------------ 3D HUD

        [HarmonyPatch(typeof(PhysicalWeaponIndicator), "RefreshAmmoOrCharge")]
        private static class ThreeAmmo
        {
            private static void Postfix(WeaponStation station, TextMeshPro ___weaponAmmoText) { TritonBay b = At(station); if (b != null) ___weaponAmmoText.text = b.Hud.Three; }
        }

        [HarmonyPatch(typeof(PhysicalWeaponIndicator), "RefreshColors")]
        private static class ThreeColors
        {
            private static void Postfix(WeaponStation station, TextMeshPro ___weaponAmmoText, TextMeshPro ___weaponNameText, MeshRenderer ___weaponImageRenderer, bool ___safetyOn)
            {
                TritonBay b = At(station);
                if (b is null) return;
                Color c = ___safetyOn ? Color.gray : b.Power.Locked ? Alarm : ThemeManager.Active.ColorTheme.AllClear;
                ___weaponNameText.color = ___weaponAmmoText.color = c;
                ___weaponImageRenderer.SetColor(PhysicalHUDApp.BaseColorId, c);
            }
        }

        /// <summary>The aircraft's own supply has changed. For our station that is not news.</summary>
        [HarmonyPatch(typeof(PhysicalWeaponIndicator), "OnChargeChanged")]
        private static class ThreeCharge
        {
            private static bool Prefix(Aircraft ___aircraft) => Chosen(___aircraft) is null;
        }

        /// <summary>Runs in every frame; writes when a word or the lock has changed since the last time.</summary>
        [HarmonyPatch(typeof(PhysicalWeaponIndicator), nameof(PhysicalWeaponIndicator.Refresh))]
        private static class ThreeFrame
        {
            /// <summary>Apart: read only once a Triton is in hand, and behind Guard.Caught, so a renamed method costs nobody his HUD.</summary>
            private static class Stock
            {
                public static readonly Action<PhysicalWeaponIndicator, WeaponStation> Ammo = AccessTools.MethodDelegate<Action<PhysicalWeaponIndicator, WeaponStation>>(AccessTools.Method(typeof(PhysicalWeaponIndicator), "RefreshAmmoOrCharge")),
                    Colors = AccessTools.MethodDelegate<Action<PhysicalWeaponIndicator, WeaponStation>>(AccessTools.Method(typeof(PhysicalWeaponIndicator), "RefreshColors"));
            }

            private static TritonHud of;
            private static int version;

            private static void Postfix(PhysicalWeaponIndicator __instance, Aircraft ___aircraft, WeaponStation ___activeStation)
            {
                TritonBay b = Chosen(___aircraft);
                if (b is null || b.Hud == of && b.Hud.Version == version || ___activeStation != b.Station) return;
                of = b.Hud; version = b.Hud.Version;
                try { Stock.Ammo(__instance, b.Station); Stock.Colors(__instance, b.Station); }
                catch (Exception e) { Guard.Caught("triton_hud_3d", e); }
            }
        }
    }
}
