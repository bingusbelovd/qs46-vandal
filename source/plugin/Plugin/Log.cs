using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Logging;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Lines of the form "[QS46Vandal] event key=value ...". <see cref="Event"/> adds t= and f= and is never dropped: the test
    /// harness reads those lines (wait_until event:QS46Vandal.ready, assert event_count). The others are limited to one
    /// line per second and event, so a fault in Update cannot flood the log.
    /// </summary>
    internal static class Log
    {
        internal static ManualLogSource Source;
        private const string Tag = "[QS46Vandal] ";
        private static readonly Dictionary<string, float> Last = new Dictionary<string, float>(StringComparer.Ordinal);

        public static void Event(string name, params object[] keyValues) =>
            Source.LogInfo(Line(name, keyValues).Append(" t=").Append(Time.timeSinceLevelLoad.ToString("0.000", CultureInfo.InvariantCulture)).Append(" f=").Append(Time.frameCount));

        public static void Info(string name, params object[] keyValues) => Limited(LogLevel.Info, name, keyValues);
        public static void Warn(string name, params object[] keyValues) => Limited(LogLevel.Warning, name, keyValues);
        public static void Error(string name, params object[] keyValues) => Limited(LogLevel.Error, name, keyValues);

        private static void Limited(LogLevel level, string name, object[] keyValues)
        {
            float now = Time.realtimeSinceStartup;
            if (Last.TryGetValue(name, out float t) && now - t < 1f) return;
            Last[name] = now;
            Source.Log(level, Line(name, keyValues));
        }

        private static StringBuilder Line(string name, object[] keyValues)
        {
            StringBuilder sb = new StringBuilder(96).Append(Tag).Append(name);
            for (int i = 0; i + 1 < keyValues.Length; i += 2) sb.Append(' ').Append(keyValues[i]).Append('=').Append(Text(keyValues[i + 1]));
            return sb;
        }

        private static string Text(object value)
        {
            string s = value is float f ? f.ToString("0.###", CultureInfo.InvariantCulture) : value is IFormattable x ? x.ToString(null, CultureInfo.InvariantCulture) : value?.ToString() ?? "null";
            return s.Length == 0 || s.IndexOf(' ') >= 0 ? "\"" + s.Replace('"', '\'') + "\"" : s;
        }
    }

    /// <summary>
    /// Wraps code the game calls into (patches, event handlers, Update): an exception of the mod must never stop the game's own
    /// loop. The first one per site is logged with its stack; a site that failed 20 times stays off until the next start.
    /// </summary>
    internal static class Guard
    {
        private static readonly Dictionary<string, int> Faults = new Dictionary<string, int>(StringComparer.Ordinal);

        public static void Run(string site, Action body)
        {
            if (Faults.TryGetValue(site, out int n) && n >= 20) return;
            try { body(); }
            catch (Exception e) { Caught(site, e); }
        }

        /// <summary>For places that run many times a second and must not make a closure each time: an ordinary try, with this in its catch.</summary>
        public static void Caught(string site, Exception e)
        {
            Faults.TryGetValue(site, out int n);
            Faults[site] = ++n;
            if (n == 1) Log.Source.LogError($"[QS46Vandal] exception site={site}\n{e}");
            if (n == 20) Log.Source.LogError($"[QS46Vandal] switched_off site={site}");
        }
    }
}
