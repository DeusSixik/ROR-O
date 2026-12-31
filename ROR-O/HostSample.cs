using System.Text;
using HarmonyLib;
using RoR2;
using RoR2.CharacterAI;
using RoR2.Navigation;
using RoR2.Networking;
using RoR2.Projectile;
using UnityEngine.Networking;

namespace ROR_O
{
    // Experimental. An end-of-window census, sampled infrequently without scanning the scene.
    internal struct HostSample
    {
        internal const string Columns = ",exp_stage_clear,exp_charged,exp_monsters,exp_bosses,exp_masters,exp_network_objects,exp_transforms,exp_projectiles,exp_vfx,exp_nav_slots,exp_peers,exp_player_displays,exp_allies,exp_pickups,exp_item_types";
        internal const string Empty = ",,,,,,,,,,,,,,,";
        private static readonly System.Reflection.FieldInfo? Agents = AccessTools.DeclaredField(typeof(NodeGraphNavigationSystem), "allAgentData");

        private static readonly System.Reflection.FieldInfo? Displays = AccessTools.DeclaredField(typeof(CharacterModel), "parentedPrefabDisplays");

        internal static int DisplayCount(CharacterModel? model) =>
            model ? (Displays?.GetValue(model) as System.Collections.ICollection)?.Count ?? -1 : -1;

        internal int PlayerDisplays, Allies, Pickups, ItemTypes;
        internal int Stages, Charged, Monsters, Bosses, Masters, Identities, Transforms, Projectiles, Effects, Slots, Peers;

        internal static HostSample Capture()
        {
            var result = new HostSample { Stages = -1, Charged = -1 };
            if (!Run.instance)
            {
                return result;
            }

            result.Stages = Run.instance.stageClearCount;
            if (TeleporterInteraction.instance)
            {
                result.Charged = TeleporterInteraction.instance.isCharged ? 1 : 0;
            }

            foreach (CharacterBody body in CharacterBody.readOnlyInstancesList)
            {
                if (!body || !body.healthComponent || !body.healthComponent.alive)
                {
                    continue;
                }

                if (body.isPlayerControlled && body.inventory)
                {
                    // Acquisition entries count item types per player, including
                    // hidden inventory entries. Stacks do not multiply this value.
                    result.ItemTypes += body.inventory.itemAcquisitionOrder.Count;
                }

                if (body.isPlayerControlled && result.PlayerDisplays >= 0)
                {
                    var locator = body.modelLocator;
                    int count = locator && locator.modelTransform
                        ? DisplayCount(locator.modelTransform.GetComponent<CharacterModel>()) : -1;
                    result.PlayerDisplays = count < 0 ? -1 : result.PlayerDisplays + count;
                }

                if (body.isBoss || body.isChampion)
                {
                    result.Bosses++;
                }

                if (body.teamComponent)
                {
                    TeamIndex team = body.teamComponent.teamIndex;
                    if (team == TeamIndex.Player && !body.isPlayerControlled)
                    {
                        result.Allies++;
                    }
                    if (team == TeamIndex.Monster || team == TeamIndex.Void || team == TeamIndex.Lunar)
                    {
                        result.Monsters++;
                    }
                }
            }

            result.Pickups = InstanceTracker.GetInstancesList<GenericPickupController>().Count;
            result.Masters = CharacterMaster.readOnlyInstancesList.Count;
            result.Transforms = CharacterNetworkTransform.readOnlyInstancesList.Count;
            result.Projectiles = InstanceTracker.GetInstancesList<ProjectileController>().Count;
            result.Effects = VFXAttributes.readonlyVFXList.Count;
            result.Slots = (Agents?.GetValue(BaseAI.nodeGraphNavigationSystem) as System.Array)?.Length ?? -1;
            if (NetworkServer.active)
            {
                result.Identities = NetworkServer.objects.Count;
                foreach (var peer in NetworkServer.connections)
                {
                    if (peer != null && peer.isReady && !NetworkServer.localConnections.Contains(peer))
                    {
                        result.Peers++;
                    }
                }
            }

            return result;
        }

        internal void Append(StringBuilder line)
        {
            line.Append(',').Append(Stages).Append(',').Append(Charged).Append(',').Append(Monsters)
                .Append(',').Append(Bosses).Append(',').Append(Masters).Append(',').Append(Identities)
                .Append(',').Append(Transforms).Append(',').Append(Projectiles).Append(',').Append(Effects)
                .Append(',').Append(Slots).Append(',').Append(Peers).Append(',').Append(PlayerDisplays)
                .Append(',').Append(Allies).Append(',').Append(Pickups).Append(',').Append(ItemTypes);
        }
    }
}
