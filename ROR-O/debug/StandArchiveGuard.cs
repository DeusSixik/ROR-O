#if DEBUG
// Dev stand only. Keep temporary benchmark settings out of the game and Steam archives.
using System;
using HarmonyLib;

namespace ROR_O
{
    [HarmonyPatch(typeof(RoR2.Console), nameof(RoR2.Console.SaveArchiveConVars))]
    internal static class StandArchiveGuard
    {
        private static readonly bool testing = Array.Exists(Environment.GetCommandLineArgs(),
            arg => arg.StartsWith("-roro-perf=", StringComparison.Ordinal));

        private static bool Prefix() => !testing;
    }
}
#endif
