#if DEBUG
// Dev-only. A published mod must not ship the performance scene runner.
using System;
using BepInEx.Configuration;
using ROR_O.patches;
using ROR_O.patches.mods;

namespace ROR_O
{
    // Only one row runs at a time. Reset returns all gates to their live config values.
    internal static class PerfOverrides
    {
        internal static bool? SkipLocal;
        internal static bool? EmptyEquipment;
        internal static bool? LimitPaths;
        internal static bool? SharedGoals;
        internal static bool? Bones;
        internal static bool? Jobs;
        internal static bool? Ik;
        internal static bool? Cull;
        internal static bool? Trail;
        internal static bool? Unet;
        internal static bool VanillaAnimator;

        internal static void Reset()
        {
            PerfExperimentChecks.ReleaseSamples();
            SkipLocal = SharedGoals = LimitPaths = EmptyEquipment = null;
            Bones = Jobs = Ik = Cull = Trail = Unet = null;
            VanillaAnimator = false;
        }
    }

    internal enum PerfSampleKind
    {
        Startup,
        Live,
        StageLoad
    }

    // One checkbox arms this system's autotest. It does not flip the optimization.
    // The BepInEx config remains the switch, and the result line reports that gate.
    internal sealed class PerfSystem
    {
        internal PerfSystem(
            string id,
            string name,
            string optimizes,
            string source,
            string scene,
            string place,
            string instruction,
            PerfSampleKind kind,
            Func<string> gate,
            Func<bool>? isOn = null,
            Action<bool>? apply = null)
        {
            Id = id;
            Name = name;
            Optimizes = optimizes;
            Source = source;
            Scene = scene;
            Place = place;
            Instruction = instruction;
            Kind = kind;
            Gate = gate;
            IsOn = isOn;
            Apply = apply;
            Armed = true;
            Label = place.Length == 0 ? name : name + " — " + place;
        }

        internal string Id { get; }
        internal string Name { get; }
        internal string Optimizes { get; }
        internal string Source { get; }
        internal string Scene { get; }
        internal string Place { get; }
        internal string Instruction { get; }
        internal PerfSampleKind Kind { get; }
        internal Func<string> Gate { get; }
        internal Func<bool>? IsOn { get; }
        internal Action<bool>? Apply { get; }
        internal string Label { get; }
        internal bool Armed;
    }

