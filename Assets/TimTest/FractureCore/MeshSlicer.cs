using System;
using System.Collections.Generic;
using UnityEngine;

namespace TimTest.FractureSystem
{
    public struct SlicerVertex
    {
        public Vector3 Position;
        public Vector3 Normal;
        public Vector2 UV;

        public static SlicerVertex Lerp(in SlicerVertex a, in SlicerVertex b, float t)
        {
            Vector3 n = Vector3.LerpUnclamped(a.Normal, b.Normal, t);
            float sqrMag = n.sqrMagnitude;
            if (sqrMag > 1e-12f)
                n /= Mathf.Sqrt(sqrMag);
            else
                n = a.Normal;

            return new SlicerVertex
            {
                Position = Vector3.LerpUnclamped(a.Position, b.Position, t),
                Normal = n,
                UV = Vector2.LerpUnclamped(a.UV, b.UV, t)
            };
        }
    }

    public struct SlicerTriangle
    {
        public SlicerVertex A;
        public SlicerVertex B;
        public SlicerVertex C;
        public int SubmeshIndex;
    }

    public sealed class SlicerMesh
    {
        public List<SlicerTriangle> Triangles;
        public int SubmeshCount;
        public Bounds Bounds;

        public SlicerMesh(int capacity, int submeshCount)
        {
            Triangles = new List<SlicerTriangle>(capacity);
            SubmeshCount = Mathf.Max(1, submeshCount);
            Bounds = new Bounds();
        }

        public void RecalculateBounds()
        {
            if (Triangles.Count == 0)
            {
                Bounds = new Bounds();
                return;
            }

            Vector3 min = Triangles[0].A.Position;
            Vector3 max = min;

            for (int i = 0; i < Triangles.Count; i++)
            {
                SlicerTriangle t = Triangles[i];
                Encapsulate(ref min, ref max, t.A.Position);
                Encapsulate(ref min, ref max, t.B.Position);
                Encapsulate(ref min, ref max, t.C.Position);
            }

            Bounds = new Bounds((min + max) * 0.5f, max - min);
        }

        private static void Encapsulate(ref Vector3 min, ref Vector3 max, in Vector3 p)
        {
            if (p.x < min.x) min.x = p.x;
            if (p.y < min.y) min.y = p.y;
            if (p.z < min.z) min.z = p.z;
            if (p.x > max.x) max.x = p.x;
            if (p.y > max.y) max.y = p.y;
            if (p.z > max.z) max.z = p.z;
        }
    }

    /// <summary>
    /// Exact half-space mesh slicer with concave/hole-aware polygon capping,
    /// connected-component splitting, signed volume calculation, and point-in-mesh queries.
    /// </summary>
    public static class MeshSlicer
    {
        private const float PlaneEps = 1e-6f;
        private const float DegenerateAreaSqEps = 1e-12f;

        /// <summary>
        /// Converts a Unity Mesh into a working SlicerMesh baked with a local scale (so Voronoi distances are metric).
        /// </summary>
        public static SlicerMesh FromUnityMesh(Mesh mesh, Vector3 scale)
        {
            Vector3[] verts = mesh.vertices;
            Vector3[] norms = mesh.normals;
            Vector2[] uvs = mesh.uv;

            bool hasNorms = norms != null && norms.Length == verts.Length;
            bool hasUvs = uvs != null && uvs.Length == verts.Length;

            bool flipWinding = (scale.x * scale.y * scale.z) < 0f;
            Vector3 invScale = new Vector3(
                Mathf.Abs(scale.x) > 1e-6f ? 1f / scale.x : 1f,
                Mathf.Abs(scale.y) > 1e-6f ? 1f / scale.y : 1f,
                Mathf.Abs(scale.z) > 1e-6f ? 1f / scale.z : 1f
            );

            SlicerVertex[] converted = new SlicerVertex[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 p = Vector3.Scale(verts[i], scale);
                Vector3 n = hasNorms ? Vector3.Scale(norms[i], invScale).normalized : Vector3.up;
                Vector2 uv = hasUvs ? uvs[i] : Vector2.zero;
                converted[i] = new SlicerVertex { Position = p, Normal = n, UV = uv };
            }

            int submeshCount = Mathf.Max(1, mesh.subMeshCount);
            int totalTriEstimate = mesh.triangles.Length / 3;
            SlicerMesh result = new SlicerMesh(totalTriEstimate, submeshCount);

            for (int sub = 0; sub < submeshCount; sub++)
            {
                int[] indices = mesh.GetTriangles(sub);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    SlicerVertex a = converted[indices[i]];
                    SlicerVertex b = converted[indices[i + 1]];
                    SlicerVertex c = converted[indices[i + 2]];

                    if (flipWinding)
                    {
                        SlicerVertex tmp = b;
                        b = c;
                        c = tmp;
                    }

                    if (!hasNorms)
                    {
                        Vector3 fn = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                        if (fn.sqrMagnitude > 1e-12f)
                            fn.Normalize();
                        else
                            fn = Vector3.up;
                        a.Normal = b.Normal = c.Normal = fn;
                    }

                    result.Triangles.Add(new SlicerTriangle
                    {
                        A = a,
                        B = b,
                        C = c,
                        SubmeshIndex = sub
                    });
                }
            }

