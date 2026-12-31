using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Bootstrap;

namespace QS46Vandal
{
    /// <summary>
    /// Blueprinter notes the game's version text when it starts and later compares its first two numbers with those of every mod's bundle. A mod that starts before Blueprinter and adds its name to that text ("0.35.4_some.mod-v1.0")
    /// makes it unreadable, and Blueprinter then lists every mod as outdated, this one too. Here its note is cut back to the number. The note serves only that comparison: what the lobbies compare is the game's own text, which stays
    /// as it is. A mod that really was made for another version of the game is still listed.
    /// </summary>
    internal static class PlainVersion
    {
        /// <summary>From Awake: this mod starts after Blueprinter (BepInDependency), and Blueprinter compares only in the main menu.</summary>
        internal static void Restore()
        {
            if (!Chainloader.PluginInfos.TryGetValue("com.nikkorap.blueprinter", out PluginInfo blueprinter) || blueprinter.Instance == null) return;
            FieldInfo note = blueprinter.Instance.GetType().GetField("GameVersion", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (!(note?.GetValue(blueprinter.Instance) is string text)) return;
            if (System.Version.TryParse(text, out _)) return;                          // the question Blueprinter asks: nothing to repair
            string number = Regex.Match(text, @"\d+(\.\d+){1,3}").Value;
            if (number.Length == 0) return;
            note.SetValue(blueprinter.Instance, number);
            Log.Info("version_text", "was", text, "now", number);
        }
    }
}
