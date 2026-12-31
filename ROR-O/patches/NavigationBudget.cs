using System;
using RoR2.CharacterAI;
using RoR2.Navigation;

namespace ROR_O.patches
{
    // Experimental. The game sets its counter to one every fixed step but never
    // spends it. Restrict new work only. Pending results and movement still tick.
    internal static class NavigationBudget
    {
        private static long[] tickets = Array.Empty<long>();
        private static long sequence;
        private static int reserved = -1;
        private static int next = -1;
        private static bool enabled;
        private static int spent;

        internal static void Begin(NodeGraphNavigationSystem system)
        {
            if (!ReferenceEquals(system, BaseAI.nodeGraphNavigationSystem)) return;
            if (enabled && !HostExperiments.LimitPaths)
            {
                Array.Clear(tickets, 0, tickets.Length);
                next = -1;
            }
            enabled = HostExperiments.LimitPaths;
            spent = 0;
            reserved = next;
            next = -1;
        }

        internal static void Release(int index)
        {
            if ((uint)index >= (uint)tickets.Length) return;
            tickets[index] = 0;
            if (reserved == index) reserved = -1;
            if (next == index) next = -1;
        }

        // Rebuild the next reservation from agents still requesting a path. A
        // disabled/destroyed agent cannot keep a place at the head of the queue.
        internal static int Allow(int remaining, NodeGraphNavigationSystem system,
            in BroadNavigationSystem.AgentHandle handle)
        {
            int index = (int)handle;
            if (!enabled || remaining != 1 || !ReferenceEquals(system, BaseAI.nodeGraphNavigationSystem))
                return remaining;
            if (!SharedGoalPatch.Ordinary(index))
            {
                Release(index);
                return remaining;
            }
            if (spent == 0 && (reserved == -1 || reserved == index))
            {
                Release(index);
                return remaining;
            }

            if (tickets.Length <= index) Array.Resize(ref tickets, UnityEngine.Mathf.NextPowerOfTwo(index + 1));
            if (tickets[index] == 0) tickets[index] = ++sequence;
            if (next < 0 || tickets[index] < tickets[next]) next = index;
            return 0;
        }

        internal static void Charge(NodeGraphNavigationSystem system, int index)
        {
#if DEBUG
            // Dev stand only. Track an excluded champion independently of ordinary routes.
            if (ReferenceEquals(system, BaseAI.nodeGraphNavigationSystem)) PerfHostChecks.CheckChampion(index);
#else
            if (!enabled) return;
#endif
            if (!ReferenceEquals(system, BaseAI.nodeGraphNavigationSystem) || !SharedGoalPatch.Ordinary(index)) return;
            spent++;
#if DEBUG
            // Dev stand only. Count executed searches, not handle visits.
            PerfHostChecks.PathIssued(index, spent);
#endif
        }
    }
}