            result.RecalculateBounds();
            return result;
        }

        /// <summary>
        /// Builds a Unity Mesh centered around the shard's centroid, returning the centroid offset.
        /// </summary>
        public static Mesh ToUnityMesh(SlicerMesh source, int totalSubmeshes, out Vector3 centroid)
        {
            centroid = ComputeCentroid(source);
            int triCount = source.Triangles.Count;
            int vertCount = triCount * 3;

            Vector3[] positions = new Vector3[vertCount];
            Vector3[] normals = new Vector3[vertCount];
            Vector2[] uvs = new Vector2[vertCount];

            int actualSubmeshCount = Mathf.Max(1, totalSubmeshes);
            List<int>[] submeshIndices = new List<int>[actualSubmeshCount];
            for (int s = 0; s < actualSubmeshCount; s++)
                submeshIndices[s] = new List<int>(triCount);

            int vIdx = 0;
            for (int i = 0; i < triCount; i++)
            {
                SlicerTriangle t = source.Triangles[i];
                int sub = Mathf.Clamp(t.SubmeshIndex, 0, actualSubmeshCount - 1);

                positions[vIdx] = t.A.Position - centroid;
                normals[vIdx] = t.A.Normal;
                uvs[vIdx] = t.A.UV;
                submeshIndices[sub].Add(vIdx++);

                positions[vIdx] = t.B.Position - centroid;
                normals[vIdx] = t.B.Normal;
                uvs[vIdx] = t.B.UV;
                submeshIndices[sub].Add(vIdx++);

                positions[vIdx] = t.C.Position - centroid;
                normals[vIdx] = t.C.Normal;
                uvs[vIdx] = t.C.UV;
                submeshIndices[sub].Add(vIdx++);
            }

            Mesh mesh = new Mesh
            {
                indexFormat = vertCount > 65535
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16
            };

            mesh.vertices = positions;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.subMeshCount = actualSubmeshCount;

            for (int s = 0; s < actualSubmeshCount; s++)
                mesh.SetTriangles(submeshIndices[s], s, false);

            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        /// <summary>
        /// Clips the mesh to keep the half-space Dot(p - planePoint, planeNormal) &lt;= 0,
        /// capping the newly exposed cross-section with properly oriented triangles.
        /// Returns null if the mesh is completely clipped away.
        /// </summary>
        public static SlicerMesh ClipHalfSpace(
            SlicerMesh source,
            Vector3 planePoint,
            Vector3 planeNormal,
            int capSubmeshIndex,
            float interiorUVScale)
        {
            if (source == null || source.Triangles.Count == 0)
                return null;

            planeNormal.Normalize();

            // Fast AABB classification against the half-space plane.
            Vector3 center = source.Bounds.center;
            Vector3 extents = source.Bounds.extents;
            float centerDist = Vector3.Dot(center - planePoint, planeNormal);
            float radius = Mathf.Abs(planeNormal.x) * extents.x +
                           Mathf.Abs(planeNormal.y) * extents.y +
                           Mathf.Abs(planeNormal.z) * extents.z;

            if (centerDist + radius <= PlaneEps)
                return source; // Entirely inside kept half-space.

            if (centerDist - radius >= -PlaneEps)
                return null; // Entirely outside kept half-space.

            int subCount = Mathf.Max(source.SubmeshCount, capSubmeshIndex + 1);
            SlicerMesh result = new SlicerMesh(source.Triangles.Count, subCount);
            List<(Vector3 start, Vector3 end)> cutSegments = new List<(Vector3, Vector3)>(32);

            for (int i = 0; i < source.Triangles.Count; i++)
            {
                SlicerTriangle tri = source.Triangles[i];

                float dA = SignedDistance(tri.A.Position, planePoint, planeNormal);
                float dB = SignedDistance(tri.B.Position, planePoint, planeNormal);
                float dC = SignedDistance(tri.C.Position, planePoint, planeNormal);

                bool inA = dA <= 0f;
                bool inB = dB <= 0f;
                bool inC = dC <= 0f;

                int insideCount = (inA ? 1 : 0) + (inB ? 1 : 0) + (inC ? 1 : 0);

                if (insideCount == 3)
                {
                    result.Triangles.Add(tri);
                }
                else if (insideCount == 1)
                {
                    // Rotate cyclic order so A is inside, B and C are outside.
                    SlicerVertex a, b, c;
                    float da, db, dc;
                    if (inA) { a = tri.A; b = tri.B; c = tri.C; da = dA; db = dB; dc = dC; }
                    else if (inB) { a = tri.B; b = tri.C; c = tri.A; da = dB; db = dC; dc = dA; }
                    else { a = tri.C; b = tri.A; c = tri.B; da = dC; db = dA; dc = dB; }

                    float tAB = da / (da - db);
                    float tAC = da / (da - dc);

                    SlicerVertex vAB = SlicerVertex.Lerp(a, b, tAB);
                    SlicerVertex vAC = SlicerVertex.Lerp(a, c, tAC);

                    AddTriangleIfValid(result.Triangles, a, vAB, vAC, tri.SubmeshIndex);

                    if ((vAB.Position - vAC.Position).sqrMagnitude > 1e-12f)
                        cutSegments.Add((vAC.Position, vAB.Position));
                }
                else if (insideCount == 2)
                {
                    // Rotate cyclic order so A and B are inside, C is outside.
                    SlicerVertex a, b, c;
                    float da, db, dc;
                    if (!inC) { a = tri.A; b = tri.B; c = tri.C; da = dA; db = dB; dc = dC; }
                    else if (!inA) { a = tri.B; b = tri.C; c = tri.A; da = dB; db = dC; dc = dA; }
                    else { a = tri.C; b = tri.A; c = tri.B; da = dC; db = dA; dc = dB; }

                    float tAC = da / (da - dc);
                    float tBC = db / (db - dc);

                    SlicerVertex vAC = SlicerVertex.Lerp(a, c, tAC);
                    SlicerVertex vBC = SlicerVertex.Lerp(b, c, tBC);

                    AddTriangleIfValid(result.Triangles, a, b, vBC, tri.SubmeshIndex);
                    AddTriangleIfValid(result.Triangles, a, vBC, vAC, tri.SubmeshIndex);

                    if ((vBC.Position - vAC.Position).sqrMagnitude > 1e-12f)
                        cutSegments.Add((vAC.Position, vBC.Position));
                }
            }

            if (result.Triangles.Count == 0)
                return null;

            if (cutSegments.Count >= 3)
            {
                CapCutPlane(
                    result.Triangles,
                    cutSegments,
                    planePoint,
                    planeNormal,
                    capSubmeshIndex,
                    interiorUVScale,
                    source.Bounds.size.magnitude);
            }

            result.RecalculateBounds();
            return result;
        }

        /// <summary>
        /// Splits a SlicerMesh into separate connected components (islands) based on shared vertex positions.
        /// Useful when a Voronoi cell cuts through a concave asset and captures two disconnected prongs.
        /// </summary>
        public static List<SlicerMesh> SplitConnectedComponents(SlicerMesh source)
        {
            List<SlicerMesh> components = new List<SlicerMesh>();
            if (source == null || source.Triangles.Count == 0)
                return components;

            int triCount = source.Triangles.Count;
            float scale = Mathf.Max(1e-3f, source.Bounds.size.magnitude);
            float invQuant = 1f / (scale * 1e-4f);

            Dictionary<Vector3Int, List<int>> vertexToTris = new Dictionary<Vector3Int, List<int>>(triCount * 2);
            Vector3Int[] triKeys = new Vector3Int[triCount * 3];

            for (int i = 0; i < triCount; i++)
            {
                SlicerTriangle t = source.Triangles[i];
                Vector3Int k0 = Quantize(t.A.Position, invQuant);
                Vector3Int k1 = Quantize(t.B.Position, invQuant);
                Vector3Int k2 = Quantize(t.C.Position, invQuant);

                triKeys[i * 3] = k0;
                triKeys[i * 3 + 1] = k1;
                triKeys[i * 3 + 2] = k2;

                AddToMap(vertexToTris, k0, i);
                AddToMap(vertexToTris, k1, i);
                AddToMap(vertexToTris, k2, i);
            }

            bool[] visited = new bool[triCount];
            Queue<int> queue = new Queue<int>(triCount);

            for (int i = 0; i < triCount; i++)
            {
                if (visited[i]) continue;

                SlicerMesh comp = new SlicerMesh(32, source.SubmeshCount);
                visited[i] = true;
                queue.Enqueue(i);

                while (queue.Count > 0)
                {
                    int current = queue.Dequeue();
                    comp.Triangles.Add(source.Triangles[current]);

                    for (int corner = 0; corner < 3; corner++)
                    {
                        List<int> neighbors = vertexToTris[triKeys[current * 3 + corner]];
                        for (int n = 0; n < neighbors.Count; n++)
                        {
                            int nb = neighbors[n];
                            if (!visited[nb])
                            {
                                visited[nb] = true;
                                queue.Enqueue(nb);
                            }
                        }
                    }
                }

                comp.RecalculateBounds();
                components.Add(comp);
            }

            return components;
        }

        /// <summary>
        /// Computes the exact unsigned volume of a closed triangle mesh.
        /// </summary>
        public static float ComputeVolume(SlicerMesh mesh)
        {
            if (mesh == null || mesh.Triangles.Count == 0)
                return 0f;

            Vector3 pivot = mesh.Bounds.center;
            double sum = 0.0;

            for (int i = 0; i < mesh.Triangles.Count; i++)
            {
                SlicerTriangle t = mesh.Triangles[i];
                Vector3 a = t.A.Position - pivot;
                Vector3 b = t.B.Position - pivot;
                Vector3 c = t.C.Position - pivot;
                sum += Vector3.Dot(a, Vector3.Cross(b, c));
            }

            return (float)(Math.Abs(sum) / 6.0);
        }

        /// <summary>
        /// Computes the volume-weighted centroid of a closed triangle mesh (falls back to area-weighted centroid).
        /// </summary>
        public static Vector3 ComputeCentroid(SlicerMesh mesh)
        {
            if (mesh == null || mesh.Triangles.Count == 0)
                return Vector3.zero;

            Vector3 pivot = mesh.Bounds.center;
            double volSum = 0.0;
            Vector3 weightedSum = Vector3.zero;
            double areaSum = 0.0;
            Vector3 areaCentroid = Vector3.zero;

            for (int i = 0; i < mesh.Triangles.Count; i++)
            {
                SlicerTriangle t = mesh.Triangles[i];
                Vector3 a = t.A.Position - pivot;
                Vector3 b = t.B.Position - pivot;
                Vector3 c = t.C.Position - pivot;

                Vector3 cross = Vector3.Cross(b, c);
                double signedVol6 = Vector3.Dot(a, cross);
                volSum += signedVol6;
                weightedSum += (a + b + c) * (float)(signedVol6 * 0.25);

                float area = Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                areaSum += area;
                areaCentroid += ((t.A.Position + t.B.Position + t.C.Position) / 3f) * area;
            }

            if (Math.Abs(volSum) > 1e-8)
                return pivot + weightedSum / (float)volSum;

            if (areaSum > 1e-8)
                return areaCentroid / (float)areaSum;

            return pivot;
        }

        /// <summary>
        /// Tests whether a point lies inside a closed mesh using odd-even ray intersection parity.
        /// </summary>
        public static bool IsPointInside(SlicerMesh mesh, Vector3 point)
        {
            if (mesh == null || !mesh.Bounds.Contains(point))
                return false;

            // Slightly skewed direction avoids hitting axis-aligned edges/vertices directly.
            Vector3 dir = new Vector3(0.83127f, 0.41739f, 0.36694f).normalized;
            int hits = 0;

            for (int i = 0; i < mesh.Triangles.Count; i++)
            {
                SlicerTriangle t = mesh.Triangles[i];
                if (RayIntersectsTriangle(point, dir, t.A.Position, t.B.Position, t.C.Position))
                    hits++;
            }

            return (hits & 1) == 1;
        }

        private static bool RayIntersectsTriangle(
            in Vector3 origin,
            in Vector3 dir,
            in Vector3 v0,
            in Vector3 v1,
            in Vector3 v2)
        {
            const float eps = 1e-7f;
            Vector3 e1 = v1 - v0;
            Vector3 e2 = v2 - v0;
            Vector3 h = Vector3.Cross(dir, e2);
            float a = Vector3.Dot(e1, h);
            if (a > -eps && a < eps)
                return false;

            float f = 1f / a;
            Vector3 s = origin - v0;
            float u = f * Vector3.Dot(s, h);
            if (u < 0f || u > 1f)
                return false;

            Vector3 q = Vector3.Cross(s, e1);
            float v = f * Vector3.Dot(dir, q);
            if (v < 0f || u + v > 1f)
                return false;

            float t = f * Vector3.Dot(e2, q);
            return t > eps;
        }

        private static float SignedDistance(in Vector3 p, in Vector3 planePoint, in Vector3 planeNormal)
        {
            float d = Vector3.Dot(p - planePoint, planeNormal);
            // Simulation-of-simplicity nudge prevents exact-zero coplanar degeneracies.
            if (Mathf.Abs(d) < PlaneEps)
                return -PlaneEps;
            return d;
        }

        private static void AddTriangleIfValid(
            List<SlicerTriangle> list,
            in SlicerVertex a,
            in SlicerVertex b,
            in SlicerVertex c,
            int submeshIndex)
        {
            Vector3 cross = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (cross.sqrMagnitude <= DegenerateAreaSqEps)
                return;

            list.Add(new SlicerTriangle
            {
                A = a,
                B = b,
                C = c,
                SubmeshIndex = submeshIndex
            });
        }

        private static void CapCutPlane(
            List<SlicerTriangle> targetTriangles,
            List<(Vector3 start, Vector3 end)> cutSegments,
            Vector3 planePoint,
            Vector3 planeNormal,
            int capSubmeshIndex,
            float interiorUVScale,
            float boundsDiag)
        {
            // Build orthonormal basis (u, v) on the cut plane such that Cross(u, v) == planeNormal.
            Vector3 refAxis = Mathf.Abs(planeNormal.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 uAxis = Vector3.Cross(refAxis, planeNormal).normalized;
            Vector3 vAxis = Vector3.Cross(planeNormal, uAxis).normalized;

            float weldEps = Mathf.Max(1e-5f, boundsDiag * 1e-4f);
            List<List<Vector2>> loops = ExtractLoops2D(cutSegments, planePoint, uAxis, vAxis, weldEps);
            if (loops.Count == 0)
                return;

            List<List<Vector2>> outerLoops = new List<List<Vector2>>();
            List<List<Vector2>> holeLoops = new List<List<Vector2>>();

            for (int i = 0; i < loops.Count; i++)
            {
                List<Vector2> cleaned = RemoveCollinearVertices(loops[i], weldEps);
                if (cleaned.Count < 3)
                    continue;

                float area = ComputeSignedArea2D(cleaned);
                if (area > 1e-8f)
                    outerLoops.Add(cleaned);
                else if (area < -1e-8f)
                    holeLoops.Add(cleaned);
            }

            if (outerLoops.Count == 0)
                return;

            // Merge hole loops into their smallest enclosing outer polygon.
            if (holeLoops.Count > 0)
                MergeHolesIntoOuters(outerLoops, holeLoops);

            float uvScale = interiorUVScale / Mathf.Max(1e-3f, boundsDiag);

            for (int i = 0; i < outerLoops.Count; i++)
            {
                List<Vector2> poly = outerLoops[i];
                List<(int a, int b, int c)> tris = EarClipTriangulate(poly);

                for (int t = 0; t < tris.Count; t++)
                {
                    Vector2 p0 = poly[tris[t].a];
                    Vector2 p1 = poly[tris[t].b];
                    Vector2 p2 = poly[tris[t].c];

                    Vector3 v0 = planePoint + uAxis * p0.x + vAxis * p0.y;
                    Vector3 v1 = planePoint + uAxis * p1.x + vAxis * p1.y;
                    Vector3 v2 = planePoint + uAxis * p2.x + vAxis * p2.y;

                    // Guarantee cap face normal matches planeNormal.
                    if (Vector3.Dot(Vector3.Cross(v1 - v0, v2 - v0), planeNormal) < 0f)
                    {
                        Vector3 tmp = v1;
                        v1 = v2;
                        v2 = tmp;
                    }

                    SlicerVertex sv0 = MakeCapVertex(v0, planeNormal, uAxis, vAxis, uvScale);
                    SlicerVertex sv1 = MakeCapVertex(v1, planeNormal, uAxis, vAxis, uvScale);
                    SlicerVertex sv2 = MakeCapVertex(v2, planeNormal, uAxis, vAxis, uvScale);

                    AddTriangleIfValid(targetTriangles, sv0, sv1, sv2, capSubmeshIndex);
                }
            }
        }

        private static SlicerVertex MakeCapVertex(
            in Vector3 pos,
            in Vector3 normal,
            in Vector3 uAxis,
            in Vector3 vAxis,
            float uvScale)
        {
            return new SlicerVertex
            {
                Position = pos,
                Normal = normal,
                UV = new Vector2(Vector3.Dot(pos, uAxis) * uvScale, Vector3.Dot(pos, vAxis) * uvScale)
            };
        }

        private static List<List<Vector2>> ExtractLoops2D(
            List<(Vector3 start, Vector3 end)> segments3D,
            Vector3 planePoint,
            Vector3 uAxis,
            Vector3 vAxis,
            float weldEps)
        {
            List<Vector2> weldedPoints = new List<Vector2>(segments3D.Count);
            float weldEpsSq = weldEps * weldEps;

            int FindOrAddVertex(Vector2 p)
            {
                for (int i = 0; i < weldedPoints.Count; i++)
                {
                    if ((weldedPoints[i] - p).sqrMagnitude <= weldEpsSq)
                        return i;
                }
                weldedPoints.Add(p);
                return weldedPoints.Count - 1;
            }

            List<(int from, int to)> edges = new List<(int, int)>(segments3D.Count);
            for (int i = 0; i < segments3D.Count; i++)
            {
                Vector3 d0 = segments3D[i].start - planePoint;
                Vector3 d1 = segments3D[i].end - planePoint;

                Vector2 p0 = new Vector2(Vector3.Dot(d0, uAxis), Vector3.Dot(d0, vAxis));
                Vector2 p1 = new Vector2(Vector3.Dot(d1, uAxis), Vector3.Dot(d1, vAxis));

                int i0 = FindOrAddVertex(p0);
                int i1 = FindOrAddVertex(p1);
                if (i0 == i1)
                    continue;

                // Cancel opposing duplicate edges if present.
                int reverseIdx = -1;
                for (int e = 0; e < edges.Count; e++)
                {
                    if (edges[e].from == i1 && edges[e].to == i0)
                    {
                        reverseIdx = e;
                        break;
                    }
                }

                if (reverseIdx >= 0)
                    edges.RemoveAt(reverseIdx);
                else
                    edges.Add((i0, i1));
            }

            bool[] used = new bool[edges.Count];
            List<List<Vector2>> loops = new List<List<Vector2>>();

            for (int startEdge = 0; startEdge < edges.Count; startEdge++)
            {
                if (used[startEdge])
                    continue;

                List<int> chain = new List<int>(16);
                int startVertex = edges[startEdge].from;
                int currentVertex = edges[startEdge].to;
                used[startEdge] = true;
                chain.Add(startVertex);

                int safety = edges.Count + 2;
                while (currentVertex != startVertex && safety-- > 0)
                {
                    chain.Add(currentVertex);

                    // Prefer exact vertex match.
                    int nextEdge = -1;
                    for (int e = 0; e < edges.Count; e++)
                    {
                        if (!used[e] && edges[e].from == currentVertex)
                        {
                            nextEdge = e;
                            break;
                        }
                    }

                    // Fallback: snap to nearest unused edge start within relaxed tolerance.
                    if (nextEdge < 0)
                    {
                        float bestDistSq = weldEpsSq * 400f;
                        Vector2 curPos = weldedPoints[currentVertex];
                        for (int e = 0; e < edges.Count; e++)
                        {
                            if (used[e]) continue;
                            float dSq = (weldedPoints[edges[e].from] - curPos).sqrMagnitude;
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                nextEdge = e;
                            }
                        }
                    }

                    if (nextEdge < 0)
                        break;

                    used[nextEdge] = true;
                    currentVertex = edges[nextEdge].to;
                }

                if (chain.Count >= 3)
                {
                    List<Vector2> loop = new List<Vector2>(chain.Count);
                    for (int k = 0; k < chain.Count; k++)
                        loop.Add(weldedPoints[chain[k]]);
                    loops.Add(loop);
                }
            }

            return loops;
        }

        private static List<Vector2> RemoveCollinearVertices(List<Vector2> loop, float eps)
        {
            List<Vector2> result = new List<Vector2>(loop);
            bool changed = true;
            int guard = result.Count + 4;

            while (changed && result.Count >= 3 && guard-- > 0)
            {
                changed = false;
                for (int i = 0; i < result.Count; i++)
                {
                    Vector2 prev = result[(i - 1 + result.Count) % result.Count];
                    Vector2 curr = result[i];
                    Vector2 next = result[(i + 1) % result.Count];

                    Vector2 e1 = curr - prev;
                    Vector2 e2 = next - curr;

                    if (e1.sqrMagnitude <= eps * eps ||
                        Mathf.Abs(Cross2D(e1, e2)) <= eps * (e1.magnitude + e2.magnitude) * 0.05f &&
                        Vector2.Dot(e1, e2) > 0f)
                    {
                        result.RemoveAt(i);
                        changed = true;
                        break;
                    }
                }
            }

            return result;
        }

        private static void MergeHolesIntoOuters(List<List<Vector2>> outers, List<List<Vector2>> holes)
        {
            // Sort holes by rightmost vertex X descending (Eberly bridge algorithm).
            holes.Sort((a, b) => GetRightmostX(b).CompareTo(GetRightmostX(a)));

            for (int h = 0; h < holes.Count; h++)
            {
                List<Vector2> hole = holes[h];
                int holeRightIdx = GetRightmostIndex(hole);
                Vector2 holePoint = hole[holeRightIdx];

                // Find smallest-area outer polygon containing this hole.
                int enclosingIdx = -1;
                float smallestArea = float.MaxValue;
                for (int o = 0; o < outers.Count; o++)
                {
                    if (IsPointInPolygon2D(holePoint, outers[o]))
                    {
                        float area = ComputeSignedArea2D(outers[o]);
                        if (area < smallestArea)
                        {
                            smallestArea = area;
                            enclosingIdx = o;
                        }
                    }
                }

                if (enclosingIdx < 0)
                    continue;

                List<Vector2> outer = outers[enclosingIdx];
                int bridgeOuterIdx = FindVisibleOuterVertex(outer, holePoint);
                if (bridgeOuterIdx < 0)
                    continue;

                // Splice hole into outer loop via zero-width bridge.
                List<Vector2> merged = new List<Vector2>(outer.Count + hole.Count + 2);
                for (int i = 0; i <= bridgeOuterIdx; i++)
                    merged.Add(outer[i]);

                for (int i = 0; i <= hole.Count; i++)
                    merged.Add(hole[(holeRightIdx + i) % hole.Count]);

                for (int i = bridgeOuterIdx; i < outer.Count; i++)
                    merged.Add(outer[i]);

                outers[enclosingIdx] = merged;
            }
        }

        private static int FindVisibleOuterVertex(List<Vector2> outer, Vector2 holePoint)
        {
            // Cast +X ray from holePoint to nearest intersecting outer edge.
            float bestT = float.MaxValue;
            int bestEdgeEnd = -1;
            Vector2 hitPoint = Vector2.zero;

            for (int i = 0; i < outer.Count; i++)
            {
                Vector2 a = outer[i];
                Vector2 b = outer[(i + 1) % outer.Count];

                if ((a.y <= holePoint.y && b.y > holePoint.y) ||
                    (b.y <= holePoint.y && a.y > holePoint.y))
                {
                    float frac = (holePoint.y - a.y) / (b.y - a.y);
                    float xHit = a.x + frac * (b.x - a.x);
                    if (xHit >= holePoint.x && (xHit - holePoint.x) < bestT)
                    {
                        bestT = xHit - holePoint.x;
                        hitPoint = new Vector2(xHit, holePoint.y);
                        bestEdgeEnd = a.x > b.x ? i : (i + 1) % outer.Count;
                    }
                }
            }

            if (bestEdgeEnd < 0)
            {
                // Fallback: closest outer vertex.
                float minDistSq = float.MaxValue;
                int closest = 0;
                for (int i = 0; i < outer.Count; i++)
                {
                    float d = (outer[i] - holePoint).sqrMagnitude;
                    if (d < minDistSq)
                    {
                        minDistSq = d;
                        closest = i;
                    }
                }
                return closest;
            }

            Vector2 candidate = outer[bestEdgeEnd];
            // Check if any reflex vertex of outer lies inside triangle (holePoint, hitPoint, candidate).
            int chosenIdx = bestEdgeEnd;
            float bestAngle = float.MaxValue;

            for (int i = 0; i < outer.Count; i++)
            {
                if (i == bestEdgeEnd) continue;
                Vector2 p = outer[i];
                if (p.x < holePoint.x) continue;

                if (PointInTriangle2D(p, holePoint, hitPoint, candidate))
                {
                    Vector2 dir = p - holePoint;
                    float angle = Mathf.Abs(Mathf.Atan2(dir.y, dir.x));
                    if (angle < bestAngle)
                    {
                        bestAngle = angle;
                        chosenIdx = i;
                    }
                }
            }

            return chosenIdx;
        }

        private static List<(int a, int b, int c)> EarClipTriangulate(List<Vector2> poly)
        {
            List<(int a, int b, int c)> tris = new List<(int, int, int)>(Mathf.Max(0, poly.Count - 2));
            if (poly.Count < 3)
                return tris;

            List<int> indices = new List<int>(poly.Count);
            for (int i = 0; i < poly.Count; i++)
                indices.Add(i);

            int maxIterations = poly.Count * poly.Count + 16;

            while (indices.Count > 3 && maxIterations-- > 0)
            {
                bool earFound = false;

                for (int i = 0; i < indices.Count; i++)
                {
                    int prevIdx = indices[(i - 1 + indices.Count) % indices.Count];
                    int currIdx = indices[i];
                    int nextIdx = indices[(i + 1) % indices.Count];

                    Vector2 a = poly[prevIdx];
                    Vector2 b = poly[currIdx];
                    Vector2 c = poly[nextIdx];

                    // Must be strictly convex (CCW).
                    if (Cross2D(b - a, c - a) <= 1e-10f)
                        continue;

                    // Ensure no other polygon vertex lies inside triangle (a, b, c).
                    bool containsOther = false;
                    for (int j = 0; j < indices.Count; j++)
                    {
                        int testIdx = indices[j];
                        if (testIdx == prevIdx || testIdx == currIdx || testIdx == nextIdx)
                            continue;

                        if (PointInTriangle2D(poly[testIdx], a, b, c))
                        {
                            containsOther = true;
                            break;
                        }
                    }

                    if (!containsOther)
                    {
                        tris.Add((prevIdx, currIdx, nextIdx));
                        indices.RemoveAt(i);
                        earFound = true;
                        break;
                    }
                }

                if (!earFound)
                {
                    // Numerical fallback: clip the most convex remaining vertex so we always finish cleanly.
                    int bestI = 0;
                    float bestCross = float.MinValue;
                    for (int i = 0; i < indices.Count; i++)
                    {
                        int prevIdx = indices[(i - 1 + indices.Count) % indices.Count];
                        int currIdx = indices[i];
                        int nextIdx = indices[(i + 1) % indices.Count];
                        float cr = Cross2D(poly[currIdx] - poly[prevIdx], poly[nextIdx] - poly[prevIdx]);
                        if (cr > bestCross)
                        {
                            bestCross = cr;
                            bestI = i;
                        }
                    }

                    int pI = indices[(bestI - 1 + indices.Count) % indices.Count];
                    int cI = indices[bestI];
                    int nI = indices[(bestI + 1) % indices.Count];
                    if (bestCross > 1e-12f)
                        tris.Add((pI, cI, nI));
                    indices.RemoveAt(bestI);
                }
            }

            if (indices.Count == 3)
                tris.Add((indices[0], indices[1], indices[2]));

            return tris;
        }

        private static float ComputeSignedArea2D(List<Vector2> poly)
        {
            float sum = 0f;
            for (int i = 0; i < poly.Count; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % poly.Count];
                sum += a.x * b.y - b.x * a.y;
            }
            return sum * 0.5f;
        }

