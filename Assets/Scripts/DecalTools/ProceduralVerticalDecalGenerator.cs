using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace DecalTools
{
    public enum DecalSpawnMode
    {
        [Tooltip("Spawns lightweight transparent Quad planes offset slightly from each vertical face.")]
        QuadPlane,

        [Tooltip("Spawns URP DecalProjector prefabs projecting into each vertical face.")]
        DecalProjector
    }

    public enum SurfaceScanScope
    {
        [Tooltip("Scans all active vertical surfaces across loaded scenes.")]
        EntireScene,

        [Tooltip("Scans only objects under Target Roots.")]
        TargetRootsOnly,

        [Tooltip("Scans only surfaces intersecting this generator's Bounds Volume.")]
        InsideBoundsVolume
    }

    public enum DistributionMode
    {
        [Tooltip("Area-weighted random scatter with minimum spacing.")]
        UniformRandom,

        [Tooltip("Natural groups/clusters of notes scattered across vertical faces.")]
        Clustered,

        [Tooltip("Aligned horizontal/vertical grid with subtle position jitter.")]
        Grid
    }

    public enum HeightFilterMode
    {
        [Tooltip("Allow placement at any height on vertical surfaces.")]
        None,

        [Tooltip("Filter by absolute world Y coordinate.")]
        WorldY,

        [Tooltip("Filter by height above the local static floor detected below each point (fallback: surface bottom).")]
        RelativeToFloor,

        [Tooltip("Filter by height above each vertical surface patch's own bottom edge.")]
        RelativeToSurfaceBottom
    }

    [Serializable]
    public struct GenerationStats
    {
        public int RenderersScanned;
        public int BoxFallbacksUsed;
        public int VerticalPatches;
        public float TotalVerticalAreaSqM;
        public int PlacedCount;
        public int RejectedHeight;
        public int RejectedBounds;
        public int RejectedSupport;
        public int RejectedOcclusion;
        public int RejectedSpacing;
        public int NonUniformParentFallback;
    }

    [Serializable]
    public sealed class DecalPoolEntry
    {
        public bool Enabled = true;
        [Min(0f)] public float Weight = 1f;
        public bool OverrideSize = false;
        [Tooltip("Custom min/max decal size (meters) when OverrideSize is enabled.")]
        public Vector2 SizeRange = new Vector2(0.25f, 0.25f);
        public string PackName = string.Empty;
        public Material PlaneMaterial;
        public GameObject DecalPrefab;
        public Texture2D Texture;

        public string DisplayName
        {
            get
            {
                if (PlaneMaterial != null) return StripKnownPrefix(PlaneMaterial.name);
                if (DecalPrefab != null) return StripKnownPrefix(DecalPrefab.name);
                if (Texture != null) return StripKnownPrefix(Texture.name);
                return "(Empty)";
            }
        }

        public bool IsUsableFor(DecalSpawnMode mode)
        {
            if (!Enabled || Weight <= 0f)
                return false;

            return mode == DecalSpawnMode.QuadPlane
                ? (PlaneMaterial != null || Texture != null)
                : DecalPrefab != null;
        }

        public Texture ResolveTexture()
        {
            if (Texture != null)
                return Texture;

            if (PlaneMaterial != null)
            {
                Texture t = GetMaterialTexture(PlaneMaterial);
                if (t != null)
                    return t;
            }

            if (DecalPrefab != null)
            {
                var proj = DecalPrefab.GetComponent<DecalProjector>();
                if (proj != null && proj.material != null)
                {
                    Texture t = GetMaterialTexture(proj.material);
                    if (t != null)
                        return t;
                }

                var mr = DecalPrefab.GetComponentInChildren<MeshRenderer>();
                if (mr != null && mr.sharedMaterial != null)
                {
                    Texture t = GetMaterialTexture(mr.sharedMaterial);
                    if (t != null)
                        return t;
                }
            }

            return null;
        }

        internal static Texture GetMaterialTexture(Material mat)
        {
            if (mat == null) return null;
            if (mat.HasProperty("Base_Map"))
            {
                Texture t = mat.GetTexture("Base_Map");
                if (t != null) return t;
            }
            if (mat.HasProperty("_BaseMap"))
            {
                Texture t = mat.GetTexture("_BaseMap");
                if (t != null) return t;
            }
            return mat.mainTexture;
        }

        private static string StripKnownPrefix(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            if (raw.StartsWith("M_DecalPlane_", StringComparison.OrdinalIgnoreCase) && raw.Length > 13) return raw.Substring(13);
            if (raw.StartsWith("M_Decal_", StringComparison.OrdinalIgnoreCase) && raw.Length > 8) return raw.Substring(8);
            if (raw.StartsWith("T_Decal_", StringComparison.OrdinalIgnoreCase) && raw.Length > 8) return raw.Substring(8);
            if (raw.StartsWith("Decal_", StringComparison.OrdinalIgnoreCase) && raw.Length > 6) return raw.Substring(6);
            return raw;
        }
    }

    /// <summary>
    /// Procedurally places decals (as transparent Quad planes or URP DecalProjectors)
    /// onto flat vertical surfaces in Edit Mode or at Runtime.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Decal Tools/Procedural Vertical Decal Generator")]
    public sealed class ProceduralVerticalDecalGenerator : MonoBehaviour
    {
        private const string ContainerName = "Generated_VerticalDecals";
        private const string PreviewContainerName = "~Preview_VerticalDecals";
        private const float EdgeSupportToleranceMeters = 0.0025f;
        private const float MicroDepthLayerStep = 0.0002f;
        private const int MicroDepthLayers = 16;

        [Header("Spawn Mode & Decal Pool")]
        [SerializeField] private DecalSpawnMode _spawnMode = DecalSpawnMode.QuadPlane;
        [SerializeField] private List<DecalPoolEntry> _decalPool = new List<DecalPoolEntry>();
        [SerializeField, HideInInspector] private List<Material> _planeMaterials = new List<Material>();
        [SerializeField, HideInInspector] private List<GameObject> _decalPrefabs = new List<GameObject>();
        [SerializeField, HideInInspector] private List<Texture2D> _fallbackTextures = new List<Texture2D>();
        [Tooltip("Uses a shuffled bag (equal weights) or avoids back-to-back repeats (custom weights).")]
        [SerializeField] private bool _balancedShuffle = true;
        [Tooltip("Preserves each texture's width/height ratio (both QuadPlane and DecalProjector modes).")]
        [SerializeField] private bool _preserveAspectRatio = true;

        [Header("Scan Scope")]
        [SerializeField] private SurfaceScanScope _scanScope = SurfaceScanScope.EntireScene;
        [SerializeField] private List<Transform> _targetRoots = new List<Transform>();
        [SerializeField] private Vector3 _volumeCenter = Vector3.zero;
        [SerializeField] private Vector3 _volumeSize = new Vector3(20f, 8f, 20f);

        [Header("Vertical Surface Filters")]
        [SerializeField] private LayerMask _surfaceLayers = ~((1 << 2) | (1 << 4) | (1 << 5));
        [Range(0.5f, 45f)]
        [Tooltip("Maximum angle deviation from perfectly vertical (0° = vertical only).")]
        [SerializeField] private float _maxSlopeDeviationDeg = 12f;
        [Min(0.01f)]
        [Tooltip("Ignore small coplanar vertical patches below this area (m²).")]
        [SerializeField] private float _minPatchArea = 0.25f;
        [Tooltip("Skip objects with a non-kinematic Rigidbody (dynamic props, ragdolls, etc.).")]
        [SerializeField] private bool _skipDynamicRigidbodies = true;
        [Tooltip("Skip meshes using transparent materials (windows, glass, existing decal planes).")]
        [SerializeField] private bool _skipTransparentRenderers = true;
        [Tooltip("Only include objects whose name contains one of these tokens (empty = allow all).")]
        [SerializeField] private List<string> _includeNameContains = new List<string>();
        [Tooltip("Exclude objects whose name contains any of these tokens (case-insensitive).")]
        [SerializeField] private List<string> _excludeNameContains = new List<string>
        {
            "Player", "Character", "NPC", "Floor", "Ceiling", "Decal", "VFX"
        };

        [Header("Height Band")]
        [SerializeField] private HeightFilterMode _heightFilter = HeightFilterMode.RelativeToFloor;
        [SerializeField] private float _minHeight = 0.65f;
        [SerializeField] private float _maxHeight = 2.35f;
        [Min(0.5f)]
        [SerializeField] private float _floorProbeDistance = 10f;

        [Header("Distribution & Density")]
        [SerializeField] private DistributionMode _distribution = DistributionMode.Clustered;
        [Min(0.01f)]
        [Tooltip("Target decals per square meter of eligible vertical surface.")]
        [SerializeField] private float _densityPerSquareMeter = 0.35f;
        [Min(1)]
        [SerializeField] private int _maxTotalDecals = 400;
        [Min(1)]
        [SerializeField] private int _maxDecalsPerPatch = 24;
        [SerializeField] private Vector2Int _clusterSizeRange = new Vector2Int(2, 5);
        [Min(0.05f)]
        [SerializeField] private float _clusterSpread = 0.45f;
        [Range(0f, 0.45f)]
        [Tooltip("Random jitter fraction applied to Grid cell centers.")]
        [SerializeField] private float _gridJitter = 0.22f;

        [Header("Transform & Spacing")]
        [SerializeField] private Vector2 _sizeRange = new Vector2(0.18f, 0.28f);
        [Range(0f, 180f)]
        [SerializeField] private float _maxRollAngleDeg = 14f;
        [Tooltip("Prevent decal quads from overlapping each other on the same face.")]
        [SerializeField] private bool _preventOverlap = true;
        [Range(0f, 0.6f)]
        [Tooltip("Allowed overlap fraction when Prevent Overlap is enabled (0 = none).")]
        [SerializeField] private float _allowedOverlap = 0.05f;
        [Min(0f)]
        [SerializeField] private float _minSpacing = 0.24f;
        [Min(0f)]
        [Tooltip("Extra inset from vertical face edges so corners never float in mid-air.")]
        [SerializeField] private float _edgeMargin = 0.03f;
        [Range(0.0005f, 0.05f)]
        [Tooltip("Distance along surface normal to lift Quad planes and prevent z-fighting.")]
        [SerializeField] private float _surfaceOffset = 0.004f;
        [Min(0.02f)]
        [Tooltip("Projection box depth when Spawn Mode is DecalProjector.")]
        [SerializeField] private float _projectorDepth = 0.15f;

        [Header("Occlusion & Parenting")]
        [Tooltip("Avoid overlapping decals already spawned by other ProceduralVerticalDecalGenerator components (e.g. Posters vs Post-its).")]
        [SerializeField] private bool _avoidOtherGenerators = true;
        [Min(0f)]
        [Tooltip("Extra clearance margin (m) kept away from other generators' decals.")]
        [SerializeField] private float _otherGeneratorMargin = 0.04f;
        [Tooltip("Raycasts in front of center and all 4 corners to skip spots blocked by furniture or intersecting walls.")]
        [SerializeField] private bool _checkPhysicsOcclusion = true;
        [SerializeField] private LayerMask _occlusionLayers = ~((1 << 2) | (1 << 4) | (1 << 5));
        [Min(0.02f)]
        [SerializeField] private float _occlusionClearance = 0.12f;
        [Tooltip("Parent each decal directly to its wall/prop when the parent has uniform scale.")]
        [SerializeField] private bool _parentToTargetSurface = false;
        [Tooltip("When enabled, Quad planes receive scene shadows (casts shadows is always off).")]
        [SerializeField] private bool _receiveShadows = true;

        [Header("Seed & Runtime")]
        [SerializeField] private int _seed = 12345;
        [SerializeField] private bool _generateOnStart = false;
        [SerializeField] private bool _drawGizmos = true;
        [SerializeField] private bool _drawPatchNormals = false;

        [SerializeField, HideInInspector] private List<GameObject> _spawnedDecals = new List<GameObject>();
        [SerializeField, HideInInspector] private GenerationStats _lastStats;

        private static Mesh _cachedQuadMesh;
        private readonly Dictionary<Texture2D, Material> _runtimeMaterials = new Dictionary<Texture2D, Material>();
        private readonly RaycastHit[] _raycastBuffer = new RaycastHit[16];
        private readonly List<PreviewPatchGizmo> _gizmoPatches = new List<PreviewPatchGizmo>();
        private readonly HashSet<GameObject> _externalDecalObjects = new HashSet<GameObject>();
        private readonly List<Vector2> _activeSizeRanges = new List<Vector2>();

        // Transient live-preview state (never saved into scenes)
        private bool _isPreviewActive;
        private bool _isSpawningPreview;
        private GameObject _previewContainer;
        private readonly List<GameObject> _previewDecals = new List<GameObject>();
        private readonly List<GameObject> _hiddenBakedDuringPreview = new List<GameObject>();

        // Cached vertical surface scan for smooth slider dragging
        private List<VerticalPatch> _cachedPatches;
        private int _cachedScanSignature;
        private int _cachedRenderersScanned;
        private int _cachedBoxFallbacks;
        private bool _lastUsedSurfaceCache;

        private struct PreviewPatchGizmo
        {
            public Vector3 Center;
            public Vector3 Normal;
        }

        private readonly struct PlaneKey : IEquatable<PlaneKey>
        {
            public readonly int OwnerId;
            public readonly int Nx;
            public readonly int Ny;
            public readonly int Nz;
            public readonly int Dist;

            public PlaneKey(int ownerId, Vector3 normal, float planeDist)
            {
                OwnerId = ownerId;
                // Quantize normal (~1.8 deg bins) and plane distance (1 cm bins)
                Nx = Mathf.RoundToInt(normal.x * 32f);
                Ny = Mathf.RoundToInt(normal.y * 32f);
                Nz = Mathf.RoundToInt(normal.z * 32f);
                Dist = Mathf.RoundToInt(planeDist * 100f);
            }

            public bool Equals(PlaneKey other)
            {
                return OwnerId == other.OwnerId && Nx == other.Nx && Ny == other.Ny && Nz == other.Nz && Dist == other.Dist;
            }

            public override bool Equals(object obj) => obj is PlaneKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = OwnerId;
                    h = (h * 397) ^ Nx;
                    h = (h * 397) ^ Ny;
                    h = (h * 397) ^ Nz;
                    h = (h * 397) ^ Dist;
                    return h;
                }
            }
        }

        private struct WorldTri
        {
            public Vector3 A, B, C;
            public Vector3 Normal;
            public float Area;
        }

        private struct Tri2D
        {
            public float Ax, Ay, Bx, By, Cx, Cy;
            public float MinX, MaxX, MinY, MaxY;
            // Unit inward edge normals (for scale-independent meter edge tolerance)
            public float E0x, E0y, E1x, E1y, E2x, E2y;
        }

        private sealed class VerticalPatch
        {
            public Transform Owner;
            public Matrix4x4 CachedMatrix;
            public Collider[] OwnerColliders;
            public Vector3 Origin;
            public Vector3 Normal;
            public Vector3 Right;
            public Vector3 Up;
            public float TotalArea;
            public float MinWorldY;
            public float MaxWorldY;
            public float MinU, MaxU, MinV, MaxV;
            public Tri2D[] Tris2D;
            public float[] CumulativeArea;

            public Vector3 ToWorld(float u, float v)
            {
                return Origin + Right * u + Up * v;
            }

            public void ToLocal2D(Vector3 worldPos, out float u, out float v)
            {
                Vector3 d = worldPos - Origin;
                u = Vector3.Dot(d, Right);
                v = Vector3.Dot(d, Up);
            }

            public bool ContainsPoint2D(float u, float v, float tolerance)
            {
                if (u < MinU - tolerance || u > MaxU + tolerance || v < MinV - tolerance || v > MaxV + tolerance)
                    return false;

                for (int i = 0; i < Tris2D.Length; i++)
                {
                    ref readonly Tri2D t = ref Tris2D[i];
                    if (u < t.MinX - tolerance || u > t.MaxX + tolerance || v < t.MinY - tolerance || v > t.MaxY + tolerance)
                        continue;

                    float d0 = (u - t.Ax) * t.E0x + (v - t.Ay) * t.E0y;
                    if (d0 < -tolerance) continue;
                    float d1 = (u - t.Bx) * t.E1x + (v - t.By) * t.E1y;
                    if (d1 < -tolerance) continue;
                    float d2 = (u - t.Cx) * t.E2x + (v - t.Cy) * t.E2y;
                    if (d2 < -tolerance) continue;

                    return true;
                }

                return false;
            }

            public Vector3 SampleRandomPoint(System.Random rng)
            {
                double target = rng.NextDouble() * TotalArea;
                int lo = 0;
                int hi = CumulativeArea.Length - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (CumulativeArea[mid] < target)
                        lo = mid + 1;
                    else
                        hi = mid;
                }

                ref readonly Tri2D t = ref Tris2D[lo];
                float r1 = (float)rng.NextDouble();
                float r2 = (float)rng.NextDouble();
                if (r1 + r2 > 1f)
                {
                    r1 = 1f - r1;
                    r2 = 1f - r2;
                }

                float u = t.Ax + r1 * (t.Bx - t.Ax) + r2 * (t.Cx - t.Ax);
                float v = t.Ay + r1 * (t.By - t.Ay) + r2 * (t.Cy - t.Ay);
                return ToWorld(u, v);
            }
        }

        private readonly struct PlacedEntry
        {
            public readonly Vector3 Position;
            public readonly Vector3 Normal;
            public readonly float Radius;

            public PlacedEntry(Vector3 position, Vector3 normal, float radius)
            {
                Position = position;
                Normal = normal;
                Radius = radius;
            }
        }

        private sealed class SpatialHash
        {
            private readonly float _invCellSize;
            private readonly Dictionary<Vector3Int, List<PlacedEntry>> _cells = new Dictionary<Vector3Int, List<PlacedEntry>>();

            public SpatialHash(float cellSize)
            {
                _invCellSize = 1f / Mathf.Max(0.1f, cellSize);
            }

            public void Add(PlacedEntry entry)
            {
                Vector3Int key = ToCell(entry.Position);
                if (!_cells.TryGetValue(key, out List<PlacedEntry> list))
                {
                    list = new List<PlacedEntry>(4);
                    _cells.Add(key, list);
                }
                list.Add(entry);
            }

            public bool IsTooClose(Vector3 pos, Vector3 normal, float radius, float minSpacing, bool preventOverlap, float allowedOverlap)
            {
                Vector3Int c = ToCell(pos);
                float overlapFactor = 1f - Mathf.Clamp01(allowedOverlap);

                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            var key = new Vector3Int(c.x + dx, c.y + dy, c.z + dz);
                            if (!_cells.TryGetValue(key, out List<PlacedEntry> list))
                                continue;

                            for (int i = 0; i < list.Count; i++)
                            {
                                PlacedEntry other = list[i];
                                // Allow decals back-to-back on opposite sides of thin walls or around 90° corners
                                if (Vector3.Dot(other.Normal, normal) < 0.5f)
                                    continue;

                                float required = minSpacing;
                                if (preventOverlap)
                                    required = Mathf.Max(required, (other.Radius + radius) * overlapFactor);

                                if ((other.Position - pos).sqrMagnitude < required * required)
                                    return true;
                            }
                        }
                    }
                }

                return false;
            }

            private Vector3Int ToCell(Vector3 p)
            {
                return new Vector3Int(
                    Mathf.FloorToInt(p.x * _invCellSize),
                    Mathf.FloorToInt(p.y * _invCellSize),
                    Mathf.FloorToInt(p.z * _invCellSize));
            }
        }

        private sealed class ShuffledBag
        {
            private readonly int _count;
            private readonly bool _balanced;
            private readonly bool _uniformWeights;
            private readonly float[] _weights;
            private readonly float _totalWeight;
            private readonly int[] _indices;
            private int _cursor;
            private int _lastPicked = -1;

            public ShuffledBag(IList<float> weights, bool balanced)
            {
                _count = weights.Count;
                _balanced = balanced;
                _weights = new float[_count];
                _indices = new int[_count];

                bool allEqual = true;
                float first = _count > 0 ? Mathf.Max(0.0001f, weights[0]) : 1f;
                float sum = 0f;

                for (int i = 0; i < _count; i++)
                {
                    float w = Mathf.Max(0.0001f, weights[i]);
                    _weights[i] = w;
                    sum += w;
                    if (Mathf.Abs(w - first) > 0.001f)
                        allEqual = false;
                    _indices[i] = i;
                }

                _uniformWeights = allEqual;
                _totalWeight = sum;
                _cursor = _count;
            }

            public int Next(System.Random rng)
            {
                if (_count <= 1)
                    return 0;

                if (!_uniformWeights)
                    return PickWeighted(rng);

                if (!_balanced)
                    return rng.Next(_count);

                if (_cursor >= _count)
                {
                    for (int i = _count - 1; i > 0; i--)
                    {
                        int j = rng.Next(i + 1);
                        int tmp = _indices[i];
                        _indices[i] = _indices[j];
                        _indices[j] = tmp;
                    }
                    // Avoid repeating the exact same decal across bag refill boundary
                    if (_indices[0] == _lastPicked)
                    {
                        int swap = rng.Next(1, _count);
                        int tmp = _indices[0];
                        _indices[0] = _indices[swap];
                        _indices[swap] = tmp;
                    }
                    _cursor = 0;
                }

                _lastPicked = _indices[_cursor++];
                return _lastPicked;
            }

            private int PickWeighted(System.Random rng)
            {
                bool skipLast = _balanced && _lastPicked >= 0 && _lastPicked < _count && _count > 1;
                float poolSum = skipLast ? (_totalWeight - _weights[_lastPicked]) : _totalWeight;
                if (poolSum <= 0f)
                {
                    skipLast = false;
                    poolSum = _totalWeight;
                }

                double target = rng.NextDouble() * poolSum;
                double acc = 0.0;
                int picked = _count - 1;

                for (int i = 0; i < _count; i++)
                {
                    if (skipLast && i == _lastPicked)
                        continue;
                    acc += _weights[i];
                    picked = i;
                    if (acc >= target)
                        break;
                }

                _lastPicked = picked;
                return picked;
            }
        }

        public DecalSpawnMode SpawnMode
        {
            get => _spawnMode;
            set => _spawnMode = value;
        }

        public SurfaceScanScope ScanScope => _scanScope;
        public Vector3 VolumeCenter { get => _volumeCenter; set => _volumeCenter = value; }
        public Vector3 VolumeSize { get => _volumeSize; set => _volumeSize = new Vector3(Mathf.Max(0.2f, value.x), Mathf.Max(0.2f, value.y), Mathf.Max(0.2f, value.z)); }
        public int Seed { get => _seed; set => _seed = value; }
        public Vector2 DefaultSizeRange
        {
            get => _sizeRange;
            set
            {
                float lo = Mathf.Max(0.02f, value.x);
                float hi = Mathf.Max(0.02f, value.y);
                _sizeRange = new Vector2(lo, hi);
            }
        }
        public GenerationStats LastStats => _lastStats;
        public int SpawnedCount => CountLiving(_spawnedDecals);
        public int PreviewCount => CountLiving(_previewDecals);
        public bool IsPreviewActive => _isPreviewActive;
        public bool LastUsedSurfaceCache => _lastUsedSurfaceCache;
        public bool ReceiveShadows => _receiveShadows;
        public List<DecalPoolEntry> DecalPool => _decalPool;
        public IReadOnlyList<GameObject> ActiveVisibleDecals => _isPreviewActive ? _previewDecals : _spawnedDecals;

        public int CountActivePoolEntries()
        {
            MigrateLegacyPoolIfNeeded();
            int count = 0;
            for (int i = 0; i < _decalPool.Count; i++)
            {
                if (_decalPool[i] != null && _decalPool[i].IsUsableFor(_spawnMode))
                    count++;
            }
            return count;
        }

        public bool MigrateLegacyPoolIfNeeded()
        {
            if (_decalPool.Count > 0)
                return false;
            if (_planeMaterials.Count == 0 && _decalPrefabs.Count == 0 && _fallbackTextures.Count == 0)
                return false;

            int max = Mathf.Max(_planeMaterials.Count, Mathf.Max(_decalPrefabs.Count, _fallbackTextures.Count));
            for (int i = 0; i < max; i++)
            {
                Material mat = i < _planeMaterials.Count ? _planeMaterials[i] : null;
                GameObject pf = i < _decalPrefabs.Count ? _decalPrefabs[i] : null;
                Texture2D tex = i < _fallbackTextures.Count ? _fallbackTextures[i] : null;
                if (mat == null && pf == null && tex == null)
                    continue;

                _decalPool.Add(new DecalPoolEntry
                {
                    Enabled = true,
                    Weight = 1f,
                    PackName = string.Empty,
                    PlaneMaterial = mat,
                    DecalPrefab = pf,
                    Texture = tex
                });
            }

            _planeMaterials.Clear();
            _decalPrefabs.Clear();
            _fallbackTextures.Clear();
            return _decalPool.Count > 0;
        }

        private void OnValidate()
        {
            MigrateLegacyPoolIfNeeded();
            for (int i = 0; i < _decalPool.Count; i++)
            {
                if (_decalPool[i] == null)
                    continue;
                if (_decalPool[i].Weight < 0f)
                    _decalPool[i].Weight = 0f;
                if (_decalPool[i].OverrideSize)
                {
                    _decalPool[i].SizeRange = new Vector2(
                        Mathf.Max(0.02f, _decalPool[i].SizeRange.x),
                        Mathf.Max(0.02f, _decalPool[i].SizeRange.y));
                }
            }
        }

        private void Start()
        {
            ClearPreview(restoreBaked: true);
            if (_generateOnStart)
                Generate();
        }

        private void OnDestroy()
        {
            ClearPreview(restoreBaked: false);
            foreach (var kv in _runtimeMaterials)
            {
                if (kv.Value != null)
                    DestroyObjectSafe(kv.Value, recordUndo: false);
            }
            _runtimeMaterials.Clear();
        }

        public void InvalidateSurfaceCache()
        {
            _cachedPatches = null;
        }

        public void RegisterExternallyBakedObject(GameObject bakedObject)
        {
            if (bakedObject != null && !_spawnedDecals.Contains(bakedObject))
                _spawnedDecals.Add(bakedObject);
        }

        public void RandomizeSeed()
        {
            _seed = UnityEngine.Random.Range(int.MinValue / 2, int.MaxValue / 2);
        }

        public void ApplyPreset(
            DistributionMode mode,
            float density,
            int maxTotal,
            Vector2 sizeRange,
            float rollDeg,
            Vector2Int clusterSize,
            float clusterSpread,
            float minSpacing,
            float? minHeight = null,
            float? maxHeight = null,
            float? edgeMargin = null,
            float? minPatchArea = null)
        {
            _distribution = mode;
            _densityPerSquareMeter = density;
            _maxTotalDecals = maxTotal;
            _sizeRange = sizeRange;
            _maxRollAngleDeg = rollDeg;
            _clusterSizeRange = clusterSize;
            _clusterSpread = clusterSpread;
            _minSpacing = minSpacing;
            if (minHeight.HasValue) _minHeight = minHeight.Value;
            if (maxHeight.HasValue) _maxHeight = maxHeight.Value;
            if (edgeMargin.HasValue) _edgeMargin = edgeMargin.Value;
            if (minPatchArea.HasValue) _minPatchArea = minPatchArea.Value;
        }

        public void ClearGenerated(bool recordUndo = false)
        {
            Transform existingContainer = transform.Find(ContainerName);
            SanitizeEditorSelectionBeforeDestroy(_spawnedDecals, existingContainer != null ? existingContainer.gameObject : null);

            _hiddenBakedDuringPreview.Clear();
            for (int i = _spawnedDecals.Count - 1; i >= 0; i--)
            {
                if (_spawnedDecals[i] != null)
                    DestroyObjectSafe(_spawnedDecals[i], recordUndo);
            }
            _spawnedDecals.Clear();

            if (existingContainer != null)
                DestroyObjectSafe(existingContainer.gameObject, recordUndo);

            if (!_isPreviewActive)
                _gizmoPatches.Clear();
        }

        public void ClearPreview(bool restoreBaked = true)
        {
            DestroyPreviewContainerOnly();
            _isPreviewActive = false;

            if (restoreBaked)
            {
                for (int i = 0; i < _hiddenBakedDuringPreview.Count; i++)
                {
                    if (_hiddenBakedDuringPreview[i] != null)
                        _hiddenBakedDuringPreview[i].SetActive(true);
                }
            }
            _hiddenBakedDuringPreview.Clear();
        }

        public GenerationStats GeneratePreview(bool forceRescan = false)
        {
            DestroyPreviewContainerOnly();

            if (!_isPreviewActive)
            {
                _hiddenBakedDuringPreview.Clear();
                for (int i = 0; i < _spawnedDecals.Count; i++)
                {
                    GameObject baked = _spawnedDecals[i];
                    if (baked != null && baked.activeSelf)
                    {
                        baked.SetActive(false);
                        _hiddenBakedDuringPreview.Add(baked);
                    }
                }
                _isPreviewActive = true;
            }

            if (forceRescan)
                InvalidateSurfaceCache();

            return GenerateInternal(recordUndo: false, isPreview: true, allowSurfaceCache: !forceRescan);
        }

        public GenerationStats BakePreview(bool recordUndo = false, bool forceRescan = false)
        {
            // Restore hidden baked objects first so Undo records them in their visible state
            ClearPreview(restoreBaked: true);
            ClearGenerated(recordUndo);
            if (forceRescan)
                InvalidateSurfaceCache();

            return GenerateInternal(recordUndo: recordUndo, isPreview: false, allowSurfaceCache: !forceRescan);
        }

        public GenerationStats Generate(bool recordUndo = false)
        {
            ClearPreview(restoreBaked: true);
            ClearGenerated(recordUndo);
            return GenerateInternal(recordUndo: recordUndo, isPreview: false, allowSurfaceCache: true);
        }

        private void DestroyPreviewContainerOnly()
        {
            SanitizeEditorSelectionBeforeDestroy(_previewDecals, _previewContainer);

            for (int i = _previewDecals.Count - 1; i >= 0; i--)
            {
                if (_previewDecals[i] != null)
                    DestroyObjectSafe(_previewDecals[i], recordUndo: false);
            }
            _previewDecals.Clear();

            if (_previewContainer != null)
            {
                DestroyObjectSafe(_previewContainer, recordUndo: false);
                _previewContainer = null;
            }

            // Also clean any orphaned preview child left after a reload
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                Transform child = transform.GetChild(i);
                if (child != null && child.name == PreviewContainerName)
                {
                    SanitizeEditorSelectionBeforeDestroy(null, child.gameObject);
                    DestroyObjectSafe(child.gameObject, recordUndo: false);
                }
            }
        }

        private void SanitizeEditorSelectionBeforeDestroy(List<GameObject> items, GameObject container)
        {
#if UNITY_EDITOR
            if (Application.isPlaying)
                return;

            UnityEngine.Object[] current = Selection.objects;
            if (current == null || current.Length == 0)
                return;

            HashSet<GameObject> doomed = null;
            if (items != null && items.Count > 0)
            {
                doomed = new HashSet<GameObject>();
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] != null)
                        doomed.Add(items[i]);
                }
            }

            Transform containerTr = container != null ? container.transform : null;
            List<UnityEngine.Object> kept = null;

            for (int i = 0; i < current.Length; i++)
            {
                UnityEngine.Object obj = current[i];
                GameObject go = obj as GameObject;
                if (go == null && obj is Component comp)
                    go = comp.gameObject;

                bool willDestroy = go != null && (
                    (containerTr != null && (go.transform == containerTr || go.transform.IsChildOf(containerTr))) ||
                    (doomed != null && doomed.Contains(go)));

                if (willDestroy)
                {
                    if (kept == null)
                    {
                        kept = new List<UnityEngine.Object>(current.Length);
                        for (int k = 0; k < i; k++)
                            kept.Add(current[k]);
                    }
                }
                else if (kept != null)
                {
                    kept.Add(obj);
                }
            }

            if (kept != null)
            {
                if (kept.Count == 0 && this != null && gameObject != null)
                    Selection.activeGameObject = gameObject;
                else
                    Selection.objects = kept.ToArray();
            }
