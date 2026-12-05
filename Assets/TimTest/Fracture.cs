using System.Collections.Generic;
using TimTest.FractureSystem;
using UnityEngine;

/// <summary>
/// Attach to any GameObject with a MeshFilter and MeshRenderer to enable physically-based,
/// impact-propagating 3D Voronoi fracturing (higher shard frequency toward the impact point,
/// impulse threshold, momentum-conserving shard physics, and progressive shockwave detachment).
/// Supports real physics collisions (hammers, thrown objects, falls), simulated physical impacts,
/// per-submesh FBX fracture filtering, and Editor preview / prefab baking.
/// </summary>
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
[DisallowMultipleComponent]
public class Fracture : MonoBehaviour
{
    [Header("Submesh Filtering")]
    [SubmeshMask]
    [Tooltip("Select which submeshes of this FBX mesh are fracturable. Unselected submeshes stay intact.")]
    public int fracturableSubmeshMask = -1;

    [Tooltip("On partial submesh fracture, swap any MeshCollider on this object to the intact remainder mesh instead of disabling all colliders.")]
    public bool keepIntactMeshCollider = true;

    [Header("Physical Impact Thresholds")]
    [Tooltip("Automatically fracture when struck in OnCollisionEnter with enough physical impulse.")]
    public bool enablePhysicsFracture = true;

    [Min(0.01f)]
    [Tooltip("Minimum physical impact impulse (N*s = mass * speed) required to break this asset. E.g. 2 kg hammer at 4 m/s = 8 N*s.")]
    public float breakImpulseThreshold = 8f;

    [Min(0.1f)]
    [Tooltip("Physical impact impulse (N*s) at which the asset reaches full shard count and peak shockwave speed.")]
    public float maxImpactImpulse = 40f;

    [Tooltip("Scales shard count, impact concentration, and wave speed dynamically between Break Threshold and Max Impact Impulse.")]
    public bool scaleFractureWithImpact = true;

    [Range(4, 150)]
    [Tooltip("Shard count used when impact barely exceeds Break Impulse Threshold (only used when Scale Fracture With Impact is enabled).")]
    public int minShardCount = 12;

    [Header("Fracture Pattern")]
    [Range(4, 150)]
    [Tooltip("Maximum (or fixed) number of Voronoi shards to generate.")]
    public int shardCount = 32;

    [Range(0f, 5f)]
    [Tooltip("How strongly shards cluster toward the impact point. 0 = uniform, higher = much finer/denser shards near impact.")]
    public float impactConcentration = 2.5f;

    [Tooltip("0 = random pattern each fracture; non-zero = deterministic repeatable seed.")]
    public int randomSeed = 0;

    [Tooltip("Splits disconnected geometry islands inside a single Voronoi cell into separate shards (recommended for concave meshes).")]
    public bool splitDisconnectedIslands = true;

    [Range(0f, 0.01f)]
    [Tooltip("Minimum shard volume as a fraction of the original mesh volume (filters out tiny degenerate slivers).")]
    public float minShardVolumeRatio = 0.0002f;

    [Header("Propagation Wave & Momentum")]
    [Min(0f)]
    [Tooltip("Base time (seconds) for the fracture wave to sweep from impact to the farthest shard. Set to 0 for instant shattering.")]
    public float propagationDuration = 0.3f;

    [Tooltip("Controls the speed profile of the outward fracture wave (X = normalized distance from impact, Y = normalized release time).")]
    public AnimationCurve propagationCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

    [Min(0f)]
    [Tooltip("How sharply impact momentum concentrates near the strike point (higher = crater shards fly fast while far chunks crumble).")]
    public float forceFalloff = 1.8f;

    [Min(0f)]
    [Tooltip("Multiplier on net physical impact momentum transferred into shards (1 = textbook conservation).")]
    public float momentumTransfer = 1f;

