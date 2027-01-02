#if DEBUG
// Dev-only. Exercise the patches in the loaded game without a run or real Steam requests.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using RoR2;
using ROR_O.patches;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ROR_O
{
    internal static class PerfRegression
    {
        private static GameObject? actor;
        private static DynamicBone bone = null!;
        private static Component ik = null!;
        private static bool boneSkipped;
        private static bool ikSkipped;
        private static bool poseHeld;
        private static int frames;

        // Two consecutive frames include a skipped step for every interval >= 2.
        // Keep the same instance IDs but disable the dummy rig between checks.
        internal static bool Tick(StreamWriter report, out bool passed)
        {
            passed = false;
            if (actor == null)
            {
                actor = new GameObject("ROR-O Dev stand");
                actor.AddComponent<MeshRenderer>().enabled = false;
                bone = actor.AddComponent<DynamicBone>();
                bone.m_Root = actor.transform;
                AccessTools.DeclaredMethod(typeof(DynamicBone), "SetupParticles").Invoke(bone, null);
                ik = actor.AddComponent(OptimizeGenericIkLateUpdatePatch.InverseKinematicsType
                    ?? throw new InvalidOperationException("GenericIK is unavailable"));
                PerfOverrides.Bones = PerfOverrides.Ik = true;
                frames = 0;
                boneSkipped = ikSkipped = poseHeld = false;
            }

            actor.SetActive(true);
            if (!OptimizeDynamicBoneLateUpdatePatch.ShouldSimulate(bone))
            {
                boneSkipped = true;
                actor.transform.localPosition = Vector3.up;
                AccessTools.DeclaredMethod(typeof(DynamicBone), "PreUpdate").Invoke(bone, null);
                poseHeld = actor.transform.localPosition == Vector3.up;
            }

            MethodInfo prefix = AccessTools.DeclaredMethod(typeof(OptimizeGenericIkLateUpdatePatch), "Prefix");
            ikSkipped |= !(bool)prefix.Invoke(null, new object[] { ik });
            actor.SetActive(false);
            if (++frames < 2)
            {
                return false;
            }

            passed = Check(report, "never-visible-bone", () => boneSkipped);
            passed &= Check(report, "never-visible-ik", () => ikSkipped);
            passed &= Check(report, "skipped-bone-pose", () => poseHeld);
            passed &= Check(report, "secondary-particles", Particles);
            passed &= Check(report, "avatar-request", AvatarRequest);
            passed &= Check(report, "radial-cache", RadialCache);
            return true;
        }

        internal static void Cleanup()
        {
            if (actor != null)
            {
                Object.Destroy(actor);
                actor = null;
                bone = null!;
                ik = null!;
            }
        }

        private static bool Check(StreamWriter report, string name, Func<bool> test)
        {
            bool ok = false;
            try
            {
                ok = test();
            }
            catch (Exception error)
            {
                report.WriteLine(error.GetBaseException());
            }

            report.WriteLine(name + (ok ? " passed" : " failed"));
            return ok;
        }

        private static bool Particles()
        {
            var first = new GameObject("Playing");
            var second = new GameObject("Stopped");
            try
            {
                var playing = first.AddComponent<ParticleSystem>();
                var stopped = second.AddComponent<ParticleSystem>();
                playing.Play(false);
                stopped.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                object?[] args = { new[] { playing, stopped }, null, new EffectCullState() };
                AccessTools.DeclaredMethod(typeof(EffectRuntime), "StopSecondary").Invoke(null, args);
                bool paused = !playing.isPlaying && !stopped.isPlaying;
                AccessTools.DeclaredMethod(typeof(EffectRuntime), "PlaySecondary").Invoke(null, args);
                return paused && playing.isPlaying && !stopped.isPlaying;
            }
            finally
            {
                Object.Destroy(first);
                Object.Destroy(second);
            }
        }

        private static bool AvatarRequest()
        {
            MethodInfo prefix = AccessTools.DeclaredMethod(typeof(OptimizeSteamUserManagerGetSteamAvatarPatch), "Prefix");
            if (prefix.GetParameters().Length != 5)
            {
                return false;
            }

            var id = (RoR2.PlatformID)ulong.MaxValue;
            var size = default(UserManager.AvatarSize);
            var previous = new Texture2D(1, 1);
            var next = new Texture2D(1, 1);
            try
            {
                bool delivered = false;
                bool notified = false;
                Action<Texture2D> receive = texture => delivered = texture == next;
                object?[] args = { id, actor, previous, size, receive };
                if (!(bool)prefix.Invoke(null, args) || args[2] != null)
                {
                    return false;
                }

                bool duplicate = SteamAvatarHotspotCache.ShouldRunOriginalRequest(id, size, t => notified = t == next);
                ((Action<Texture2D>)args[4]!)(next);
                return !duplicate && delivered && notified;
            }
            finally
            {
                SteamAvatarHotspotCache.CompleteRequest(id, size, null);
                Object.Destroy(previous);
                Object.Destroy(next);
            }
        }

        private static bool RadialCache()
        {
            Type cache = typeof(OptimizeSphereSearch).GetNestedType("HurtBoxQueryCache", BindingFlags.NonPublic);
            object slots = AccessTools.Field(cache, "Slots").GetValue(null);
            var owner = new GameObject("Radial force");
            try
            {
                var force = owner.AddComponent<RadialForce>();
                object[] args = { force, new List<HurtBox>() };
                MethodInfo read = AccessTools.DeclaredMethod(cache, "TryFill");
                bool cold = !(bool)read.Invoke(null, args);
                AccessTools.DeclaredMethod(cache, "Store").Invoke(null, args);
                bool hit = (bool)read.Invoke(null, args);
                force.radius += 1f;
                return cold && hit && !(bool)read.Invoke(null, args) && slots is IFixedConditionalWeakTable;
            }
            finally
            {
                Object.Destroy(owner);
            }
        }
    }
}
#endif
