using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using RoR2;
using RoR2.ContentManagement;
using RoR2.Networking;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Networking;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.SceneManagement;

namespace ROR_O
{
    // The first spawn of a monster pays CharacterBody.PreloadAssets: animator, avatar, and skins.
    // The game already does that for the selected non-champion masters, all inside one network message.
    // This spreads the same call across frames. Champions are not in that message; the stage list adds them.
    // Instantiating a prefab and destroying it does not keep that load, and Awake runs again on the real spawn.
    // While a scene is loading the game's own loader refuses the call and would drop a Preload handle on
    // activation, so the fade only starts Addressables loads and does not wait. The game registers them
    // after the stage is in.
    internal sealed class SpawnPrewarm : MonoBehaviour
    {
        // Same gate EffectRuntime uses: a frame that already ran long does not also start a preload.
        private const float HitchFrameSeconds = 0.033f;

        private sealed class PendingMaster
        {
            internal readonly CharacterMaster Master;
            internal readonly AssetLoadAhead Assets = new AssetLoadAhead();
            internal readonly List<AssetReferenceGameObject> Displays = new List<AssetReferenceGameObject>();
            internal readonly int QueuedFrame = Time.frameCount;
            internal bool Incoming;

            internal PendingMaster(CharacterMaster master)
            {
                Master = master;
            }
        }

        private static readonly Queue<PendingMaster> pending = new Queue<PendingMaster>();
        private static readonly Dictionary<CharacterMaster, PendingMaster> queued = new Dictionary<CharacterMaster, PendingMaster>();
        private static readonly HashSet<CharacterMaster> done = new HashSet<CharacterMaster>();
        private static readonly HashSet<string> eliteDisplayPins = new HashSet<string>();
        private static readonly StringBuilder statusBuilder = new StringBuilder(256);

        private static ConfigEntry<bool>? enable;
        private static ConfigEntry<bool>? warmBosses;
        private static ConfigEntry<bool>? skipLongFrames;
        private static ConfigEntry<bool>? showStatus;
        private static ConfigEntry<bool>? logStatus;
        private static ConfigEntry<bool>? lateSpawnImmunity;
        private static float nextLogTime;
        private static float lastStatusRefresh;

        private const float LateSpawnImmunitySeconds = 5f;

        private static int warmedSinceLog;
        private static int stageListed;
        private static int stageQueued;
        private static int bossesListed;
        private static int bossesQueued;
        private static int networkListed;
        private static int networkQueued;
        private static int warmed;
        private static int eliteDisplays;
        private static int missing;
        private static int longSkips;
        private static float lastAttempt;
        private static bool sceneHold;
        private static float lastMs;
        private static float maxMs;
        private static float totalMs;
        private static string lastName = "";
        private static string statusText = "Mob status is not ready yet.";
        private static GUIStyle? statusStyle;

        internal static ConfigEntry<SettingsProfiles.Profile>? Profile { get; private set; }
        internal static ConfigEntry<bool>? EnableEntry => enable;
        internal static ConfigEntry<bool>? WarmBossesEntry => warmBosses;
        internal static ConfigEntry<bool>? SkipLongFramesEntry => skipLongFrames;
        internal static ConfigEntry<bool>? ShowStatusEntry => showStatus;
        internal static ConfigEntry<bool>? LogStatusEntry => logStatus;
        internal static ConfigEntry<bool>? LateSpawnImmunityEntry => lateSpawnImmunity;

        private static bool Enabled => enable?.Value ?? true;

