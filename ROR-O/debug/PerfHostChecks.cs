#if DEBUG
// Dev stand only. The synthetic traffic and forced paths run on a disposable local host.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RoR2;
using RoR2.CharacterAI;
using RoR2.Navigation;
using RoR2.Networking;
using ROR_O.patches;
using UnityEngine;
using UnityEngine.Networking;

namespace ROR_O
{
    internal static class PerfHostChecks
    {
        private const int Batch = 32;
        private static bool? previousDirector;
        private static CharacterModel? model;
        private static int baselineDisplays;
        private static Vector3 origin;
        private static bool far;
        internal static bool DisplaysOn { get; private set; }

        internal static void ApplyDisplays(bool on)
        {
            if (on)
            {
                EnsureLocal();
                var enable = AccessTools.MethodDelegate<Action<CharacterModel, ItemIndex>>(
                    AccessTools.Method(typeof(CharacterModel), "EnableItemDisplay"));
                DisplaysOn = true;
                int added = 0;
                for (int i = 0; i < ItemCatalog.itemCount && added < 50; i++)
                {
                    var def = ItemCatalog.GetItemDef((ItemIndex)i);
                    if (def && !def.hidden && (def.tier == ItemTier.Tier1 || def.tier == ItemTier.Tier2))
                    {
                        enable(model!, def.itemIndex);
                        added++;
                    }
                }
            }
            else if (DisplaysOn)
            {
                DisplaysOn = false;
                if (model && model!.body && model.body.inventory)
                {
                    model.UpdateItemDisplay(model.body.inventory);
                }
            }
        }

        private static readonly BroadNavigationSystem.Agent[] agents = new BroadNavigationSystem.Agent[4];
        private static readonly Dictionary<string, int> before = new Dictionary<string, int>();
        private static CharacterNetworkTransformManager? manager;
        private static Queue<CharacterNetworkTransformManager.NetSnapshot>? queue;
        private static Action<CharacterNetworkTransformManager>? flush;

        internal static void Begin(string id)
        {
            if ((id == "host-before" || id == "host-items" || PerfLateStage.IsRow(id)) && previousDirector == null)
            {
                previousDirector = CombatDirector.cvDirectorCombatDisable.value;
                CombatDirector.cvDirectorCombatDisable.value = true;
            }
        }