    internal static class PerfAutotestCatalog
    {
        internal static readonly PerfSystem[] Systems =
        {
            Row(
                "startup", "Plugin startup",
                "Resolves patch targets without enumerating types across loaded assemblies.",
                "ROR-O/RORO.cs", "", "Awake",
                "Reports this launch's Awake time. Restart the game for another measurement.",
                PerfSampleKind.Startup, NotToggleable),
            Row(
                "settings-profiles",
                "Settings profiles",
                "Checks presets, manual edits, slider ordering and restoration in memory.",
                "ROR-O/SettingsProfiles.cs",
                "title",
                "title",
                "Automatic only. Verifies all five profile groups before sampling the menu.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "ui-text-style",
                "UI text style",
                "Skips applying a skin text style when the label already has that font, size, color, and alignment.",
                "ROR-O/patches/OptimizeUiTextStyleHotspots_Patch.cs",
                "title",
                "title",
                "Move through the title menu so button labels restyle.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "translucent-image",
                "Translucent image",
                "Reuses the blurred-menu source instead of searching for it every refresh.",
                "ROR-O/patches/OptimizeTranslucentImageSource_Patch.cs",
                "title",
                "title",
                "Open a title-menu panel that uses the translucent background.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "ui-raycast",
                "UI raycast",
                "Would reuse pointer hits. The patch is compiled out, so this sample is the unpatched menu.",
                "ROR-O/patches/OptimizeUiRaycast_Patch.cs",
                "title",
                "title",
                "Move the pointer across the title menu. The optimization is not in this build.",
                PerfSampleKind.Live,
                CompiledOut),
            Row(
                "lobby-menu",
                "Lobby and avatars",
                "Throttles lobby user-list refresh and reuses Steam avatar textures.",
                "ROR-O/patches/OptimizeLobbyAndMenuHotspots_Patch.cs",
                "lobby",
                "lobby",
                "Stay on the lobby or character select with the player list visible.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "survivor-availability",
                "Survivor availability",
                "Caches SurvivorCatalog unlock checks until the profile or the catalog changes.",
                "ROR-O/patches/OptimizeSurvivorAvailabilityCache_Patch.cs",
                "lobby",
                "lobby",
                "Open the survivor grid so unlock checks run.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "morgue-history",
                "Morgue history",
                "Caches run reports loaded for the history list.",
                "ROR-O/patches/OptimizeMorgueHistoryCache_Patch.cs",
                "logbook",
                "logbook",
                "Open the logbook run history so the cached reports are read.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "spawn-prewarm",
                "Spawn prewarm",
                "Spreads monster master preparation across frames at stage start, including AssetLoadAhead.",
                "ROR-O/SpawnPrewarm.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Stage start. Prewarm runs while masters are prepared. The gate is Prewarm Stage Spawns.",
                PerfSampleKind.StageLoad,
                () => Entry(SpawnPrewarm.EnableEntry)),
            Row(
                "asset-load-ahead",
                "Asset load ahead",
                "Shares typed Addressables reads across queued masters during the fade and stage start.",
                "ROR-O/AssetLoadAhead.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Stage change. This path has no switch; spawn prewarm is what enqueues it.",
                PerfSampleKind.StageLoad,
                NotToggleable),
            Row(
                "effect-warmup",
                "Effect warmup",
                "Pins and builds effect copies ahead of combat, paced by Warmup Pace.",
                "ROR-O/EffectRuntime.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Stage entry. Effect warmup runs only while Enable Effect Warmup is on.",
                PerfSampleKind.StageLoad,
                () => Entry(EffectRuntime.WarmEffects)),
            Row(
                "warmup-pace",
                "Warmup pace",
                "Caps how many masters, effect loads, effect copies, and shader draws run on one frame, including the loading-window budget.",
                "ROR-O/WarmPace.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Stage change. The gate is Warmup Pace, Lazy or Faster.",
                PerfSampleKind.StageLoad,
                Pace),
            Row(
                "generic-ik",
                "Generic IK",
                "Updates off-screen InverseKinematics less often after a short grace.",
                "ROR-O/patches/OptimizeGenericIkHotspots_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Bring a character that uses InverseKinematics on screen, then look away.",
                PerfSampleKind.Live,
                () => OnOff(ROROConfig.EnableGenericIkInvisibleThrottling),
                () => ROROConfig.EnableGenericIkInvisibleThrottling,
                on => PerfOverrides.Ik = on),
            Row(
                "host-before", "Experimental host baseline",
                "Records stage counters before the stand creates its crowd.", "ROR-O/HostSample.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic only. Run through host-after to compare the same stage without combat director spawns.",
                PerfSampleKind.Live, NotToggleable),
            Row(
                "host-snapshots", "Experimental local character snapshots",
                "Skips local character updates on the listen server.", "ROR-O/patches/HostExperiments.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic runs add 32 owner snapshots per frame. For multiplayer use a moving remote player.",
                PerfSampleKind.Live, () => OnOff(HostExperiments.SkipLocal),
                () => HostExperiments.SkipLocal, on => PerfOverrides.SkipLocal = on),
            Row(
                "path-goal", "Experimental shared AI goal",
                "Shares the last matching destination node between ordinary monsters in one navigation step.", "ROR-O/patches/HostExperiments.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic runs give four agents the same distant goal. Compare grounded monsters chasing an airborne player.",
                PerfSampleKind.Live, () => OnOff(HostExperiments.SharedGoals),
                () => HostExperiments.SharedGoals, on => PerfOverrides.SharedGoals = on),
            Row(
                "path-budget", "Experimental navigation budget",
                "Spreads ordinary monster route requests across steps.", "ROR-O/patches/NavigationBudget.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic runs force four competing paths and check that all four keep receiving service.",
                PerfSampleKind.Live, () => OnOff(HostExperiments.LimitPaths),
                () => HostExperiments.LimitPaths, on => PerfOverrides.LimitPaths = on),
            Row(
                "inventory-empty", "Experimental empty equipment",
                "Skips charge calculations for single empty equipment slots.", "ROR-O/patches/HostExperiments.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic runs check a real recharge and compare the same crowd with and without the shortcut.",
                PerfSampleKind.Live, () => OnOff(HostExperiments.EmptyEquipment),
                () => HostExperiments.EmptyEquipment, on => PerfOverrides.EmptyEquipment = on),
            Row(
                "host-after", "Experimental host recovery",
                "Removes the test crowd and records the same stage again.", "ROR-O/HostSample.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic only. Pair with host-before and host-snapshots.",
                PerfSampleKind.Live, NotToggleable),
            Row(
                "host-items", "Experimental player item display cost",
                "Measures the cost of item models without changing inventory.", "ROR-O/debug/PerfHostChecks.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic only. Adds cosmetic displays to the local survivor for the second pass.",
                PerfSampleKind.Live, () => OnOff(PerfHostChecks.DisplaysOn),
                () => PerfHostChecks.DisplaysOn, PerfHostChecks.ApplyDisplays),
            Row(
                "late-early", "Experimental early clear",
                "Checks a charged teleporter and an empty inventory on the first stage.", "ROR-O/debug/PerfLateStage.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic offline host only. Use the late-stage suite in a fresh run.",
                PerfSampleKind.Live, NotToggleable),
            Row(
                "late-empty", "Experimental late clear",
                "Revisits the map at 65 minutes after ten stage clears with an empty inventory.", "ROR-O/debug/PerfLateStage.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic offline host only. Use the late-stage suite in a fresh run.",
                PerfSampleKind.Live, NotToggleable),
            Row(
                "late-inventory", "Experimental late inventory",
                "Adds real item stacks and passive effects after clearing the teleporter.", "ROR-O/debug/PerfLateStage.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic offline host only. Use the late-stage suite in a fresh run.",
                PerfSampleKind.Live, NotToggleable),
            Row(
                "late-hud", "Experimental late HUD",
                "Hides the HUD temporarily with the same inventory.", "ROR-O/debug/PerfLateStage.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic offline host only. Use the late-stage suite in a fresh run.",
                PerfSampleKind.Live, () => OnOff(PerfLateStage.HideHud), () => PerfLateStage.HideHud, PerfLateStage.ToggleHud),
            Row(
                "late-scrap", "Experimental late recycling",
                "Starts a real item conversion at a nearby scrapper.", "ROR-O/debug/PerfLateStage.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic offline host only. Use the late-stage suite in a fresh run.",
                PerfSampleKind.Live, NotToggleable),
            Row(
                "late-drones", "Experimental idle allies",
                "Measures twelve allied drones with active AI.", "ROR-O/debug/PerfLateStage.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic offline host only. Requires a fresh run.", PerfSampleKind.Live, NotToggleable),
            Row(
                "late-loot", "Experimental idle pickups",
                "Adds twenty-four synchronized pickups near the player.", "ROR-O/debug/PerfLateStage.cs",
                "golemplains", "Titanic Plains (golemplains)",
                "Automatic offline host only. Requires a fresh run.", PerfSampleKind.Live, NotToggleable),
            Row(
                "network-snapshots",
                "Network snapshots",
                "Builds character and projectile snapshots when a send is due, not on every physics step.",
                "ROR-O/patches/OptimizeNetworkSnapshots_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Move and fire projectiles in a run so character and projectile transforms sync.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "effect-checks",
                "Effect warmup checks",
                "Verifies a partially populated pool, the copy budget and one hidden shader render.",
                "ROR-O/EffectRuntime.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Automatic runs perform the checks before sampling. This is a functional test.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "parallel-snapshots",
                "Parallel snapshots",
                "Reads poses due for a snapshot on worker threads once a step has at least 32 poses.",
                "ROR-O/patches/ParallelSnapshotGather.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "A crowd large enough for 32 poses. Workers stay idle while the experimental switch is off.",
                PerfSampleKind.Live,
                () => OnOff(ParallelSnapshotGather.Enabled)),
            Row(
                "snapshot-overlap",
                "Snapshot overlap",
                "Starts that pose read before PhysicsFixedUpdate and waits at the next player-loop entry.",
                "ROR-O/patches/ParallelSnapshotGather.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Select Overlap in Experimental Snapshot Reads. Only batches of at least 32 transforms schedule a job.",
                PerfSampleKind.Live,
                () => OnOff(ParallelSnapshotGather.TestOverlap)),
            Row(
                "character-motor-pose",
                "Character motor pose",
                "Takes a character snapshot from the kinematic motor instead of the interpolated transform.",
                "ROR-O/patches/ParallelSnapshotGather.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Select Motor in Experimental Character Pose. Use a remote client to check motion.",
                PerfSampleKind.Live,
                () => OnOff(ParallelSnapshotGather.TestMotorPose)),
            Row(
                "character-simulated-pose",
                "Character simulated pose",
                "Snapshots the motor position just simulated, one physics step newer than the stock transform.",
                "ROR-O/patches/ParallelSnapshotGather.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Select Simulated in Experimental Character Pose. Use a remote client to check motion.",
                PerfSampleKind.Live,
                () => OnOff(ParallelSnapshotGather.TestSimulatedPose)),
            Row(
                "trail-mesh",
                "Trail mesh buffers",
                "Reuses the trail mesh arrays and uploads only the used range.",
                "ROR-O/patches/ReuseSmoothTrailMeshPatch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Automatic runs rebuild a 32-point trail 32 times per frame. For manual checks fire a projectile with a trail.",
                PerfSampleKind.Live,
                () => OnOff(ReuseSmoothTrailMeshPatch.Enabled),
                () => ReuseSmoothTrailMeshPatch.Enabled,
                on => PerfOverrides.Trail = on),
            Row(
                "skip-clean-unet",
                "Skip clean UNet update",
                "Skips NetworkIdentity.UNetUpdate when every sync bit is clear.",
                "ROR-O/patches/SkipCleanUNetUpdatePatch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Stand in a run with many network identities. The experimental switch defaults off.",
                PerfSampleKind.Live,
                () => OnOff(SkipCleanUNetUpdatePatch.Enabled),
                () => SkipCleanUNetUpdatePatch.Enabled,
                on => PerfOverrides.Unet = on),
            Row(
                "chat-box",
                "Chat box",
                "Rebuilds the collapsed chat from a short tail instead of laying out every stored line.",
                "ROR-O/patches/OptimizeChatBox_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Open chat and send several messages while the box is collapsed.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "inventory-scoreboard",
                "Inventory and scoreboard",
                "Skips inventory, scoreboard, and unchanged buff-timer rebuilds.",
                "ROR-O/patches/OptimizeInventoryAndScoreboard_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Open the scoreboard and the inventory with a stack of items.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "looking-glass",
                "Looking Glass text",
                "Reuses item description strings and skips buff-timer text when the shown value did not change.",
                "ROR-O/patches/mods/OptimizeLookingGlassPatch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Hover item icons so descriptions rebuild. Idle when Looking Glass is not installed.",
                PerfSampleKind.Live,
                LookingGate),
            Row(
                "hud-context",
                "HUD and context",
                "Caches interactable, inspectable, and player-master lookups on the HUD and context prompt.",
                "ROR-O/patches/OptimizeHudContextNetwork_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Walk up to chests and other interactables so the context prompt updates.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "run-camera",
                "Run camera",
                "Caches the run-camera popout container instead of finding and instantiating it every update.",
                "ROR-O/patches/OptimizeRunCameraManager_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Stay in a run so RunCameraManager.Update is ticking.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "sphere-search",
                "Sphere search",
                "Reuses hurtbox search buffers and refreshes a still radial pull on a short interval.",
                "ROR-O/patches/OptimizeSphereSearch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Charge the teleporter or stand in a radial pull so SphereSearch and RadialForce run.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "combat-hierarchy",
                "Combat hierarchy",
                "Caches child particle, light, and transform lookups on titan rocks, talismans, grav cubes, and vagrant jelly.",
                "ROR-O/patches/OptimizeCombatHierarchyHotspots_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Fight while TitanRockController, a grav cube, a talisman, or a vagrant jelly attack is updating.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "combat-model-direction",
                "Combat model direction",
                "Caches the model-direction lookup in melee and dash states.",
                "ROR-O/patches/OptimizeCombatModelDirectionHotspots_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Swing as Merc, Bandit, or Loader, or fight a clay man, golem clap, or newt kick.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "mass-combat",
                "Mass combat",
                "Caches motor and rigidbody lookups on drone auras, MUL-T dash, soul search, and False Son spikes.",
                "ROR-O/patches/OptimizeMassCombatHotspots_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Fight with drones out, or trigger a MUL-T dash, soul search, or False Son overload spike.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "state-vfx",
                "State VFX",
                "Caches the child lookups those boss and weapon states repeat inside FixedUpdate.",
                "ROR-O/patches/OptimizeStateVfxHotspots_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Trigger one patched attack: grandparent, lunar chimera, loader fist, elder lemurian flame, tanker, False Son, Artificer flamethrower, Xi Construct beam, or Seeker meditate.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "pretether-projectiles",
                "Tethers and projectiles",
                "Caches the lookups on jailer and tar tethers, damage trails, cleavers, missiles, and daggers.",
                "ROR-O/patches/OptimizePreTetherProjectileHotspots_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Fire a trail, cleaver, missile, or dagger, or stand in a jailer or tar tether.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "network-animator",
                "Network animator",
                "Reuses the animation message and skips a send when the animator did not change.",
                "ROR-O/patches/OptimizeNetworkAnimator_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Move and attack so networked animators are ticking.",
                PerfSampleKind.Live,
                AnimatorGate,
                () => !PerfOverrides.VanillaAnimator,
                on => PerfOverrides.VanillaAnimator = !on),
            Row(
                "skip-remote-pickup",
                "Remote pickup notice",
                "Skips the pickup notification vanilla would reject for a master this client does not own.",
                "ROR-O/patches/SkipRemotePickupNotification_Patch.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Needs another player's pickup. In single player the prefix returns before that work.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "effect-cull",
                "Effect cull",
                "Disables secondary particles and optional lights on distant or off-screen effects.",
                "ROR-O/EffectRuntime.cs",
                "golemplains",
                "Titanic Plains (golemplains)",
                "Stack effects, then look away or walk off. The gate is Cull Secondary Effects.",
                PerfSampleKind.Live,
                () => OnOff(CullEnabled()),
                CullEnabled,
                on => PerfOverrides.Cull = on),
            Row(
                "damage-numbers",
                "Damage numbers",
                "Drops ordinary damage numbers once the particle and spawn caps are hot. Crits and marked colors stay.",
                "ROR-O/patches/OptimizeDamageNumberHotspots_Patch.cs",
                "shipgraveyard",
                "Siren's Call (shipgraveyard)",
                "Fight a dense crowd so many damage numbers spawn. The gate is Enable Load Shedding.",
                PerfSampleKind.Live,
                () => OnOff(ROROConfig.EnableDamageNumberLoadShedding)),
            Row(
                "dynamic-bone-throttle",
                "Dynamic bone throttle",
                "Steps distant and off-screen DynamicBones less often, with a grace period after they leave the screen.",
                "ROR-O/patches/OptimizeDynamicBoneHotspots_Patch.cs",
                "shipgraveyard",
                "Siren's Call (shipgraveyard)",
                "Watch characters with DynamicBones, then look away so some leave the screen.",
                PerfSampleKind.Live,
                () => OnOff(ROROConfig.EnableDynamicBoneInvisibleThrottling),
                () => ROROConfig.EnableDynamicBoneInvisibleThrottling,
                on => PerfOverrides.Bones = on),
            Row(
                "dynamic-bone-jobs",
                "Dynamic bone jobs",
                "Runs DynamicBone simulation in a job beside LateUpdate instead of on the main thread alone.",
                "ROR-O/patches/DynamicBoneJobs.cs",
                "shipgraveyard",
                "Siren's Call (shipgraveyard)",
                "Keep several DynamicBones simulating. The gate is Multithreaded Simulation, and it is off when the job failed to install.",
                PerfSampleKind.Live,
                () => OnOff(DynamicBoneJobs.Active),
                () => DynamicBoneJobs.Active,
                on => PerfOverrides.Jobs = on),
            Row(
                "effect-pools",
                "Effect pools",
                "Keeps hot effect copies parked and skips the forced GC.Collect on pool teardown.",
                "ROR-O/patches/EffectPools.cs",
                "shipgraveyard",
                "Siren's Call (shipgraveyard)",
                "Fight so effects spawn more than once. Parking runs only while Keep Effect Pools is on.",
                PerfSampleKind.Live,
                () => OnOff(EffectRuntime.KeepPools)),
            Row(
                "ui-utility",
                "HUD utility hotspots",
                "Caches lookups on nameplates, the bazaar, screen damage, stock displays, and a handful of item controllers.",
                "ROR-O/patches/OptimizeUiAndUtilityHotspots_Patch.cs",
                "bazaar",
                "Bazaar Between Time (bazaar)",
                "Stand in the bazaar so the shop and its stock displays tick. Nameplates also run in a stage.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "more-hotspots",
                "Triggers and lifts",
                "Caches rigidbody and body lookups on network visualizers, zone triggers, and the bazaar lift.",
                "ROR-O/patches/OptimizeMoreHotspots_Patch.cs",
                "bazaar",
                "Bazaar Between Time (bazaar)",
                "Ride the bazaar lift or stand in a multi-body trigger.",
                PerfSampleKind.Live,
                NotToggleable),
            Row(
                "steam-p2p",
                "Steam P2P",
                "Moves client Steam packet send and receive off the main thread and throttles session checks.",
                "ROR-O/patches/OptimizeSteamP2PPolling_Patch.cs",
                "",
                "",
                "Use a remote Steam peer for traffic and reconnect checks. Solo measures idle polling only.",
                PerfSampleKind.Live,
                () => OnOff(SteamP2PSettings.Threaded))
        };