        private static bool IsPointInPolygon2D(Vector2 p, List<Vector2> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 pi = poly[i];
                Vector2 pj = poly[j];
                bool intersect = ((pi.y > p.y) != (pj.y > p.y)) &&
                                 (p.x < (pj.x - pi.x) * (p.y - pi.y) / (pj.y - pi.y + 1e-12f) + pi.x);
                if (intersect)
                    inside = !inside;
            }
            return inside;
        }

        private static bool PointInTriangle2D(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross2D(b - a, p - a);
            float d2 = Cross2D(c - b, p - b);
            float d3 = Cross2D(a - c, p - c);

            bool hasNeg = (d1 < -1e-9f) || (d2 < -1e-9f) || (d3 < -1e-9f);
            bool hasPos = (d1 > 1e-9f) || (d2 > 1e-9f) || (d3 > 1e-9f);
            return !(hasNeg && hasPos);
        }

        private static float Cross2D(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private static int GetRightmostIndex(List<Vector2> poly)
        {
            int idx = 0;
            for (int i = 1; i < poly.Count; i++)
            {
                if (poly[i].x > poly[idx].x)
                    idx = i;
            }
            return idx;
        }

        private static float GetRightmostX(List<Vector2> poly) => poly[GetRightmostIndex(poly)].x;

        private static Vector3Int Quantize(Vector3 p, float invQuant)
        {
            return new Vector3Int(
                Mathf.RoundToInt(p.x * invQuant),
                Mathf.RoundToInt(p.y * invQuant),
                Mathf.RoundToInt(p.z * invQuant));
        }

        private static void AddToMap(Dictionary<Vector3Int, List<int>> map, Vector3Int key, int triIndex)
        {
            if (!map.TryGetValue(key, out List<int> list))
            {
                list = new List<int>(4);
                map[key] = list;
            }
            list.Add(triIndex);
        }
    }
}