        internal static void Prepare(string id, TextWriter writer)
        {
            if (PerfLateStage.IsRow(id)) PerfLateStage.Check(id, writer);
            else if (id == "host-before" || id == "host-after")
            {
                Census(id, writer);
            }
            else if (id == "host-items")
            {
                EnsureLocal();
                var player = CharacterBody.readOnlyInstancesList.First(b => b && b.isPlayerControlled);
                model = player.modelLocator.modelTransform.GetComponent<CharacterModel>();
                baselineDisplays = HostSample.DisplayCount(model);
                if (baselineDisplays < 0 || !player.inventory)
                {
                    throw new InvalidOperationException("Player display list unavailable");
                }

                writer.WriteLine($"check host-items passed, player model ready, original displays={baselineDisplays}");
            }
            else if (id == "inventory-empty")
            {
                EnsureLocal();
                var inventory = CharacterBody.readOnlyInstancesList.First(b => b && b.isPlayerControlled).inventory;
                var location = EquipmentLocation.zero;
                var original = inventory.GetEquipment(location);
                if (original.equipmentIndex != EquipmentIndex.None)
                    throw new InvalidOperationException("Expected a fresh empty inventory");
                try
                {
                    PerfOverrides.EmptyEquipment = true;
                    EmptyEquipmentPatch.Skips = 0;
                    inventory.RefreshInventoryStateServer();
                    if (EmptyEquipmentPatch.Skips != 1) throw new InvalidOperationException("Empty slot not skipped");
                    var equipment = RoR2Content.Equipment.CommandMissile.equipmentIndex;
                    inventory.SetEquipment(new EquipmentState(equipment, Run.FixedTimeStamp.now - 1f, 0), location);
                    inventory.RefreshInventoryStateServer();
                    var after = inventory.GetEquipment(location);
                    if (after.equipmentIndex != equipment || after.charges == 0)
                        throw new InvalidOperationException("Equipped item failed to recharge");
                }
                finally
                {
                    PerfOverrides.EmptyEquipment = false;
                    inventory.SetEquipment(original, location);
                    EmptyEquipmentPatch.Skips = 0;
                }
                writer.WriteLine("check inventory-empty passed, empty skipped and equipped slot recharged");
            }
            else if (id == "host-snapshots")
            {
                EnsureLocal();
                VerifyRecipients();
                manager = UnityEngine.Object.FindObjectOfType<CharacterNetworkTransformManager>();
                if (!manager || !NetworkServer.localClientActive || NetworkServer.localConnections.Count != 1
                    || !NetworkServer.localConnections[0].isReady)
                {
                    throw new InvalidOperationException("Expected one ready local client");
                }

                queue = (Queue<CharacterNetworkTransformManager.NetSnapshot>)AccessTools.Field(
                    typeof(CharacterNetworkTransformManager), "snapshotQueue").GetValue(manager);
                flush = AccessTools.MethodDelegate<Action<CharacterNetworkTransformManager>>(
                    AccessTools.Method(typeof(CharacterNetworkTransformManager), "ProcessQueue"));
                LocalSnapshotPatch.LocalCopies = LocalSnapshotPatch.SkippedCopies = 0;
                writer.WriteLine("check host-snapshots passed, original message bytes and channel, two ready peers, one unready, one local");
            }
            else if (id == "path-goal" || id == "path-budget")
            {
                EnsureLocal();
                PerfOverrides.LimitPaths = false;
                if (id == "path-budget") PerfOverrides.SharedGoals = false;
                var bodies = CharacterBody.readOnlyInstancesList;
                var body = bodies.First(b => SharedGoalPatch.Eligible(b) && !b.isFlying);
                int bosses = 0;
                foreach (var other in bodies)
                {
                    if (other && (other.isBoss || other.isChampion))
                    {
                        bosses++;
                        if (SharedGoalPatch.Eligible(other))
                        {
                            throw new InvalidOperationException("Boss entered experimental lookup");
                        }
                    }
                }

                if (bosses == 0)
                {
                    throw new InvalidOperationException("No boss or champion in path sample");
                }

                var graph = SceneInfo.instance.GetNodeGraph(MapNodeGroup.GraphType.Ground);
                var hull = body.hullClassification;
                SharedGoalPatch.ResetLookup();
                SharedGoalPatch.Lookups = SharedGoalPatch.Reused = 0;
                foreach (float height in new[] { 0f, 80f, 135f, 360f, 550f })
                {
                    var point = body.footPosition + Vector3.up * height;
                    var expected = graph.FindClosestNodeWithRaycast(point, hull, 500f, 0);
                    if (SharedGoalPatch.Resolve(graph, point, hull) != expected ||
                        SharedGoalPatch.Resolve(graph, point, hull) != expected)
                    {
                        throw new InvalidOperationException("Different goal node at " + point);
                    }

                    SharedGoalPatch.ResetLookup();
                    SharedGoalPatch.Resolve(graph, point, hull);
                }

                if (SharedGoalPatch.Lookups != 10 || SharedGoalPatch.Reused != 5)
                {
                    throw new InvalidOperationException("Goal cache failed to invalidate");
                }

                SharedGoalPatch.ResetLookup();
                // Feed four agents the same exact goal and hull. Require a real
                // game lookup and at least three successful reuses in the on pass.
                origin = body.footPosition;
                // Four synthetic agents share one goal per frame. The actor's own
                // target and path are never modified. Each agent still runs A*.
                for (int i = 0; i < agents.Length; i++)
                {
                    BaseAI.nodeGraphNavigationSystem.RequestAgent(ref agents[i]);
                    agents[i].ConfigureFromBody(body);
                    agents[i].enabled = true;
                    agents[i].goalPosition = origin + Vector3.up * 135f;
                }

                SharedGoalPatch.Lookups = SharedGoalPatch.Reused = 0;
                checkBudget = id == "path-budget";
                maximum = received = championRequests = 0;
                if (checkBudget)
                {
                    var boss = bodies.First(b => b && (b.isChampion || b.isBoss) && !b.isFlying);
                    BaseAI.nodeGraphNavigationSystem.RequestAgent(ref champion);
                    champion.ConfigureFromBody(boss);
                    champion.enabled = true;
                    champion.goalPosition = boss.footPosition + Vector3.up * 5f;
                }
                writer.WriteLine($"check {id} passed, {bosses} bosses/champions bypassed, 5 repeated goals checked, {agents.Length} agents per goal");
            }
        }

