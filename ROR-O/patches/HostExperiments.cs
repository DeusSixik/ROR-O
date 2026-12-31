using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Stopwatch = System.Diagnostics.Stopwatch;
using BepInEx.Configuration;
using HarmonyLib;
using RoR2;
using RoR2.CharacterAI;
using RoR2.Navigation;
using RoR2.Networking;
using UnityEngine;
using UnityEngine.Networking;

namespace ROR_O.patches
{
    internal static class HostExperiments
    {
        private static ConfigEntry<bool>? skipLocal;
        private static ConfigEntry<bool>? sharedGoals;
        private static ConfigEntry<bool>? limitPaths;

        private static ConfigEntry<bool>? emptyEquipment;

        internal static bool EmptyEquipment =>
#if DEBUG
            // Dev stand only.
            PerfOverrides.EmptyEquipment ??
#endif
            emptyEquipment?.Value == true;

        internal static bool LimitPaths =>
#if DEBUG
            // Dev stand only.
            PerfOverrides.LimitPaths ??
#endif
            limitPaths?.Value == true;

        internal static bool SkipLocal =>
#if DEBUG
            // Dev stand only. Compare the same host without saving plugin settings.
            PerfOverrides.SkipLocal ??
#endif
            skipLocal?.Value == true;

        internal static bool SharedGoals =>
#if DEBUG
            // Dev stand only. Exercise the real path lookup in both modes.
            PerfOverrides.SharedGoals ??
#endif
            sharedGoals?.Value == true;

        internal static void Register(ConfigFile config)
        {
            skipLocal = config.Bind("Network", "Experimental Skip Local Character Snapshots", false,
                "Experimental. A listen server skips the copy of character position packets to its own local client. "
                + "Remote peers still receive the original packets. Disable if another mod observes local transform messages.");
            sharedGoals = config.Bind("Navigation", "Experimental Shared AI Goal Lookup", false,
                "Experimental. Ordinary monsters with the same graph, hull and exact goal can reuse the last destination node "
                + "during one navigation step. Each agent still computes its own path. Bosses and champions always use the original lookup.");
            limitPaths = config.Bind("Navigation", "Experimental Navigation Budget", false,
                "Experimental. Start at most one new ordinary monster route per AI step, oldest request first. "
                + "Existing paths still update. Bosses and champions bypass the limit. Crowds can react more slowly.");
            emptyEquipment = config.Bind("Inventory", "Experimental Skip Empty Equipment", false,
                "Experimental. Skip charge and cooldown calculations on the server for a single empty equipment slot. "
                + "Keep off if mods depend on cooldown callbacks for empty slots.");
            RiskOfOptionsIntegration.Hold(new RiskOfOptionsCatalog
            {
                SkipLocalCharacterSnapshots = skipLocal,
                SkipEmptyEquipment = emptyEquipment,
                NavigationBudget = limitPaths,
                SharedGoalLookup = sharedGoals
            });
        }
    }

    // Experimental. RecalculateEquipmentSetsServer has already run. Empty slots
    // have no timers to advance. Always let the game handle multiple slots/sets.
    [HarmonyPatch(typeof(Inventory), "UpdateEquipment")]
    internal static class EmptyEquipmentPatch
    {
#if DEBUG
        // Dev stand only.
        internal static int Skips;
#endif
        private static bool Prefix(Inventory __instance)
        {
            if (!HostExperiments.EmptyEquipment || !NetworkServer.active ||
                __instance.equipmentSlotCount != 1 || __instance.equipmentSetCount != 1 ||
                __instance.GetEquipment(EquipmentLocation.zero).equipmentIndex != EquipmentIndex.None)
                return true;
#if DEBUG
            // Dev stand only.
            Skips++;
#endif
            return false;
        }
    }

    // Message 51 only. The host already applied incoming owner snapshots before relaying
    // them. The local client's connection is not the server-side clientAuthorityOwner.
    [HarmonyPatch(typeof(CharacterNetworkTransformManager), "ProcessQueue")]
    internal static class LocalSnapshotPatch
    {
#if DEBUG
        // Dev stand only. Count actual sends through the patched game method.
        internal static int LocalCopies;
        internal static int SkippedCopies;
#endif
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo original = AccessTools.Method(typeof(NetworkServer), nameof(NetworkServer.SendWriterToReady));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(original))
                {
                    instruction.operand = AccessTools.Method(typeof(LocalSnapshotPatch), nameof(Broadcast));
                }