        internal static void Bind(ConfigFile config)
        {
            const string section = "Spawns";

            enable = config.Bind(
                section,
                "Prewarm Stage Spawns",
                true,
                OptionCopy.SpawnPrewarm);

            warmBosses = config.Bind(
                section,
                "Warm Stage Bosses",
                true,
                OptionCopy.WarmBosses);

            skipLongFrames = config.Bind(
                section,
                "Skip Long Frames",
                false,
                OptionCopy.SkipLongFrames);

            showStatus = config.Bind(
                section,
                "Show Mob Status",
                false,
                OptionCopy.MobStatus);

            logStatus = config.Bind(
                section,
                "Log Mob Status",
                false,
                OptionCopy.MobLog);

            lateSpawnImmunity = config.Bind(
                section,
                "Late Spawn Immunity",
                false,
                OptionCopy.LateImmunity);

            Profile = SettingsProfiles.Begin(config, section, OptionCopy.SpawnProfile);
            SettingsProfiles.Add(enable, true, true, true);
            SettingsProfiles.Add(warmBosses, true, true, false);
            SettingsProfiles.Add(skipLongFrames, true, false, true);
            SettingsProfiles.End();
        }

        private static void LogStatus()
        {
            RefreshStatus();
            RORO.GlobalLogger?.LogInfo(statusText.Replace('\n', ' '));
        }

        private static bool Enqueue(CharacterMaster master, bool incoming = false)
        {
            if (!master || (!incoming && done.Contains(master)))
            {
                return false;
            }

            if (queued.TryGetValue(master, out PendingMaster? existing))
            {
                existing.Incoming |= incoming;
                return false;
            }

            var item = new PendingMaster(master) { Incoming = incoming };
            queued.Add(master, item);
            pending.Enqueue(item);
            CollectAssets(item);
            return true;
        }

        private void OnEnable()
        {
            Stage.onStageStartGlobal += OnStageStart;
            SceneManager.sceneLoaded += OnSceneLoaded;
            Run.onRunDestroyGlobal += OnRunDestroy;
        }

        private void OnDisable()
        {
            Stage.onStageStartGlobal -= OnStageStart;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            Run.onRunDestroyGlobal -= OnRunDestroy;
            ResetQueue();
        }

        private static void OnRunDestroy(Run run)
        {
            ResetQueue();
            eliteDisplayPins.Clear();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single)
            {
                return;
            }

            // Elite display pins are held to run end. Outside a run they may already be
            // released, so the next run must be allowed to request them again.
            if (!Run.instance)
            {
                eliteDisplayPins.Clear();
            }

            // Retain the actual in-flight reads for masters requested during FadeToBlack.
            ResetQueue(keepIncoming: Enabled);
        }

        private static void ResetQueue(bool keepIncoming = false)
        {
            int count = pending.Count;
            for (int i = 0; i < count; i++)
            {
                PendingMaster item = pending.Dequeue();
                if (keepIncoming && item.Incoming && item.Master)
                {
                    item.Incoming = false;
                    pending.Enqueue(item);
                    continue;
                }

                queued.Remove(item.Master);
                item.Assets.Release();
            }

            done.Clear();
            warmedSinceLog = 0;
            stageListed = 0;
            stageQueued = 0;
            bossesListed = 0;
            bossesQueued = 0;
            networkListed = 0;
            networkQueued = 0;
            warmed = 0;
            eliteDisplays = 0;
            missing = 0;
            longSkips = 0;
            lastAttempt = Time.unscaledTime;
            sceneHold = false;
            lastMs = 0f;
            maxMs = 0f;
            totalMs = 0f;
            lastName = "";
        }

        private void OnStageStart(Stage stage)
        {
            if (!Enabled || stage == null)
            {
                return;
            }

            CollectSelectedMasters();
        }

