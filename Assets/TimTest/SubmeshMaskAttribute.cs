using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TimTest.FractureSystem
{
    /// <summary>
    /// Draws an int bitmask field as a named submesh/material dropdown in the Unity Inspector.
    /// Leave sibling field names empty when placed directly on a MonoBehaviour (e.g. Fracture).
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SubmeshMaskAttribute : PropertyAttribute
    {
        public readonly string MeshFilterField;
        public readonly string RendererField;

        public SubmeshMaskAttribute(string meshFilterField = null, string rendererField = null)
        {
            MeshFilterField = meshFilterField;
            RendererField = rendererField;
        }
    }

    public readonly struct PartitionedMeshResult
    {
        public readonly Mesh FracturableMesh;
        public readonly Material[] FracturableMaterials;
        public readonly Mesh IntactMesh;
        public readonly Material[] IntactMaterials;
        public readonly float FracturableAreaRatio;
        public readonly bool IsPartialSplit;

        public bool HasFracturable => FracturableMesh != null;
        public bool HasIntact => IntactMesh != null;

        public PartitionedMeshResult(
            Mesh fracturableMesh,
            Material[] fracturableMaterials,
            Mesh intactMesh,
            Material[] intactMaterials,
            float fracturableAreaRatio,
            bool isPartialSplit)
        {
            FracturableMesh = fracturableMesh;
            FracturableMaterials = fracturableMaterials;
            IntactMesh = intactMesh;
            IntactMaterials = intactMaterials;
            FracturableAreaRatio = fracturableAreaRatio;
            IsPartialSplit = isPartialSplit;
        }
    }

    /// <summary>
    /// Splits multi-submesh FBX meshes into vertex-compacted Fracturable and Intact meshes.
    /// Geometry splits are cached by (Mesh EntityId, NormalizedSubmeshMask) while materials
    /// are remapped per renderer so material overrides on shared FBX meshes stay independent.
    /// </summary>
    public static class SubmeshFracturePartitioner
    {
        private readonly struct CacheKey : IEquatable<CacheKey>
        {
            public readonly EntityId MeshId;
            public readonly uint NormalizedMask;

            public CacheKey(EntityId meshId, uint normalizedMask)
            {
                MeshId = meshId;
                NormalizedMask = normalizedMask;
            }

            public bool Equals(CacheKey other) => MeshId == other.MeshId && NormalizedMask == other.NormalizedMask;
            public override bool Equals(object obj) => obj is CacheKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(MeshId, NormalizedMask);
        }

        private sealed class CachedGeometrySplit
        {
            public Mesh FracturableMesh;
            public int[] FracturableSubmeshIndices;
            public Mesh IntactMesh;
            public int[] IntactSubmeshIndices;
            public float FracturableAreaRatio;
        }

        private static readonly Dictionary<CacheKey, CachedGeometrySplit> _cache = new Dictionary<CacheKey, CachedGeometrySplit>(64);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnDomainReload() => ClearCache();

        public static void ClearCache()
        {
            foreach (KeyValuePair<CacheKey, CachedGeometrySplit> kv in _cache)
            {
                DestroyMeshSafe(kv.Value.FracturableMesh);
                DestroyMeshSafe(kv.Value.IntactMesh);
            }
            _cache.Clear();
        }

        public static uint NormalizeMask(int rawMask, int submeshCount)
        {
            if (submeshCount <= 0) return 0u;
            uint allBits = submeshCount >= 32 ? uint.MaxValue : (1u << submeshCount) - 1u;
            return ((uint)rawMask) & allBits;
        }

        public static bool IsPartialSelection(Mesh source, int rawMask)
        {
            if (source == null) return false;
            int count = source.subMeshCount;
            if (count <= 1) return false;
            uint allBits = count >= 32 ? uint.MaxValue : (1u << count) - 1u;
            uint normalized = ((uint)rawMask) & allBits;
            return normalized != 0u && normalized != allBits;
        }

        public static PartitionedMeshResult GetOrBuild(Mesh source, Material[] sourceMaterials, int rawSubmeshMask)
        {
            if (source == null)
                return default;

            int submeshCount = Mathf.Max(1, source.subMeshCount);
            uint allBits = submeshCount >= 32 ? uint.MaxValue : (1u << submeshCount) - 1u;
            uint normalized = ((uint)rawSubmeshMask) & allBits;

            if (normalized == 0u)
                return new PartitionedMeshResult(null, null, source, sourceMaterials, 0f, isPartialSplit: false);

            if (normalized == allBits)
                return new PartitionedMeshResult(source, sourceMaterials, null, null, 1f, isPartialSplit: false);

            if (!source.isReadable)
            {
                Debug.LogError(
                    $"[SubmeshFracturePartitioner] Mesh '{source.name}' is not readable. Enable 'Read/Write' in Model Import Settings.",
                    source);
                return default;
            }

            CacheKey key = new CacheKey(source.GetEntityId(), normalized);
            if (!_cache.TryGetValue(key, out CachedGeometrySplit split) ||
                (split.FracturableMesh == null && split.FracturableSubmeshIndices.Length > 0) ||
                (split.IntactMesh == null && split.IntactSubmeshIndices.Length > 0))
            {
                split = BuildGeometrySplit(source, normalized, rawSubmeshMask == -1);
                _cache[key] = split;
            }

            Material[] fracMats = RemapMaterials(sourceMaterials, split.FracturableSubmeshIndices);
            Material[] intactMats = RemapMaterials(sourceMaterials, split.IntactSubmeshIndices);

            return new PartitionedMeshResult(
                split.FracturableMesh,
                fracMats,
                split.IntactMesh,
                intactMats,
                split.FracturableAreaRatio,
                isPartialSplit: split.FracturableMesh != null && split.IntactMesh != null);
        }

        private static CachedGeometrySplit BuildGeometrySplit(Mesh src, uint normalizedMask, bool selectOverflowSubmeshes)
        {
            Vector3[] srcVerts = src.vertices;
            Vector3[] srcNorms = src.normals;
            Vector4[] srcTangs = src.tangents;
            Vector2[] srcUv0 = src.uv;
            Vector2[] srcUv1 = src.uv2;
            Color[] srcCols = src.colors;

            bool hasNorms = srcNorms != null && srcNorms.Length == srcVerts.Length;
            bool hasTangs = srcTangs != null && srcTangs.Length == srcVerts.Length;
            bool hasUv0 = srcUv0 != null && srcUv0.Length == srcVerts.Length;
            bool hasUv1 = srcUv1 != null && srcUv1.Length == srcVerts.Length;
            bool hasCols = srcCols != null && srcCols.Length == srcVerts.Length;

            int submeshCount = src.subMeshCount;
            var fracTris = new List<int[]>(submeshCount);
            var fracIndices = new List<int>(submeshCount);
            var intactTris = new List<int[]>(submeshCount);
            var intactIndices = new List<int>(submeshCount);

            float fracArea = 0f;
            float totalArea = 0f;

            for (int s = 0; s < submeshCount; s++)
            {
                int[] tris = src.GetTriangles(s);
                if (tris == null || tris.Length < 3)
                    continue;

                float submeshArea = ComputeSurfaceArea(srcVerts, tris);
                totalArea += submeshArea;

                bool isFracturable = s < 32
                    ? (normalizedMask & (1u << s)) != 0u
                    : selectOverflowSubmeshes;

                if (isFracturable)
                {
                    fracTris.Add(tris);
                    fracIndices.Add(s);
                    fracArea += submeshArea;
                }
                else
                {
                    intactTris.Add(tris);
                    intactIndices.Add(s);
                }
            }

            // Both meshes remain readable: FracturableMesh feeds VoronoiFracturer,
            // IntactMesh can be assigned directly to a runtime MeshCollider.
            Mesh fracMesh = BuildCompactedMesh(
                $"{src.name}_Fracturable",
                srcVerts, srcNorms, srcTangs, srcUv0, srcUv1, srcCols,
                hasNorms, hasTangs, hasUv0, hasUv1, hasCols,
                fracTris);

            Mesh intactMesh = BuildCompactedMesh(
                $"{src.name}_Intact",
                srcVerts, srcNorms, srcTangs, srcUv0, srcUv1, srcCols,
                hasNorms, hasTangs, hasUv0, hasUv1, hasCols,
                intactTris);

            float ratio = totalArea > 1e-6f ? Mathf.Clamp01(fracArea / totalArea) : 1f;

            return new CachedGeometrySplit
            {
                FracturableMesh = fracMesh,
                FracturableSubmeshIndices = fracIndices.ToArray(),
                IntactMesh = intactMesh,
                IntactSubmeshIndices = intactIndices.ToArray(),
                FracturableAreaRatio = ratio
            };
        }

        private static Mesh BuildCompactedMesh(
            string meshName,
            Vector3[] srcVerts,
            Vector3[] srcNorms,
            Vector4[] srcTangs,
            Vector2[] srcUv0,
            Vector2[] srcUv1,
            Color[] srcCols,
            bool hasNorms,
            bool hasTangs,
            bool hasUv0,
            bool hasUv1,
            bool hasCols,
            List<int[]> submeshTris)
        {
            if (submeshTris.Count == 0)
                return null;

            int[] remap = new int[srcVerts.Length];
            Array.Fill(remap, -1);

            var outVerts = new List<Vector3>(srcVerts.Length / 2);
            var outNorms = hasNorms ? new List<Vector3>(srcVerts.Length / 2) : null;
            var outTangs = hasTangs ? new List<Vector4>(srcVerts.Length / 2) : null;
            var outUv0 = hasUv0 ? new List<Vector2>(srcVerts.Length / 2) : null;
            var outUv1 = hasUv1 ? new List<Vector2>(srcVerts.Length / 2) : null;
            var outCols = hasCols ? new List<Color>(srcVerts.Length / 2) : null;

            var remappedSubmeshes = new int[submeshTris.Count][];

            for (int s = 0; s < submeshTris.Count; s++)
            {
                int[] srcT = submeshTris[s];
                int[] dstT = new int[srcT.Length];

                for (int i = 0; i < srcT.Length; i++)
                {
                    int oldIdx = srcT[i];
                    int newIdx = remap[oldIdx];
                    if (newIdx < 0)
                    {
                        newIdx = outVerts.Count;
                        remap[oldIdx] = newIdx;
                        outVerts.Add(srcVerts[oldIdx]);
                        if (hasNorms) outNorms.Add(srcNorms[oldIdx]);
                        if (hasTangs) outTangs.Add(srcTangs[oldIdx]);
                        if (hasUv0) outUv0.Add(srcUv0[oldIdx]);
                        if (hasUv1) outUv1.Add(srcUv1[oldIdx]);
                        if (hasCols) outCols.Add(srcCols[oldIdx]);
                    }
                    dstT[i] = newIdx;
                }

                remappedSubmeshes[s] = dstT;
            }

            Mesh mesh = new Mesh
            {
                name = meshName,
                hideFlags = HideFlags.HideAndDontSave
            };

            if (outVerts.Count > 65535)
                mesh.indexFormat = IndexFormat.UInt32;

            mesh.SetVertices(outVerts);
            if (hasNorms) mesh.SetNormals(outNorms);
            if (hasTangs) mesh.SetTangents(outTangs);
            if (hasUv0) mesh.SetUVs(0, outUv0);
            if (hasUv1) mesh.SetUVs(1, outUv1);
            if (hasCols) mesh.SetColors(outCols);

            mesh.subMeshCount = remappedSubmeshes.Length;
            for (int s = 0; s < remappedSubmeshes.Length; s++)
                mesh.SetTriangles(remappedSubmeshes[s], s, calculateBounds: false);

            mesh.RecalculateBounds();
            return mesh;
        }

        private static float ComputeSurfaceArea(Vector3[] verts, int[] tris)
        {
            float area = 0f;
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 v0 = verts[tris[i]];
                Vector3 v1 = verts[tris[i + 1]];
                Vector3 v2 = verts[tris[i + 2]];
                area += Vector3.Cross(v1 - v0, v2 - v0).magnitude * 0.5f;
            }
            return area;
        }

        private static Material[] RemapMaterials(Material[] sourceMaterials, int[] submeshIndices)
        {
            if (submeshIndices == null || submeshIndices.Length == 0)
                return null;

            Material[] result = new Material[submeshIndices.Length];
            for (int i = 0; i < submeshIndices.Length; i++)
            {
                int srcIdx = submeshIndices[i];
                result[i] = (sourceMaterials != null && srcIdx < sourceMaterials.Length)
                    ? sourceMaterials[srcIdx]
                    : null;
            }
            return result;
        }

        private static void DestroyMeshSafe(Mesh mesh)
        {
            if (mesh == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(mesh);
            else UnityEngine.Object.DestroyImmediate(mesh);
        }
    }
}