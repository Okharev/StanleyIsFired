using System;
using System.Collections.Generic;
using UnityEngine;

namespace TimTest.FractureSystem
{
    public struct FractureConfig
    {
        public int ShardCount;
        public float ImpactConcentration;
        public int RandomSeed;
        public bool SplitDisconnectedIslands;
        public float MinShardVolumeRatio;
        public int CapSubmeshIndex;
        public int TotalSubmeshCount;
        public float InteriorUVScale;
    }

    public struct ShardData
    {
        public Mesh Mesh;
        public Vector3 LocalCentroid;
        public float DistanceFromImpact;
        public float NormalizedDistance;
        public float Volume;
    }

    /// <summary>
    /// Generates impact-propagating 3D Voronoi fractures where shard frequency increases toward the impact point.
    /// </summary>
    public static class VoronoiFracturer
    {
        private struct PlaneDef
        {
            public Vector3 Point;
            public Vector3 Normal;
        }

        /// <summary>
        /// Fractures a Unity Mesh (scaled into metric space by <paramref name="metricScale"/>)
        /// around <paramref name="impactPointMetric"/>.
        /// </summary>
        public static List<ShardData> FractureMesh(
            Mesh sourceUnityMesh,
            Vector3 metricScale,
            Vector3 impactPointMetric,
            in FractureConfig config)
        {
            List<ShardData> shards = new List<ShardData>(Mathf.Max(4, config.ShardCount));
            if (sourceUnityMesh == null || config.ShardCount <= 1)
                return shards;

            SlicerMesh source = MeshSlicer.FromUnityMesh(sourceUnityMesh, metricScale);
            if (source.Triangles.Count < 4)
                return shards;

            float originalVolume = MeshSlicer.ComputeVolume(source);
            float minVolume = Mathf.Max(1e-8f, originalVolume * Mathf.Clamp(config.MinShardVolumeRatio, 0f, 0.1f));
            float minExtent = Mathf.Max(1e-4f, source.Bounds.size.magnitude * 0.002f);

            List<Vector3> seeds = GenerateImpactBiasedSeeds(
                source.Bounds,
                impactPointMetric,
                config.ShardCount,
                config.ImpactConcentration,
                config.RandomSeed,
                source);

            if (seeds.Count < 2)
                return shards;

            // Slightly expanded AABB used to quickly determine exact active Voronoi neighbor planes per seed.
            Bounds cellBounds = source.Bounds;
            cellBounds.Expand(Mathf.Max(0.02f, source.Bounds.size.magnitude * 0.02f));

            int seedCount = seeds.Count;
            int[] neighborOrder = new int[seedCount - 1];
            float[] neighborDistSq = new float[seedCount - 1];
            List<PlaneDef> activePlanes = new List<PlaneDef>(24);

            for (int i = 0; i < seedCount; i++)
            {
                Vector3 pi = seeds[i];

                // Sort all other seeds by squared distance to pi ascending.
                int idx = 0;
                for (int j = 0; j < seedCount; j++)
                {
                    if (j == i) continue;
                    neighborOrder[idx] = j;
                    neighborDistSq[idx] = (seeds[j] - pi).sqrMagnitude;
                    idx++;
                }
                Array.Sort(neighborDistSq, neighborOrder);

                // Pre-clip a 12-triangle bounding box to find the exact minimal active Voronoi planes for seed i.
                activePlanes.Clear();
                SlicerMesh cellPoly = CreateBoxMesh(cellBounds);

                for (int k = 0; k < neighborOrder.Length; k++)
                {
                    if (cellPoly == null)
                        break;

                    float dist = Mathf.Sqrt(neighborDistSq[k]);
                    if (dist < 1e-6f)
                        continue;

                    // Exact mathematical early-out: if D > 2 * Rmax, no remaining neighbor can intersect cellPoly.
                    float rMax = MaxDistanceFromPointToBounds(pi, cellPoly.Bounds);
                    if (dist > 2f * rMax + 1e-4f)
                        break;

                    Vector3 pj = seeds[neighborOrder[k]];
                    Vector3 mid = (pi + pj) * 0.5f;
                    Vector3 normal = (pj - pi) / dist;

                    if (IsBoundsStrictlyInsideHalfSpace(cellPoly.Bounds, mid, normal))
                        continue;

                    cellPoly = MeshSlicer.ClipHalfSpace(cellPoly, mid, normal, 0, 1f);
                    if (cellPoly == null)
                        break;

                    activePlanes.Add(new PlaneDef { Point = mid, Normal = normal });
                }

                if (cellPoly == null || activePlanes.Count == 0)
                    continue;

                // Order active planes so the plane removing the bulk of the mesh executes first.
                Vector3 meshCenter = source.Bounds.center;
                activePlanes.Sort((a, b) =>
                {
                    float scoreA = Vector3.Dot(meshCenter - a.Point, a.Normal);
                    float scoreB = Vector3.Dot(meshCenter - b.Point, b.Normal);
                    return scoreB.CompareTo(scoreA);
                });

                // Clip the actual asset mesh sequentially against the minimal active planes.
                SlicerMesh clipped = source;
                for (int p = 0; p < activePlanes.Count; p++)
                {
                    clipped = MeshSlicer.ClipHalfSpace(
                        clipped,
                        activePlanes[p].Point,
                        activePlanes[p].Normal,
                        config.CapSubmeshIndex,
                        config.InteriorUVScale);

                    if (clipped == null || clipped.Triangles.Count < 4)
                    {
                        clipped = null;
                        break;
                    }
                }

                if (clipped == null)
                    continue;

                if (config.SplitDisconnectedIslands)
                {
                    List<SlicerMesh> islands = MeshSlicer.SplitConnectedComponents(clipped);
                    for (int m = 0; m < islands.Count; m++)
                        TryEmitShard(islands[m], impactPointMetric, minVolume, minExtent, config.TotalSubmeshCount, shards);
                }
                else
                {
                    TryEmitShard(clipped, impactPointMetric, minVolume, minExtent, config.TotalSubmeshCount, shards);
                }
            }

            // Normalize propagation distance [0, 1] across generated shards.
            float minDist = float.MaxValue;
            float maxDist = 0f;
            for (int i = 0; i < shards.Count; i++)
            {
                float d = shards[i].DistanceFromImpact;
                if (d < minDist) minDist = d;
                if (d > maxDist) maxDist = d;
            }

            float range = Mathf.Max(1e-5f, maxDist - minDist);
            for (int i = 0; i < shards.Count; i++)
            {
                ShardData sd = shards[i];
                sd.NormalizedDistance = Mathf.Clamp01((sd.DistanceFromImpact - minDist) / range);
                shards[i] = sd;
            }

            return shards;
        }