        private void Update()
        {
            MaybeLogStatus();
            if (!Enabled && pending.Count > 0)
            {
                ResetQueue();
            }

            if (!Enabled || LoadingPhase.IsStartupSplash(SceneManager.GetActiveScene().name))
            {
                sceneHold = false;
                return;
            }

            // Loads start when the master is queued. The game's PreloadAssets refuses to run
            // during the fade and, once the stage is in, waits if the read is not finished.
            // Registration waits until that read is done, and never on the frame that started it.
            bool loading = LoadingPhase.IsLoading;
            sceneHold = loading && pending.Count > 0;
            // A machine below 30 FPS must still make progress.
            bool longFrame = !loading && skipLongFrames?.Value == true && Time.unscaledDeltaTime > HitchFrameSeconds;
            if (longFrame && Time.unscaledTime - lastAttempt < 0.5f)
            {
                longSkips++;
                return;
            }

            lastAttempt = Time.unscaledTime;
            int budget = longFrame ? 1 : WarmPaceSettings.MastersPerFrame;
            long frameStart = Stopwatch.GetTimestamp();
            int processed = 0;
            if (!loading)
            {
                int remaining = pending.Count;
                while (processed < budget && remaining-- > 0 && !LoadingPhase.BudgetExpired(frameStart, processed))
                {
                    PendingMaster item = pending.Dequeue();
                    CharacterMaster master = item.Master;
                    if (master && (item.QueuedFrame == Time.frameCount || !item.Assets.IsSettled()))
                    {
                        pending.Enqueue(item);
                        continue;
                    }

                    queued.Remove(master);
                    if (!master)
                    {
                        item.Assets.Release();
                        missing++;
                        continue;
                    }

                    WarmOne(item);
                    processed++;
                }
            }

            AssetLoadAhead.Pump(frameStart, processed);
            PublishProgress();

            if (loading || pending.Count > 0)
            {
                return;
            }

            if (warmedSinceLog > 0)
            {
                RORO.GlobalLogger?.LogInfo($"Stage spawn prewarm finished: {warmedSinceLog} masters.");
                warmedSinceLog = 0;
            }
        }

        private static void MaybeLogStatus()
        {
            if (logStatus?.Value != true)
            {
                nextLogTime = 0f;
                return;
            }

            float now = Time.unscaledTime;
            if (nextLogTime != 0f && now < nextLogTime)
            {
                return;
            }

            nextLogTime = now + 1f;
            LogStatus();
        }

        private void OnGUI()
        {
            if (showStatus?.Value != true)
            {
                return;
            }

            if (Time.unscaledTime - lastStatusRefresh >= 0.5f)
            {
                lastStatusRefresh = Time.unscaledTime;
                RefreshStatus();
            }

            if (statusStyle == null)
            {
                statusStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 14,
                    wordWrap = false
                };
                statusStyle.normal.textColor = Color.white;
            }

            float top = 16f + LoadingProgressView.BlockHeight;
            if (EffectRuntime.ShowStatusEntry?.Value == true)
            {
                top += 110f;
            }

