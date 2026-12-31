#if DEBUG
// Dev-only. A published mod must not enable cheats, host a server, or spawn a stress crowd.
using System;
using System.Collections.Generic;
using System.Reflection;
using EntityStates;
using System.Text;
using RoR2;
using RoR2.Projectile;
using RoR2.UI;
using RoR2.UI.SkinControllers;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ROR_O
{
    // Automatic travel and the per-system load. Spawn commands are not registered in this
    // game build: DevCheatMenu submits create_master and give_item, and nothing handles them.
    // Masters come from MasterSummon. The first stage of a run comes from run_scene_override.
    internal static class PerfAutotestLoad
    {
        private const int SpawnsPerFrame = 4;
        private const int ProjectilesPerFrame = 4;
        private const int EffectsPerFrame = 8;
        private const int DamageNumbersPerFrame = 40;
        private const int PlanCapacity = 128;
        private const int HeavyCount = 100;

        private const int Flamebreath = 0;
        private const int Clap = 1;
        private const int GroundSwipe = 2;
        private const int SeekingBomb = 3;
        private const int JellyBarrage = 4;
        private const int SwipeForward = 5;
        private const int GroundLight = 6;
        private const int Flamethrower = 7;
        private const int ChargeFist = 8;
        private const int ToolbotDash = 9;
        private const int KineticAura = 10;
        private const int OverloadSpike = 11;

        private enum Step
        {
            Idle,
            Cheats,
            Decide,
            Host,
            WaitPregame,
            WaitQuiet,
            WaitScene,
            WaitBody,
            Settle,
            Spawn,
            Arm,
        }

        private enum Rig
        {
            None,
            Combat,
            Bones,
            Ik,
            Light,
        }

        [Flags]
        private enum Stimulus
        {
            None = 0,
            Projectiles = 1,
            Effects = 2,
            DamageNumbers = 4,
            Chat = 8,
            Inventory = 16,
            Labels = 32,
            Raycast = 64,
            Survivors = 128,
            Morgue = 256,
            States = 512,
        }

        private struct ArmedAttack
        {
            public EntityStateMachine Machine;
            public int Kind;
            public int Cooldown;
        }

        private static readonly CharacterMaster[] spawned = new CharacterMaster[PlanCapacity];
        private static readonly int[] spawnedState = new int[PlanCapacity];
        private static readonly bool[] spawnedArmed = new bool[PlanCapacity];
        private static readonly GameObject[] planPrefab = new GameObject[PlanCapacity];
        private static readonly int[] planState = new int[PlanCapacity];
        private static readonly bool[] planFar = new bool[PlanCapacity];
        private static readonly GameObject[] projectilePrefabs = new GameObject[8];
        private static readonly GameObject[] best = new GameObject[6];
        private static readonly int[] bestScore = new int[6];
        private static readonly ArmedAttack[] armed = new ArmedAttack[32];
        private static readonly string[] chatLines = new string[8];
        private static readonly StringBuilder noteBuilder = new StringBuilder(280);
        private static readonly MorgueManager.HistoryFileInfo[] history = new MorgueManager.HistoryFileInfo[32];

        private static bool hooked;
        private static bool typesFound;
        private static bool itemsReady;
        private static bool removingItem;
        private static bool waitingForLoad;
        private static bool arrived;
        private static bool record;
        private static bool ready;
        private static bool failed;
        private static bool runRequested;
        private static bool hostRequested;
        private static bool disconnectRequested;
        private static bool protectedRun;
        private static Step step;
        private static Rig rig;
        private static Rig builtRig;
        private static Stimulus stimulus;
        private static SceneDef? sceneDef;
        private static string requestedScene = "";
        private static string status = "";
        private static string noteText = "";
        private static string builtScene = "";
        private static Type? boneType;
        private static Type? ikType;
        private static PerfSystem current = null!;
        private static int spawnedCount;
        private static int planCount;
        private static int planCursor;
        private static int projectileCount;
        private static int armedCount;
        private static int missingMasters;
        private static int settleLeft;
        private static int armWait;
        private static int shot;
        private static int chatCursor;
        private static int itemCooldown;
        private static int historyCount;
        private static float deadline;
        private static float catalogWaitStart;
        private static Vector3 anchor;
        private static Transform? player;
        private static GameObject? effectPrefab;
        private static EffectData? effectData;
        private static FireProjectileInfo fire;
        private static ItemDef? toggleItem;
        private static Inventory? playerInventory;
        private static ButtonSkinController[] buttons = Array.Empty<ButtonSkinController>();
        private static TextMeshProUGUI[] styleLabels = Array.Empty<TextMeshProUGUI>();
        private static UISkinData.TextStyle[] styleValues = Array.Empty<UISkinData.TextStyle>();
        private static bool[] styleAlignment = Array.Empty<bool>();
        private static bool[] styleReady = Array.Empty<bool>();
        private static GraphicRaycaster[] raycasters = Array.Empty<GraphicRaycaster>();
        private static PointerEventData? pointer;
        private static readonly System.Collections.Generic.List<RaycastResult> raycastResults = new System.Collections.Generic.List<RaycastResult>(64);

        static PerfAutotestLoad()
        {
            for (int i = 0; i < chatLines.Length; i++)
            {
                chatLines[i] = "perf " + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        internal static bool Record => record;

        internal static bool Ready => ready;

        internal static bool Failed => failed;

        internal static string Status => status;

        internal static string Note => noteText;

        internal static bool SceneMatches => requestedScene.Length == 0 || Here();

        internal static int LiveBodies()
        {
            int count = 0;
            for (int i = 0; i < spawnedCount; i++)
            {
                CharacterMaster master = spawned[i];
                if (master && master.GetBody())
                {
                    count++;
                }
            }

            return count;
        }

        internal static bool NeedsCrowd => rig == Rig.Bones || rig == Rig.Ik || rig == Rig.Combat;

        private static void EnsureHooks()
        {
            if (hooked)
            {
                return;
            }

            hooked = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        internal static void Begin(PerfSystem system)
        {
            EnsureHooks();
            current = system;
            PerfLateStage.Begin(system.Id);
            PerfHostChecks.Begin(system.Id);
            requestedScene = system.Scene ?? "";
            sceneDef = requestedScene.Length == 0 ? null : SceneCatalog.FindSceneDef(requestedScene);
            rig = RigFor(system);
            stimulus = StimulusFor(system.Id);
            ready = false;
            failed = false;
            record = false;
            arrived = false;
            waitingForLoad = false;
            runRequested = false;
            hostRequested = false;
            disconnectRequested = false;
            protectedRun = false;
            catalogWaitStart = 0f;
            noteText = "";
            status = "Preparing " + system.Id + ".";
            step = Step.Cheats;
            deadline = Time.unscaledTime + 20f;
        }

        internal static void Stop(bool leaveHost)
        {
            PerfLateStage.Stop();
            if (hooked)
            {
                SceneManager.sceneLoaded -= OnSceneLoaded;
                hooked = false;
            }

            stimulus = Stimulus.None;
            player = null;
            playerInventory = null;
            itemsReady = false;
            toggleItem = null;
            removingItem = false;
            step = Step.Idle;
            ready = false;
            failed = false;
            record = false;
            waitingForLoad = false;
            if (leaveHost)
            {
                ClearSpawnedReferences();
                Submit("disconnect");
            }
            else
            {
                KillSpawned();
            }

            missingMasters = 0;
            Array.Clear(armed, 0, armed.Length);
            Array.Clear(history, 0, historyCount);
            historyCount = 0;
            pointer = null;
            raycastResults.Clear();
            buttons = Array.Empty<ButtonSkinController>();
            styleLabels = Array.Empty<TextMeshProUGUI>();
            styleValues = Array.Empty<UISkinData.TextStyle>();
            raycasters = Array.Empty<GraphicRaycaster>();
        }

        internal static void Tick()
        {
            if (ready || failed || step == Step.Idle)
            {
                return;
            }

            try
            {
                TickStep();
            }
            catch (Exception exception)
            {
                Fail(exception.GetType().Name + ": " + exception.Message);
            }
        }

        private static void TickStep()
        {
            switch (step)
            {
                case Step.Cheats:
                    if (NetworkClient.active && !NetworkServer.active)
                    {
                        Fail("connected to a remote server");
                        return;
                    }

                    EnableCheats();
                    step = Step.Decide;
                    break;
                case Step.Decide:
                    Decide();
                    break;
                case Step.Host:
                    Submit("host 0");
                    hostRequested = true;
                    status = "Hosting a local server.";
                    step = Step.WaitPregame;
                    deadline = Time.unscaledTime + 40f;
                    break;
                case Step.WaitPregame:
                    if (PreGameController.instance || Run.instance)
                    {
                        step = Step.Decide;
                        break;
                    }

                    if (TimedOut())
                    {
                        Fail("lobby did not come up");
                    }

                    break;
                case Step.WaitQuiet:
                    if (!SessionActive())
                    {
                        step = Step.Decide;
                        break;
                    }

                    if (TimedOut())
                    {
                        Fail("session did not close");
                    }

                    break;
                case Step.WaitScene:
                    if (!arrived)
                    {
                        if (TimedOut())
                        {
                            Fail("scene did not load");
                        }

                        break;
                    }

                    arrived = false;
                    waitingForLoad = false;
                    ProtectRun();
                    if (current.Kind == PerfSampleKind.StageLoad)
                    {
                        Finish("stage load");
                        break;
                    }

                    if (rig == Rig.None && !PerfLateStage.IsRow(current.Id) && current.Id != "host-before" && current.Id != "host-after" && current.Id != "host-items")
                    {
                        settleLeft = 45;
                        step = Step.Settle;
                        status = "Waiting for the menu.";
                        break;
                    }

                    step = Step.WaitBody;
                    deadline = Time.unscaledTime + 30f;
                    status = "Waiting for the player body.";
                    break;
                case Step.WaitBody:
                    if (TryAnchor(out anchor, out player))
                    {
                        ProtectRun();
                        if (PerfLateStage.Advance(Run.instance))
                        {
                            waitingForLoad = true;
                            arrived = false;
                            step = Step.WaitScene;
                            deadline = Time.unscaledTime + 75f;
                            Run.instance.AdvanceStage(sceneDef!);
                            return;
                        }
                        GodMode(player);
                        MovePlayer(player);
                        if (player != null)
                        {
                            anchor = player.position;
                        }

                        BeginSpawn();
                        break;
                    }

                    if (TimedOut())
                    {
                        Fail("player body did not spawn");
                    }

                    break;
                case Step.Settle:
                    if (--settleLeft <= 0)
                    {
                        Finish(PerfLateStage.IsRow(current.Id) || current.Id == "host-before" || current.Id == "host-after" || current.Id == "host-items" ? "settled" : "menu");
                    }

                    break;
                case Step.Spawn:
                    SpawnSlice();
                    break;
                case Step.Arm:
                    ArmSlice();
                    break;
            }
        }

        internal static void Pump(bool recording)
        {
            PerfLateStage.Pump(recording);
            PerfHostChecks.Pump();
            PerfExperimentChecks.PumpTrail();
            if (player != null)
            {
                anchor = player.position;
            }

            if ((stimulus & Stimulus.Projectiles) != 0)
            {
                FireSlice();
            }

            if ((stimulus & Stimulus.Effects) != 0)
            {
                EffectSlice();
            }

            if ((stimulus & Stimulus.DamageNumbers) != 0)
            {
                DamageSlice();
            }

            if ((stimulus & Stimulus.Labels) != 0)
            {
                LabelSlice();
            }

            if ((stimulus & Stimulus.Raycast) != 0)
            {
                RaycastSlice();
            }

            if ((stimulus & Stimulus.Survivors) != 0)
            {
                SurvivorSlice();
            }

            if ((stimulus & Stimulus.States) != 0)
            {
                StateSlice();
            }

            if (!recording)
            {
                return;
            }

            if ((stimulus & Stimulus.Chat) != 0)
            {
                ChatSlice();
            }

            if ((stimulus & Stimulus.Inventory) != 0)
            {
                InventorySlice();
            }

            if ((stimulus & Stimulus.Morgue) != 0)
            {
                MorgueSlice();
            }
        }

        private static void Decide()
        {
            if (sceneDef == null && requestedScene.Length > 0)
            {
                sceneDef = SceneCatalog.FindSceneDef(requestedScene);
                if (!sceneDef)
                {
                    sceneDef = SceneCatalog.GetSceneDefFromSceneName(requestedScene);
                }
            }

            if (requestedScene.Length > 0 && sceneDef == null)
            {
                if (catalogWaitStart <= 0f)
                {
                    catalogWaitStart = Time.unscaledTime;
                }

                if (Time.unscaledTime - catalogWaitStart < 90f)
                {
                    status = "Waiting for the scene catalog.";
                    return;
                }

                Fail("scene is not in the catalog");
                return;
            }

            if (requestedScene.Length == 0)
            {
                if (!NetworkServer.active && !hostRequested)
                {
                    step = Step.Host;
                    return;
                }

                Finish("current session");
                return;
            }

            bool here = Here();
            bool menu = sceneDef!.isOfflineScene
                || sceneDef.sceneType == SceneType.Menu
                || sceneDef.sceneType == SceneType.Cutscene;
            if (menu)
            {
                if (sceneDef.isOfflineScene && SessionActive())
                {
                    if (disconnectRequested)
                    {
                        step = Step.WaitQuiet;
                        deadline = Time.unscaledTime + 20f;
                        return;
                    }

                    Submit("disconnect");
                    disconnectRequested = true;
                    hostRequested = false;
                    runRequested = false;
                    status = "Closing the session for an offline scene.";
                    step = Step.WaitQuiet;
                    deadline = Time.unscaledTime + 20f;
                    return;
                }

                if (!sceneDef.isOfflineScene && !SessionActive())
                {
                    step = Step.Host;
                    return;
                }

                if (!here)
                {
                    ForceCheats();
                    waitingForLoad = true;
                    arrived = false;
                    Submit("set_scene " + requestedScene);
                    status = "Loading " + requestedScene + ".";
                    step = Step.WaitScene;
                    deadline = Time.unscaledTime + 40f;
                    return;
                }

                settleLeft = 45;
                step = Step.Settle;
                status = "Waiting for the menu.";
                return;
            }

            if (NetworkClient.active && !NetworkServer.active)
            {
                Fail("connected to a remote server");
                return;
            }

            if (Run.instance && NetworkServer.active)
            {
                bool reload = current.Kind == PerfSampleKind.StageLoad;
                if (!here || reload)
                {
                    record = reload;
                    waitingForLoad = true;
                    arrived = false;
                    Run.instance.AdvanceStage(sceneDef);
                    status = "Loading " + requestedScene + ".";
                    step = Step.WaitScene;
                    deadline = Time.unscaledTime + 70f;
                    return;
                }

                step = Step.WaitBody;
                deadline = Time.unscaledTime + 30f;
                status = "Waiting for the player body.";
                return;
            }

            if (PreGameController.instance && NetworkServer.active && !runRequested)
            {
                record = current.Kind == PerfSampleKind.StageLoad;
                runRequested = true;
                waitingForLoad = true;
                arrived = false;
                ForceCheats();
                Submit("run_scene_override " + requestedScene);
                Submit("pregame_start_run");
                status = "Starting a run on " + requestedScene + ".";
                step = Step.WaitScene;
                deadline = Time.unscaledTime + 70f;
                return;
            }

            if (!hostRequested)
            {
                step = Step.Host;
                return;
            }

            if (TimedOut())
            {
                Fail("run did not start");
            }
        }

        private static void BeginSpawn()
        {
            if (spawnedCount > 0 && (builtRig != rig || builtScene != requestedScene))
            {
                KillSpawned();
            }

            if (PerfLateStage.IsRow(current.Id))
            {
                PerfLateStage.SetUp(player!);
                settleLeft = current.Id == "late-early" || current.Id == "late-empty" ? EffectCatalog.effectCount + 180 : 300;
                step = Step.Settle;
                status = "Waiting for the charged teleporter and inventory.";
                return;
            }

            if (current.Id == "host-before" || current.Id == "host-after" || current.Id == "host-items")
            {
                // Let the initial effect pin queue finish before comparing idle costs.
                settleLeft = current.Id == "host-before" && EffectRuntime.WarmEffects?.Value == true
                    ? EffectCatalog.effectCount + 120 : 120;
                step = Step.Settle;
                status = "Waiting for the empty stage.";
                return;
            }

            if (spawnedCount > 0 && builtRig == rig && builtScene == requestedScene)
            {
                CacheCombat();
                Finish("kept the crowd");
                return;
            }

            FillPlan();
            planCursor = 0;
            step = Step.Spawn;
            status = "Spawning the load.";
        }

        private static void SpawnSlice()
        {
            int budget = SpawnsPerFrame;
            while (budget > 0 && planCursor < planCount)
            {
                SpawnOne(planCursor);
                planCursor++;
                budget--;
            }

            if (planCursor < planCount)
            {
                return;
            }

            armWait = 0;
            step = Step.Arm;
            status = "Arming attacks.";
        }

        private static void ArmSlice()
        {
            armWait++;
            int waiting = 0;
            for (int i = 0; i < spawnedCount; i++)
            {
                if (spawnedArmed[i])
                {
                    continue;
                }

                CharacterMaster master = spawned[i];
                CharacterBody? body = master ? master.GetBody() : null;
                if (body == null)
                {
                    waiting++;
                    continue;
                }

                HealthComponent health = body.GetComponent<HealthComponent>();
                if (health)
                {
                    health.godMode = true;
                }

                // Keep the ranked rigs in place. AI combat can summon more bodies and
                // turn the second pass into a different physics and navigation workload.
                if (rig == Rig.Bones || rig == Rig.Ik)
                {
                    foreach (var ai in master.AiComponents)
                    {
                        if (ai)
                        {
                            ai.SetBaseAIEnabled(false);
                        }
                    }
                }

                if ((stimulus & Stimulus.States) != 0 && spawnedState[i] >= 0)
                {
                    Enter(body, spawnedState[i]);
                }

                spawnedArmed[i] = true;
            }

            if (waiting > 0 && armWait < 120)
            {
                return;
            }

            builtRig = rig;
            builtScene = requestedScene;
            CacheCombat();
            Finish("crowd");
        }

        private static void Finish(string why)
        {
            if ((stimulus & (Stimulus.Labels | Stimulus.Raycast)) != 0)
            {
                CacheMenu();
            }

            if ((stimulus & Stimulus.Morgue) != 0)
            {
                CacheHistory();
                if (historyCount == 0)
                {
                    Fail("no run history to sample");
                    return;
                }
            }

            if ((stimulus & Stimulus.Inventory) != 0)
            {
                GiveItems();
                if (!itemsReady)
                {
                    Fail("player inventory unavailable");
                    return;
                }
            }

            if (rig == Rig.Bones && (boneType == null || !best[0]))
            {
                Fail("no masters with DynamicBone");
                return;
            }

            if (rig == Rig.Ik && (ikType == null || !best[0]))
            {
                Fail("no masters with InverseKinematics");
                return;
            }

            if ((stimulus & Stimulus.Effects) != 0 && !effectPrefab)
            {
                Fail("no suitable effect prefab");
                return;
            }

            if ((stimulus & Stimulus.Projectiles) != 0 && projectileCount == 0)
            {
                Fail("no suitable projectile prefab");
                return;
            }

            noteBuilder.Clear();
            noteBuilder.Append(why);
            noteBuilder.Append(". spawned ");
            noteBuilder.Append(spawnedCount);
            if (rig == Rig.Bones || rig == Rig.Ik)
            {
                noteBuilder.Append(", crowd-ai=off");
            }

            if (missingMasters > 0)
            {
                noteBuilder.Append(", missing ");
                noteBuilder.Append(missingMasters);
            }

            if ((stimulus & Stimulus.Projectiles) != 0)
            {
                noteBuilder.Append(", ");
                noteBuilder.Append(ProjectilesPerFrame);
                noteBuilder.Append(" projectiles/frame");
            }

            if ((stimulus & Stimulus.Effects) != 0)
            {
                noteBuilder.Append(", ");
                noteBuilder.Append(EffectsPerFrame);
                noteBuilder.Append(" effects/frame");
            }

            if ((stimulus & Stimulus.DamageNumbers) != 0)
            {
                noteBuilder.Append(", ");
                noteBuilder.Append(DamageNumbersPerFrame);
                noteBuilder.Append(" damage numbers/frame");
            }

            noteText = noteBuilder.ToString();
            status = noteText;
            ready = true;
            step = Step.Idle;
            RORO.GlobalLogger?.LogInfo("Perf autotest load " + current.Id + ": " + noteText);
        }

        private static void Fail(string why)
        {
            noteText = why;
            status = why;
            failed = true;
            step = Step.Idle;
            RORO.GlobalLogger?.LogInfo("Perf autotest load " + current.Id + " failed: " + why);
        }

        private static void EnableCheats()
        {
            ForceCheats();
            status = "Enabling cheats.";
        }

        // SetString on CheatsConVar did not stick across host: run_scene_override was rejected
        // and the run started on a random stage. The private flag is what the console checks.
        private static void ForceCheats()
        {
            RoR2.Console.CheatsConVar cheat = RoR2.Console.CheatsConVar.instance;
            if (cheat == null)
            {
                return;
            }

            FieldInfo field = cheat.GetType().GetField("_boolValue", BindingFlags.Instance | BindingFlags.NonPublic);
            field?.SetValue(cheat, true);
            PropertyInfo session = typeof(RoR2.Console).GetProperty(
                "sessionCheatsEnabled",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            session?.SetValue(null, true);
            Submit("cheats 1");
            RORO.GlobalLogger?.LogInfo("Perf autotest cheats=" + cheat.GetString());
        }

        private static void ProtectRun()
        {
            if (protectedRun || !Run.instance)
            {
                return;
            }

            protectedRun = true;
            Submit("run_prevent_gameover 1");
        }

        private static void Submit(string command)
        {
            if (RoR2.Console.instance == null)
            {
                return;
            }

            RoR2.Console.instance.SubmitCmd(null, command);
        }

        private static bool SessionActive()
        {
            return NetworkManager.singleton && NetworkManager.singleton.isNetworkActive;
        }

        private static bool TimedOut()
        {
            return Time.unscaledTime >= deadline;
        }

        private static bool Here()
        {
            if (sceneDef == null)
            {
                return false;
            }

            string name = SceneManager.GetActiveScene().name;
            return name.Equals(sceneDef.baseSceneName, StringComparison.OrdinalIgnoreCase)
                || name.Equals(sceneDef.cachedName, StringComparison.OrdinalIgnoreCase)
                || name.Equals(requestedScene, StringComparison.OrdinalIgnoreCase);
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single)
            {
                return;
            }

            ClearSpawnedReferences();
            itemsReady = false;
            playerInventory = null;
            if (!waitingForLoad)
            {
                return;
            }

            string name = scene.name;
            if (sceneDef == null)
            {
                return;
            }

            if (name.Equals(sceneDef.baseSceneName, StringComparison.OrdinalIgnoreCase)
                || name.Equals(sceneDef.cachedName, StringComparison.OrdinalIgnoreCase)
                || name.Equals(requestedScene, StringComparison.OrdinalIgnoreCase))
            {
                arrived = true;
            }
        }

        private static void ClearSpawnedReferences()
        {
            for (int i = 0; i < spawned.Length; i++)
            {
                spawned[i] = null!;
                spawnedArmed[i] = false;
            }

            spawnedCount = 0;
            armedCount = 0;
            builtRig = Rig.None;
            builtScene = "";
        }

        private static void KillSpawned()
        {
            for (int i = 0; i < spawnedCount; i++)
            {
                CharacterMaster master = spawned[i];
                if (master)
                {
                    // Test bodies are invulnerable and death can trigger child spawns.
                    // Remove only the network objects that this stand created.
                    CharacterBody body = master.GetBody();
                    if (body && NetworkServer.active)
                    {
                        NetworkServer.Destroy(body.gameObject);
                    }

                    if (master && NetworkServer.active)
                    {
                        NetworkServer.Destroy(master.gameObject);
                    }
                }
            }

            ClearSpawnedReferences();
        }

        private static bool TryAnchor(out Vector3 position, out Transform bodyTransform)
        {
            position = Vector3.zero;
            bodyTransform = null!;
            var users = NetworkUser.readOnlyLocalPlayersList;
            if (users == null || users.Count == 0)
            {
                return false;
            }

            NetworkUser user = users[0];
            if (!user || !user.master)
            {
                return false;
            }

            CharacterBody body = user.master.GetBody();
            if (!body)
            {
                return false;
            }

            bodyTransform = body.transform;
            position = bodyTransform.position;
            playerInventory = user.master.inventory;
            return true;
        }

        private static void GodMode(Transform bodyTransform)
        {
            if (!bodyTransform)
            {
                return;
            }

            HealthComponent health = bodyTransform.GetComponent<HealthComponent>();
            if (health)
            {
                health.godMode = true;
            }
        }

        private static void MovePlayer(Transform bodyTransform)
        {
            if (!bodyTransform)
            {
                return;
            }

            Vector3 destination;
            if (current.Id == "hud-context" && TryClosest<PurchaseInteraction>(bodyTransform.position, out destination))
            {
                TeleportHelper.TeleportGameObject(bodyTransform.gameObject, destination);
            }
            else if (current.Id == "more-hotspots" && (TryClosest<VerticalLift>(bodyTransform.position, out destination) || TryClosest<PurchaseInteraction>(bodyTransform.position, out destination)))
            {
                TeleportHelper.TeleportGameObject(bodyTransform.gameObject, destination);
            }
            else if (current.Id == "ui-utility" && TryClosest<ShopTerminalBehavior>(bodyTransform.position, out destination))
            {
                TeleportHelper.TeleportGameObject(bodyTransform.gameObject, destination);
            }
        }

        private static bool TryClosest<T>(Vector3 from, out Vector3 position) where T : Component
        {
            position = from;
            T[] found = UnityEngine.Object.FindObjectsOfType<T>();
            if (found == null || found.Length == 0)
            {
                return false;
            }

            float bestDistance = float.MaxValue;
            bool any = false;
            for (int i = 0; i < found.Length; i++)
            {
                T item = found[i];
                if (!item)
                {
                    continue;
                }

                float distance = (item.transform.position - from).sqrMagnitude;
                if (distance >= bestDistance)
                {
                    continue;
                }

                bestDistance = distance;
                position = item.transform.position + Vector3.right * 2f;
                any = true;
            }

            return any;
        }

        private static void FillPlan()
        {
            planCount = 0;
            missingMasters = 0;
            FindTypes();
            if (rig == Rig.Light)
            {
                Add("BeetleMaster", 16, -1, false, "");
                return;
            }

            if (rig == Rig.Bones || rig == Rig.Ik)
            {
                Type? component = rig == Rig.Bones ? boneType : ikType;
                if (component != null)
                {
                    Rank(component);
                }

                for (int i = 0; i < best.Length; i++)
                {
                    if (best[i])
                    {
                        RORO.GlobalLogger?.LogInfo($"Dev stand {rig} master {best[i].name}, components {bestScore[i]}");
                    }
                }

                Pad(HeavyCount, true, true);
                return;
            }

            Add("BeetleMaster", 80, -1, false, "Guard");
            Add("LemurianMaster", 16, -1, false, "Bruiser");
            Add("LemurianBruiserMaster", 4, Flamebreath, false, "");
            Pad(HeavyCount, false, false);
        }

        private static void Pad(int target, bool farHalf, bool repeatRanked)
        {
            // Alternate near and far positions across the whole plan.
            while (repeatRanked && planCount < target)
            {
                int before = planCount;
                AddBest(target, farHalf);
                if (planCount == before)
                {
                    break;
                }
            }

            while (planCount < target)
            {
                int before = planCount;
                Add("BeetleMaster", target - planCount, -1, false, "Guard");
                if (planCount == before)
                {
                    break;
                }
            }
        }

        private static void Add(string exact, int count, int state, bool far, string avoid)
        {
            GameObject? prefab = FindPrefab(exact, avoid);
            if (prefab == null)
            {
                missingMasters++;
                return;
            }

            for (int i = 0; i < count && planCount < PlanCapacity; i++)
            {
                planPrefab[planCount] = prefab;
                planState[planCount] = state;
                planFar[planCount] = far && (i & 1) == 0;
                planCount++;
            }
        }

        private static void AddBest(int target, bool far)
        {
            for (int i = 0; i < best.Length && planCount < target; i++)
            {
                if (!best[i])
                {
                    continue;
                }

                planPrefab[planCount] = best[i];
                planState[planCount] = -1;
                planFar[planCount] = far && (planCount & 1) == 0;
                planCount++;
            }
        }

        private static GameObject? FindPrefab(string exact, string avoid)
        {
            GameObject prefab = MasterCatalog.FindMasterPrefab(exact);
            if (prefab)
            {
                return prefab;
            }

            foreach (CharacterMaster master in MasterCatalog.allMasters)
            {
                if (!master)
                {
                    continue;
                }

                string name = master.name;
                if (!name.Equals(exact, StringComparison.OrdinalIgnoreCase)
                    && name.IndexOf(exact, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (avoid.Length > 0 && name.IndexOf(avoid, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                return master.gameObject;
            }

            return null;
        }

        private static void Rank(Type component)
        {
            for (int i = 0; i < best.Length; i++)
            {
                best[i] = null!;
                bestScore[i] = 0;
            }

            foreach (CharacterMaster master in MasterCatalog.allMasters)
            {
                // Timed summons require an owner and can expire during a paired sample.
                if (!master || !master.bodyPrefab || master.GetComponent<MasterSuicideOnTimer>())
                {
                    continue;
                }

                // HereticMonsterMaster sends an unregistered SpawnOnNewStageState.
                // Boss scripts can teleport and summon allies even with BaseAI disabled.
                if (rig == Rig.Bones && (master.name == "HereticMonsterMaster"
                    || (master.bodyPrefab.TryGetComponent(out CharacterBody body) && body.isChampion)))
                {
                    continue;
                }

                int score = master.bodyPrefab.GetComponentsInChildren(component, true).Length;
                if (score <= 0)
                {
                    continue;
                }

                InsertBest(master.gameObject, score);
            }
        }

        private static void InsertBest(GameObject prefab, int score)
        {
            int slot = -1;
            int lowest = int.MaxValue;
            for (int i = 0; i < best.Length; i++)
            {
                if (!best[i])
                {
                    slot = i;
                    break;
                }

                if (bestScore[i] < lowest)
                {
                    lowest = bestScore[i];
                    slot = i;
                }
            }

            if (slot < 0 || (best[slot] && bestScore[slot] >= score))
            {
                return;
            }

            best[slot] = prefab;
            bestScore[slot] = score;
        }

        private static void SpawnOne(int index)
        {
            if (spawnedCount >= spawned.Length || !NetworkServer.active)
            {
                return;
            }

            float angle = spawnedCount * 2.39996314f;
            float radius = planFar[index] ? 55f : 7f + (spawnedCount % 6) * 2.2f;
            Vector3 position = anchor + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            MasterSummon summon = new MasterSummon();
            summon.masterPrefab = planPrefab[index];
            summon.position = position;
            summon.rotation = Quaternion.identity;
            summon.teamIndexOverride = TeamIndex.Monster;
            summon.ignoreTeamMemberLimit = true;
            summon.useAmbientLevel = true;
            CharacterMaster master = summon.Perform();
            if (!master)
            {
                return;
            }

            spawned[spawnedCount] = master;
            spawnedState[spawnedCount] = planState[index];
            spawnedArmed[spawnedCount] = false;
            spawnedCount++;
        }

        private static void Enter(CharacterBody body, int state)
        {
            string machineName = state == JellyBarrage || state == GroundLight || state == Flamethrower ? "Weapon" : "Body";
            EntityStateMachine machine = EntityStateMachine.FindByCustomName(body.gameObject, machineName);
            if (!machine)
            {
                machine = EntityStateMachine.FindByCustomName(body.gameObject, "Body");
            }

            if (!machine || armedCount >= armed.Length)
            {
                return;
            }

            EntityState? next = MakeState(state);
            if (next == null)
            {
                return;
            }

            machine.SetNextState(next);
            armed[armedCount].Machine = machine;
            armed[armedCount].Kind = state;
            armed[armedCount].Cooldown = 180;
            armedCount++;
        }

        private static EntityState? MakeState(int state)
        {
            switch (state)
            {
                case Flamebreath:
                    return new EntityStates.LemurianBruiserMonster.Flamebreath();
                case Clap:
                    return new EntityStates.GolemMonster.ClapState();
                case GroundSwipe:
                    return new EntityStates.GrandParentBoss.GroundSwipe();
                case SeekingBomb:
                    return new EntityStates.LunarWisp.SeekingBomb();
                case JellyBarrage:
                    return new EntityStates.VagrantMonster.Weapon.JellyBarrage();
                case SwipeForward:
                    return new EntityStates.ClaymanMonster.SwipeForward();
                case GroundLight:
                    return new EntityStates.Merc.GroundLight();
                case Flamethrower:
                    return new EntityStates.Mage.Weapon.Flamethrower();
                case ChargeFist:
                    return new EntityStates.Loader.ChargeFist();
                case ToolbotDash:
                    return new EntityStates.Toolbot.ToolbotDash();
                case KineticAura:
                    return new EntityStates.FriendUnit.KineticAura();
                case OverloadSpike:
                    return new EntityStates.FalseSonBoss.OverloadSpike();
                default:
                    return null;
            }
        }

        private static void StateSlice()
        {
            for (int i = 0; i < armedCount; i++)
            {
                armed[i].Cooldown--;
                if (armed[i].Cooldown > 0)
                {
                    continue;
                }

                EntityStateMachine machine = armed[i].Machine;
                if (!machine)
                {
                    continue;
                }

                if (!machine.IsInMainState())
                {
                    armed[i].Cooldown = 30;
                    continue;
                }

                armed[i].Cooldown = 180;
                EntityState? next = MakeState(armed[i].Kind);
                if (next != null)
                {
                    machine.SetNextState(next);
                }
            }
        }

        private static void CacheCombat()
        {
            if ((stimulus & Stimulus.Projectiles) != 0)
            {
                CacheProjectiles();
            }

            if ((stimulus & Stimulus.Effects) != 0)
            {
                CacheEffect();
            }
        }

        private static void CacheMenu()
        {
            if ((stimulus & Stimulus.Labels) != 0)
            {
                buttons = UnityEngine.Object.FindObjectsOfType<ButtonSkinController>();
                styleLabels = new TextMeshProUGUI[buttons.Length];
                styleValues = new UISkinData.TextStyle[buttons.Length];
                styleAlignment = new bool[buttons.Length];
                styleReady = new bool[buttons.Length];
                for (int i = 0; i < buttons.Length; i++)
                {
                    ButtonSkinController button = buttons[i];
                    if (!button || !button.button || !button.skinData)
                    {
                        continue;
                    }

                    TextMeshProUGUI label = button.button.GetComponentInChildren<TextMeshProUGUI>();
                    if (!label)
                    {
                        continue;
                    }

                    styleLabels[i] = label;
                    styleValues[i] = button.skinData.buttonStyle.interactableTextStyle;
                    styleAlignment[i] = button.useRecommendedAlignment;
                    styleReady[i] = true;
                }
            }

            if ((stimulus & Stimulus.Raycast) != 0)
            {
                raycasters = UnityEngine.Object.FindObjectsOfType<GraphicRaycaster>();
                if (pointer == null && EventSystem.current)
                {
                    pointer = new PointerEventData(EventSystem.current);
                }
            }
        }

        private static void CacheProjectiles()
        {
            projectileCount = 0;
            for (int i = 0; i < ProjectileCatalog.projectilePrefabCount && projectileCount < projectilePrefabs.Length; i++)
            {
                GameObject prefab = ProjectileCatalog.GetProjectilePrefab(i);
                if (!prefab)
                {
                    continue;
                }

                bool useful = prefab.GetComponentInChildren<SmoothTrailMesh>(true)
                    || prefab.GetComponentInChildren<MissileController>(true)
                    || prefab.GetComponentInChildren<DaggerController>(true)
                    || prefab.GetComponentInChildren<ProjectileDamageTrail>(true)
                    || prefab.GetComponentInChildren<JailerTetherController>(true)
                    || prefab.GetComponentInChildren<TarTetherController>(true)
                    || prefab.GetComponentInChildren<RadialForce>(true);
                if (current.Id == "sphere-search")
                {
                    useful = prefab.GetComponentInChildren<RadialForce>(true);
                }

                if (!useful)
                {
                    continue;
                }

                projectilePrefabs[projectileCount++] = prefab;
            }
        }

        private static void CacheEffect()
        {
            effectPrefab = null;
            for (int i = 0; i < EffectCatalog.effectCount; i++)
            {
                EffectDef def = EffectCatalog.GetEffectDef((EffectIndex)i);
                if (def?.prefabName == null || def.prefabName.IndexOf("Explosion", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                GameObject prefab = def.prefab;
                if (!prefab)
                {
                    continue;
                }

                effectPrefab = prefab;
                effectData = new EffectData();
                break;
            }
        }

        private static void CacheHistory()
        {
            var files = new List<MorgueManager.HistoryFileInfo>();
            MethodInfo read = HarmonyLib.AccessTools.DeclaredMethod(typeof(MorgueManager), "GetHistoryFiles",
                new[] { files.GetType() });
            read.Invoke(null, new object[] { files });
            historyCount = Math.Min(files.Count, history.Length);
            files.CopyTo(0, history, 0, historyCount);
        }

        private static void GiveItems()
        {
            if (itemsReady || playerInventory == null)
            {
                return;
            }

            int given = 0;
            for (int i = 0; i < ItemCatalog.itemCount && given < 25; i++)
            {
                ItemDef def = ItemCatalog.GetItemDef((ItemIndex)i);
                if (!def || def.hidden || def.tier != ItemTier.Tier1)
                {
                    continue;
                }

                playerInventory.GiveItemPermanent(def, 3);
                if (!toggleItem)
                {
                    toggleItem = def;
                }

                given++;
            }

            itemsReady = given > 0;
            itemCooldown = 20;
        }

        private static void FireSlice()
        {
            if (projectileCount == 0 || !ProjectileManager.instance)
            {
                return;
            }

            for (int i = 0; i < ProjectilesPerFrame; i++)
            {
                shot++;
                fire.projectilePrefab = projectilePrefabs[shot % projectileCount];
                fire.position = anchor + Vector3.up * 1.5f;
                fire.rotation = Quaternion.Euler(0f, shot * 17f, 0f);
                fire.owner = player != null ? player.gameObject : null;
                fire.damage = 1f;
                fire.force = 0f;
                fire.crit = false;
                fire.fuseOverride = 1.2f;
                ProjectileManager.instance.FireProjectile(fire);
            }
        }

        private static void EffectSlice()
        {
            if (!effectPrefab || effectData == null)
            {
                return;
            }

            for (int i = 0; i < EffectsPerFrame; i++)
            {
                shot++;
                float distance = (shot & 1) == 0 ? 4f : 42f;
                effectData.origin = anchor + new Vector3(distance, 1f, (shot & 2) == 0 ? 2f : -2f);
                effectData.rotation = Quaternion.identity;
                effectData.scale = 1f;
                EffectManager.SpawnEffect(effectPrefab, effectData, false);
            }
        }

        private static void DamageSlice()
        {
            DamageNumberManager manager = DamageNumberManager.instance;
            if (!manager)
            {
                return;
            }

            Vector3 position = anchor + Vector3.up * 2f;
            for (int i = 0; i < DamageNumbersPerFrame; i++)
            {
                manager.SpawnDamageNumber(12f, position, false, TeamIndex.Monster, DamageColorIndex.Default);
            }
        }

        private static void LabelSlice()
        {
            bool dirty = (Time.frameCount & 1) == 0;
            for (int i = 0; i < styleLabels.Length; i++)
            {
                if (!styleReady[i])
                {
                    continue;
                }

                TextMeshProUGUI label = styleLabels[i];
                UISkinData.TextStyle style = styleValues[i];
                if (!label)
                {
                    continue;
                }

                if (dirty)
                {
                    label.fontSize = style.fontSize + 1f;
                }

                style.Apply(label, styleAlignment[i]);
            }
        }

        private static void RaycastSlice()
        {
            if (pointer == null || raycasters.Length == 0)
            {
                return;
            }

            pointer.position = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            for (int i = 0; i < raycasters.Length; i++)
            {
                GraphicRaycaster raycaster = raycasters[i];
                if (!raycaster)
                {
                    continue;
                }

                raycastResults.Clear();
                raycaster.Raycast(pointer, raycastResults);
            }
        }

        private static void SurvivorSlice()
        {
            for (int i = 0; i < SurvivorCatalog.survivorCount; i++)
            {
                SurvivorCatalog.SurvivorIsUnlockedOnThisClient((SurvivorIndex)i);
            }
        }

        private static void ChatSlice()
        {
            if ((shot & 7) != 0)
            {
                shot++;
                return;
            }

            shot++;
            Chat.AddMessage(chatLines[chatCursor]);
            chatCursor++;
            if (chatCursor >= chatLines.Length)
            {
                chatCursor = 0;
            }
        }

        private static void InventorySlice()
        {
            if (toggleItem == null || playerInventory == null)
            {
                return;
            }

            itemCooldown--;
            if (itemCooldown > 0)
            {
                return;
            }

            itemCooldown = 20;
            if (removingItem)
            {
                playerInventory.GiveItemPermanent(toggleItem.itemIndex, 1);
            }
            else
            {
                playerInventory.RemoveItemPermanent(toggleItem.itemIndex, 1);
            }

            removingItem = !removingItem;
        }

        private static void MorgueSlice()
        {
            for (int i = 0; i < historyCount; i++)
            {
                history[i].LoadRunReport();
            }
        }

        private static void FindTypes()
        {
            if (typesFound)
            {
                return;
            }

            typesFound = true;
            boneType = FindType("DynamicBone");
            ikType = FindType("Generics.Dynamics.InverseKinematics");
        }

        private static Type? FindType(string fullName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type found = assemblies[i].GetType(fullName);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static Rig RigFor(PerfSystem system)
        {
            switch (system.Id)
            {
                case "host-snapshots":
                case "inventory-empty":
                case "path-budget":
                case "path-goal":
                case "parallel-snapshots":
                case "snapshot-overlap":
                case "trail-mesh":
                case "effect-cull":
                case "skip-clean-unet":
                    // Use the same mixed near/far crowd as IK. Packed stationary beetles
                    // can spend most of the sample resolving character collisions.
                    return Rig.Ik;
                case "late-drones":
                case "late-loot":
                case "late-early":
                case "late-empty":
                case "late-inventory":
                case "late-hud":
                case "late-scrap":
                case "host-before":
                case "host-after":
                case "host-items":
                case "effect-checks":
                case "settings-profiles":
                    return Rig.None;
                case "generic-ik":
                    return Rig.Ik;
                case "dynamic-bone-throttle":
                case "dynamic-bone-jobs":
                case "damage-numbers":
                case "effect-pools":
                    return Rig.Bones;
                case "ui-utility":
                case "more-hotspots":
                    return Rig.Light;
                case "ui-text-style":
                case "translucent-image":
                case "ui-raycast":
                case "lobby-menu":
                case "survivor-availability":
                case "morgue-history":
                case "steam-p2p":
                case "spawn-prewarm":
                case "asset-load-ahead":
                case "effect-warmup":
                case "warmup-pace":
                    return Rig.None;
                default:
                    return system.Scene.Length == 0 ? Rig.None : Rig.Combat;
            }
        }

        private static Stimulus StimulusFor(string id)
        {
            switch (id)
            {
                case "ui-text-style":
                    return Stimulus.Labels;
                case "ui-raycast":
                    return Stimulus.Raycast;
                case "survivor-availability":
                    return Stimulus.Survivors;
                case "morgue-history":
                    return Stimulus.Morgue;
                case "pretether-projectiles":
                case "sphere-search":
                    return Stimulus.Projectiles;
                case "chat-box":
                    return Stimulus.Chat;
                case "inventory-scoreboard":
                case "looking-glass":
                    return Stimulus.Inventory;
                case "combat-hierarchy":
                case "combat-model-direction":
                case "mass-combat":
                case "state-vfx":
                    return Stimulus.States;
                case "damage-numbers":
                    return Stimulus.DamageNumbers;
                case "effect-pools":
                    return Stimulus.Effects;
                default:
                    return Stimulus.None;
            }
        }
    }
}
#endif