                yield return instruction;
            }
        }

        private static void Broadcast(GameObject context, NetworkWriter writer, int channel)
        {
            if (!HostExperiments.SkipLocal || context != null || !NetworkServer.localClientActive
                || NetworkServer.localConnections.Count != 1 || writer.Position <= 0)
            {
#if DEBUG
                if (NetworkServer.localClientActive && NetworkServer.localConnections.Count == 1
                    && NetworkServer.localConnections[0].isReady)
                {
                    LocalCopies++;
                }
#endif
                NetworkServer.SendWriterToReady(context, writer, channel);
                return;
            }

            NetworkConnection local = NetworkServer.localConnections[0];
#if DEBUG
            if (local.isReady)
            {
                SkippedCopies++;
            }
#endif
            if (!SendRemote(NetworkServer.connections, local, writer, channel))
            {
                RORO.GlobalLogger?.LogWarning("Could not send a character update to a ready remote client.");
            }
        }

        internal static bool SendRemote(IList<NetworkConnection> connections, NetworkConnection local,
            NetworkWriter writer, int channel)
        {
            bool sent = true;
            byte[] buffer = writer.AsArray();
            int length = writer.Position;
            for (int i = 0; i < connections.Count; i++)
            {
                NetworkConnection peer = connections[i];
                if (peer != null && !ReferenceEquals(peer, local) && peer.isReady)
                {
                    sent &= peer.SendBytes(buffer, length, channel);
                }
            }

            return sent;
        }
    }

    // Scope the substitution to the call made by the AI navigation system. Other
    // ComputePath callers, including scripted movements, never enter this code.
    [HarmonyPatch]
    internal static class SharedGoalPatch
    {
        private static NodeGraph? lastGraph;
        private static HullClassification lastHull;
        private static Vector3 lastGoal;
        private static NodeGraph.NodeIndex lastNode;

        // Only consecutive identical queries in one synchronous batch can share a
        // destination. The path, origin, traversal penalties and jumps remain per agent.
        [HarmonyPrefix, HarmonyPatch(typeof(NodeGraphNavigationSystem), "UpdateAgents")]
        private static void BeginStep(NodeGraphNavigationSystem __instance)
        {
            ResetLookup();
            NavigationBudget.Begin(__instance);
        }

        internal static void ResetLookup()
        {
            lastGraph = null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(NodeGraph), "TrySetGateState")]
        private static void GateChanged() => ResetLookup();

        private static CharacterBody?[] owners = Array.Empty<CharacterBody?>();
        [HarmonyPostfix, HarmonyPatch(typeof(NodeGraphNavigationSystem), "ConfigureAgentFromBody")]
        private static void Track(NodeGraphNavigationSystem __instance, in BroadNavigationSystem.AgentHandle __0, CharacterBody __1)
        {
            if (!ReferenceEquals(__instance, BaseAI.nodeGraphNavigationSystem))
            {
                return;
            }

            int i = (int)__0;
            if (i >= owners.Length)
            {
                Array.Resize(ref owners, Mathf.NextPowerOfTwo(i + 1));
            }

            if (!ReferenceEquals(owners[i], __1)) NavigationBudget.Release(i);
            owners[i] = __1;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(NodeGraphNavigationSystem), "DestroyAgent")]
        private static void Release(NodeGraphNavigationSystem __instance, in BroadNavigationSystem.AgentHandle __0)
        {
            int i = (int)__0;
            if (ReferenceEquals(__instance, BaseAI.nodeGraphNavigationSystem) && (uint)i < (uint)owners.Length)
            {
                NavigationBudget.Release(i);
                owners[i] = null;
            }
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(NodeGraphNavigationSystem), "UpdateAgent")]
        private static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo original = AccessTools.Method(typeof(NodeGraph), nameof(NodeGraph.ComputePath));
            var budget = AccessTools.Field(typeof(NodeGraphNavigationSystem), "remainingAgentUpdateBudget");
            bool first = true;
            foreach (var instruction in instructions)
            {
                // Only the first read controls creation. Keep the completion check intact.
                if (first && instruction.LoadsField(budget))
                {
                    first = false;
                    yield return instruction;
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NavigationBudget), nameof(NavigationBudget.Allow)));
                    continue;
                }
                if (!instruction.Calls(original))
                {
                    yield return instruction;
                    continue;
                }

                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SharedGoalPatch), nameof(Compute)));
            }
        }

        private static PathTask Compute(NodeGraph graph, NodeGraph.PathRequest request,
            NodeGraphNavigationSystem system, in BroadNavigationSystem.AgentHandle handle)
        {
            long started = HitchProbes.Armed ? Stopwatch.GetTimestamp() : 0L;
            NodeGraph.PathRequestPosition original = request.endPos;
            bool replaced = false;
            try
            {
                int index = (int)handle;
                NavigationBudget.Charge(system, index);
                if (HostExperiments.SharedGoals && ReferenceEquals(system, BaseAI.nodeGraphNavigationSystem)
                    && (uint)index < (uint)owners.Length && Eligible(owners[index]) && original.position.HasValue)
                {
                    request.endPos = Resolve(graph, original.position.Value, request.hullClassification);
                    replaced = true;
                }

                return graph.ComputePath(request);
            }
            finally
            {
                if (replaced)
                {
                    request.endPos = original;
                }

                // This outer timer includes both resolving the goal and the game search.
                HitchProbes.Note(HitchProbes.Id.AiPath, started);
            }
        }

        internal static bool Ordinary(int index) => (uint)index < (uint)owners.Length && Eligible(owners[index]);

        internal static bool Eligible(CharacterBody? body)
        {
            // BossGroup changes the master flag during play. Check it at query time.
            return body && body!.master && !body.isChampion && !body.isBoss && !body.isPlayerControlled
                && body.teamComponent && body.teamComponent.teamIndex == TeamIndex.Monster;
        }

        internal static NodeGraph.NodeIndex Resolve(NodeGraph graph, Vector3 goal, HullClassification hull)
        {
            if (ReferenceEquals(graph, lastGraph) && hull == lastHull && goal.Equals(lastGoal))
            {
#if DEBUG
                // Dev stand only.
                Reused++;
#endif
                return lastNode;
            }

            // Keep the installed game's destination radius, raycasts and tie breaking.
            lastNode = graph.FindClosestNodeWithRaycast(goal, hull, 500f, 0);
            lastGraph = graph;
            lastGoal = goal;
            lastHull = hull;
#if DEBUG
            // Dev stand only.
            Lookups++;
#endif
            return lastNode;
        }

#if DEBUG
        // Dev stand only.
        internal static int Lookups;
        internal static int Reused;
#endif
    }
}