        // Not listed: OptimizedComponentCache is the shared lookup table behind the hotspot patches.
        // HitchWatch, the frame graph, the profiler toggle, and the network debug overlay measure or draw; they are not optimization systems.

        private static PerfSystem Row(
            string id,
            string name,
            string optimizes,
            string source,
            string scene,
            string place,
            string instruction,
            PerfSampleKind kind,
            Func<string> gate,
            Func<bool>? isOn = null,
            Action<bool>? apply = null)
        {
            return new PerfSystem(id, name, optimizes, source, scene, place, instruction, kind, gate, isOn, apply);
        }

        private static string OnOff(bool on)
        {
            return on ? "on" : "off";
        }

        private static string Entry(ConfigEntry<bool>? entry)
        {
            return entry?.Value == true ? "on" : "off";
        }

        private static bool CullEnabled() => PerfOverrides.Cull ?? EffectRuntime.CullSecondary?.Value == true;

        private static string AnimatorGate()
        {
            return PerfOverrides.VanillaAnimator ? "vanilla" : "patched";
        }

        private static string NotToggleable()
        {
            return "not-toggleable";
        }

        private static string CompiledOut()
        {
            return "compiled out";
        }

        private static string Pace()
        {
            return WarmPaceSettings.Current == WarmPace.Faster ? "Faster" : "Lazy";
        }

        private static string LookingGate()
        {
            return OptimizeLookingGlassPatch.Applied ? "on" : "not installed";
        }
    }
}
#endif
