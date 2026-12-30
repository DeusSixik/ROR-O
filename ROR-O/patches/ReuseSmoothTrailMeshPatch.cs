using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using RoR2;
using UnityEngine;

namespace ROR_O.patches
{
    [HarmonyPatch(typeof(SmoothTrailMesh), "GenerateMesh")]
    internal static class ReuseSmoothTrailMeshPatch
    {
        private sealed class Buffers
        {
            public Vector3[] Vertices = Array.Empty<Vector3>();
            public Vector2[] Uvs = Array.Empty<Vector2>();
            public Color[] Colors = Array.Empty<Color>();
            public int[] Indices = Array.Empty<int>();
            public int Segments;
        }

        private static readonly FixedConditionalWeakTable<SmoothTrailMesh, Buffers> BuffersByTrail = new FixedConditionalWeakTable<SmoothTrailMesh, Buffers>();

        private static ConfigEntry<bool>? entry;
        internal static bool Enabled =>
#if DEBUG
            // Dev-only. Compare the same trail without writing the profile.
            PerfOverrides.Trail ??
#endif
            entry?.Value == true;

        internal static void Register(RORO plugin)
        {
            bool previous = SettingsProfiles.TakeFlag(plugin.Config, "Network", "Experimental Trail Mesh Buffers", true);
            entry = plugin.Config.Bind(
                "Effects",
                "Reuse Trail Mesh Buffers",
                previous,
                "Reuses the vertex, UV, color and index arrays for each trail. The mesh contains only the current points. "
                    + "Turn off to compare with the original trail renderer.");
            RiskOfOptionsIntegration.Hold(new RiskOfOptionsCatalog
            {
                ReuseTrailMeshBuffers = entry,
            });
        }

        private static bool Prefix(SmoothTrailMesh __instance)
        {
            if (!Enabled)
            {
                return true;
            }

            Queue<SmoothTrailMesh.Point> points = __instance.pointsQueue;
            Mesh mesh = __instance.mesh;
            if (points == null || mesh == null)
            {
                return true;
            }

            int pointCount = points.Count;
            int vertexCount = pointCount * 2;
            int indexCount = (pointCount - 1) * 6;
            if (pointCount == 0)
            {
                mesh.Clear();
                return false;
            }

            Buffers buffers = BuffersByTrail.GetOrCreateValue(__instance);
            if (!Grow(ref buffers.Vertices, vertexCount)
                || !Grow(ref buffers.Uvs, vertexCount)
                || !Grow(ref buffers.Colors, vertexCount)
                || (indexCount > 0 && !Grow(ref buffers.Indices, indexCount)))
            {
                return true;
            }

            // Only the first vertex of each pair is colored. Even indices are overwritten, odd ones remain zero.
            bool fadeVertexAlpha = __instance.fadeVertexAlpha;
            float newest = Time.time;
            float span = newest - points.Peek().time;
            float invSpan = span > 0f ? 1f / span : 0f;
            int vertex = 0;
            foreach (SmoothTrailMesh.Point point in points)
            {
                float along = (newest - point.time) * invSpan;
                buffers.Vertices[vertex] = point.vertex1;
                buffers.Uvs[vertex] = new Vector2(1f, along);
                buffers.Colors[vertex] = new Color(1f, 1f, 1f, fadeVertexAlpha ? 1f - along : 1f);
                vertex++;
                buffers.Vertices[vertex] = point.vertex2;
                buffers.Uvs[vertex] = new Vector2(0f, along);
                vertex++;
            }

            // Segment topology is fixed. Growing the buffer preserves the previous prefix.
            int cursor = buffers.Segments * 6;
            int vertexIndex = buffers.Segments * 2;
            int segments = pointCount - 1;
            for (int segment = buffers.Segments; segment < segments; segment++)
            {
                buffers.Indices[cursor] = vertexIndex;
                buffers.Indices[cursor + 1] = vertexIndex + 1;
                buffers.Indices[cursor + 2] = vertexIndex + 2;
                buffers.Indices[cursor + 3] = vertexIndex + 3;
                buffers.Indices[cursor + 4] = vertexIndex + 1;
                buffers.Indices[cursor + 5] = vertexIndex + 2;
                cursor += 6;
                vertexIndex += 2;
            }

            buffers.Segments = Math.Max(buffers.Segments, segments);
            mesh.Clear();
            mesh.SetVertices(buffers.Vertices, 0, vertexCount);
            mesh.SetUVs(0, buffers.Uvs, 0, vertexCount);
            // Used length, not the buffer length. The whole array would upload the spare tail.
            if (mesh.subMeshCount != 1)
            {
                mesh.subMeshCount = 1;
            }

            mesh.SetTriangles(buffers.Indices, 0, indexCount, 0, false);
            mesh.SetColors(buffers.Colors, 0, vertexCount);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);
            return false;
        }

        private static bool Grow<T>(ref T[] buffer, int needed)
        {
            if (buffer.Length >= needed)
            {
                return true;
            }

            int size = buffer.Length == 0 ? 4 : buffer.Length;
            while (size < needed)
            {
                if (size > int.MaxValue / 2)
                {
                    return false;
                }

                size *= 2;
            }

            Array.Resize(ref buffer, size);
            return true;
        }
    }
}