        // Count active objects once before warmup. Never scan a scene while sampling.
        private static void Census(string id, TextWriter writer)
        {
            var renderers = UnityEngine.Object.FindObjectsOfType<Renderer>();
            var counts = new Dictionary<string, int>();
            int enabled = 0;
            foreach (var renderer in renderers)
            {
                if (renderer.enabled)
                {
                    enabled++;
                    string name = renderer.gameObject.name;
                    counts.TryGetValue(name, out int n);
                    counts[name] = n + 1;
                }
            }

            writer.WriteLine($"check {id} renderers={enabled}/{renderers.Length}, lights={UnityEngine.Object.FindObjectsOfType<Light>().Length}, animators={UnityEngine.Object.FindObjectsOfType<Animator>().Length}");
            if (id == "host-before")
            {
                before.Clear();
                foreach (var pair in counts)
                {
                    before.Add(pair.Key, pair.Value);
                }
            }
            else if (before.Count != 0)
            {
                var increases = counts.Select(pair => (name: pair.Key, count: pair.Value - (before.TryGetValue(pair.Key, out int n) ? n : 0)))
                    .Where(item => item.count > 0).OrderByDescending(item => item.count).Take(10);
                writer.WriteLine("check host-after added renderers " + string.Join(", ", increases.Select(x => x.name + " +" + x.count)));
            }
        }

        private static void EnsureLocal()
        {
            if (!NetworkServer.active || HostSample.Capture().Peers != 0)
            {
                throw new InvalidOperationException("Host test requires a local session");
            }
        }

        internal static void Pump()
        {
            for (int i = 0; i < agents.Length && agents[i].system != null; i++)
            {
                // Alternate a normal cell lookup and a long empty-space lookup.
                if (i == 0)
                {
                    far = !far;
                }
                agents[i].goalPosition = origin + Vector3.up * (far ? 360f : 135f);
                agents[i].InvalidatePath();
            }

            if (champion.system != null) champion.InvalidatePath();

            if (manager && queue != null && flush != null)
            {
                // Keep the real writer and packet size. Never push test packets onto a remote peer.
                if (NetworkServer.connections.Any(c => c != null && !NetworkServer.localConnections.Contains(c)))
                {
                    throw new InvalidOperationException("Remote connection during host test");
                }

                var characters = CharacterNetworkTransform.readOnlyInstancesList;
                int count = 0;
                for (int i = 0; i < characters.Count && count < Batch; i++)
                {
                    var character = characters[i];
                    if (!character || !character.hasEffectiveAuthority)
                    {
                        continue;
                    }

                    queue.Enqueue(new CharacterNetworkTransformManager.NetSnapshot
                    {
                        gameObject = character.gameObject,
                        snapshot = character.newestNetSnapshot
                    });
                    count++;
                }

                if (count != Batch)
                {
                    throw new InvalidOperationException("Missing host-owned character transforms");
                }

                while (queue.Count != 0)
                {
                    flush(manager!);
                }
            }
        }

        private static BroadNavigationSystem.Agent champion;
        private static int championRequests;
        private static bool checkBudget;
        private static int maximum, received;

        internal static void CheckChampion(int index)
        {
            if (checkBudget && champion.system != null && index == (int)champion.handle) championRequests++;
        }

        internal static void PathIssued(int index, int issued)
        {
            if (!checkBudget) return;
            maximum = Math.Max(maximum, issued);
            for (int i = 0; i < agents.Length; i++)
                if ((int)agents[i].handle == index) received |= 1 << i;
        }

