using System;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>Short lines in the game's own report field, only for the player who flies this aircraft.</summary>
    internal static class Hud
    {
        private static string last = "";
        private static float lastAt = -10f;

        public static void Say(Conversion c, string text)
        {
            if (c == null || !GameManager.IsLocalAircraft(c.Craft)) return;
            if (text == last && Time.time - lastAt < 2f) return;
            last = text; lastAt = Time.time;
            Log.Event("hud", "text", text);
            if (SceneSingleton<AircraftActionsReport>.i != null) SceneSingleton<AircraftActionsReport>.i.ReportText(text, 4f);
        }

        /// <summary>In the units the player has chosen.</summary>
        public static string Speed(float mps) => UnitConverter.SpeedReading(mps);
    }
}
