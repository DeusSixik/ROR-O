#if DEBUG
// Dev-only. Exercise the actual patched methods before warmup, outside frame measurements.
using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using RoR2;
using RoR2.Networking;
using ROR_O.patches;
using UnityEngine;
using UnityEngine.Networking;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace ROR_O
{
    internal sealed partial class EffectRuntime
    {
        internal static void CheckWarmup(TextWriter writer)
        {
            int count = EnsureCatalog();
            for (int index = 0; index < count; index++)
            {
                var def = EffectCatalog.GetEffectDef((EffectIndex)index);
                if (def?.prefabName == null || !def.shouldPool || queued[index] || settled[index]
                    || def.prefabName.IndexOf("Explosion", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var prefab = def.prefab;
                if (!prefab || !prefab.GetComponentInChildren<ParticleSystemRenderer>(true)
                    || EffectPools.PoolTotalCount(prefab) != 0)
                {
                    continue;
                }

                // This is an isolated local run. Leave the two copies in the real scene pool.
                prefabs[index] = prefab;
                if (!TryWarm(index, 1) || EffectPools.PoolIdleCount(prefab) != 1
                    || !TryWarm(index, 2) || EffectPools.PoolIdleCount(prefab) != 2
                    || TryWarm(index, 2) || EffectPools.CheckoutCount(prefab) != 0)
                {
                    throw new InvalidOperationException("Unexpected pool growth for " + prefab.name);
                }

                int before = shaderWarmCalls;
                long us = shaderWarmMicroseconds;
                RenderPrefabShaders(prefab, index);
                if (shaderWarmCalls == before)
                {
                    throw new InvalidOperationException("Missing hidden render for " + prefab.name);
                }

                writer.WriteLine($"check effect-checks passed, {prefab.name}, idle 0/1/2/2, checked out 0, hidden render {shaderWarmMicroseconds - us} us");
                return;
            }

            throw new InvalidOperationException("No unused pooled explosion with particles");
        }
    }

    internal static class PerfExperimentChecks
    {
        private static SmoothTrailMesh? sampleTrail;
        private static Action<SmoothTrailMesh>? rebuild;

        internal static void PumpTrail()
        {
            if (sampleTrail && rebuild != null)
            {
                for (int i = 0; i < 32; i++)
                {
                    rebuild(sampleTrail!);
                }
            }
        }

        private static GameObject? particleRoot;
        private static readonly ParticleSystem[] particles = new ParticleSystem[96];

        // Keep the same simulation alive for both passes. Instantiating explosions here
        // would measure pool growth, audio and the number of successful spawns as well.
        private static void PrepareParticles()
        {
            particleRoot = new GameObject("ROR-O dev secondary particles");
            particleRoot.transform.position = Camera.main.transform.position + Vector3.up * 300f;
            for (int i = 0; i < particles.Length; i++)
            {
                var child = new GameObject("Secondary");
                child.transform.SetParent(particleRoot.transform, false);
                ParticleSystem system = particles[i] = child.AddComponent<ParticleSystem>();
                system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                var main = system.main;
                main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                main.loop = true;
                main.startLifetime = 1f;
                var emission = system.emission;
                emission.rateOverTime = 100f;
                child.AddComponent<VFXAttributes>().secondaryParticleSystem = new[] { system };
                system.Play(false);
            }
        }

        internal static int PlayingParticles()
        {
            return particles.Count(system => system && system.isPlaying);
        }

        internal static int ParticleCount => particles.Length;

        internal static void ReleaseSamples()
        {
            if (particleRoot)
            {
                UnityEngine.Object.Destroy(particleRoot);
            }

            particleRoot = null;
            Array.Clear(particles, 0, particles.Length);

            if (sampleTrail)
            {
                UnityEngine.Object.Destroy(sampleTrail!.mesh);
                UnityEngine.Object.Destroy(sampleTrail.gameObject);
            }

            sampleTrail = null;
            rebuild = null;
        }

        internal static void Run(string id, TextWriter writer)
        {
            if (id == "effect-cull")
            {
                PrepareParticles();
                return;
            }

            if (id == "effect-checks")
            {
                EffectRuntime.CheckWarmup(writer);
                return;
            }

            if (id == "settings-profiles")
            {
                SettingsProfiles.CheckProfiles(writer);
                return;
            }

            if (id == "parallel-snapshots")
            {
                ParallelSnapshotGather.ComparePoseReads(writer);
                return;
            }

            if (id != "trail-mesh" && id != "skip-clean-unet")
            {
                return;
            }

            var root = new GameObject("ROR-O dev check");
            root.SetActive(false);
            try
            {
                if (id == "trail-mesh")
                {
                    CheckMesh(root, writer);
                }
                else
                {
                    CheckIdentity(root, writer);
                }
            }
            finally
            {
                if (!sampleTrail)
                {
                    UnityEngine.Object.Destroy(root);
                }
            }
        }

        private static void CheckMesh(GameObject root, TextWriter writer)
        {
            var trail = root.AddComponent<SmoothTrailMesh>();
            var mesh = trail.mesh = new Mesh();
            var generate = AccessTools.MethodDelegate<Action<SmoothTrailMesh>>(
                AccessTools.DeclaredMethod(typeof(SmoothTrailMesh), "GenerateMesh"));
            try
            {
                foreach (int count in new[] { 3, 65, 2, 1, 32 })
                {
                    trail.pointsQueue.Clear();
                    trail.fadeVertexAlpha = count % 2 == 1;
                    for (int i = 0; i < count; i++)
                    {
                        trail.pointsQueue.Enqueue(new SmoothTrailMesh.Point
                        {
                            vertex1 = new Vector3(i, 1, 0), vertex2 = new Vector3(i, 0, 0),
                            time = Time.time - (count - i) * 0.01f
                        });
                    }

                    PerfOverrides.Trail = false;
                    generate(trail);
                    var vertices = mesh.vertices;
                    var colors = mesh.colors;
                    var uv = mesh.uv;
                    var indices = mesh.triangles;
                    var bounds = mesh.bounds;
                    PerfOverrides.Trail = true;
                    generate(trail);
                    if (!vertices.SequenceEqual(mesh.vertices) || !colors.SequenceEqual(mesh.colors)
                        || !uv.SequenceEqual(mesh.uv) || !indices.SequenceEqual(mesh.triangles) || bounds != mesh.bounds)
                    {
                        throw new InvalidOperationException("Trail mesh mismatch at " + count + " points");
                    }
                }

                Compare(writer, "trail-mesh 32 points", 12, on => PerfOverrides.Trail = on, () => generate(trail));
                PerfOverrides.Trail = true;
                var points = trail.pointsQueue;
                trail.pointsQueue = new System.Collections.Generic.Queue<SmoothTrailMesh.Point>();
                trail.pointsQueue.Enqueue(new SmoothTrailMesh.Point { time = Time.time });
                generate(trail);
                if (float.IsNaN(mesh.uv[0].y))
                {
                    throw new InvalidOperationException("Non-finite trail UV at birth");
                }

                trail.pointsQueue = points;
                sampleTrail = trail;
                rebuild = generate;
            }
            finally
            {
                PerfOverrides.Trail = false;
                if (!sampleTrail)
                {
                    UnityEngine.Object.Destroy(mesh);
                }
            }
        }

        private static void CheckIdentity(GameObject root, TextWriter writer)
        {
            var identity = root.AddComponent<NetworkIdentity>();
            var behaviours = new NetworkBehaviour[8];
            for (int i = 0; i < behaviours.Length; i++)
            {
                behaviours[i] = root.AddComponent<NetworkBehaviour>();
            }

            AccessTools.Field(typeof(NetworkIdentity), "m_NetworkBehaviours").SetValue(identity, behaviours);
            try
            {
                Compare(writer, "skip-clean-unet 8 clean behaviours", 128, on => PerfOverrides.Unet = on, identity.UNetUpdate);
                PerfOverrides.Unet = true;
                var shouldRun = AccessTools.MethodDelegate<Func<NetworkIdentity, bool>>(
                    AccessTools.DeclaredMethod(typeof(SkipCleanUNetUpdatePatch), "Prefix"));
                if (shouldRun(identity))
                {
                    throw new InvalidOperationException("Clean identity was not skipped");
                }

                behaviours[7].SetDirtyBit(1);
                if (!shouldRun(identity))
                {
                    throw new InvalidOperationException("Dirty behaviour was skipped");
                }
            }
            finally
            {
                PerfOverrides.Unet = false;
            }
        }

        // Alternate order to limit warm-cache bias. This is isolated time per call, not FPS.
        internal static void Compare(TextWriter writer, string name, int batch, Action<bool> set, Action call)
        {
            var totals = new long[2];
            var bytes = new long[2];
            const int rounds = 64;
            for (int i = -4; i < rounds; i++)
            {
                for (int half = 0; half < 2; half++)
                {
                    int pass = (i & 1) ^ half;
                    set(pass == 1);
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int j = 0; j < batch; j++)
                    {
                        call();
                    }

                    long elapsed = Stopwatch.GetTimestamp() - start;
                    if (i >= 0)
                    {
                        totals[pass] += elapsed;
                        bytes[pass] += GC.GetAllocatedBytesForCurrentThread() - allocated;
                    }
                }
            }

            double calls = rounds * batch;
            double us = 1000000d / Stopwatch.Frequency / calls;
            string allocation = bytes[0] + bytes[1] == 0 ? "no allocation data"
                : FormattableString.Invariant($"{bytes[0] / calls:F1}/{bytes[1] / calls:F1} managed bytes/call");
            writer.WriteLine(FormattableString.Invariant($"check {name} passed, {calls} calls per mode, off/on {totals[0] * us:F3}/{totals[1] * us:F3} us/call, {allocation}"));
        }
    }
}

namespace ROR_O.patches
{
    internal static partial class ParallelSnapshotGather
    {
        internal static void ComparePoseReads(TextWriter writer)
        {
            Flush();
            var loop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop().subSystemList
                .First(stage => stage.type == typeof(UnityEngine.PlayerLoop.FixedUpdate)).subSystemList;
            int tail = Array.FindIndex(loop, stage => stage.type == typeof(ParallelSnapshotFixedTail));
            int join = Array.FindIndex(loop, stage => stage.type == typeof(ParallelSnapshotBeforePhysics));
            int physics = Array.FindIndex(loop, stage => stage.type == typeof(UnityEngine.PlayerLoop.FixedUpdate.PhysicsFixedUpdate));
            if (tail < 0 || join <= tail || physics <= join)
            {
                throw new InvalidOperationException("Missing or misplaced snapshot hooks");
            }

            writer.WriteLine($"check snapshot-overlap passed, {join - tail - 1} loop entries between schedule and join");
            int motors = 0;
            int newer = 0;
            foreach (CharacterNetworkTransform character in CharacterNetworkTransform.readOnlyInstancesList)
            {
                if (!character || !ReadMotor(character, false, out var saved) || !ReadMotor(character, true, out var simulated))
                {
                    continue;
                }

                var motor = character.characterMotor.Motor;
                var expected = KinematicCharacterController.KinematicCharacterSystem.Settings.Interpolate
                    ? motor.InitialTickPosition : motor.TransientPosition;
                if (saved != expected || simulated != motor.TransientPosition)
                {
                    throw new InvalidOperationException("Motor snapshot source mismatch");
                }

                motors++;
                if (saved != simulated)
                {
                    newer++;
                }
            }

            writer.WriteLine($"check character pose sources, {motors} motors sampled, {newer} distinct simulated positions");
            var bodies = CharacterBody.readOnlyInstancesList.Where(body => body).Select(body => body.transform).Take(96).ToArray();
            if (bodies.Length < MinPosesForWorkers)
            {
                throw new InvalidOperationException("Not enough poses");
            }

            foreach (int count in new[] { MinPosesForWorkers, bodies.Length })
            {
                EnsureSources(count);
                Array.Copy(bodies, sources, count);
                bool jobs = false;
                PerfExperimentChecks.Compare(writer, "parallel-snapshots " + count + " poses", 1, on => jobs = on, () =>
                {
                    if (!jobs)
                    {
                        ReadOnMainThread(count);
                    }
                    else if (TrySchedule(count, out var handle))
                    {
                        handle.Complete();
                    }
                    else
                    {
                        throw new InvalidOperationException("Snapshot worker did not start");
                    }
                });

                if (!TrySchedule(count, out var job))
                {
                    throw new InvalidOperationException("Snapshot worker unavailable");
                }

                Unity.Jobs.JobHandle.ScheduleBatchedJobs();
                job.Complete();
                for (int i = 0; i < count; i++)
                {
                    if (valid[i] == 0 || positions[i] != bodies[i].position || rotations[i] != bodies[i].rotation)
                    {
                        throw new InvalidOperationException("Snapshot mismatch at index " + i);
                    }
                }
            }
        }
    }
}
#endif