        internal static string Finish(string id, bool on)
        {
            if (PerfLateStage.IsRow(id)) return ", " + PerfLateStage.State(id);
            if (id == "host-items")
            {
                int extra = HostSample.DisplayCount(model) - baselineDisplays;
                HostSample sample = HostSample.Capture();
                if ((on ? extra < 20 : extra != 0) || sample.Monsters != 0 || sample.Projectiles != 0 || sample.Bosses != 0)
                {
                    throw new InvalidOperationException("Invalid idle item sample, extra displays=" + extra);
                }
                return $", extra displays={extra}, monsters={sample.Monsters}, net={sample.Identities}";
            }

            if (id == "host-snapshots")
            {
                int copies = LocalSnapshotPatch.LocalCopies;
                int skipped = LocalSnapshotPatch.SkippedCopies;
                LocalSnapshotPatch.LocalCopies = LocalSnapshotPatch.SkippedCopies = 0;
                if (on ? copies != 0 || skipped == 0 : copies == 0 || skipped != 0)
                {
                    throw new InvalidOperationException($"Loopback mismatch: {copies} sent, {skipped} skipped");
                }

                return $", local={copies}, skipped={skipped}, {Batch} extra snapshots/frame";
            }

            if (id == "inventory-empty")
            {
                int skips = EmptyEquipmentPatch.Skips;
                EmptyEquipmentPatch.Skips = 0;
                if (on ? skips < 1000 : skips != 0) throw new InvalidOperationException("Empty slot count " + skips);
                return $", empty skips={skips}";
            }

            if (id == "path-budget")
            {
                if (championRequests < 250 || received != 15 || (on ? maximum != 1 : maximum < 4))
                    throw new InvalidOperationException($"Navigation budget mismatch {maximum}, served mask {received}, champion {championRequests}");
                string result = $", max routes/step={maximum}, served=4/4, champion requests={championRequests}";
                maximum = received = championRequests = 0;
                return result;
            }

            if (id == "path-goal")
            {
                int lookups = SharedGoalPatch.Lookups;
                int reused = SharedGoalPatch.Reused;
                if (on ? lookups <= 0 || reused < 3 : lookups != 0 || reused != 0)
                {
                    throw new InvalidOperationException("Path lookup count " + lookups + ", reused " + reused);
                }

                return $", goal lookups={lookups}, shared goals={reused}";
            }

            if (id == "host-before" || id == "host-after")
            {
                HostSample s = HostSample.Capture();
                return $", monsters={s.Monsters}, bosses={s.Bosses}, net={s.Identities}, transforms={s.Transforms}, masters={s.Masters}, projectiles={s.Projectiles}, vfx={s.Effects}, slots={s.Slots}";
            }

            return "";
        }

        internal static void Reset(bool stop)
        {
            for (int i = 0; i < agents.Length; i++)
            {
                if (agents[i].system != null)
                {
                    agents[i].system.ReturnAgent(ref agents[i]);
                }
            }

            if (champion.system != null) champion.system.ReturnAgent(ref champion);
            checkBudget = false;
            ApplyDisplays(false);
            model = null;
            manager = null;
            queue = null;
            flush = null;
            if (stop)
            {
                before.Clear();
            }

            if (stop && previousDirector.HasValue)
            {
                CombatDirector.cvDirectorCombatDisable.value = previousDirector.Value;
                previousDirector = null;
            }
        }

        private sealed class Receiver : NetworkConnection
        {
            public int Calls;
            public int Channel;
            public byte[]? Bytes;
            public override bool SendBytes(byte[] bytes, int numBytes, int channelId)
            {
                Calls++;
                Channel = channelId;
                Bytes = bytes.Take(numBytes).ToArray();
                return true;
            }
        }

        private static void VerifyRecipients()
        {
            var writer = new NetworkWriter();
            writer.StartMessage(51);
            writer.Write((byte)0);
            writer.FinishMessage();
            var local = new Receiver { isReady = true };
            var a = new Receiver { isReady = true };
            var b = new Receiver { isReady = true };
            var unready = new Receiver();
            var peers = new NetworkConnection[] { a, null!, local, unready, b };
            if (!LocalSnapshotPatch.SendRemote(peers, local, writer, 7) || local.Calls != 0 || unready.Calls != 0
                || a.Calls != 1 || b.Calls != 1 || a.Channel != 7 || b.Channel != 7
                || !writer.ToArray().SequenceEqual(a.Bytes!) || !writer.ToArray().SequenceEqual(b.Bytes!))
            {
                throw new InvalidOperationException("Snapshot recipient mismatch");
            }
        }
    }
}
#endif