            GUI.Label(new Rect(16f, top, 760f, 160f), statusText, statusStyle);
        }

        private static void WarmOne(PendingMaster item)
        {
            CharacterMaster master = item.Master;
            long started = Stopwatch.GetTimestamp();
            done.Add(master);
            long preloaded;
            try
            {
                master.PreloadAssets();
                preloaded = Stopwatch.GetTimestamp();
                PinEliteDisplays(item.Displays);
            }
            finally
            {
                item.Assets.Release();
            }

            long finished = Stopwatch.GetTimestamp();
            if (HitchProbes.Armed)
            {
                HitchProbes.Add(HitchProbes.Id.Prewarm, preloaded - started);
                HitchProbes.Add(HitchProbes.Id.ElitePin, finished - preloaded);
            }

            float ms = (float)((finished - started) * 1000d / Stopwatch.Frequency);
            lastMs = ms;
            totalMs += ms;
            if (ms > maxMs)
            {
                maxMs = ms;
            }

            lastName = master.name;
            warmed++;
            warmedSinceLog++;
        }

        private static void PublishProgress()
        {
            int left = pending.Count;
            int total = warmed + left;
            // Nothing queued and nothing warmed. Publishing 0/0 still creates the lines, and a
            // line at zero that is not working stays on screen. The menu was showing that.
            if (total <= 0)
            {
                return;
            }

            LoadingProgress.Set("Mobs", warmed, total, left > 0);
            if (eliteDisplays > 0)
            {
                LoadingProgress.Set("Elite displays", warmed, total, left > 0);
            }
        }

        private static void CollectReference<T>(AssetOrDirectReference<T>? reference, AssetLoadAhead assets) where T : UnityEngine.Object
        {
            if (reference?.address != null && !reference.IsLoaded())
            {
                assets.Add(reference.address);
            }
        }

        // Snapshot the game's preload walk once. Release exactly these references even if the
        // game loads one independently or the master is destroyed before registration.
        private static void CollectAssets(PendingMaster item)
        {
            AssetLoadAhead assets = item.Assets;
            GameObject? bodyPrefab = item.Master.bodyPrefab;
            if (!bodyPrefab || !bodyPrefab.TryGetComponent(out ModelLocator? locator) || locator == null || !locator.modelTransform)
            {
                return;
            }

            if (locator.modelTransform.TryGetComponent(out ModelSkinController? skins) && skins != null)
            {
                CollectReference(skins.animatorControllerRef, assets);
                CollectReference(skins.avatarRef, assets);

                SkinDef[]? skinDefs = skins.skins;
                if (skinDefs != null)
                {
                    for (int i = 0; i < skinDefs.Length; i++)
                    {
                        SkinDef? skin = skinDefs[i];
                        SkinDef.RuntimeSkin? runtime = skin ? skin.runtimeSkin : null;
                        if (runtime == null)
                        {
                            continue;
                        }

                        foreach (SkinDef.MeshReplacementTemplate template in runtime.meshReplacementTemplates)
                        {
                            CollectReference(template.meshReference, assets);
                        }

                        foreach (SkinDef.RendererInfoTemplate template in runtime.rendererInfoTemplates)
                        {
                            CollectReference(template.materialReference, assets);
                        }

                        foreach (SkinDef.GhostReplacementTemplate template in runtime.ghostReplacementTemplates)
                        {
                            CollectReference(template.ghostReference, assets);
                        }

                        foreach (SkinDef.GameObjectActivationTemplate template in runtime.gameObjectActivationTemplates)
                        {
                            CollectReference(template.prefabReference, assets);
                        }
                    }
                }
            }

            if (!EliteCatalog.availability.available)
            {
                return;
            }

            if (!locator.modelTransform.TryGetComponent(out CharacterModel? model) || model == null || !model.itemDisplayRuleSet)
            {
                return;
            }

            ItemDisplayRuleSet ruleSet = model.itemDisplayRuleSet;
            foreach (EliteIndex eliteIndex in EliteCatalog.eliteList)
            {
                EliteDef? eliteDef = EliteCatalog.GetEliteDef(eliteIndex);
                if (eliteDef == null || !eliteDef.eliteEquipmentDef || !eliteDef.IsAvailable())
                {
                    continue;
                }

                DisplayRuleGroup group = ruleSet.GetEquipmentDisplayRuleGroup(eliteDef.eliteEquipmentDef.equipmentIndex);
                if (group.rules == null)
                {
                    continue;
                }

                for (int i = 0; i < group.rules.Length; i++)
                {
                    AssetReferenceGameObject? address = group.rules[i].followerPrefabAddress;
                    if (address != null && address.RuntimeKeyIsValid() && !eliteDisplayPins.Contains(address.RuntimeKey.ToString()))
                    {
                        item.Displays.Add(address);
                        assets.Add(address);
                    }
                }
            }
        }

        // An elite is equipment on an ordinary spawn, so there is no elite master to preload.
        // What the first elite spawn does pay is instantiating that body's display for the
        // elite equipment. Pinning the display prefabs in every available elite rule of this
        // body turns that spawn-time WaitForCompletion into a load that already happened.
        // Pins are run-scoped and each address is requested once per run.
        private static void PinEliteDisplays(List<AssetReferenceGameObject> displays)
        {
            foreach (AssetReferenceGameObject address in displays)
            {
                string key = address.RuntimeKey.ToString();
                if (!eliteDisplayPins.Add(key))
                {
                    continue;
                }

                AsyncOperationHandle<GameObject> handle = EffectPools.PinAddress(new AssetReferenceT<GameObject>(address.AssetGUID));
                if (!handle.IsValid())
                {
                    eliteDisplayPins.Remove(key);
                    continue;
                }

                eliteDisplays++;
            }
        }

        private static void CollectSelectedMasters()
        {
            ClassicStageInfo? info = ClassicStageInfo.instance;
            WeightedSelection<DirectorCard>? selection = info ? info.monsterSelection : null;
            if (selection == null)
            {
                return;
            }

            bool bosses = warmBosses?.Value ?? true;
            int count = selection.Count;
            for (int i = 0; i < count; i++)
            {
                DirectorCard? card = selection.choices[i].value;
                SpawnCard? spawnCard = card != null ? card.GetSpawnCard() : null;
                GameObject? prefab = spawnCard != null ? spawnCard.prefab : null;
                if (prefab == null || !prefab.TryGetComponent(out CharacterMaster? master) || master == null)
                {
                    continue;
                }

                stageListed++;
                if (IsChampion(master))
                {
                    bossesListed++;
                    if (bosses && Enqueue(master))
                    {
                        bossesQueued++;
                    }

                    continue;
                }

                if (Enqueue(master))
                {
                    stageQueued++;
                }
            }
        }

        // isChampion is the body flag the game's own master preload skips. On a prefab, isBoss is
        // false because that property reads the live master, which a prefab does not have.
        private static bool IsChampion(CharacterMaster master)
        {
            GameObject? bodyPrefab = master.bodyPrefab;
            if (!bodyPrefab || !bodyPrefab.TryGetComponent(out CharacterBody body))
            {
                return false;
            }

            return body.isChampion;
        }

        private static void RefreshStatus()
        {
            int left = pending.Count;
            int stageBodies = stageListed - bossesListed;
            if (stageBodies < 0)
            {
                stageBodies = 0;
            }

            statusBuilder.Clear();
            statusBuilder.Append(Enabled ? "Mobs on" : "Mobs off");
            statusBuilder.Append("  warmed ").Append(warmed);
            statusBuilder.Append("  left ").Append(left);
            statusBuilder.Append("  missing ").Append(missing);
            statusBuilder.Append("\nStage list ").Append(stageBodies).Append(" added ").Append(stageQueued);
            statusBuilder.Append("  bosses ").Append(bossesListed).Append(" added ").Append(bossesQueued);
            statusBuilder.Append("  elite displays pinned ").Append(eliteDisplays);
            statusBuilder.Append("  network list ").Append(networkListed).Append(" added ").Append(networkQueued);
            statusBuilder.Append("\nPace ").Append(WarmPaceSettings.Current);
            statusBuilder.Append("  per frame ").Append(WarmPaceSettings.MastersPerFrame);
            statusBuilder.Append("  skip long ").Append(skipLongFrames?.Value == true ? "on" : "off");
            statusBuilder.Append("  long skips ").Append(longSkips);
            if (sceneHold)
            {
                statusBuilder.Append("  scene loading");
            }

            statusBuilder.Append("\nLast ");
            statusBuilder.Append(lastName.Length == 0 ? "none" : lastName);
            statusBuilder.Append(' ');
            AppendTenths(statusBuilder, lastMs);
            statusBuilder.Append(" ms  max ");
            AppendTenths(statusBuilder, maxMs);
            statusBuilder.Append("  avg ");
            AppendTenths(statusBuilder, warmed > 0 ? totalMs / warmed : 0f);
            if (left > 0 && pending.Peek().Master)
            {
                statusBuilder.Append("  next ").Append(pending.Peek().Master.name);
            }

            statusText = statusBuilder.ToString();
        }

        private static void AppendTenths(StringBuilder builder, float value)
        {
            int tenths = (int)(value * 10f + 0.5f);
            if (tenths < 0)
            {
                tenths = 0;
            }

            builder.Append(tenths / 10);
            builder.Append('.');
            builder.Append(tenths % 10);
        }

        [HarmonyPatch(typeof(NetworkPreloadManager), "PreloadRequestedMastersCache")]
        private static class SliceNetworkMasterPreload
        {
            private static HashSet<MasterCatalog.MasterIndex>? requestedMasters;
            private static bool missingFieldLogged;

            private static bool Prefix()
            {
                if (!Enabled)
                {
                    return true;
                }

                HashSet<MasterCatalog.MasterIndex>? cache = RequestedMasters();
                if (cache == null)
                {
                    return true;
                }

                foreach (MasterCatalog.MasterIndex index in cache)
                {
                    networkListed++;
                    GameObject prefab = MasterCatalog.GetMasterPrefab(index);
                    if (prefab && prefab.TryGetComponent(out CharacterMaster master) && Enqueue(master, LoadingPhase.IsLoading))
                    {
                        networkQueued++;
                    }
                }

                cache.Clear();
                return false;
            }

            private static HashSet<MasterCatalog.MasterIndex>? RequestedMasters()
            {
                if (requestedMasters != null)
                {
                    return requestedMasters;
                }

                FieldInfo? field = AccessTools.Field(typeof(NetworkPreloadManager), "requestedMasterPreloadsCache");
                if (field == null)
                {
                    if (!missingFieldLogged)
                    {
                        missingFieldLogged = true;
                        RORO.GlobalLogger?.LogWarning("Stage spawn prewarm could not find the game's master preload list. The game will preload those masters in one frame.");
                    }

                    return null;
                }

                requestedMasters = (HashSet<MasterCatalog.MasterIndex>)field.GetValue(null);
                return requestedMasters;
            }
        }

        // The game parks the master list while the scene is still loading and only calls
        // PreloadRequestedMastersCache once the load is done, which wastes the whole window.
        // During loading, run the cache through the slicing prefix above right away; the
        // parked subscription later finds an empty cache and does nothing.
        [HarmonyPatch(typeof(NetworkPreloadManager), "HandleMasterPreloadMessage")]
        private static class UseLoadingWindowForMasterList
        {
            private static MethodInfo? preloadCache;
            private static bool missingMethodLogged;

            private static void Postfix()
            {
                if (!Enabled || !LoadingPhase.IsLoading)
                {
                    return;
                }

                if (preloadCache == null)
                {
                    preloadCache = AccessTools.Method(typeof(NetworkPreloadManager), "PreloadRequestedMastersCache");
                    if (preloadCache == null)
                    {
                        if (!missingMethodLogged)
                        {
                            missingMethodLogged = true;
                            RORO.GlobalLogger?.LogWarning("Stage spawn prewarm could not start the master preload during loading; it will run after the stage loads.");
                        }

                        return;
                    }
                }

                preloadCache.Invoke(null, null);
            }
        }

        // Stage entry goes through RespawnCharacter and grants no buff. The 3 second Immune
        // buff exists only on revive respawns. This adds 5 seconds for every player whose
        // body is not the listen host's, and it runs on the server because AddTimedBuff
        // from the joining client would not be authoritative.
        [HarmonyPatch(typeof(Stage), nameof(Stage.RespawnCharacter))]
        private static class GrantLateSpawnImmunity
        {
            private static void Postfix(CharacterMaster characterMaster)
            {
                if (lateSpawnImmunity?.Value != true || !NetworkServer.active || !characterMaster)
                {
                    return;
                }

                PlayerCharacterMasterController? player = characterMaster.playerCharacterMasterController;
                if (!player || !player.networkUser || player.networkUser.isLocalPlayer)
                {
                    return;
                }

                CharacterBody? body = characterMaster.GetBody();
                if (!body)
                {
                    return;
                }

                long started = HitchProbes.Armed ? Stopwatch.GetTimestamp() : 0L;
                body.AddTimedBuff(RoR2Content.Buffs.Immune, LateSpawnImmunitySeconds);
                HitchProbes.Note(HitchProbes.Id.SpawnImmunity, started);
            }
        }
    }
}
