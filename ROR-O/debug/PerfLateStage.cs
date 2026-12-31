#if DEBUG
// Experimental Dev stand only. Use a disposable offline run and the player's real
// Inventory, teleporter state machine, HUD and server-side ScrapperController.
using System;
using System.IO;
using RoR2;
using RoR2.UI;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Networking;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace ROR_O
{
    internal static class PerfLateStage
    {
        private static bool active, loaded, inventoryAdded, requestedScrap;
        private static int originalSync, originalRate, taken;
        private static CharacterBody? player;
        private static ScrapperController? scrapper;
        private static AsyncOperationHandle<GameObject> prefab;
        private static bool created;
        private static readonly CharacterMaster?[] drones = new CharacterMaster?[12];
        private static readonly GenericPickupController?[] pickups = new GenericPickupController?[24];
        private static string row = "";

        internal static bool IsRow(string id) => id.StartsWith("late-", StringComparison.Ordinal);
        internal static bool HideHud { get; private set; }

        internal static void Begin(string id)
        {
            if (!IsRow(id))
            {
                Stop();
                return;
            }

            row = id;
            if (active) return;
            originalSync = QualitySettings.vSyncCount;
            originalRate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            HUD.shouldHudDisplay += ShouldDisplay;
            active = true;
        }

        private static void ShouldDisplay(HUD hud, ref bool show)
        {
            if (HideHud) show = false;
        }

        internal static void ToggleHud(bool hide) => HideHud = hide;

        internal static bool Advance(Run run)
        {
            if (!active || loaded || row == "late-early") return false;
            RequireLocal();
            run.NetworkstageClearCount = 9;
            run.SetRunStopwatch(3900f);
            loaded = true;
            return true;
        }

        private static void RequireLocal()
        {
            if (!NetworkServer.active || !NetworkServer.localClientActive || HostSample.Capture().Peers != 0)
                throw new InvalidOperationException("Late-stage scenario requires a disposable local host");
        }

        internal static void SetUp(Transform transform)
        {
            RequireLocal();
            player = transform.GetComponent<CharacterBody>();
            if (!player || !player!.inventory || !TeleporterInteraction.instance)
                throw new InvalidOperationException("Missing survivor, inventory or teleporter");
            var teleporter = TeleporterInteraction.instance;
            if (!teleporter.isCharged)
            {
                teleporter.holdoutZoneController.RaiseCharge(1f);
                teleporter.mainStateMachine.SetNextState(new TeleporterInteraction.ChargedState());
            }

            if (!scrapper)
            {
                if (!prefab.IsValid())
                    prefab = Addressables.LoadAssetAsync<GameObject>("RoR2/Base/Scrapper/Scrapper.prefab");
                var instance = Object.Instantiate(prefab.WaitForCompletion(),
                    player.footPosition + transform.forward * 3f, Quaternion.identity);
                scrapper = instance.GetComponent<ScrapperController>();
                NetworkServer.Spawn(instance);
                created = true;
            }

            if (!inventoryAdded && row != "late-early" && row != "late-empty")
            {
                Populate(player.inventory);
                inventoryAdded = true;
            }

            if ((row == "late-drones" || row == "late-loot") && !drones[0]) SpawnAllies(player);
            if (row == "late-loot") SpawnItems(player);
        }

        private static void SpawnAllies(CharacterBody body)
        {
            var names = new[] { "Drone1Master", "Drone2Master", "DroneMissileMaster" };
            for (int i = 0; i < drones.Length; i++)
            {
                foreach (var master in MasterCatalog.allMasters)
                {
                    if (!master || master.name != names[i % names.Length]) continue;
                    drones[i] = new MasterSummon
                    {
                        masterPrefab = master.gameObject,
                        summonerBodyObject = body.gameObject,
                        teamIndexOverride = TeamIndex.Player,
                        ignoreTeamMemberLimit = true,
                        useAmbientLevel = true,
                        rotation = Quaternion.identity,
                        position = body.corePosition + Vector3.up * 4f + Quaternion.Euler(0f, 30f * i, 0f) * Vector3.forward * 9f
                    }.Perform();
                    break;
                }
            }
        }

        private static void SpawnItems(CharacterBody body)
        {
            int n = 0;
            for (int i = 0; i < ItemCatalog.itemCount && n < pickups.Length; i++)
            {
                var def = ItemCatalog.GetItemDef((ItemIndex)i);
                if (!def || def.hidden || body.inventory.GetItemCountPermanent(def.itemIndex) == 0) continue;
                Vector3 position = body.footPosition + Quaternion.Euler(0f, n * 15f, 0f) * Vector3.forward * (6f + n % 4 * 2f);
                if (Physics.Raycast(position + Vector3.up * 10f, Vector3.down, out var hit, 32f, LayerIndex.world.mask, QueryTriggerInteraction.Ignore))
                    position = hit.point;
                pickups[n++] = GenericPickupController.CreatePickup(new GenericPickupController.CreatePickupInfo
                {
                    position = position + Vector3.up * 0.8f,
                    rotation = Quaternion.identity,
                    pickup = new UniquePickup(PickupCatalog.FindPickupIndex(def.itemIndex))
                });
            }
        }

        private static void Populate(Inventory inventory)
        {
            int common = 0, uncommon = 0, rare = 0;
            for (int i = 0; i < ItemCatalog.itemCount; i++)
            {
                var def = ItemCatalog.GetItemDef((ItemIndex)i);
                if (!def || def.hidden || !def.canRemove || !Run.instance.IsItemAvailable(def.itemIndex)) continue;
                int count;
                if (def.tier == ItemTier.Tier1 && common < 30) { common++; count = 5; }
                else if (def.tier == ItemTier.Tier2 && uncommon < 30) { uncommon++; count = 2; }
                else if (def.tier == ItemTier.Tier3 && rare < 10) { rare++; count = 1; }
                else continue;
                inventory.GiveItemPermanent(def.itemIndex, count);
            }
        }

        internal static void Check(string id, TextWriter writer)
        {
            RequireLocal();
            if (HUD.readOnlyInstanceList.Count == 0 || !scrapper)
                throw new InvalidOperationException("Missing HUD or scrapper");
            writer.WriteLine($"check {id} passed, {State(id)}");
        }

        internal static void Pump(bool recording)
        {
            if (!recording || row != "late-scrap" || requestedScrap || !player || !scrapper) return;
            requestedScrap = true;
            RequireLocal();
            var inventory = player!.inventory;
            for (int i = 0; i < ItemCatalog.itemCount; i++)
            {
                var def = ItemCatalog.GetItemDef((ItemIndex)i);
                if (!def || def.tier != ItemTier.Tier1 || inventory.GetItemCountPermanent(def.itemIndex) < 2) continue;
                var scrapItem = def.itemIndex;
                int before = inventory.GetItemCountPermanent(scrapItem);
                scrapper!.AssignPotentialInteractor(player.GetComponent<Interactor>());
                scrapper.BeginScrapping(new UniquePickup(PickupCatalog.FindPickupIndex(scrapItem)));
                taken = before - inventory.GetItemCountPermanent(scrapItem);
                break;
            }
        }

        internal static string State(string id)
        {
            var s = HostSample.Capture();
            var inventory = player!.inventory;
            int kinds = 0, count = 0;
            for (int i = 0; i < ItemCatalog.itemCount; i++)
            {
                var def = ItemCatalog.GetItemDef((ItemIndex)i);
                if (!def || def.hidden) continue;
                int stacks = inventory.GetItemCountPermanent(def.itemIndex);
                if (stacks > 0) { kinds++; count += stacks; }
            }

            bool visible = HUD.readOnlyInstanceList.Count > 0 && HUD.readOnlyInstanceList[0].mainUIPanel.activeInHierarchy;
            int allies = 0, loot = 0;
            foreach (var drone in drones) if (drone && drone!.GetBody()) allies++;
            foreach (var pickup in pickups) if (pickup) loot++;
            var result = $"clears={s.Stages}, charged={s.Charged}, monsters={s.Monsters}, bosses={s.Bosses}, items={count}, types={kinds}, displays={s.PlayerDisplays}, hud={visible}, scrapped={taken}, drones={allies}, drops={loot}, net={s.Identities}, masters={s.Masters}, vfx={s.Effects}, projectiles={s.Projectiles}";
            if (s.Charged != 1 || s.Monsters != 0 || s.Bosses != 0 || (id != "late-early" && s.Stages != 10)
                || visible == HideHud || (inventoryAdded ? kinds < 40 || count < 130 : kinds > 2)
                || ((id == "late-drones" || id == "late-loot") && allies != drones.Length)
                || (id == "late-loot" && loot != pickups.Length)
                || (requestedScrap && taken == 0)) throw new InvalidOperationException(result);
            return result;
        }

        internal static void Stop()
        {
            if (!active) return;
            HUD.shouldHudDisplay -= ShouldDisplay;
            HideHud = false;
            QualitySettings.vSyncCount = originalSync;
            Application.targetFrameRate = originalRate;
            if (NetworkServer.active)
            {
                foreach (var pickup in pickups) if (pickup) NetworkServer.Destroy(pickup!.gameObject);
                foreach (var drone in drones)
                {
                    if (!drone) continue;
                    var body = drone!.GetBody();
                    if (body) NetworkServer.Destroy(body.gameObject);
                    if (drone) NetworkServer.Destroy(drone.gameObject);
                }
            }
            Array.Clear(pickups, 0, pickups.Length);
            Array.Clear(drones, 0, drones.Length);
            if (created && scrapper && NetworkServer.active) NetworkServer.Destroy(scrapper!.gameObject);
            if (prefab.IsValid()) Addressables.Release(prefab);
            player = null;
            scrapper = null;
            row = "";
            taken = 0;
            created = loaded = active = inventoryAdded = requestedScrap = false;
        }
    }
}
#endif
