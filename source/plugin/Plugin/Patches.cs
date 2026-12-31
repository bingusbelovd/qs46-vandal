using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace QS46Vandal
{
    /// <summary>
    /// Puts this mod's patches on the game, one class after the other, and takes back what does not fit.
    /// Harmony keeps one list of patches per method of the game, for all mods together. It writes a new patch into that list first and builds the method afterwards. When the building fails, the patch stays in the list, and from then on
    /// every other mod that wants the same method fails as well, with an error that names our patch; a mod that puts on all its patches at its start then does not start at all. So a class that failed is taken out of the list again.
    /// </summary>
    internal static class Patches
    {
        internal static void Apply(Harmony harmony, Assembly from)
        {
            Type[] types;
            try { types = from.GetTypes(); }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t != null).ToArray();
                Log.Error("types_missing", "loaded", types.Length, "first", e.LoaderExceptions.FirstOrDefault()?.Message);
            }
            foreach (Type type in types)
            {
                bool ours = false;
                try
                {
                    if (!(ours = type.IsDefined(typeof(HarmonyPatch), false))) continue;
                    harmony.CreateClassProcessor(type).Patch();             // one by one: after a game update a single renamed method must not switch off every other patch
                }
                catch (Exception e)
                {
                    Log.Source.LogError($"patch {type.Name} failed (game update?): {(e.InnerException ?? e).Message}");
                    if (ours) Withdraw(harmony, type);
                }
            }
        }

        private static void Withdraw(Harmony harmony, Type type)
        {
            foreach (MethodBase method in Harmony.GetAllPatchedMethods().ToList())
            {
                HarmonyLib.Patches on = Harmony.GetPatchInfo(method);
                if (on == null) continue;
                foreach (Patch p in on.Prefixes.Concat(on.Postfixes).Concat(on.Transpilers).Concat(on.Finalizers).Where(p => p.owner == harmony.Id && p.PatchMethod?.DeclaringType == type).ToList())
                {
                    // Out of the list first, then the method is built anew without it. When that fails too, the patch of another mod is the bad one: ours is gone all the same.
                    try { harmony.Unpatch(method, p.PatchMethod); Log.Info("patch_withdrawn", "patch", type.Name, "method", method.DeclaringType?.Name + "." + method.Name); }
                    catch (Exception e) { Log.Error("method_broken_by_another_mod", "method", method.DeclaringType?.Name + "." + method.Name, "error", (e.InnerException ?? e).Message, "owners", string.Join(";", on.Owners)); }
                }
            }
        }
    }
}