    [Range(0f, 0.9f)]
    [Tooltip("Fraction of Break Impulse Threshold absorbed into creating fracture surfaces.")]
    public float fractureEnergyLoss = 0.25f;

    [Range(0f, 1.5f)]
    [Tooltip("Outward radial spalling / scatter ratio relative to the directional impact impulse.")]
    public float radialScatterRatio = 0.35f;

    [Range(0f, 0.5f)]
    [Tooltip("Subtle upward lift ratio relative to shard impulse.")]
    public float upwardScatterRatio = 0.08f;

    [Min(0f)]
    [Tooltip("Physical spin transfer from off-center impact lever arms (r x J) plus micro-tumble.")]
    public float angularTransfer = 0.6f;

    [Min(1f)]
    [Tooltip("Maximum initial delta speed (m/s) applied to any shard to prevent PhysX tunneling.")]
    public float maxShardSpeed = 28f;

    [Header("Physics & Materials")]
    [Min(0.05f)]
    [Tooltip("Total mass (kg) distributed across shards by volume (if an attached Rigidbody exists, its mass is used instead).")]
    public float totalMass = 10f;

    [Min(0f)]
    [Tooltip("Linear damping (drag) applied to spawned shard Rigidbodies.")]
    public float shardLinearDamping = 0.05f;

    [Min(0f)]
    [Tooltip("Angular damping applied to spawned shard Rigidbodies.")]
    public float shardAngularDamping = 0.05f;

    [Tooltip("Optional material for newly exposed interior cut faces. If left empty, the original mesh material is reused.")]
    public Material insideMaterial;

    [Min(0.01f)]
    [Tooltip("UV tiling scale for newly exposed interior cut faces.")]
    public float interiorUVScale = 1f;

    [Min(0f)]
    [Tooltip("Seconds after full propagation before shards are automatically destroyed. 0 = keep forever.")]
    public float shardLifetime = 0f;

    [Header("Pre-Baked Mode (Optional)")]
    [Tooltip("Optional Editor-baked FractureWaveController prefab. If assigned, runtime fracturing spawns this prefab instead of slicing on the fly.")]
    public FractureWaveController preBakedPrefab;

    [Header("Editor Preview")]
    [Tooltip("Local-space impact point used for Editor preview, Scene Gizmo, and Prefab baking.")]
    public Vector3 previewImpactLocalPoint = Vector3.zero;

    [Tooltip("Local-space impact direction used for Editor preview and testing.")]
    public Vector3 previewImpactLocalDirection = Vector3.forward;

    [Tooltip("Visualize the impact-biased Voronoi seed distribution in the Scene View.")]
    public bool showSeedPreview = true;

    [Range(0f, 2f)]
    [Tooltip("Separates Editor preview shards outward from the impact point for visual inspection.")]
    public float previewExplodeAmount = 0f;

    [HideInInspector]
    [SerializeField]
    private FractureWaveController editorPreviewContainer;

    private FractureWaveController _runtimeContainer;
    private Rigidbody _attachedRb;
    private Vector3 _preCollisionVelocity;
    private Vector3 _preCollisionAngularVelocity;

    private bool _isFractured;
    private bool _cachedRbHadKinematic;
    private bool _cachedRbHadGravity;
    private float _cachedRbOriginalMass;
    private Collider[] _cachedColliders;
    private bool[] _cachedColliderStates;

    // Partial submesh restore state
    private bool _swappedToIntactMesh;
    private Mesh _cachedOriginalMesh;
    private Material[] _cachedOriginalMaterials;
    private MeshCollider _cachedSwappedMeshCollider;
    private Mesh _cachedSwappedColliderMesh;

    public bool IsFractured => _isFractured;
    public float LastImpactImpulse { get; private set; }
    public FractureWaveController EditorPreviewContainer
    {
        get => editorPreviewContainer;
        set => editorPreviewContainer = value;
    }

