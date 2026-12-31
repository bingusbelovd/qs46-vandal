using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The game tells somebody who joins what an aircraft carries, but neither which station its pilot has selected nor the targets of that station. Weapons that come out of the side doors when they are selected would stay inside on his machine until the first
    /// shot, or stand outside unselected if theirs is the first station.
    /// So the machine that flies says both once more when a player has come: after a moment, and again for a slow machine. For <see cref="GunBay"/>, <see cref="HelionBay"/> and <see cref="TritonBay"/>.
    /// </summary>
    internal sealed class Latecomers
    {
        /// <summary>s after the new player is known here: then his machine has all aircraft</summary>
        private const float Soon = 1.5f, Again = 6f;
        // the sending half of Aircraft.SetActiveStation; the other half would tell our own pilot once more that he controls the turret
        private static readonly MethodInfo FromServer = AccessTools.Method(typeof(Aircraft), "RpcSetActiveStation"), FromOwner = AccessTools.Method(typeof(Aircraft), "CmdSetActiveStation");

        private int players;
        private float soon = -1f, again = -1f;

        /// <summary>Once in every step, on the machine whose player flies. True: his station has just been told again, whichever it is; now his targets.</summary>
        public bool Tell(Aircraft craft)
        {
            int now = UnitRegistry.playerLookup.Count;
            if (now > players && players > 0) { soon = Time.unscaledTime + Soon; again = Time.unscaledTime + Again; }
            players = now;
            WeaponStation station = craft.weaponManager.currentWeaponStation;
            if (!Due(ref soon) && !Due(ref again) || station == null || FromServer == null || FromOwner == null) return false;
            (craft.IsServer ? FromServer : FromOwner).Invoke(craft, new object[] { station.Number });
            Log.Event("told_latecomer", "unit", craft.persistentID.Id, "station", station.Number, "players", players);
            return true;
        }

        private static bool Due(ref float at)
        {
            if (at < 0f || Time.unscaledTime < at) return false;
            at = -1f;
            return true;
        }
    }
}
