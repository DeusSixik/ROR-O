using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace ROR_O
{
    internal static class ROROConfig
    {
        private static ConfigEntry<bool>? enableDamageNumberLoadShedding;
        private static ConfigEntry<int>? softParticleCap;
        private static ConfigEntry<int>? hardParticleCap;
        private static ConfigEntry<int>? absoluteParticleCap;

        private static ConfigEntry<int>? softSpawnsPerFrame;
        private static ConfigEntry<int>? hardSpawnsPerFrame;
        private static ConfigEntry<int>? absoluteSpawnsPerFrame;

        private static ConfigEntry<float>? softPeakDamageFraction;
        private static ConfigEntry<float>? hardPeakDamageFraction;
        private static ConfigEntry<float>? absolutePeakDamageFraction;

        private static ConfigEntry<float>? softMinimumDamage;
        private static ConfigEntry<float>? hardMinimumDamage;
        private static ConfigEntry<float>? absoluteMinimumDamage;

        private static ConfigEntry<float>? peakDamageHalfLifeSeconds;

        private static ConfigEntry<bool>? preserveCriticalHits;
        private static ConfigEntry<bool>? preserveImportantColors;

        private static ConfigEntry<bool>? enableDynamicBoneInvisibleThrottling;
        private static ConfigEntry<int>? dynamicBoneInvisibleUpdateInterval;
        private static ConfigEntry<int>? dynamicBoneRecentlyVisibleGraceFrames;
        private static ConfigEntry<float>? dynamicBoneVisibleMidDistance;
        private static ConfigEntry<float>? dynamicBoneVisibleFarDistance;
        private static ConfigEntry<int>? dynamicBoneVisibleMidUpdateInterval;
        private static ConfigEntry<int>? dynamicBoneVisibleFarUpdateInterval;
        private static ConfigEntry<bool>? enableGenericIkInvisibleThrottling;
        private static ConfigEntry<int>? genericIkInvisibleUpdateInterval;
        private static ConfigEntry<int>? genericIkRecentlyVisibleGraceFrames;

        public static bool EnableDamageNumberLoadShedding => enableDamageNumberLoadShedding?.Value ?? true;
        public static int SoftParticleCap => softParticleCap?.Value ?? 96;
        public static int HardParticleCap => hardParticleCap?.Value ?? 144;
        public static int AbsoluteParticleCap => absoluteParticleCap?.Value ?? 208;

        public static int SoftSpawnsPerFrame => softSpawnsPerFrame?.Value ?? 18;
        public static int HardSpawnsPerFrame => hardSpawnsPerFrame?.Value ?? 32;
        public static int AbsoluteSpawnsPerFrame => absoluteSpawnsPerFrame?.Value ?? 44;

        public static float SoftPeakDamageFraction => softPeakDamageFraction?.Value ?? 0.04f;
        public static float HardPeakDamageFraction => hardPeakDamageFraction?.Value ?? 0.10f;
        public static float AbsolutePeakDamageFraction => absolutePeakDamageFraction?.Value ?? 0.20f;

        public static float SoftMinimumDamage => softMinimumDamage?.Value ?? 1f;
        public static float HardMinimumDamage => hardMinimumDamage?.Value ?? 2f;
        public static float AbsoluteMinimumDamage => absoluteMinimumDamage?.Value ?? 5f;

        public static float PeakDamageHalfLifeSeconds => peakDamageHalfLifeSeconds?.Value ?? 1.75f;

        public static bool PreserveCriticalHits => preserveCriticalHits?.Value ?? true;
        public static bool PreserveImportantColors => preserveImportantColors?.Value ?? true;

        public static bool EnableDynamicBoneInvisibleThrottling =>
#if DEBUG
            // Dev-only. Never write temporary test settings to the profile.
            PerfOverrides.Bones ??
#endif
            enableDynamicBoneInvisibleThrottling?.Value ?? true;
        public static int DynamicBoneInvisibleUpdateInterval => dynamicBoneInvisibleUpdateInterval?.Value ?? 8;
        public static int DynamicBoneRecentlyVisibleGraceFrames => dynamicBoneRecentlyVisibleGraceFrames?.Value ?? 8;
        public static float DynamicBoneVisibleMidDistance => dynamicBoneVisibleMidDistance?.Value ?? 18f;
        public static float DynamicBoneVisibleFarDistance => dynamicBoneVisibleFarDistance?.Value ?? 40f;
        public static int DynamicBoneVisibleMidUpdateInterval => dynamicBoneVisibleMidUpdateInterval?.Value ?? 2;
        public static int DynamicBoneVisibleFarUpdateInterval => dynamicBoneVisibleFarUpdateInterval?.Value ?? 4;
        public static bool EnableGenericIkInvisibleThrottling =>
#if DEBUG
            // Dev-only. Never write temporary test settings to the profile.
            PerfOverrides.Ik ??
#endif
            enableGenericIkInvisibleThrottling?.Value ?? true;
        public static int GenericIkInvisibleUpdateInterval => genericIkInvisibleUpdateInterval?.Value ?? 4;
        public static int GenericIkRecentlyVisibleGraceFrames => genericIkRecentlyVisibleGraceFrames?.Value ?? 4;

        private static ConfigEntry<SettingsProfiles.Profile>? damageNumbersProfile;
        private static ConfigEntry<SettingsProfiles.Profile>? dynamicBonesProfile;
        private static ConfigEntry<SettingsProfiles.Profile>? genericIkProfile;

        public static void Bind(ConfigFile config)
        {
            WarmPaceSettings.Bind(config);

            const string damageNumbersSection = "Damage Numbers";

            enableDamageNumberLoadShedding = config.Bind(
                damageNumbersSection,
                "Enable Load Shedding",
                true,
                OptionCopy.DamageShedding);

            softParticleCap = config.Bind(
                damageNumbersSection,
                "Soft Particle Cap",
                96,
                SettingsProfiles.Range(OptionCopy.SoftParticleCap, 1, 798));

            hardParticleCap = config.Bind(
                damageNumbersSection,
                "Hard Particle Cap",
                144,
                SettingsProfiles.Range(OptionCopy.HardParticleCap, 2, 799));

            absoluteParticleCap = config.Bind(
                damageNumbersSection,
                "Absolute Particle Cap",
                208,
                SettingsProfiles.Range(OptionCopy.AbsoluteParticleCap, 3, 800));

            softSpawnsPerFrame = config.Bind(
                damageNumbersSection,
                "Soft Spawns Per Frame",
                18,
                SettingsProfiles.Range(OptionCopy.SoftSpawnsPerFrame, 1, 198));

            hardSpawnsPerFrame = config.Bind(
                damageNumbersSection,
                "Hard Spawns Per Frame",
                32,
                SettingsProfiles.Range(OptionCopy.HardSpawnsPerFrame, 2, 199));

            absoluteSpawnsPerFrame = config.Bind(
                damageNumbersSection,
                "Absolute Spawns Per Frame",
                44,
                SettingsProfiles.Range(OptionCopy.AbsoluteSpawnsPerFrame, 3, 200));

            softPeakDamageFraction = config.Bind(
                damageNumbersSection,
                "Soft Peak Damage Fraction",
                0.04f,
                SettingsProfiles.Range(OptionCopy.SoftPeakFraction, 0f, 1f));

            hardPeakDamageFraction = config.Bind(
                damageNumbersSection,
                "Hard Peak Damage Fraction",
                0.10f,
                SettingsProfiles.Range(OptionCopy.HardPeakFraction, 0f, 1f));

            absolutePeakDamageFraction = config.Bind(
                damageNumbersSection,
                "Absolute Peak Damage Fraction",
                0.20f,
                SettingsProfiles.Range(OptionCopy.AbsolutePeakFraction, 0f, 1f));

            softMinimumDamage = config.Bind(
                damageNumbersSection,
                "Soft Minimum Damage",
                1f,
                SettingsProfiles.Range(OptionCopy.SoftMinimumDamage, 0f, 100f));

            hardMinimumDamage = config.Bind(
                damageNumbersSection,
                "Hard Minimum Damage",
                2f,
                SettingsProfiles.Range(OptionCopy.HardMinimumDamage, 0f, 100f));

            absoluteMinimumDamage = config.Bind(
                damageNumbersSection,
                "Absolute Minimum Damage",
                5f,
                SettingsProfiles.Range(OptionCopy.AbsoluteMinimumDamage, 0f, 100f));

            peakDamageHalfLifeSeconds = config.Bind(
                damageNumbersSection,
                "Peak Damage Half Life Seconds",
                1.75f,
                SettingsProfiles.Range(OptionCopy.PeakHalfLife, 0.05f, 10f));

            preserveCriticalHits = config.Bind(
                damageNumbersSection,
                "Preserve Critical Hits",
                true,
                OptionCopy.PreserveCrits);

            preserveImportantColors = config.Bind(
                damageNumbersSection,
                "Preserve Important Colors",
                true,
                OptionCopy.PreserveColors);

            damageNumbersProfile = SettingsProfiles.Begin(config, damageNumbersSection, OptionCopy.DamageProfile);
            SettingsProfiles.Ordered(1, softParticleCap, hardParticleCap, absoluteParticleCap);
            SettingsProfiles.Ordered(1, softSpawnsPerFrame, hardSpawnsPerFrame, absoluteSpawnsPerFrame);
            SettingsProfiles.Ordered(0, softPeakDamageFraction, hardPeakDamageFraction, absolutePeakDamageFraction);
            SettingsProfiles.Ordered(0, softMinimumDamage, hardMinimumDamage, absoluteMinimumDamage);
            SettingsProfiles.Add(enableDamageNumberLoadShedding, false, true, true);
            SettingsProfiles.Add(softParticleCap, 256, 96, 32);
            SettingsProfiles.Add(hardParticleCap, 384, 144, 64);
            SettingsProfiles.Add(absoluteParticleCap, 512, 208, 96);
            SettingsProfiles.Add(softSpawnsPerFrame, 48, 18, 8);
            SettingsProfiles.Add(hardSpawnsPerFrame, 72, 32, 14);
            SettingsProfiles.Add(absoluteSpawnsPerFrame, 96, 44, 22);
            SettingsProfiles.Add(softPeakDamageFraction, 0.02f, 0.04f, 0.12f);
            SettingsProfiles.Add(hardPeakDamageFraction, 0.05f, 0.10f, 0.30f);
            SettingsProfiles.Add(absolutePeakDamageFraction, 0.10f, 0.20f, 0.55f);
            SettingsProfiles.Add(softMinimumDamage, 1f, 1f, 4f);
            SettingsProfiles.Add(hardMinimumDamage, 1f, 2f, 12f);
            SettingsProfiles.Add(absoluteMinimumDamage, 2f, 5f, 25f);
            SettingsProfiles.Add(peakDamageHalfLifeSeconds, 1.0f, 1.75f, 2.0f);
            SettingsProfiles.Add(preserveCriticalHits, true, true, false);
            SettingsProfiles.Add(preserveImportantColors, true, true, true);
            SettingsProfiles.End();

            const string dynamicBonesSection = "Dynamic Bones";

            enableDynamicBoneInvisibleThrottling = config.Bind(
                dynamicBonesSection,
                "Enable Invisible Update Throttling",
                true,
                OptionCopy.BoneThrottle);

            dynamicBoneInvisibleUpdateInterval = config.Bind(
                dynamicBonesSection,
                "Invisible Update Interval",
                8,
                SettingsProfiles.Range(OptionCopy.BoneInvisibleInterval, 2, 30));

            dynamicBoneRecentlyVisibleGraceFrames = config.Bind(
                dynamicBonesSection,
                "Recently Visible Grace Frames",
                8,
                SettingsProfiles.Range(OptionCopy.BoneGrace, 0, 120));

            dynamicBoneVisibleMidDistance = config.Bind(
                dynamicBonesSection,
                "Visible Mid Distance",
                18f,
                SettingsProfiles.Range(OptionCopy.BoneMidDistance, 0f, 200f));

            dynamicBoneVisibleFarDistance = config.Bind(
                dynamicBonesSection,
                "Visible Far Distance",
                40f,
                SettingsProfiles.Range(OptionCopy.BoneFarDistance, 1f, 400f));

            dynamicBoneVisibleMidUpdateInterval = config.Bind(
                dynamicBonesSection,
                "Visible Mid Update Interval",
                2,
                SettingsProfiles.Range(OptionCopy.BoneMidInterval, 1, 30));

            dynamicBoneVisibleFarUpdateInterval = config.Bind(
                dynamicBonesSection,
                "Visible Far Update Interval",
                4,
                SettingsProfiles.Range(OptionCopy.BoneFarInterval, 1, 30));

            // Detect the profile only after every member is bound. A saved Custom profile
            // can differ from a preset solely by the simulation switch.
            ConfigEntry<bool> jobs = config.Bind(dynamicBonesSection, "Multithreaded Simulation", true, OptionCopy.BoneJobs);
            patches.DynamicBoneJobs.Bind(jobs);
            RiskOfOptionsIntegration.Hold(new RiskOfOptionsCatalog { EnableDynamicBoneJobs = jobs });
            dynamicBonesProfile = SettingsProfiles.Begin(config, dynamicBonesSection, OptionCopy.BoneProfile);
            SettingsProfiles.Ordered(1, dynamicBoneVisibleMidDistance, dynamicBoneVisibleFarDistance);
            SettingsProfiles.Ordered(0, dynamicBoneVisibleMidUpdateInterval, dynamicBoneVisibleFarUpdateInterval);
            SettingsProfiles.Add(jobs, true, true, true);
            SettingsProfiles.Add(enableDynamicBoneInvisibleThrottling, true, true, true);
            SettingsProfiles.Add(dynamicBoneInvisibleUpdateInterval, 6, 8, 20);
            SettingsProfiles.Add(dynamicBoneRecentlyVisibleGraceFrames, 18, 8, 2);
            SettingsProfiles.Add(dynamicBoneVisibleMidDistance, 80f, 18f, 12f);
            SettingsProfiles.Add(dynamicBoneVisibleFarDistance, 130f, 40f, 22f);
            SettingsProfiles.Add(dynamicBoneVisibleMidUpdateInterval, 1, 2, 3);
            SettingsProfiles.Add(dynamicBoneVisibleFarUpdateInterval, 1, 4, 8);
            SettingsProfiles.End();

            const string genericIkSection = "Generic IK";

            enableGenericIkInvisibleThrottling = config.Bind(
                genericIkSection,
                "Enable Invisible Update Throttling",
                true,
                OptionCopy.IkThrottle);

            genericIkInvisibleUpdateInterval = config.Bind(
                genericIkSection,
                "Invisible Update Interval",
                4,
                SettingsProfiles.Range(OptionCopy.IkInterval, 2, 30));

            genericIkRecentlyVisibleGraceFrames = config.Bind(
                genericIkSection,
                "Recently Visible Grace Frames",
                4,
                SettingsProfiles.Range(OptionCopy.IkGrace, 0, 120));

            genericIkProfile = SettingsProfiles.Begin(config, genericIkSection, OptionCopy.IkProfile);
            SettingsProfiles.Add(enableGenericIkInvisibleThrottling, true, true, true);
            SettingsProfiles.Add(genericIkInvisibleUpdateInterval, 2, 4, 15);
            SettingsProfiles.Add(genericIkRecentlyVisibleGraceFrames, 20, 4, 1);
            SettingsProfiles.End();

            SpawnPrewarm.Bind(config);
            EffectRuntime.Bind(config);
            FrameTimeGraph.Bind(config);

            RiskOfOptionsIntegration.Hold(new RiskOfOptionsCatalog
            {
                WarmupPace = WarmPaceSettings.Entry,
                DamageNumbersProfile = damageNumbersProfile,
                EnableDamageNumberLoadShedding = enableDamageNumberLoadShedding,
                SoftParticleCap = softParticleCap,
                HardParticleCap = hardParticleCap,
                AbsoluteParticleCap = absoluteParticleCap,
                SoftSpawnsPerFrame = softSpawnsPerFrame,
                HardSpawnsPerFrame = hardSpawnsPerFrame,
                AbsoluteSpawnsPerFrame = absoluteSpawnsPerFrame,
                SoftPeakDamageFraction = softPeakDamageFraction,
                HardPeakDamageFraction = hardPeakDamageFraction,
                AbsolutePeakDamageFraction = absolutePeakDamageFraction,
                SoftMinimumDamage = softMinimumDamage,
                HardMinimumDamage = hardMinimumDamage,
                AbsoluteMinimumDamage = absoluteMinimumDamage,
                PeakDamageHalfLifeSeconds = peakDamageHalfLifeSeconds,
                PreserveCriticalHits = preserveCriticalHits,
                PreserveImportantColors = preserveImportantColors,
                DynamicBonesProfile = dynamicBonesProfile,
                EnableDynamicBoneInvisibleThrottling = enableDynamicBoneInvisibleThrottling,
                DynamicBoneInvisibleUpdateInterval = dynamicBoneInvisibleUpdateInterval,
                DynamicBoneRecentlyVisibleGraceFrames = dynamicBoneRecentlyVisibleGraceFrames,
                DynamicBoneVisibleMidDistance = dynamicBoneVisibleMidDistance,
                DynamicBoneVisibleFarDistance = dynamicBoneVisibleFarDistance,
                DynamicBoneVisibleMidUpdateInterval = dynamicBoneVisibleMidUpdateInterval,
                DynamicBoneVisibleFarUpdateInterval = dynamicBoneVisibleFarUpdateInterval,
                GenericIkProfile = genericIkProfile,
                EnableGenericIkInvisibleThrottling = enableGenericIkInvisibleThrottling,
                GenericIkInvisibleUpdateInterval = genericIkInvisibleUpdateInterval,
                GenericIkRecentlyVisibleGraceFrames = genericIkRecentlyVisibleGraceFrames,
                SpawnsProfile = SpawnPrewarm.Profile,
                EnableSpawnPrewarm = SpawnPrewarm.EnableEntry,
                WarmStageBosses = SpawnPrewarm.WarmBossesEntry,
                SkipLongSpawnFrames = SpawnPrewarm.SkipLongFramesEntry,
                ShowMobStatus = SpawnPrewarm.ShowStatusEntry,
                LogMobStatus = SpawnPrewarm.LogStatusEntry,
                LateSpawnImmunity = SpawnPrewarm.LateSpawnImmunityEntry,
                EffectsProfile = EffectRuntime.Profile,
                EnableEffectWarmup = EffectRuntime.WarmEffects,
                KeepEffectPools = EffectRuntime.KeepPoolsEntry,
                KeepEffectCopiesActive = EffectRuntime.KeepCopiesActiveEntry,
                ActiveParkLimit = EffectRuntime.ActiveParkLimitEntry,
                WarmShaders = EffectRuntime.WarmShadersEntry,
                WarmPeakCopies = EffectRuntime.WarmPeakCopiesEntry,
                CullSecondaryEffects = EffectRuntime.CullSecondary,
                EffectCullDistance = EffectRuntime.CullDistanceEntry,
                CullEffectsOffScreen = EffectRuntime.CullOffScreenEntry,
                EffectCullInterval = EffectRuntime.CullIntervalEntry,
                ShowEffectStatus = EffectRuntime.ShowStatusEntry,
                ShowFrameGraph = FrameTimeGraph.ShowEntry,
                ShowShaderStatus = EffectRuntime.ShowShaderStatusEntry,
                LogEffectStatus = EffectRuntime.LogStatusEntry,
            });
        }
    }

    [BepInPlugin(Modguid, ModName, ModVersion)]
    [BepInDependency("com.rune580.riskofoptions", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(LookingGlassGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class RORO : BaseUnityPlugin
    {
        public static ManualLogSource? GlobalLogger { get; private set; }

        private const string Modguid = "net.sixik.plugin.roro";
        private const string ModName = "ROR-O";
        private const string ModVersion = ModVersionInfo.Value;
        private const string LookingGlassGuid = "droppod.lookingglass";

        private void Awake()
        {
#if DEBUG
            // Dev-only. A frame sample at the title screen misses plugin initialization.
            var startup = System.Diagnostics.Stopwatch.StartNew();
#endif
            GlobalLogger = Logger;
            GlobalLogger.LogInfo($"Initialize ROR-O mod: {ModName} v{ModVersion}");
#if DEBUG
            // Dev-only. Automatic runs must not migrate a player's config on disk.
            if (System.Array.Exists(System.Environment.GetCommandLineArgs(), arg => arg.StartsWith("-roro-perf=", System.StringComparison.Ordinal)))
            {
                Config.SaveOnConfigSet = false;
            }
#endif
            ROROConfig.Bind(Config);

            var harmony = new Harmony(Modguid);
            harmony.PatchAll();
            Chainloader.PluginInfos.TryGetValue(LookingGlassGuid, out var plugin);
            var lookingGlass = plugin?.Instance?.GetType().Assembly;
            if (lookingGlass != null)
            {
                patches.mods.OptimizeLookingGlassPatch.Register(harmony, lookingGlass);
            }

            patches.OptimizeSphereSearch.Install(harmony);
            EffectPools.Install(harmony);
            GlobalLogger.LogInfo("Harmony patches applied successfully!");
            if (lookingGlass != null)
            {
                patches.SkipUnchangedBuffTimerPatch.Register(lookingGlass);
            }

            HitchWatchStartup.Register(this);
            patches.DynamicBoneJobs.Install();
            patches.RegisterSteamP2PPatch.Register(this);
            patches.HostExperiments.Register(Config);
            patches.ParallelSnapshotGather.Register(this);
            patches.ReuseSmoothTrailMeshPatch.Register(this);
            patches.SkipCleanUNetUpdatePatch.Register(this);
            RiskOfOptionsIntegration.Publish();
            gameObject.AddComponent<SpawnPrewarm>();
            gameObject.AddComponent<EffectRuntime>();
            gameObject.AddComponent<LoadingProgressView>();
            gameObject.AddComponent<FrameTimeGraph>();
#if DEBUG
            // Dev-only. The stand can change scenes and spawn a stress crowd.
            gameObject.AddComponent<PerfAutotest>().AwakeMilliseconds = startup.Elapsed.TotalMilliseconds;
#endif
        }
    }
}
