using System;
using HarmonyLib;
using NuclearOption.SavedMission;
using TMPro;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The engines as an entry of the loadout: the last weapon set, "Engines", one socket in each nacelle. An upgrade is a mount without a weapon (EngineBuilder), so the game itself takes the price and the weight, saves the choice,
    /// sends it to every machine and lets a mission forbid it. The empty entry is the standard engine; that way every loadout and mission saved before 1.6 keeps the engine it had.
    /// </summary>
    internal static class EngineChoice
    {
        public const string AbKey = "qs46_engine_ab", EcoKey = "qs46_engine_eco";
        private const string Empty = "Empty", Plain = "Standard";              // the game's word for no mount, and ours for it in this one row

        private const string PlainText = "The engines the Vandal comes with. About 650 km/h in jet mode, no afterburner. No extra cost and no extra weight.";

        public static bool IsEngine(WeaponMount m) => m != null && (m.jsonKey == AbKey || m.jsonKey == EcoKey);

        public static bool IsSet(HardpointSet s)
        {
            if (s != null && s.weaponOptions != null) foreach (WeaponMount m in s.weaponOptions) if (IsEngine(m)) return true;
            return false;
        }

        /// <summary>From what really hangs on the aircraft and not from its loadout: what a mission has forbidden stands in the loadout, but the game does not put it on.</summary>
        public static EngineKind Read(WeaponManager weapons)
        {
            if (weapons == null || weapons.hardpointSets == null) return EngineKind.Standard;
            foreach (HardpointSet s in weapons.hardpointSets)
            {
                WeaponMount m = s.mount.WeaponMount;
                if (!IsEngine(m)) continue;
                return m.jsonKey == AbKey ? EngineKind.Afterburner : EngineKind.Economizer;
            }
            return EngineKind.Standard;
        }

        /// <summary>Takes the engine out of a loadout nobody has chosen.</summary>
        public static void TakeOut(Loadout load)
        {
            if (load?.mounts == null) return;
            for (int i = 0; i < load.mounts.Count; i++) if (IsEngine(load.mounts[i].WeaponMount)) load.mounts[i] = Loadout.Mount.Empty;
        }

        /// <summary>After every change of the loadout: in the hangar with each click, in a mission once at the start, there on every machine.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.SpawnWeapons))]
        private static class Fitted
        {
            private static void Postfix(WeaponManager __instance, Aircraft ___aircraft) => Guard.Run("engine_choice", () =>
            {
                AircraftDriver d = Airframe.DriverOf(___aircraft);
                if (d != null) d.SetEngine(Read(__instance));
            });
        }

        /// <summary>The factions' own pilots draw a mount for every set by lot and never leave one empty. They cannot use a burner, and 25 million for it would come out of nowhere.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.SelectAIAircraftWeapons))]
        private static class NotByLot
        {
            private static void Postfix(Aircraft ___aircraft, Loadout __result) => Guard.Run("engine_lot", () => { if (Airframe.DriverOf(___aircraft) != null) TakeOut(__result); });
        }

        /// <summary>"Empty" would read as an aircraft without engines. Only the word changes, the game goes by the place in the list. Also in the mission editor, which uses the same field.</summary>
        [HarmonyPatch(typeof(WeaponSelector), "PopulateOptions")]
        private static class Names
        {
            private static void Postfix(HardpointSet hardpointSet, TMP_Dropdown ___dropdown) => Guard.Run("engine_names", () =>
            {
                if (___dropdown == null || !IsSet(hardpointSet)) return;
                foreach (TMP_Dropdown.OptionData o in ___dropdown.options) if (o.text == Empty) o.text = Plain;
                ___dropdown.RefreshShownValue();
            });
        }

        /// <summary>The game finds the text beside the menu by the name of the mount, and for the empty entry shows that of the whole aircraft. Here it gets a mount that is nothing but a text.</summary>
        [HarmonyPatch(typeof(WeaponSelector), nameof(WeaponSelector.HoverWeapon))]
        private static class Words
        {
            private static WeaponMount text;

            private static void Postfix(TMP_Text weaponLabel, HardpointSet ___hardpointSet, Action<WeaponMount> ___OnHover) => Guard.Run("engine_text", () =>
            {
                if (___OnHover == null || weaponLabel == null || weaponLabel.text != Plain || !IsSet(___hardpointSet)) return;
                if (text == null) { text = ScriptableObject.CreateInstance<WeaponMount>(); text.name = text.mountName = Plain; text.description = PlainText; text.hideFlags = HideFlags.DontUnloadUnusedAsset; }
                ___OnHover(text);
            });
        }
    }
}