        /// <summary>
        /// Generates 3D Voronoi seeds concentrated toward <paramref name="impactPoint"/> with
        /// distance-scaled minimum spacing (higher frequency near impact, larger shards farther away).
        /// Also usable directly for Scene View previews without slicing the mesh.
        /// </summary>
        public static List<Vector3> GenerateImpactBiasedSeeds(
            Bounds bounds,
            Vector3 impactPoint,
            int shardCount,
            float impactConcentration,
            int randomSeed,
            SlicerMesh optionalClosedMesh = null)
        {
            List<Vector3> seeds = new List<Vector3>(Mathf.Max(2, shardCount));
            if (shardCount <= 0)
                return seeds;

            System.Random rng = randomSeed == 0
                ? new System.Random(Guid.NewGuid().GetHashCode())
                : new System.Random(randomSeed);

            Vector3 impactOrigin = bounds.ClosestPoint(impactPoint);
            float maxRadius = Mathf.Max(1e-4f, MaxDistanceFromPointToBounds(impactOrigin, bounds));

            // Estimate characteristic spacing based on mesh bounding volume and target shard count.
            Vector3 size = bounds.size;
            float effectiveVol = Mathf.Max(1e-6f, size.x * size.y * size.z);
            float baseSpacing = 0.42f * Mathf.Pow(effectiveVol / Mathf.Max(1, shardCount), 1f / 3f);

            // Concentration exponent: 0 => uniform (w = 1), higher => denser clustering near impact.
            float concentrationExp = Mathf.Max(0f, impactConcentration) * 0.85f;

            // Anchor one seed right behind the impact point to guarantee dense shattering at ground zero.
            Vector3 inwardDir = (bounds.center - impactOrigin);
            Vector3 coreSeed = inwardDir.sqrMagnitude > 1e-8f
                ? impactOrigin + inwardDir.normalized * Mathf.Min(inwardDir.magnitude * 0.15f, baseSpacing * 0.25f)
                : impactOrigin;
            seeds.Add(coreSeed);

            int maxAttempts = shardCount * 80;
            int attempts = 0;
            int failedInARow = 0;

            // Verify whether optionalClosedMesh actually accepts interior points (open meshes might fail parity test).
            bool useInsideTest = optionalClosedMesh != null &&
                                 (MeshSlicer.IsPointInside(optionalClosedMesh, bounds.center) ||
                                  MeshSlicer.IsPointInside(optionalClosedMesh, coreSeed));

            while (seeds.Count < shardCount && attempts < maxAttempts)
            {
                attempts++;

                // Uniform point inside the convex AABB, then warped radially toward impactOrigin.
                // This guarantees 100% bounds containment even on razor-thin walls or glass panes.
                Vector3 boxPoint = new Vector3(
                    Mathf.Lerp(bounds.min.x, bounds.max.x, (float)rng.NextDouble()),
                    Mathf.Lerp(bounds.min.y, bounds.max.y, (float)rng.NextDouble()),
                    Mathf.Lerp(bounds.min.z, bounds.max.z, (float)rng.NextDouble()));

                float warp = concentrationExp > 1e-4f
                    ? Mathf.Pow((float)rng.NextDouble(), concentrationExp)
                    : 1f;

                Vector3 candidate = Vector3.LerpUnclamped(impactOrigin, boxPoint, warp);

                // For concave closed meshes, avoid wasting seeds in empty cavities.
                if (useInsideTest && failedInARow < 20 && !MeshSlicer.IsPointInside(optionalClosedMesh, candidate))
                {
                    failedInARow++;
                    continue;
                }

                // Distance-scaled blue-noise spacing: tight near impact, wider farther away.
                float distToImpact = Vector3.Distance(candidate, impactOrigin);
                float normDist = Mathf.Clamp01(distToImpact / maxRadius);
                float relaxation = Mathf.Clamp01(1f - failedInARow / 35f);
                float minSpacing = baseSpacing * Mathf.Lerp(0.16f, 1.30f, normDist) * relaxation;
                float minSpacingSq = minSpacing * minSpacing;

                bool tooClose = false;
                if (minSpacingSq > 1e-10f)
                {
                    for (int s = 0; s < seeds.Count; s++)
                    {
                        if ((seeds[s] - candidate).sqrMagnitude < minSpacingSq)
                        {
                            tooClose = true;
                            break;
                        }
                    }
                }

                if (tooClose)
                {
                    failedInARow++;
                    continue;
                }

                seeds.Add(candidate);
                failedInARow = 0;
            }

            return seeds;
        }