#endif
        }

        private GenerationStats GenerateInternal(bool recordUndo, bool isPreview, bool allowSurfaceCache)
        {
            _isSpawningPreview = isPreview;
            var stats = new GenerationStats();

            try
            {
                int poolCount = PreparePool(out List<Material> activePlaneMats, out List<GameObject> activePrefabs, out List<float> activeWeights);
                if (poolCount == 0)
                {
                    if (!isPreview)
                    {
                        string needed = _spawnMode == DecalSpawnMode.QuadPlane
                            ? "enabled Quad plane materials / textures"
                            : "enabled Decal prefabs";
                        Debug.LogWarning($"[DecalTools] ProceduralVerticalDecalGenerator '{name}': no {needed} in pool. Pick a pack or enable items in the Inspector.", this);
                    }
                    _lastStats = stats;
                    return stats;
                }

                Mesh quadMesh = _spawnMode == DecalSpawnMode.QuadPlane ? GetBuiltinQuadMesh() : null;
                if (_spawnMode == DecalSpawnMode.QuadPlane && quadMesh == null)
                {
                    Debug.LogError("[DecalTools] Could not obtain Unity built-in Quad mesh.", this);
                    _lastStats = stats;
                    return stats;
                }

                Physics.SyncTransforms();

                List<PlacedEntry> otherEntries = GatherOtherGeneratorsDecals(out float maxOtherRadius);

                Bounds worldVolume = GetWorldVolumeBounds();
                List<VerticalPatch> patches = GetOrCollectVerticalPatches(worldVolume, allowSurfaceCache, ref stats);
                stats.VerticalPatches = patches.Count;

                _gizmoPatches.Clear();
                float totalArea = 0f;
                for (int i = 0; i < patches.Count; i++)
                {
                    totalArea += patches[i].TotalArea;
                    _gizmoPatches.Add(new PreviewPatchGizmo
                    {
                        Center = patches[i].ToWorld(0.5f * (patches[i].MinU + patches[i].MaxU), 0.5f * (patches[i].MinV + patches[i].MaxV)),
                        Normal = patches[i].Normal
                    });
                }
                stats.TotalVerticalAreaSqM = totalArea;

                if (patches.Count == 0)
                {
                    _lastStats = stats;
                    return stats;
                }

                Transform container = CreateContainer(recordUndo, isPreview);
                if (isPreview)
                    _previewContainer = container.gameObject;

                var rng = new System.Random(_seed);
                var bag = new ShuffledBag(activeWeights, _balancedShuffle);

                float minSize = Mathf.Max(0.02f, Mathf.Min(_sizeRange.x, _sizeRange.y));
                float maxSize = Mathf.Max(minSize, Mathf.Max(_sizeRange.x, _sizeRange.y));
                float effectiveMinSize = minSize;
                float effectiveMaxSize = maxSize;
                for (int i = 0; i < _activeSizeRanges.Count; i++)
                {
                    Vector2 sr = _activeSizeRanges[i];
                    if (sr.x > 0f && sr.y > 0f)
                    {
                        float lo = Mathf.Max(0.02f, Mathf.Min(sr.x, sr.y));
                        float hi = Mathf.Max(lo, Mathf.Max(sr.x, sr.y));
                        if (lo < effectiveMinSize) effectiveMinSize = lo;
                        if (hi > effectiveMaxSize) effectiveMaxSize = hi;
                    }
                }

                float maxNewRadius = effectiveMaxSize * 0.7071f;
                float cellSize = Mathf.Max(0.2f, Mathf.Max(_minSpacing, maxNewRadius * 2f));
                if (otherEntries.Count > 0)
                    cellSize = Mathf.Max(cellSize, maxOtherRadius + maxNewRadius + _minSpacing);

                var spatialHash = new SpatialHash(cellSize);
                for (int i = 0; i < otherEntries.Count; i++)
                    spatialHash.Add(otherEntries[i]);

                // Shuffle patch processing order so MaxTotalDecals distributes across the whole level
                int[] patchOrder = new int[patches.Count];
                for (int i = 0; i < patches.Count; i++)
                    patchOrder[i] = i;
                for (int i = patchOrder.Length - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    int tmp = patchOrder[i];
                    patchOrder[i] = patchOrder[j];
                    patchOrder[j] = tmp;
                }

                // Compute proportional scale factor when total desired count exceeds _maxTotalDecals
                float rawDesiredTotal = totalArea * _densityPerSquareMeter;
                float budgetScale = rawDesiredTotal > _maxTotalDecals && rawDesiredTotal > 0f
                    ? _maxTotalDecals / rawDesiredTotal
                    : 1f;

                for (int pi = 0; pi < patchOrder.Length && stats.PlacedCount < _maxTotalDecals; pi++)
                {
                    VerticalPatch patch = patches[patchOrder[pi]];
                    float expected = patch.TotalArea * _densityPerSquareMeter * budgetScale;
                    int targetForPatch = Mathf.FloorToInt(expected);
                    if (rng.NextDouble() < (expected - targetForPatch))
                        targetForPatch++;

                    targetForPatch = Mathf.Min(targetForPatch, _maxDecalsPerPatch, _maxTotalDecals - stats.PlacedCount);
                    if (targetForPatch <= 0)
                        continue;

                    if (_distribution == DistributionMode.Grid)
                    {
                        PopulatePatchGrid(
                            patch, targetForPatch, minSize, effectiveMaxSize, worldVolume,
                            rng, bag, spatialHash, container, quadMesh, activePlaneMats, activePrefabs, recordUndo, ref stats);
                    }
                    else if (_distribution == DistributionMode.Clustered)
                    {
                        PopulatePatchClustered(
                            patch, targetForPatch, effectiveMinSize, maxSize, worldVolume,
                            rng, bag, spatialHash, container, quadMesh, activePlaneMats, activePrefabs, recordUndo, ref stats);
                    }
                    else
                    {
                        PopulatePatchUniform(
                            patch, targetForPatch, minSize, maxSize, worldVolume,
                            rng, bag, spatialHash, container, quadMesh, activePlaneMats, activePrefabs, recordUndo, ref stats);
                    }
                }

                if (container != null && container.childCount == 0)
                {
                    DestroyObjectSafe(container.gameObject, recordUndo);
                    if (isPreview)
                        _previewContainer = null;
                }
#if UNITY_EDITOR
                else if (isPreview && container != null && !Application.isPlaying)
                {
                    SceneVisibilityManager.instance.DisablePicking(container.gameObject, includeDescendants: true);
                }
#endif

                _lastStats = stats;
                return stats;
            }
            finally
            {
                _isSpawningPreview = false;
                _externalDecalObjects.Clear();
                _activeSizeRanges.Clear();
            }
        }

        private List<VerticalPatch> GetOrCollectVerticalPatches(Bounds worldVolume, bool allowCache, ref GenerationStats stats)
        {
            int sig = ComputeScanSignature();
            if (allowCache && _cachedPatches != null && _cachedScanSignature == sig && AreCachedPatchesValid())
            {
                stats.RenderersScanned = _cachedRenderersScanned;
                stats.BoxFallbacksUsed = _cachedBoxFallbacks;
                _lastUsedSurfaceCache = true;
                return _cachedPatches;
            }

            List<VerticalPatch> fresh = CollectVerticalPatches(worldVolume, ref stats);
            _cachedPatches = fresh;
            _cachedScanSignature = sig;
            _cachedRenderersScanned = stats.RenderersScanned;
            _cachedBoxFallbacks = stats.BoxFallbacksUsed;
            _lastUsedSurfaceCache = false;
            return fresh;
        }

        private bool AreCachedPatchesValid()
        {
            if (_cachedPatches == null)
                return false;

            for (int i = 0; i < _cachedPatches.Count; i++)
            {
                VerticalPatch p = _cachedPatches[i];
                if (p.Owner == null || !p.Owner.gameObject.activeInHierarchy)
                    return false;
                if (p.Owner.localToWorldMatrix != p.CachedMatrix)
                    return false;
            }
            return true;
        }

        private int ComputeScanSignature()
        {
            unchecked
            {
                int h = 17;
                h = (h * 31) ^ (int)_scanScope;
                h = (h * 31) ^ _surfaceLayers.value;
                h = (h * 31) ^ Mathf.RoundToInt(_maxSlopeDeviationDeg * 100f);
                h = (h * 31) ^ Mathf.RoundToInt(_minPatchArea * 10000f);
                h = (h * 31) ^ (_skipDynamicRigidbodies ? 1 : 0);
                h = (h * 31) ^ (_skipTransparentRenderers ? 1 : 0);

                if (_includeNameContains != null)
                {
                    h = (h * 31) ^ _includeNameContains.Count;
                    for (int i = 0; i < _includeNameContains.Count; i++)
                        h = (h * 31) ^ (_includeNameContains[i] != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(_includeNameContains[i]) : 0);
                }

                if (_excludeNameContains != null)
                {
                    h = (h * 31) ^ _excludeNameContains.Count;
                    for (int i = 0; i < _excludeNameContains.Count; i++)
                        h = (h * 31) ^ (_excludeNameContains[i] != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(_excludeNameContains[i]) : 0);
                }

                if (_scanScope == SurfaceScanScope.InsideBoundsVolume)
                {
                    Vector3 wc = transform.position + _volumeCenter;
                    h = (h * 31) ^ Mathf.RoundToInt(wc.x * 1000f);
                    h = (h * 31) ^ Mathf.RoundToInt(wc.y * 1000f);
                    h = (h * 31) ^ Mathf.RoundToInt(wc.z * 1000f);
                    h = (h * 31) ^ Mathf.RoundToInt(_volumeSize.x * 1000f);
                    h = (h * 31) ^ Mathf.RoundToInt(_volumeSize.y * 1000f);
                    h = (h * 31) ^ Mathf.RoundToInt(_volumeSize.z * 1000f);
                }
                else if (_scanScope == SurfaceScanScope.TargetRootsOnly && _targetRoots != null)
                {
                    h = (h * 31) ^ _targetRoots.Count;
                    for (int i = 0; i < _targetRoots.Count; i++)
                    {
                        Transform r = _targetRoots[i];
                        h = (h * 31) ^ (r != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(r) : 0);
                    }
                }

                return h;
            }
        }

        private List<PlacedEntry> GatherOtherGeneratorsDecals(out float maxRadius)
        {
            _externalDecalObjects.Clear();
            var entries = new List<PlacedEntry>();
            maxRadius = 0f;

            var others = FindObjectsByType<ProceduralVerticalDecalGenerator>(FindObjectsInactive.Exclude);
            for (int g = 0; g < others.Length; g++)
            {
                ProceduralVerticalDecalGenerator other = others[g];
                if (other == null || other == this)
                    continue;

                if (other._spawnedDecals != null)
                {
                    for (int i = 0; i < other._spawnedDecals.Count; i++)
                    {
                        if (other._spawnedDecals[i] != null)
                            _externalDecalObjects.Add(other._spawnedDecals[i]);
                    }
                }
                if (other._previewDecals != null)
                {
                    for (int i = 0; i < other._previewDecals.Count; i++)
                    {
                        if (other._previewDecals[i] != null)
                            _externalDecalObjects.Add(other._previewDecals[i]);
                    }
                }

                List<GameObject> spawned = other._isPreviewActive ? other._previewDecals : other._spawnedDecals;
                if (spawned == null)
                    continue;

                for (int i = 0; i < spawned.Count; i++)
                {
                    GameObject go = spawned[i];
                    if (go == null || !go.activeInHierarchy)
                        continue;

                    _externalDecalObjects.Add(go);

                    if (!_avoidOtherGenerators)
                        continue;

                    Transform tr = go.transform;
                    Vector3 normal = -(tr.rotation * Vector3.forward);
                    float w, h;

                    var proj = go.GetComponent<DecalProjector>();
                    if (proj != null)
                    {
                        Vector3 scale = proj.scaleMode == DecalScaleMode.InheritFromHierarchy ? tr.lossyScale : Vector3.one;
                        w = Mathf.Abs(proj.size.x * scale.x);
                        h = Mathf.Abs(proj.size.y * scale.y);
                    }
                    else
                    {
                        Vector3 ls = tr.lossyScale;
                        w = Mathf.Abs(ls.x);
                        h = Mathf.Abs(ls.y);
                    }

                    float radius = 0.5f * Mathf.Sqrt(w * w + h * h) + _otherGeneratorMargin;
                    if (radius > maxRadius)
                        maxRadius = radius;

                    entries.Add(new PlacedEntry(tr.position, normal.normalized, radius));
                }
            }

            return entries;
        }

        private void PopulatePatchUniform(
            VerticalPatch patch,
            int targetCount,
            float minSize,
            float maxSize,
            Bounds worldVolume,
            System.Random rng,
            ShuffledBag bag,
            SpatialHash spatialHash,
            Transform container,
            Mesh quadMesh,
            List<Material> planeMats,
            List<GameObject> prefabs,
            bool recordUndo,
            ref GenerationStats stats)
        {
            int placedOnPatch = 0;
            int maxAttempts = Mathf.Max(12, targetCount * 14);

            for (int attempt = 0; attempt < maxAttempts && placedOnPatch < targetCount && stats.PlacedCount < _maxTotalDecals; attempt++)
            {
                Vector3 candidate = patch.SampleRandomPoint(rng);
                if (TryPlaceOnPatch(patch, candidate, minSize, maxSize, worldVolume, rng, bag, spatialHash, container, quadMesh, planeMats, prefabs, recordUndo, ref stats))
                    placedOnPatch++;
            }
        }

        private void PopulatePatchClustered(
            VerticalPatch patch,
            int targetCount,
            float minSize,
            float maxSize,
            Bounds worldVolume,
            System.Random rng,
            ShuffledBag bag,
            SpatialHash spatialHash,
            Transform container,
            Mesh quadMesh,
            List<Material> planeMats,
            List<GameObject> prefabs,
            bool recordUndo,
            ref GenerationStats stats)
        {
            int cMin = Mathf.Max(1, Mathf.Min(_clusterSizeRange.x, _clusterSizeRange.y));
            int cMax = Mathf.Max(cMin, Mathf.Max(_clusterSizeRange.x, _clusterSizeRange.y));

            int placedOnPatch = 0;
            int maxSeeds = Mathf.Max(6, targetCount * 6);

            for (int s = 0; s < maxSeeds && placedOnPatch < targetCount && stats.PlacedCount < _maxTotalDecals; s++)
            {
                Vector3 anchor = patch.SampleRandomPoint(rng);
                if (!TryPlaceOnPatch(patch, anchor, minSize, maxSize, worldVolume, rng, bag, spatialHash, container, quadMesh, planeMats, prefabs, recordUndo, ref stats))
                    continue;

                placedOnPatch++;
                int clusterGoal = rng.Next(cMin, cMax + 1);
                int clusterPlaced = 1;
                patch.ToLocal2D(anchor, out float au, out float av);

                int subAttempts = clusterGoal * 10;
                for (int k = 0; k < subAttempts && clusterPlaced < clusterGoal && placedOnPatch < targetCount && stats.PlacedCount < _maxTotalDecals; k++)
                {
                    float angle = (float)(rng.NextDouble() * Math.PI * 2.0);
                    float minDist = Mathf.Max(_minSpacing * 0.9f, minSize * 0.85f);
                    float maxDist = Mathf.Max(minDist + 0.08f, _clusterSpread);
                    float dist = minDist + (float)Math.Sqrt(rng.NextDouble()) * (maxDist - minDist);

                    Vector3 candidate = patch.ToWorld(au + Mathf.Cos(angle) * dist, av + Mathf.Sin(angle) * dist);
                    if (TryPlaceOnPatch(patch, candidate, minSize, maxSize, worldVolume, rng, bag, spatialHash, container, quadMesh, planeMats, prefabs, recordUndo, ref stats))
                    {
                        clusterPlaced++;
                        placedOnPatch++;
                    }
                }
            }
        }

        private void PopulatePatchGrid(
            VerticalPatch patch,
            int targetCount,
            float minSize,
            float maxSize,
            Bounds worldVolume,
            System.Random rng,
            ShuffledBag bag,
            SpatialHash spatialHash,
            Transform container,
            Mesh quadMesh,
            List<Material> planeMats,
            List<GameObject> prefabs,
            bool recordUndo,
            ref GenerationStats stats)
        {
            float baseStep = Mathf.Max(
                Mathf.Max(_minSpacing, maxSize + _edgeMargin * 2f),
                1f / Mathf.Sqrt(Mathf.Max(0.01f, _densityPerSquareMeter)));

            float spanU = patch.MaxU - patch.MinU;
            float spanV = patch.MaxV - patch.MinV;
            int cols = Mathf.Max(1, Mathf.FloorToInt(spanU / baseStep));
            int rows = Mathf.Max(1, Mathf.FloorToInt(spanV / baseStep));

            float startU = patch.MinU + 0.5f * (spanU - (cols - 1) * baseStep);
            float startV = patch.MinV + 0.5f * (spanV - (rows - 1) * baseStep);

            var cells = new List<Vector2Int>(Mathf.Min(cols * rows, 1024));
            for (int r = 0; r < rows && cells.Count < 1024; r++)
            {
                for (int c = 0; c < cols && cells.Count < 1024; c++)
                    cells.Add(new Vector2Int(c, r));
            }

            // Shuffle cells if patch has more cells than targetCount
            for (int i = cells.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                Vector2Int tmp = cells[i];
                cells[i] = cells[j];
                cells[j] = tmp;
            }

            int placedOnPatch = 0;
            float jitterAmp = baseStep * _gridJitter;
            for (int i = 0; i < cells.Count && placedOnPatch < targetCount && stats.PlacedCount < _maxTotalDecals; i++)
            {
                float ju = (float)(rng.NextDouble() * 2.0 - 1.0) * jitterAmp;
                float jv = (float)(rng.NextDouble() * 2.0 - 1.0) * jitterAmp;
                Vector3 candidate = patch.ToWorld(startU + cells[i].x * baseStep + ju, startV + cells[i].y * baseStep + jv);

                if (TryPlaceOnPatch(patch, candidate, minSize, maxSize, worldVolume, rng, bag, spatialHash, container, quadMesh, planeMats, prefabs, recordUndo, ref stats))
                    placedOnPatch++;
            }
        }

        private bool TryPlaceOnPatch(
            VerticalPatch patch,
            Vector3 worldPos,
            float minSize,
            float maxSize,
            Bounds worldVolume,
            System.Random rng,
            ShuffledBag bag,
            SpatialHash spatialHash,
            Transform container,
            Mesh quadMesh,
            List<Material> planeMats,
            List<GameObject> prefabs,
            bool recordUndo,
            ref GenerationStats stats)
        {
            if (_scanScope == SurfaceScanScope.InsideBoundsVolume && !worldVolume.Contains(worldPos))
            {
                stats.RejectedBounds++;
                return false;
            }

            if (!PassesHeightFilter(patch, worldPos))
            {
                stats.RejectedHeight++;
                return false;
            }

            int poolIdx = bag.Next(rng);
            float itemMin = Mathf.Max(0.02f, Mathf.Min(_sizeRange.x, _sizeRange.y));
            float itemMax = Mathf.Max(itemMin, Mathf.Max(_sizeRange.x, _sizeRange.y));
            if (poolIdx < _activeSizeRanges.Count)
            {
                Vector2 customRange = _activeSizeRanges[poolIdx];
                if (customRange.x > 0f && customRange.y > 0f)
                {
                    itemMin = Mathf.Max(0.02f, Mathf.Min(customRange.x, customRange.y));
                    itemMax = Mathf.Max(itemMin, Mathf.Max(customRange.x, customRange.y));
                }
            }
            float baseSize = itemMin + (float)rng.NextDouble() * (itemMax - itemMin);
            float width = baseSize;
            float height = baseSize;

            if (_preserveAspectRatio)
            {
                Texture tex = null;
                if (_spawnMode == DecalSpawnMode.QuadPlane)
                {
                    tex = DecalPoolEntry.GetMaterialTexture(planeMats[poolIdx]);
                }
                else if (prefabs[poolIdx] != null)
                {
                    var proj = prefabs[poolIdx].GetComponent<DecalProjector>();
                    if (proj != null && proj.material != null)
                        tex = DecalPoolEntry.GetMaterialTexture(proj.material);
                }

                if (tex != null && tex.height > 0 && tex.width != tex.height)
                {
                    float aspect = (float)tex.width / tex.height;
                    if (aspect >= 1f)
                        height = width / aspect;
                    else
                        width = height * aspect;
                }
            }

            float radius = 0.5f * Mathf.Sqrt(width * width + height * height);
            if (spatialHash.IsTooClose(worldPos, patch.Normal, radius, _minSpacing, _preventOverlap, _allowedOverlap))
            {
                stats.RejectedSpacing++;
                return false;
            }

            float rollDeg = _maxRollAngleDeg > 0f
                ? (float)(rng.NextDouble() * 2.0 - 1.0) * _maxRollAngleDeg
                : 0f;

            // Built-in Unity Quad front face is -Z; URP DecalProjector projects along +Z.
            // LookRotation(-normal, up) makes both face outward along +normal and read left-to-right!
            Quaternion rotation = Quaternion.LookRotation(-patch.Normal, Vector3.up) * Quaternion.AngleAxis(rollDeg, Vector3.forward);
            Vector3 qRight = rotation * Vector3.right;
            Vector3 qUp = rotation * Vector3.up;

            float halfW = width * 0.5f + _edgeMargin;
            float halfH = height * 0.5f + _edgeMargin;

            Vector3 c0 = worldPos - qRight * halfW - qUp * halfH;
            Vector3 c1 = worldPos + qRight * halfW - qUp * halfH;
            Vector3 c2 = worldPos + qRight * halfW + qUp * halfH;
            Vector3 c3 = worldPos - qRight * halfW + qUp * halfH;

            // Ensure center and all 4 rotated corners sit cleanly inside this flat vertical face
            if (!IsSupportedByPatch(patch, worldPos) ||
                !IsSupportedByPatch(patch, c0) ||
                !IsSupportedByPatch(patch, c1) ||
                !IsSupportedByPatch(patch, c2) ||
                !IsSupportedByPatch(patch, c3))
            {
                stats.RejectedSupport++;
                return false;
            }

            // Ensure no desk, locker, monitor, or intersecting wall occludes the decal in front of the surface
            if (_checkPhysicsOcclusion)
            {
                float insetW = width * 0.45f;
                float insetH = height * 0.45f;
                if (IsPointOccluded(worldPos, patch) ||
                    IsPointOccluded(worldPos - qRight * insetW - qUp * insetH, patch) ||
                    IsPointOccluded(worldPos + qRight * insetW - qUp * insetH, patch) ||
                    IsPointOccluded(worldPos + qRight * insetW + qUp * insetH, patch) ||
                    IsPointOccluded(worldPos - qRight * insetW + qUp * insetH, patch))
                {
                    stats.RejectedOcclusion++;
                    return false;
                }
            }

            GameObject spawned = SpawnDecalObject(
                patch, worldPos, rotation, width, height, poolIdx, stats.PlacedCount,
                container, quadMesh, planeMats, prefabs, recordUndo, ref stats);

            if (spawned == null)
                return false;

            if (_isSpawningPreview)
                _previewDecals.Add(spawned);
            else
                _spawnedDecals.Add(spawned);

            spatialHash.Add(new PlacedEntry(worldPos, patch.Normal, radius));
            stats.PlacedCount++;
            return true;
        }

        private GameObject SpawnDecalObject(
            VerticalPatch patch,
            Vector3 surfacePoint,
            Quaternion rotation,
            float width,
            float height,
            int poolIdx,
            int orderIndex,
            Transform container,
            Mesh quadMesh,
            List<Material> planeMats,
            List<GameObject> prefabs,
            bool recordUndo,
            ref GenerationStats stats)
        {
            Transform parent = container;
            float uniformParentScale = 1f;

            if (!_isSpawningPreview && _parentToTargetSurface && patch.Owner != null)
            {
                Vector3 ls = patch.Owner.lossyScale;
                float ax = Mathf.Abs(ls.x);
                float ay = Mathf.Abs(ls.y);
                float az = Mathf.Abs(ls.z);
                float minA = Mathf.Min(ax, Mathf.Min(ay, az));
                float maxA = Mathf.Max(ax, Mathf.Max(ay, az));

                if (minA > 1e-4f && (maxA / minA) <= 1.02f)
                {
                    parent = patch.Owner;
                    uniformParentScale = (ax + ay + az) / 3f;
                }
                else
                {
                    stats.NonUniformParentFallback++;
                }
            }

            GameObject go;
            if (_spawnMode == DecalSpawnMode.QuadPlane)
            {
                Material mat = planeMats[poolIdx];
                float microOffset = (orderIndex % MicroDepthLayers) * MicroDepthLayerStep;
                Vector3 pos = surfacePoint + patch.Normal * (_surfaceOffset + microOffset);

                string label = mat != null ? mat.name.Replace("M_DecalPlane_", "Plane_") : $"DecalPlane_{orderIndex:D3}";
                go = new GameObject($"{label}_{orderIndex:D3}");
                go.layer = 2; // Ignore Raycast so subsequent runtime physics/camera rays ignore paper quads

                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = quadMesh;

                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = _receiveShadows;
                mr.lightProbeUsage = LightProbeUsage.BlendProbes;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;

                go.transform.SetParent(parent, worldPositionStays: false);
                go.transform.SetPositionAndRotation(pos, rotation);
                go.transform.localScale = new Vector3(width / uniformParentScale, height / uniformParentScale, 1f / uniformParentScale);
            }
            else
            {
                GameObject prefab = prefabs[poolIdx];
                if (prefab == null)
                    return null;

#if UNITY_EDITOR
                if (!Application.isPlaying && PrefabUtility.IsPartOfPrefabAsset(prefab))
                    go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
                else
                    go = Instantiate(prefab, parent);
#else
                go = Instantiate(prefab, parent);
#endif
                if (go == null)
                    return null;

                go.name = $"{prefab.name}_{orderIndex:D3}";
                go.transform.SetPositionAndRotation(surfacePoint, rotation);
                go.transform.localScale = Vector3.one / uniformParentScale;

                var projector = go.GetComponent<DecalProjector>();
                if (projector != null)
                {
                    projector.size = new Vector3(width, height, _projectorDepth);
                    projector.pivot = Vector3.zero;
                    projector.scaleMode = DecalScaleMode.InheritFromHierarchy;
                }
            }

            if (_isSpawningPreview)
            {
                go.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable;
            }
#if UNITY_EDITOR
            else if (recordUndo && !Application.isPlaying)
            {
                Undo.RegisterCreatedObjectUndo(go, "Generate Vertical Decals");
            }
#endif
            return go;
        }

        private bool IsSupportedByPatch(VerticalPatch patch, Vector3 worldPos)
        {
            patch.ToLocal2D(worldPos, out float u, out float v);
            return patch.ContainsPoint2D(u, v, EdgeSupportToleranceMeters);
        }

        private bool IsPointOccluded(Vector3 surfacePoint, VerticalPatch patch)
        {
            float margin = 0.008f;
            float rayLen = _occlusionClearance - margin;
            if (rayLen <= 0.002f)
                return false;

            Vector3 origin = surfacePoint + patch.Normal * _occlusionClearance;
            int hitCount = Physics.RaycastNonAlloc(origin, -patch.Normal, _raycastBuffer, rayLen, _occlusionLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _raycastBuffer[i].collider;
                if (col == null)
                    continue;
                // Any collider strictly in front of the wall face (including a protruding lip of the same mesh) blocks placement
                if (IsOwnCollider(col, patch.OwnerColliders))
                {
                    // Allow minor precision hit very close to the plane itself, reject true overhangs in front
                    if (_raycastBuffer[i].distance < rayLen - 0.015f)
                        return true;
                    continue;
                }
                return true;
            }

            return false;
        }

        private bool PassesHeightFilter(VerticalPatch patch, Vector3 worldPos)
        {
            if (_heightFilter == HeightFilterMode.None)
                return true;

            float lo = Mathf.Min(_minHeight, _maxHeight);
            float hi = Mathf.Max(_minHeight, _maxHeight);

            switch (_heightFilter)
            {
                case HeightFilterMode.WorldY:
                    return worldPos.y >= lo && worldPos.y <= hi;

                case HeightFilterMode.RelativeToSurfaceBottom:
                {
                    float rel = worldPos.y - patch.MinWorldY;
                    return rel >= lo && rel <= hi;
                }

                case HeightFilterMode.RelativeToFloor:
                {
                    float floorY = FindFloorYBelow(worldPos, patch);
                    float rel = worldPos.y - floorY;
                    return rel >= lo && rel <= hi;
                }

                default:
                    return true;
            }
        }

        private float FindFloorYBelow(Vector3 surfacePoint, VerticalPatch patch)
        {
            Vector3 probeOrigin = surfacePoint + patch.Normal * 0.06f;
            int hits = Physics.RaycastNonAlloc(probeOrigin, Vector3.down, _raycastBuffer, _floorProbeDistance, _occlusionLayers, QueryTriggerInteraction.Ignore);

            float nearestDist = float.MaxValue;
            float bestY = patch.MinWorldY;
            bool found = false;

            for (int i = 0; i < hits; i++)
            {
                RaycastHit h = _raycastBuffer[i];
                if (h.collider == null || h.normal.y < 0.6f)
                    continue;
                if (h.collider.attachedRigidbody != null && !h.collider.attachedRigidbody.isKinematic)
                    continue;
                if (h.distance < nearestDist)
                {
                    nearestDist = h.distance;
                    bestY = h.point.y;
                    found = true;
                }
            }

            return found ? bestY : patch.MinWorldY;
        }

        private static bool IsOwnCollider(Collider col, Collider[] ownColliders)
        {
            if (ownColliders == null)
                return false;
            for (int i = 0; i < ownColliders.Length; i++)
            {
                if (ownColliders[i] == col)
                    return true;
            }
            return false;
        }

        private List<VerticalPatch> CollectVerticalPatches(Bounds worldVolume, ref GenerationStats stats)
        {
            var meshFilters = GatherCandidateMeshFilters();
            float maxNormalY = Mathf.Sin(Mathf.Clamp(_maxSlopeDeviationDeg, 0.1f, 89f) * Mathf.Deg2Rad);

            var grouped = new Dictionary<PlaneKey, List<WorldTri>>();
            var owners = new List<Transform>();
            var visitedObjects = new HashSet<GameObject>();

            for (int i = 0; i < meshFilters.Count; i++)
            {
                MeshFilter mf = meshFilters[i];
                if (mf == null)
                    continue;

                if (!visitedObjects.Add(mf.gameObject))
                    continue;

                if (!ShouldIncludeGameObject(mf.gameObject))
                    continue;

                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled)
                    continue;

                if (_skipTransparentRenderers && IsMostlyTransparent(mr))
                    continue;

                if (_scanScope == SurfaceScanScope.InsideBoundsVolume && !mr.bounds.Intersects(worldVolume))
                    continue;

                stats.RenderersScanned++;
                int id = owners.Count;
                Mesh mesh = mf.sharedMesh;
                bool extracted = false;

                if (mesh != null && (mesh.isReadable || !Application.isPlaying))
                {
                    try
                    {
                        ExtractVerticalMeshTriangles(mf.transform, id, mesh, maxNormalY, grouped);
                        extracted = true;
                    }
                    catch (UnityException)
                    {
                        extracted = false;
                    }
                }

                if (!extracted)
                {
                    var box = mf.GetComponent<BoxCollider>();
                    if (box != null && box.enabled && !box.isTrigger)
                    {
                        ExtractVerticalBoxTriangles(mf.transform, id, box.center, box.size, maxNormalY, grouped);
                        stats.BoxFallbacksUsed++;
                        extracted = true;
                    }
                }

                if (extracted)
                    owners.Add(mf.transform);
            }

            var patches = new List<VerticalPatch>();
            var colliderCache = new Dictionary<int, Collider[]>();

            foreach (var kv in grouped)
            {
                List<WorldTri> tris = kv.Value;
                if (tris.Count == 0)
                    continue;

                float areaSum = 0f;
                Vector3 weightedNormal = Vector3.zero;
                for (int i = 0; i < tris.Count; i++)
                {
                    areaSum += tris[i].Area;
                    weightedNormal += tris[i].Normal * tris[i].Area;
                }

                if (areaSum < _minPatchArea || weightedNormal.sqrMagnitude < 1e-8f)
                    continue;

                Vector3 patchNormal = weightedNormal.normalized;
                if (Mathf.Abs(patchNormal.y) > maxNormalY)
                    continue;

                Vector3 patchRight = Vector3.Cross(Vector3.up, patchNormal);
                if (patchRight.sqrMagnitude < 1e-6f)
                    continue;
                patchRight.Normalize();
                Vector3 patchUp = Vector3.Cross(patchNormal, patchRight).normalized;
                Vector3 origin = tris[0].A;

                var tris2D = new Tri2D[tris.Count];
                var cumArea = new float[tris.Count];
                float runningArea = 0f;
                float minU = float.MaxValue, maxU = float.MinValue;
                float minV = float.MaxValue, maxV = float.MinValue;
                float minY = float.MaxValue, maxY = float.MinValue;

                for (int i = 0; i < tris.Count; i++)
                {
                    WorldTri wt = tris[i];
                    minY = Mathf.Min(minY, Mathf.Min(wt.A.y, Mathf.Min(wt.B.y, wt.C.y)));
                    maxY = Mathf.Max(maxY, Mathf.Max(wt.A.y, Mathf.Max(wt.B.y, wt.C.y)));

                    Project2D(wt.A, origin, patchRight, patchUp, out float ax, out float ay);
                    Project2D(wt.B, origin, patchRight, patchUp, out float bx, out float by);
                    Project2D(wt.C, origin, patchRight, patchUp, out float cx, out float cy);

                    // Ensure consistent CCW orientation in (u, v) so inward edge normals are always positive inside
                    float cross2 = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                    if (cross2 < 0f)
                    {
                        float tx = bx; bx = cx; cx = tx;
                        float ty = by; by = cy; cy = ty;
                    }

                    ComputeInwardNormal(ax, ay, bx, by, out float e0x, out float e0y);
                    ComputeInwardNormal(bx, by, cx, cy, out float e1x, out float e1y);
                    ComputeInwardNormal(cx, cy, ax, ay, out float e2x, out float e2y);

                    float tMinX = Mathf.Min(ax, Mathf.Min(bx, cx));
                    float tMaxX = Mathf.Max(ax, Mathf.Max(bx, cx));
                    float tMinY = Mathf.Min(ay, Mathf.Min(by, cy));
                    float tMaxY = Mathf.Max(ay, Mathf.Max(by, cy));

                    minU = Mathf.Min(minU, tMinX);
                    maxU = Mathf.Max(maxU, tMaxX);
                    minV = Mathf.Min(minV, tMinY);
                    maxV = Mathf.Max(maxV, tMaxY);

                    tris2D[i] = new Tri2D
                    {
                        Ax = ax, Ay = ay, Bx = bx, By = by, Cx = cx, Cy = cy,
                        MinX = tMinX, MaxX = tMaxX, MinY = tMinY, MaxY = tMaxY,
                        E0x = e0x, E0y = e0y, E1x = e1x, E1y = e1y, E2x = e2x, E2y = e2y
                    };

                    runningArea += wt.Area;
                    cumArea[i] = runningArea;
                }

                Transform owner = owners[kv.Key.OwnerId];
                if (!colliderCache.TryGetValue(kv.Key.OwnerId, out Collider[] ownerCols))
                {
                    ownerCols = owner != null ? owner.GetComponents<Collider>() : Array.Empty<Collider>();
                    colliderCache.Add(kv.Key.OwnerId, ownerCols);
                }

                patches.Add(new VerticalPatch
                {
                    Owner = owner,
                    CachedMatrix = owner != null ? owner.localToWorldMatrix : Matrix4x4.identity,
                    OwnerColliders = ownerCols,
                    Origin = origin,
                    Normal = patchNormal,
                    Right = patchRight,
                    Up = patchUp,
                    TotalArea = runningArea,
                    MinWorldY = minY,
                    MaxWorldY = maxY,
                    MinU = minU,
                    MaxU = maxU,
                    MinV = minV,
                    MaxV = maxV,
                    Tris2D = tris2D,
                    CumulativeArea = cumArea
                });
            }

            return patches;
        }

        private List<MeshFilter> GatherCandidateMeshFilters()
        {
            var results = new List<MeshFilter>();
            if (_scanScope == SurfaceScanScope.TargetRootsOnly)
            {
                for (int i = 0; i < _targetRoots.Count; i++)
                {
                    if (_targetRoots[i] != null)
                        results.AddRange(_targetRoots[i].GetComponentsInChildren<MeshFilter>(includeInactive: false));
                }
                return results;
            }

            MeshFilter[] all = FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude);
            results.AddRange(all);
            return results;
        }

        private bool ShouldIncludeGameObject(GameObject go)
        {
            if (go == null || !go.activeInHierarchy)
                return false;

            if (go.transform == transform || go.transform.IsChildOf(transform))
                return false;

            if (_externalDecalObjects.Contains(go))
                return false;

            if ((_surfaceLayers.value & (1 << go.layer)) == 0)
                return false;

            if (go.GetComponent<DecalProjector>() != null)
                return false;

            if (_skipDynamicRigidbodies)
            {
                var rb = go.GetComponentInParent<Rigidbody>();
                if (rb != null && !rb.isKinematic)
                    return false;
            }

            string objName = go.name;
            if (_excludeNameContains != null)
            {
                for (int i = 0; i < _excludeNameContains.Count; i++)
                {
                    string token = _excludeNameContains[i];
                    if (!string.IsNullOrEmpty(token) && objName.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        return false;
                }
            }

            if (_includeNameContains != null && _includeNameContains.Count > 0)
            {
                bool hasAnyActiveToken = false;
                bool matched = false;
                for (int i = 0; i < _includeNameContains.Count; i++)
                {
                    string token = _includeNameContains[i];
                    if (string.IsNullOrEmpty(token))
                        continue;
                    hasAnyActiveToken = true;
                    if (objName.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matched = true;
                        break;
                    }
                }
                if (hasAnyActiveToken && !matched)
                    return false;
            }

            return true;
        }

        private static bool IsMostlyTransparent(MeshRenderer mr)
        {
            Material[] mats = mr.sharedMaterials;
            if (mats == null || mats.Length == 0)
                return false;

            int valid = 0;
            int transparent = 0;
            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null)
                    continue;
                valid++;
                if (m.renderQueue >= (int)RenderQueue.Transparent ||
                    string.Equals(m.GetTag("RenderType", false), "Transparent", StringComparison.OrdinalIgnoreCase))
                {
                    transparent++;
                }
            }
            return valid > 0 && transparent == valid;
        }

        private static void ExtractVerticalMeshTriangles(
            Transform tr,
            int ownerId,
            Mesh mesh,
            float maxNormalY,
            Dictionary<PlaneKey, List<WorldTri>> grouped)
        {
            Vector3[] verts = mesh.vertices;
            if (verts == null || verts.Length < 3)
                return;

            Matrix4x4 l2w = tr.localToWorldMatrix;
            bool flipWinding = l2w.determinant < 0f;

            var worldVerts = new Vector3[verts.Length];
            for (int i = 0; i < verts.Length; i++)
                worldVerts[i] = l2w.MultiplyPoint3x4(verts[i]);

            int subMeshCount = mesh.subMeshCount;
            for (int s = 0; s < subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles)
                    continue;

                int[] indices = mesh.GetTriangles(s);
                for (int t = 0; t + 2 < indices.Length; t += 3)
                {
                    Vector3 a = worldVerts[indices[t]];
                    Vector3 b = worldVerts[flipWinding ? indices[t + 2] : indices[t + 1]];
                    Vector3 c = worldVerts[flipWinding ? indices[t + 1] : indices[t + 2]];

                    AddIfVerticalTriangle(ownerId, a, b, c, maxNormalY, grouped);
                }
            }
        }

        private static void ExtractVerticalBoxTriangles(
            Transform tr,
            int ownerId,
            Vector3 center,
            Vector3 size,
            float maxNormalY,
            Dictionary<PlaneKey, List<WorldTri>> grouped)
        {
            Vector3 h = size * 0.5f;
            Matrix4x4 l2w = tr.localToWorldMatrix;
            bool flip = l2w.determinant < 0f;

            Vector3[] corners =
            {
                l2w.MultiplyPoint3x4(center + new Vector3(-h.x, -h.y, -h.z)),
                l2w.MultiplyPoint3x4(center + new Vector3(+h.x, -h.y, -h.z)),
                l2w.MultiplyPoint3x4(center + new Vector3(+h.x, +h.y, -h.z)),
                l2w.MultiplyPoint3x4(center + new Vector3(-h.x, +h.y, -h.z)),
                l2w.MultiplyPoint3x4(center + new Vector3(-h.x, -h.y, +h.z)),
                l2w.MultiplyPoint3x4(center + new Vector3(+h.x, -h.y, +h.z)),
                l2w.MultiplyPoint3x4(center + new Vector3(+h.x, +h.y, +h.z)),
                l2w.MultiplyPoint3x4(center + new Vector3(-h.x, +h.y, +h.z))
            };

            // Unity left-handed CW outward-facing triangles for all 6 box faces
            int[] boxTris =
            {
                0, 3, 2,  0, 2, 1, // -Z
                5, 6, 7,  5, 7, 4, // +Z
                4, 7, 3,  4, 3, 0, // -X
                1, 2, 6,  1, 6, 5, // +X
                3, 7, 6,  3, 6, 2, // +Y
                4, 0, 1,  4, 1, 5  // -Y
            };

            for (int t = 0; t < boxTris.Length; t += 3)
            {
                Vector3 a = corners[boxTris[t]];
                Vector3 b = corners[flip ? boxTris[t + 2] : boxTris[t + 1]];
                Vector3 c = corners[flip ? boxTris[t + 1] : boxTris[t + 2]];
                AddIfVerticalTriangle(ownerId, a, b, c, maxNormalY, grouped);
            }
        }

        private static void AddIfVerticalTriangle(
            int ownerId,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            float maxNormalY,
            Dictionary<PlaneKey, List<WorldTri>> grouped)
        {
            Vector3 cross = Vector3.Cross(b - a, c - a);
            float doubleArea = cross.magnitude;
            if (doubleArea < 1e-4f)
                return;

            Vector3 normal = cross / doubleArea;
            if (Mathf.Abs(normal.y) > maxNormalY)
                return;

            float planeDist = Vector3.Dot(normal, a);
            var key = new PlaneKey(ownerId, normal, planeDist);
            if (!grouped.TryGetValue(key, out List<WorldTri> list))
            {
                list = new List<WorldTri>(8);
                grouped.Add(key, list);
            }

            list.Add(new WorldTri
            {
                A = a,
                B = b,
                C = c,
                Normal = normal,
                Area = doubleArea * 0.5f
            });
        }

        private static void Project2D(Vector3 p, Vector3 origin, Vector3 right, Vector3 up, out float u, out float v)
        {
            Vector3 d = p - origin;
            u = Vector3.Dot(d, right);
            v = Vector3.Dot(d, up);
        }

        private static void ComputeInwardNormal(float x0, float y0, float x1, float y1, out float nx, out float ny)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6f)
            {
                nx = 0f;
                ny = 0f;
                return;
            }
            // For CCW triangle in 2D, left-hand perpendicular (-dy, dx) points inward
            nx = -dy / len;
            ny = dx / len;
        }

        private int PreparePool(
            out List<Material> activePlaneMats,
            out List<GameObject> activePrefabs,
            out List<float> activeWeights)
        {
            MigrateLegacyPoolIfNeeded();

            activePlaneMats = new List<Material>();
            activePrefabs = new List<GameObject>();
            activeWeights = new List<float>();
            _activeSizeRanges.Clear();

            if (_spawnMode == DecalSpawnMode.QuadPlane)
            {
                Shader lit = null;
                for (int i = 0; i < _decalPool.Count; i++)
                {
                    DecalPoolEntry entry = _decalPool[i];
                    if (entry == null || !entry.Enabled || entry.Weight <= 0f)
                        continue;

                    Material mat = entry.PlaneMaterial;
                    if (mat == null && entry.Texture != null)
                    {
                        if (lit == null)
                            lit = Shader.Find("Universal Render Pipeline/Lit");
                        if (lit != null)
                        {
                            if (!_runtimeMaterials.TryGetValue(entry.Texture, out mat) || mat == null)
                            {
                                mat = CreateRuntimeTransparentMaterial(lit, entry.Texture);
                                _runtimeMaterials[entry.Texture] = mat;
                            }
                        }
                    }

                    if (mat != null)
                    {
                        activePlaneMats.Add(mat);
                        activeWeights.Add(entry.Weight);
                        _activeSizeRanges.Add(entry.OverrideSize ? entry.SizeRange : Vector2.zero);
                    }
                }
                return activePlaneMats.Count;
            }

            for (int i = 0; i < _decalPool.Count; i++)
            {
                DecalPoolEntry entry = _decalPool[i];
                if (entry == null || !entry.Enabled || entry.Weight <= 0f || entry.DecalPrefab == null)
                    continue;

                activePrefabs.Add(entry.DecalPrefab);
                activeWeights.Add(entry.Weight);
                _activeSizeRanges.Add(entry.OverrideSize ? entry.SizeRange : Vector2.zero);
            }
            return activePrefabs.Count;
        }

        private static Material CreateRuntimeTransparentMaterial(Shader litShader, Texture2D texture)
        {
            var mat = new Material(litShader)
            {
                name = $"RuntimePlane_{texture.name}",
                renderQueue = (int)RenderQueue.Transparent,
                enableInstancing = true
            };
            mat.SetTexture("_BaseMap", texture);
            mat.SetColor("_BaseColor", Color.white);
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_BlendModePreserveSpecular")) mat.SetFloat("_BlendModePreserveSpecular", 0f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            mat.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_ZWrite", 0f);
            mat.SetFloat("_Cull", 2f);
            mat.SetFloat("_Smoothness", 0.08f);
            mat.SetFloat("_Metallic", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetShaderPassEnabled("ShadowCaster", false);
            mat.SetShaderPassEnabled("DepthOnly", false);
            return mat;
        }

        private Transform CreateContainer(bool recordUndo, bool isPreview)
        {
            var go = new GameObject(isPreview ? PreviewContainerName : ContainerName);
            if (isPreview)
                go.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable;

            go.transform.SetParent(transform, worldPositionStays: false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;

            // Keep container world scale (1,1,1) even if user scaled the generator GameObject
            Vector3 ps = transform.lossyScale;
            go.transform.localScale = new Vector3(
                Mathf.Abs(ps.x) > 1e-4f ? 1f / ps.x : 1f,
                Mathf.Abs(ps.y) > 1e-4f ? 1f / ps.y : 1f,
                Mathf.Abs(ps.z) > 1e-4f ? 1f / ps.z : 1f);

#if UNITY_EDITOR
            if (!isPreview && recordUndo && !Application.isPlaying)
                Undo.RegisterCreatedObjectUndo(go, "Create Decal Container");
#endif
            return go.transform;
        }

        private Bounds GetWorldVolumeBounds()
        {
            Vector3 worldCenter = transform.position + _volumeCenter;
            Vector3 size = new Vector3(
                Mathf.Abs(_volumeSize.x),
                Mathf.Abs(_volumeSize.y),
                Mathf.Abs(_volumeSize.z));
            return new Bounds(worldCenter, size);
        }

        private static int CountLiving(List<GameObject> list)
        {
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null)
                    count++;
            }
            return count;
        }

        private static Mesh GetBuiltinQuadMesh()
        {
            if (_cachedQuadMesh != null)
                return _cachedQuadMesh;

            _cachedQuadMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            if (_cachedQuadMesh == null)
            {
                var tmp = GameObject.CreatePrimitive(PrimitiveType.Quad);
                var mf = tmp.GetComponent<MeshFilter>();
                if (mf != null)
                    _cachedQuadMesh = mf.sharedMesh;
                DestroyObjectSafe(tmp, recordUndo: false);
            }
            return _cachedQuadMesh;
        }

        private static void DestroyObjectSafe(UnityEngine.Object obj, bool recordUndo)
        {
            if (obj == null)
                return;

#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                if (recordUndo)
                    Undo.DestroyObjectImmediate(obj);
                else
                    DestroyImmediate(obj);
                return;
            }
#endif
            if (obj is GameObject go)
                go.SetActive(false);
            Destroy(obj);
        }

        private void OnDrawGizmosSelected()
        {
            if (!_drawGizmos)
                return;

            if (_scanScope == SurfaceScanScope.InsideBoundsVolume)
            {
                Bounds b = GetWorldVolumeBounds();
                Gizmos.color = new Color(0.15f, 0.85f, 1f, 0.08f);
                Gizmos.DrawCube(b.center, b.size);
                Gizmos.color = new Color(0.15f, 0.85f, 1f, 0.9f);
                Gizmos.DrawWireCube(b.center, b.size);
            }

            if (_drawPatchNormals && _gizmoPatches.Count > 0)
            {
                Gizmos.color = new Color(1f, 0.85f, 0.2f, 0.85f);
                for (int i = 0; i < _gizmoPatches.Count; i++)
                {
                    PreviewPatchGizmo g = _gizmoPatches[i];
                    Gizmos.DrawLine(g.Center, g.Center + g.Normal * 0.35f);
                    Gizmos.DrawSphere(g.Center, 0.03f);
                }
            }
        }
    }
}