    private void Reset()
    {
        MeshFilter mf = GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            Bounds b = mf.sharedMesh.bounds;
            previewImpactLocalPoint = new Vector3(b.center.x, b.center.y, b.min.z);
            previewImpactLocalDirection = Vector3.forward;
        }
    }

    private void Awake()
    {
        _attachedRb = GetComponent<Rigidbody>();

        if (editorPreviewContainer != null)
        {
            Destroy(editorPreviewContainer.gameObject);
            editorPreviewContainer = null;

            MeshRenderer mr = GetComponent<MeshRenderer>();
            if (mr != null)
                mr.enabled = true;
        }
    }

    private void FixedUpdate()
    {
        if (!_isFractured && _attachedRb != null && !_attachedRb.isKinematic)
        {
#if UNITY_6000_0_OR_NEWER
            _preCollisionVelocity = _attachedRb.linearVelocity;
#else
            _preCollisionVelocity = _attachedRb.velocity;
#endif
            _preCollisionAngularVelocity = _attachedRb.angularVelocity;
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!enablePhysicsFracture || _isFractured || collision == null || collision.contactCount == 0)
            return;

        Vector3 avgPoint = Vector3.zero;
        Vector3 avgNormal = Vector3.zero;
        int count = collision.contactCount;
        for (int i = 0; i < count; i++)
        {
            ContactPoint cp = collision.GetContact(i);
            avgPoint += cp.point;
            avgNormal += cp.normal;
        }
        avgPoint /= count;
        avgNormal = avgNormal.sqrMagnitude > 1e-6f ? avgNormal.normalized : (transform.position - avgPoint).normalized;

        FractureImpactor impactor = collision.collider != null
            ? collision.collider.GetComponentInParent<FractureImpactor>()
            : null;

        float impactImpulse;
        Vector3 impactDir = avgNormal;

        if (impactor != null)
        {
            Vector3 tipVel = impactor.GetImpactVelocityAt(avgPoint);
            Vector3 relVel = tipVel - _preCollisionVelocity;
            float normalSpeed = Vector3.Dot(relVel, avgNormal);
            float effectiveSpeed = normalSpeed > 0.05f ? normalSpeed : relVel.magnitude;

            float strikerMass = impactor.EffectiveMass;
            float effectiveMass = (_attachedRb != null && !_attachedRb.isKinematic)
                ? (strikerMass * _attachedRb.mass) / (strikerMass + _attachedRb.mass)
                : strikerMass;

            float estimatedImpulse = effectiveMass * effectiveSpeed;
            impactImpulse = Mathf.Max(collision.impulse.magnitude, estimatedImpulse) * impactor.impactMultiplier;

            if (relVel.sqrMagnitude > 1e-4f)
            {
                impactDir = relVel.normalized;
                if (Vector3.Dot(impactDir, avgNormal) < 0f)
                    impactDir = avgNormal;
            }
        }
        else
        {
            impactImpulse = collision.impulse.magnitude;

            if (impactImpulse < 1e-4f && collision.rigidbody != null)
            {
                float strikerMass = Mathf.Max(0.05f, collision.rigidbody.mass);
                float effectiveMass = (_attachedRb != null && !_attachedRb.isKinematic)
                    ? (strikerMass * _attachedRb.mass) / (strikerMass + _attachedRb.mass)
                    : strikerMass;
                float closingSpeed = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, avgNormal));
                impactImpulse = effectiveMass * closingSpeed;
            }

            if (collision.impulse.sqrMagnitude > 1e-6f)
            {
                impactDir = collision.impulse.normalized;
                if (Vector3.Dot(impactDir, avgNormal) < 0f)
                    impactDir = -impactDir;
            }
            else if (collision.rigidbody != null)
            {
                Vector3 otherVel = collision.rigidbody.GetPointVelocity(avgPoint) - _preCollisionVelocity;
                if (otherVel.sqrMagnitude > 1e-4f && Vector3.Dot(otherVel, avgNormal) > 0f)
                    impactDir = otherVel.normalized;
            }
        }

        ApplyPhysicalImpact(avgPoint, impactDir, impactImpulse, impactor, applySubThresholdKnock: false);
    }

    public FractureWaveController ApplyPhysicalImpact(
        Vector3 worldImpactPoint,
        Vector3 worldImpactDirection,
        float impactImpulse,
        FractureImpactor impactor = null,
        bool applySubThresholdKnock = true)
    {
        if (_isFractured)
            return _runtimeContainer;

        LastImpactImpulse = Mathf.Max(0f, impactImpulse);

        Vector3 dir = worldImpactDirection.sqrMagnitude > 1e-6f
            ? worldImpactDirection.normalized
            : (transform.position - worldImpactPoint).normalized;
        if (dir.sqrMagnitude < 1e-6f)
            dir = transform.TransformDirection(previewImpactLocalDirection).normalized;

        if (LastImpactImpulse < breakImpulseThreshold || fracturableSubmeshMask == 0)
        {
            if (applySubThresholdKnock && _attachedRb != null && !_attachedRb.isKinematic && LastImpactImpulse > 1e-4f)
                _attachedRb.AddForceAtPosition(dir * LastImpactImpulse, worldImpactPoint, ForceMode.Impulse);

            return null;
        }

        return ExecutePhysicalFracture(worldImpactPoint, dir, LastImpactImpulse, impactor);
    }

    public FractureWaveController FractureAt(Vector3 worldImpactPoint, float impactImpulse = -1f)
    {
        Vector3 dir = transform.position - worldImpactPoint;
        if (dir.sqrMagnitude < 1e-6f)
            dir = transform.TransformDirection(previewImpactLocalDirection);
        return FractureAt(worldImpactPoint, dir.normalized, impactImpulse);
    }

    public FractureWaveController FractureAt(
        Vector3 worldImpactPoint,
        Vector3 worldImpactDirection,
        float impactImpulse = -1f)
    {
        if (_isFractured || fracturableSubmeshMask == 0)
            return _runtimeContainer;

        float effectiveImpulse = impactImpulse >= 0f ? impactImpulse : maxImpactImpulse;
        LastImpactImpulse = effectiveImpulse;

        Vector3 dir = worldImpactDirection.sqrMagnitude > 1e-6f
            ? worldImpactDirection.normalized
            : (transform.position - worldImpactPoint).normalized;

        return ExecutePhysicalFracture(worldImpactPoint, dir, effectiveImpulse, impactor: null);
    }

    public void ResetFracture()
    {
        if (!_isFractured)
            return;

        if (_runtimeContainer != null)
        {
            Destroy(_runtimeContainer.gameObject);
            _runtimeContainer = null;
        }

        RestoreOriginalObject();
        _isFractured = false;
    }

    public PartitionedMeshResult GetPartitionedSourceMesh()
    {
        MeshFilter mf = GetComponent<MeshFilter>();
        MeshRenderer mr = GetComponent<MeshRenderer>();
        if (mf == null || mr == null || mf.sharedMesh == null)
            return default;

        return SubmeshFracturePartitioner.GetOrBuild(mf.sharedMesh, mr.sharedMaterials, fracturableSubmeshMask);
    }

    public FractureWaveController BuildFracturedContainer(
        Vector3 impactPointMetric,
        Vector3 impactDirectionMetric,
        int seedOverride,
        Transform parent,
        bool markRuntimeMeshesForCleanup,
        int shardCountOverride = -1,
        float concentrationOverride = -1f)
    {
        MeshFilter mf = GetComponent<MeshFilter>();
        MeshRenderer mr = GetComponent<MeshRenderer>();
        if (mf == null || mr == null || mf.sharedMesh == null)
        {
            Debug.LogWarning($"[Fracture] '{name}' is missing a valid MeshFilter/MeshRenderer/Mesh.", this);
            return null;
        }

        PartitionedMeshResult partition = SubmeshFracturePartitioner.GetOrBuild(
            mf.sharedMesh,
            mr.sharedMaterials,
            fracturableSubmeshMask);

        if (!partition.HasFracturable)
        {
            Debug.LogWarning($"[Fracture] '{name}' has no fracturable submeshes selected.", this);
            return null;
        }

        return BuildFracturedContainerFromPartition(
            mr,
            in partition,
            impactPointMetric,
            impactDirectionMetric,
            seedOverride,
            parent,
            markRuntimeMeshesForCleanup,
            shardCountOverride,
            concentrationOverride);
    }

    private FractureWaveController BuildFracturedContainerFromPartition(
        MeshRenderer mr,
        in PartitionedMeshResult partition,
        Vector3 impactPointMetric,
        Vector3 impactDirectionMetric,
        int seedOverride,
        Transform parent,
        bool markRuntimeMeshesForCleanup,
        int shardCountOverride,
        float concentrationOverride)
    {
        Mesh sourceMesh = partition.FracturableMesh;
        if (!sourceMesh.isReadable)
        {
            Debug.LogError(
                $"[Fracture] Mesh '{sourceMesh.name}' on '{name}' is not readable. " +
                "Enable 'Read/Write' in the asset's Model Import Settings to fracture it.",
                this);
            return null;
        }

        int origSubmeshCount = Mathf.Max(1, sourceMesh.subMeshCount);
        bool useSeparateInsideMat = insideMaterial != null;
        int capSubmeshIndex = useSeparateInsideMat ? origSubmeshCount : 0;
        int totalSubmeshes = useSeparateInsideMat ? origSubmeshCount + 1 : origSubmeshCount;

        int targetShards = shardCountOverride > 0 ? shardCountOverride : shardCount;
        float targetConcentration = concentrationOverride >= 0f ? concentrationOverride : impactConcentration;

        FractureConfig config = new FractureConfig
        {
            ShardCount = Mathf.Clamp(targetShards, 2, 200),
            ImpactConcentration = Mathf.Max(0f, targetConcentration),
            RandomSeed = seedOverride,
            SplitDisconnectedIslands = splitDisconnectedIslands,
            MinShardVolumeRatio = minShardVolumeRatio,
            CapSubmeshIndex = capSubmeshIndex,
            TotalSubmeshCount = totalSubmeshes,
            InteriorUVScale = Mathf.Max(0.01f, interiorUVScale)
        };

        List<ShardData> shardDataList = VoronoiFracturer.FractureMesh(
            sourceMesh,
            transform.lossyScale,
            impactPointMetric,
            config);

        if (shardDataList.Count == 0)
        {
            Debug.LogWarning($"[Fracture] Failed to generate any valid shards for '{name}'.", this);
            return null;
        }

        Material[] origMats = partition.FracturableMaterials;
        Material[] shardMats = new Material[totalSubmeshes];
        for (int i = 0; i < origSubmeshCount; i++)
            shardMats[i] = (origMats != null && i < origMats.Length) ? origMats[i] : null;
        if (useSeparateInsideMat)
            shardMats[capSubmeshIndex] = insideMaterial;

        float totalVolume = 0f;
        for (int i = 0; i < shardDataList.Count; i++)
            totalVolume += shardDataList[i].Volume;
        totalVolume = Mathf.Max(1e-6f, totalVolume);

        Rigidbody rb = _attachedRb != null ? _attachedRb : GetComponent<Rigidbody>();
        float baseMass = rb != null ? rb.mass : Mathf.Max(0.05f, totalMass);
        float massRatio = partition.HasIntact ? Mathf.Clamp(partition.FracturableAreaRatio, 0.05f, 0.95f) : 1f;
        float effectiveTotalMass = Mathf.Max(0.05f, baseMass * massRatio);

        GameObject rootObj = new GameObject($"{name}_Fractured");
        rootObj.transform.SetParent(parent, false);
        rootObj.transform.SetPositionAndRotation(transform.position, transform.rotation);
        rootObj.transform.localScale = Vector3.one;
        rootObj.layer = gameObject.layer;

        FractureWaveController controller = rootObj.AddComponent<FractureWaveController>();
        CopyWaveSettingsTo(controller);
        controller.impactLocalPoint = impactPointMetric;
        controller.impactLocalDirection = impactDirectionMetric.sqrMagnitude > 1e-6f
            ? impactDirectionMetric.normalized
            : Vector3.forward;
        controller.destroyMeshesOnDestroy = markRuntimeMeshesForCleanup;
        controller.shards = new List<FractureWaveController.ShardEntry>(shardDataList.Count);

        for (int i = 0; i < shardDataList.Count; i++)
        {
            ShardData sd = shardDataList[i];

            GameObject shardObj = new GameObject($"Shard_{i:000}");
            shardObj.layer = gameObject.layer;
            shardObj.transform.SetParent(rootObj.transform, false);
            shardObj.transform.localPosition = sd.LocalCentroid;
            shardObj.transform.localRotation = Quaternion.identity;
            shardObj.transform.localScale = Vector3.one;

            MeshFilter smf = shardObj.AddComponent<MeshFilter>();
            smf.sharedMesh = sd.Mesh;

            MeshRenderer smr = shardObj.AddComponent<MeshRenderer>();
            smr.sharedMaterials = shardMats;
            smr.shadowCastingMode = mr.shadowCastingMode;
            smr.receiveShadows = mr.receiveShadows;

            MeshCollider smc = shardObj.AddComponent<MeshCollider>();
            smc.sharedMesh = sd.Mesh;
            smc.convex = true;

            Rigidbody srb = shardObj.AddComponent<Rigidbody>();
            srb.mass = Mathf.Max(0.02f, effectiveTotalMass * (sd.Volume / totalVolume));
            srb.isKinematic = true;
#if UNITY_6000_0_OR_NEWER
            srb.linearDamping = shardLinearDamping;
            srb.angularDamping = shardAngularDamping;
#else
            srb.drag = shardLinearDamping;
            srb.angularDrag = shardAngularDamping;
#endif

            controller.shards.Add(new FractureWaveController.ShardEntry
            {
                Rigidbody = srb,
                RestLocalPosition = sd.LocalCentroid,
                DistanceFromImpact = sd.DistanceFromImpact,
                NormalizedDistance = sd.NormalizedDistance
            });
        }

        return controller;
    }

    public Vector3 WorldToMetricPoint(Vector3 worldPoint)
    {
        return Quaternion.Inverse(transform.rotation) * (worldPoint - transform.position);
    }

    public Vector3 GetPreviewImpactMetricPoint()
    {
        return Vector3.Scale(previewImpactLocalPoint, transform.lossyScale);
    }

    public List<Vector3> GetPreviewSeedsMetric()
    {
        PartitionedMeshResult partition = GetPartitionedSourceMesh();
        if (!partition.HasFracturable)
            return new List<Vector3>();

        Bounds localBounds = partition.FracturableMesh.bounds;
        Vector3 scale = transform.lossyScale;
        Vector3 absScale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        Bounds metricBounds = new Bounds(
            Vector3.Scale(localBounds.center, scale),
            Vector3.Scale(localBounds.size, absScale));

        int previewSeed = randomSeed != 0 ? randomSeed : 1337;
        return VoronoiFracturer.GenerateImpactBiasedSeeds(
            metricBounds,
            GetPreviewImpactMetricPoint(),
            Mathf.Clamp(shardCount, 2, 150),
            impactConcentration,
            previewSeed);
    }

    private FractureWaveController ExecutePhysicalFracture(
        Vector3 worldImpactPoint,
        Vector3 worldImpactDirection,
        float impactImpulse,
        FractureImpactor impactor)
    {
        if (editorPreviewContainer != null)
        {
            Destroy(editorPreviewContainer.gameObject);
            editorPreviewContainer = null;
        }

        MeshFilter mf = GetComponent<MeshFilter>();
        MeshRenderer mr = GetComponent<MeshRenderer>();
        if (mf == null || mr == null || mf.sharedMesh == null)
            return null;

        PartitionedMeshResult partition = SubmeshFracturePartitioner.GetOrBuild(
            mf.sharedMesh,
            mr.sharedMaterials,
            fracturableSubmeshMask);

        if (!partition.HasFracturable)
            return null;

        float intensity = Mathf.InverseLerp(
            breakImpulseThreshold,
            Mathf.Max(breakImpulseThreshold + 0.01f, maxImpactImpulse),
            impactImpulse);

        int effectiveShards = scaleFractureWithImpact
            ? Mathf.RoundToInt(Mathf.Lerp(Mathf.Min(minShardCount, shardCount), shardCount, intensity))
            : shardCount;

        float effectiveConcentration = scaleFractureWithImpact
            ? Mathf.Lerp(impactConcentration * 0.65f, impactConcentration, intensity)
            : impactConcentration;

        float effectiveWaveDuration = scaleFractureWithImpact
            ? propagationDuration * Mathf.Lerp(1.15f, 0.4f, intensity)
            : propagationDuration;

        Vector3 inheritedVel = (_attachedRb != null && !_attachedRb.isKinematic) ? _preCollisionVelocity : Vector3.zero;
        Vector3 inheritedAngVel = (_attachedRb != null && !_attachedRb.isKinematic) ? _preCollisionAngularVelocity : Vector3.zero;

        FractureWaveController waveController;

        if (preBakedPrefab != null)
        {
            waveController = Instantiate(preBakedPrefab, transform.position, transform.rotation, transform.parent);
            waveController.name = $"{name}_Fractured";
            CopyWaveSettingsTo(waveController);
            waveController.destroyMeshesOnDestroy = false;
        }
        else
        {
            Vector3 impactMetric = WorldToMetricPoint(worldImpactPoint);
            Vector3 dirMetric = Quaternion.Inverse(transform.rotation) * worldImpactDirection;

            waveController = BuildFracturedContainerFromPartition(
                mr,
                in partition,
                impactMetric,
                dirMetric,
                randomSeed,
                parent: transform.parent,
                markRuntimeMeshesForCleanup: true,
                shardCountOverride: effectiveShards,
                concentrationOverride: effectiveConcentration);

            if (waveController == null)
                return null;
        }

        ApplyPostFractureState(_attachedRb, mf, mr, in partition);
        _runtimeContainer = waveController;
        _isFractured = true;

        waveController.TriggerPhysicalWave(
            worldImpactPoint,
            worldImpactDirection,
            impactImpulse,
            breakImpulseThreshold,
            effectiveWaveDuration,
            inheritedVel,
            inheritedAngVel,
            recalculateDistances: preBakedPrefab != null);

        if (impactor != null)
        {
            float absorbedImpulse = Mathf.Min(impactImpulse, breakImpulseThreshold * Mathf.Lerp(0.45f, 0.9f, fractureEnergyLoss));
            impactor.ApplyFollowThrough(worldImpactDirection, absorbedImpulse);
        }

        return waveController;
    }

    private void CopyWaveSettingsTo(FractureWaveController controller)
    {
        controller.propagationDuration = propagationDuration;
        controller.propagationCurve = propagationCurve != null
            ? new AnimationCurve(propagationCurve.keys)
            : AnimationCurve.Linear(0f, 0f, 1f, 1f);
        controller.forceFalloff = forceFalloff;
        controller.momentumTransfer = momentumTransfer;
        controller.fractureEnergyLoss = fractureEnergyLoss;
        controller.radialScatterRatio = radialScatterRatio;
        controller.upwardScatterRatio = upwardScatterRatio;
        controller.angularTransfer = angularTransfer;
        controller.maxShardSpeed = maxShardSpeed;
        controller.shardLifetime = shardLifetime;
    }

    private void ApplyPostFractureState(
        Rigidbody attachedRb,
        MeshFilter mf,
        MeshRenderer mr,
        in PartitionedMeshResult partition)
    {
        if (partition.HasIntact)
        {
            _swappedToIntactMesh = true;
            _cachedOriginalMesh = mf.sharedMesh;
            _cachedOriginalMaterials = mr.sharedMaterials;

            mf.sharedMesh = partition.IntactMesh;
            mr.sharedMaterials = partition.IntactMaterials;

            _cachedSwappedMeshCollider = null;
            _cachedSwappedColliderMesh = null;
            if (keepIntactMeshCollider && TryGetComponent(out MeshCollider mc))
            {
                _cachedSwappedMeshCollider = mc;
                _cachedSwappedColliderMesh = mc.sharedMesh;
                mc.sharedMesh = partition.IntactMesh;
            }

            if (attachedRb != null)
            {
                _cachedRbOriginalMass = attachedRb.mass;
                float remainingRatio = Mathf.Clamp(1f - partition.FracturableAreaRatio, 0.05f, 0.95f);
                attachedRb.mass = Mathf.Max(0.05f, _cachedRbOriginalMass * remainingRatio);
                attachedRb.ResetCenterOfMass();
                attachedRb.ResetInertiaTensor();
            }
            return;
        }

        _swappedToIntactMesh = false;
        mr.enabled = false;

        _cachedColliders = GetComponents<Collider>();
        _cachedColliderStates = new bool[_cachedColliders.Length];
        for (int i = 0; i < _cachedColliders.Length; i++)
        {
            _cachedColliderStates[i] = _cachedColliders[i].enabled;
            _cachedColliders[i].enabled = false;
        }

        if (attachedRb != null)
        {
            _cachedRbHadKinematic = attachedRb.isKinematic;
            _cachedRbHadGravity = attachedRb.useGravity;
            attachedRb.isKinematic = true;
            attachedRb.useGravity = false;
        }
    }

    private void RestoreOriginalObject()
    {
        MeshFilter mf = GetComponent<MeshFilter>();
        MeshRenderer mr = GetComponent<MeshRenderer>();

        if (_swappedToIntactMesh)
        {
            if (mf != null && _cachedOriginalMesh != null)
                mf.sharedMesh = _cachedOriginalMesh;
            if (mr != null && _cachedOriginalMaterials != null)
                mr.sharedMaterials = _cachedOriginalMaterials;
            if (_cachedSwappedMeshCollider != null)
                _cachedSwappedMeshCollider.sharedMesh = _cachedSwappedColliderMesh;

            if (_attachedRb != null && _cachedRbOriginalMass > 0f)
            {
                _attachedRb.mass = _cachedRbOriginalMass;
                _attachedRb.ResetCenterOfMass();
                _attachedRb.ResetInertiaTensor();
            }

            _swappedToIntactMesh = false;
            _cachedOriginalMesh = null;
            _cachedOriginalMaterials = null;
            _cachedSwappedMeshCollider = null;
            _cachedSwappedColliderMesh = null;
            return;
        }

        if (mr != null)
            mr.enabled = true;

        if (_cachedColliders != null && _cachedColliderStates != null)
        {
            for (int i = 0; i < _cachedColliders.Length; i++)
            {
                if (_cachedColliders[i] != null)
                    _cachedColliders[i].enabled = _cachedColliderStates[i];
            }
        }

        if (_attachedRb != null)
        {
            _attachedRb.isKinematic = _cachedRbHadKinematic;
            _attachedRb.useGravity = _cachedRbHadGravity;
#if UNITY_6000_0_OR_NEWER
            _attachedRb.linearVelocity = Vector3.zero;
#else
            _attachedRb.velocity = Vector3.zero;
#endif
            _attachedRb.angularVelocity = Vector3.zero;
            _preCollisionVelocity = Vector3.zero;
            _preCollisionAngularVelocity = Vector3.zero;
        }
    }
}