        private static void TryEmitShard(
            SlicerMesh piece,
            Vector3 impactPointMetric,
            float minVolume,
            float minExtent,
            int totalSubmeshCount,
            List<ShardData> shards)
        {
            if (piece == null || piece.Triangles.Count < 4)
                return;

            Vector3 size = piece.Bounds.size;
            if (size.x < minExtent && size.y < minExtent && size.z < minExtent)
                return;

            float volume = MeshSlicer.ComputeVolume(piece);
            if (volume < minVolume)
                return;

            Mesh unityMesh = MeshSlicer.ToUnityMesh(piece, totalSubmeshCount, out Vector3 centroid);
            unityMesh.name = $"Shard_{shards.Count}";

            shards.Add(new ShardData
            {
                Mesh = unityMesh,
                LocalCentroid = centroid,
                DistanceFromImpact = Vector3.Distance(centroid, impactPointMetric),
                NormalizedDistance = 0f,
                Volume = volume
            });
        }

        private static bool IsBoundsStrictlyInsideHalfSpace(Bounds b, Vector3 planePoint, Vector3 planeNormal)
        {
            Vector3 e = b.extents;
            float centerDist = Vector3.Dot(b.center - planePoint, planeNormal);
            float radius = Mathf.Abs(planeNormal.x) * e.x +
                           Mathf.Abs(planeNormal.y) * e.y +
                           Mathf.Abs(planeNormal.z) * e.z;
            return centerDist + radius <= 1e-5f;
        }

        private static float MaxDistanceFromPointToBounds(Vector3 point, Bounds b)
        {
            float dx = Mathf.Max(Mathf.Abs(point.x - b.min.x), Mathf.Abs(point.x - b.max.x));
            float dy = Mathf.Max(Mathf.Abs(point.y - b.min.y), Mathf.Abs(point.y - b.max.y));
            float dz = Mathf.Max(Mathf.Abs(point.z - b.min.z), Mathf.Abs(point.z - b.max.z));
            return Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static SlicerMesh CreateBoxMesh(Bounds b)
        {
            Vector3 min = b.min;
            Vector3 max = b.max;

            Vector3 v000 = new Vector3(min.x, min.y, min.z);
            Vector3 v100 = new Vector3(max.x, min.y, min.z);
            Vector3 v110 = new Vector3(max.x, max.y, min.z);
            Vector3 v010 = new Vector3(min.x, max.y, min.z);
            Vector3 v001 = new Vector3(min.x, min.y, max.z);
            Vector3 v101 = new Vector3(max.x, min.y, max.z);
            Vector3 v111 = new Vector3(max.x, max.y, max.z);
            Vector3 v011 = new Vector3(min.x, max.y, max.z);

            SlicerMesh box = new SlicerMesh(12, 1);
            AddQuad(box, v000, v010, v110, v100, Vector3.back);
            AddQuad(box, v101, v111, v011, v001, Vector3.forward);
            AddQuad(box, v001, v011, v010, v000, Vector3.left);
            AddQuad(box, v100, v110, v111, v101, Vector3.right);
            AddQuad(box, v010, v011, v111, v110, Vector3.up);
            AddQuad(box, v001, v000, v100, v101, Vector3.down);
            box.Bounds = b;
            return box;
        }

        private static void AddQuad(SlicerMesh mesh, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
        {
            SlicerVertex va = new SlicerVertex { Position = a, Normal = normal };
            SlicerVertex vb = new SlicerVertex { Position = b, Normal = normal };
            SlicerVertex vc = new SlicerVertex { Position = c, Normal = normal };
            SlicerVertex vd = new SlicerVertex { Position = d, Normal = normal };

            mesh.Triangles.Add(new SlicerTriangle { A = va, B = vb, C = vc, SubmeshIndex = 0 });
            mesh.Triangles.Add(new SlicerTriangle { A = va, B = vc, C = vd, SubmeshIndex = 0 });
        }
    }
}
