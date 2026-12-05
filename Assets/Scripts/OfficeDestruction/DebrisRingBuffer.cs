using System.Collections.Generic;
using TimTest.FractureSystem;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace OfficeDestruction
{

    public sealed class DebrisRingBuffer : MonoBehaviour
    {
        // Note: Do NOT add [BurstCompile]; Physics.BakeMesh is a thread-safe Unity C++ binding, not Burst-compatible.
        private struct BakeConvexMeshJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<EntityId> MeshIds;

            public void Execute(int index)
            {
                Physics.BakeMesh(MeshIds[index], true);
            }
        }

        private struct DebrisSlot
        {
            public GameObject Root;
            public Transform Transform;
            public Rigidbody Rb;
            public BoxCollider BoxCol;
            public MeshCollider MeshCol;
            public MeshFilter MeshFilter;
            public MeshRenderer Renderer;
            public Mesh OwnedMesh;

            public Vector3 InitialScale;
            public float Age;
            public float Lifetime;
            public float ShrinkDuration;
            public bool Active;

            // Wave-delayed Voronoi release
            public bool PendingRelease;
            public float ReleaseDelay;
            public Vector3 InheritedVel;
            public Vector3 InheritedAngVel;
            public Vector3 PendingDeltaVel;
            public Vector3 PendingTorqueVel;

            // Secondary breakage state (intact limbs only)
            public bool CanSecondaryBreak;
            public byte Generation;
            public MaterialProfile Profile;
            public Vector3 GrainAxisLocal;
            public float Durability;
            public float ShatterThreshold;
            public int MaxShards;
            public Vector3 PreCollisionVel;
            public Vector3 PreCollisionAngVel;
        }

        private struct ShatterRequest
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 LossyScale;
            public Vector3 ColliderCenter;
            public Vector3 ColliderSize;
            public Mesh SourceMesh;
            public Material[] OriginalMaterials;
            public float TotalMass;
            public Vector3 GrainAxisLocal;
            public Vector3 InheritedVel;
            public Vector3 InheritedAngVel;
            public Vector3 WorldImpactPoint;
            public Vector3 NetImpulse;
            public float Intensity01;
            public int MaxShardOverride;
            public byte Generation;
            public MaterialProfile Profile;
        }

        private struct StagedShard
        {
            public Mesh Mesh;
            public Vector3 WorldPos;
            public Quaternion WorldRot;
            public float Mass;
            public Vector3 DeltaVel;
            public Vector3 TorqueVel;
            public float ReleaseDelay;
        }

        private const int MaxPendingRequests = 16;
        private const int MaxShardsPerBatch = 96;

        private static DebrisRingBuffer _instance;
        private static readonly ContactPoint[] _contactBuffer = new ContactPoint[8];

        [SerializeField] private int _capacity = 192;
        [SerializeField] private float _sleepThreshold = 0.08f;
        [SerializeField] private string _debrisLayerName = "Debris";

        private DebrisSlot[] _slots;
        private int _writeCursor;
        private int _debrisLayer = -1;

        // Per-frame shatter ring queue (budget = 1 Voronoi slice + off-thread bake batch per frame)
        private readonly ShatterRequest[] _requestQueue = new ShatterRequest[MaxPendingRequests];
        private int _queueHead;
        private int _queueCount;

        // Off-thread convex hull bake pipeline (persistent NativeArray => 0 native allocations)
        private NativeArray<EntityId> _bakeMeshIds;
        private readonly StagedShard[] _stagedShards = new StagedShard[MaxShardsPerBatch];
        private int _stagedCount;
        private Material[] _stagedMaterials;
        private MaterialProfile _stagedProfile;
        private Vector3 _stagedInheritedVel;
        private Vector3 _stagedInheritedAngVel;
        private bool _hasActiveBakeJob;
        private JobHandle _bakeJobHandle;

        public static DebrisRingBuffer EnsureExists()
        {
            if (_instance != null) return _instance;
            GameObject go = new GameObject("[DebrisRingBuffer]");
            _instance = go.AddComponent<DebrisRingBuffer>();
            DontDestroyOnLoad(go);
            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            ConfigureLayer();
            PreallocatePool();
        }

        private void OnDestroy()
        {
            if (_hasActiveBakeJob)
            {
                _bakeJobHandle.Complete();
                _hasActiveBakeJob = false;
                DiscardStagedMeshes();
            }

            if (_bakeMeshIds.IsCreated)
                _bakeMeshIds.Dispose();

            if (_slots != null)
            {
                for (int i = 0; i < _slots.Length; i++)
                    DeactivateSlot(ref _slots[i]);
            }

            if (_instance == this) _instance = null;
        }

        private void ConfigureLayer()
        {
            _debrisLayer = LayerMask.NameToLayer(_debrisLayerName);
            if (_debrisLayer >= 0)
                Physics.IgnoreLayerCollision(_debrisLayer, _debrisLayer, true);
        }

        private void PreallocatePool()
        {
            _slots = new DebrisSlot[_capacity];
            _bakeMeshIds = new NativeArray<EntityId>(MaxShardsPerBatch, Allocator.Persistent);
            Transform parent = transform;

            for (int i = 0; i < _capacity; i++)
            {
                GameObject go = new GameObject($"Debris_{i:000}");
                go.transform.SetParent(parent, false);
                if (_debrisLayer >= 0) go.layer = _debrisLayer;
                go.SetActive(false);

                MeshFilter mf = go.AddComponent<MeshFilter>();
                MeshRenderer mr = go.AddComponent<MeshRenderer>();

                BoxCollider box = go.AddComponent<BoxCollider>();
                box.enabled = false;

                MeshCollider mc = go.AddComponent<MeshCollider>();
                mc.convex = true;
                mc.enabled = false;

                Rigidbody rb = go.AddComponent<Rigidbody>();
                rb.sleepThreshold = _sleepThreshold;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;

                DebrisShardProxy proxy = go.AddComponent<DebrisShardProxy>();
                proxy.Bind(this, i);

                _slots[i] = new DebrisSlot
                {
                    Root = go,
                    Transform = go.transform,
                    Rb = rb,
                    BoxCol = box,
                    MeshCol = mc,
                    MeshFilter = mf,
                    Renderer = mr
                };
            }
        }

        public void SpawnIntactChunk(
            Vector3 position,
            Quaternion rotation,
            Vector3 lossyScale,
            Mesh sharedMesh,
            Material[] sharedMaterials,
            Vector3 colliderCenter,
            Vector3 colliderSize,
            float mass,
            Vector3 grainAxisLocal,
            float durability,
            float shatterThreshold,
            int maxShards,
            byte generation,
            Vector3 inheritedVelocity,
            Vector3 inheritedAngularVelocity,
            Vector3 hitPoint,
            Vector3 impulse,
            MaterialProfile profile)
        {
            if (_slots == null) PreallocatePool();
            ref DebrisSlot slot = ref AcquireSlot();

            slot.MeshFilter.sharedMesh = sharedMesh;
            slot.Renderer.sharedMaterials = sharedMaterials;

            slot.MeshCol.enabled = false;
            slot.BoxCol.center = colliderCenter;
            slot.BoxCol.size = colliderSize;
            slot.BoxCol.enabled = true;

            slot.Transform.SetPositionAndRotation(position, rotation);
            slot.InitialScale = lossyScale;
            slot.Transform.localScale = lossyScale;

            slot.Age = 0f;
            slot.Lifetime = profile.DebrisLifetime;
            slot.ShrinkDuration = profile.DebrisShrinkDuration;
            slot.PendingRelease = false;
            slot.Active = true;

            // Enable 1-generation secondary floor breakage on intact limbs
            slot.Generation = generation;
            slot.Profile = profile;
            slot.GrainAxisLocal = grainAxisLocal;
            slot.Durability = Mathf.Max(5f, durability);
            slot.ShatterThreshold = Mathf.Max(4f, shatterThreshold);
            slot.MaxShards = maxShards;
            slot.CanSecondaryBreak = profile.AllowVoronoiShatter &&
                                     generation < profile.MaxFractureGenerations &&
                                     sharedMesh != null &&
                                     sharedMesh.isReadable;

            if (slot.CanSecondaryBreak)
                BreakableContactManager.EnsureExists().Register(slot.BoxCol, slot.ShatterThreshold);

            slot.Root.SetActive(true);

            slot.Rb.isKinematic = false;
            slot.Rb.mass = Mathf.Max(0.1f, mass);
            slot.Rb.SetDamping(profile.LinearDamping, profile.AngularDamping);
            slot.Rb.ResetCenterOfMass();
            slot.Rb.ResetInertiaTensor();
            slot.Rb.SetLinearVelocity(inheritedVelocity);
            slot.Rb.angularVelocity = inheritedAngularVelocity;
            slot.PreCollisionVel = inheritedVelocity;
            slot.PreCollisionAngVel = inheritedAngularVelocity;

            slot.Rb.AddForceAtPosition(impulse, hitPoint, ForceMode.Impulse);
            if (profile.DebrisAngularBoost > 1f)
                slot.Rb.angularVelocity *= profile.DebrisAngularBoost;
        }

        /// <summary>
        /// Enqueues a grain-aligned procedural Voronoi shatter into the per-frame budget queue.
        /// Falls back to an intact chunk if the mesh is unreadable or the frame queue is saturated.
        /// </summary>
        public bool EnqueueVoronoiFracture(
            Transform partTransform,
            Mesh sourceMesh,
            Material[] originalMaterials,
            Vector3 colliderCenter,
            Vector3 colliderSize,
            float totalPartMass,
            Vector3 grainAxisLocal,
            Vector3 inheritedVelocity,
            Vector3 inheritedAngularVelocity,
            Vector3 worldImpactPoint,
            Vector3 netImpulse,
            float intensity01,
            int maxShardOverride,
            byte generation,
            MaterialProfile profile)
        {
            if (_slots == null) PreallocatePool();

            if (sourceMesh == null) return false;
            if (!sourceMesh.isReadable)
            {
                Debug.LogWarning($"[DebrisRingBuffer] Cannot fracture '{sourceMesh.name}': Read/Write is disabled in Model Import Settings.", sourceMesh);
                return false;
            }
            if (_queueCount >= MaxPendingRequests)
            {
                Debug.LogWarning("[DebrisRingBuffer] Shatter queue full this frame; falling back to intact chunk.");
                return false;
            }

            int writeIdx = (_queueHead + _queueCount) % MaxPendingRequests;
            _requestQueue[writeIdx] = new ShatterRequest
            {
                Position = partTransform.position,
                Rotation = partTransform.rotation,
                LossyScale = partTransform.lossyScale,
                ColliderCenter = colliderCenter,
                ColliderSize = colliderSize,
                SourceMesh = sourceMesh,
                OriginalMaterials = originalMaterials,
                TotalMass = totalPartMass,
                GrainAxisLocal = grainAxisLocal,
                InheritedVel = inheritedVelocity,
                InheritedAngVel = inheritedAngularVelocity,
                WorldImpactPoint = worldImpactPoint,
                NetImpulse = netImpulse,
                Intensity01 = Mathf.Clamp01(intensity01),
                MaxShardOverride = maxShardOverride,
                Generation = generation,
                Profile = profile
            };
            _queueCount++;
            return true;
        }

        internal void ApplyDirectHitOnDebris(int slotIndex, Vector3 hitPoint, Vector3 impulse, FractureImpactor impactor)
        {
            if (_slots == null || (uint)slotIndex >= (uint)_slots.Length) return;
            ref DebrisSlot slot = ref _slots[slotIndex];
            if (!slot.Active) return;

            float impMag = impulse.magnitude;
            if (!slot.CanSecondaryBreak || impMag < 0.5f)
            {
                slot.Rb.AddForceAtPosition(impulse, hitPoint, ForceMode.Impulse);
                return;
            }

            slot.Durability -= impMag;
            if (slot.Durability > 0f && impMag < slot.ShatterThreshold)
            {
                slot.Rb.AddForceAtPosition(impulse, hitPoint, ForceMode.Impulse);
                return;
            }

            TriggerSecondaryShatter(ref slot, hitPoint, impulse, fromPhysXCollision: false, impactor);
        }

        internal void HandleDebrisCollision(int slotIndex, Collision collision)
        {
            if (_slots == null || (uint)slotIndex >= (uint)_slots.Length) return;
            ref DebrisSlot slot = ref _slots[slotIndex];
            if (!slot.Active || !slot.CanSecondaryBreak || collision == null) return;

            int count = collision.GetContacts(_contactBuffer);
            if (count == 0) return;

            Vector3 avgPoint = Vector3.zero;
            Vector3 avgNormal = Vector3.zero;
            for (int i = 0; i < count; i++)
            {
                avgPoint += _contactBuffer[i].point;
                avgNormal += _contactBuffer[i].normal;
            }
            avgPoint /= count;
            avgNormal = avgNormal.sqrMagnitude > 1e-6f ? avgNormal.normalized : Vector3.up;

            float relSpeed = collision.relativeVelocity.magnitude;
            if (relSpeed < slot.Profile.MinCollisionBreakSpeed) return;

            FractureImpactor impactor = collision.collider != null
                ? collision.collider.GetComponentInParent<FractureImpactor>()
                : null;

            float strikerMass = impactor != null
                ? impactor.EffectiveMass
                : (collision.rigidbody != null ? Mathf.Max(0.05f, collision.rigidbody.mass) : slot.Rb.mass * 50f);

            float effMass = (strikerMass * slot.Rb.mass) / (strikerMass + slot.Rb.mass);
            float mult = impactor != null ? impactor.impactMultiplier : 1f;
            float impactMag = Mathf.Max(collision.impulse.magnitude, effMass * relSpeed * mult);

            slot.Durability -= impactMag;
            if (slot.Durability > 0f && impactMag < slot.ShatterThreshold * 0.90f)
                return;

            Vector3 dir = collision.relativeVelocity.sqrMagnitude > 1e-4f
                ? collision.relativeVelocity.normalized
                : avgNormal;
            if (Vector3.Dot(dir, avgNormal) < 0f) dir = avgNormal;

            TriggerSecondaryShatter(ref slot, avgPoint, dir * impactMag, fromPhysXCollision: true, impactor);
        }

        private void TriggerSecondaryShatter(
            ref DebrisSlot slot,
            Vector3 hitPoint,
            Vector3 impulse,
            bool fromPhysXCollision,
            FractureImpactor impactor)
        {
            Vector3 inheritedVel = fromPhysXCollision ? slot.PreCollisionVel : slot.Rb.GetLinearVelocity();
            Vector3 inheritedAngVel = fromPhysXCollision ? slot.PreCollisionAngVel : slot.Rb.angularVelocity;
            float impMag = impulse.magnitude;
            Vector3 dir = impMag > 1e-5f ? impulse / impMag : Vector3.up;

            // Capture metadata before deactivating slot
            Transform tr = slot.Transform;
            Mesh mesh = slot.MeshFilter.sharedMesh;
            Material[] mats = slot.Renderer.sharedMaterials;
            Vector3 colCenter = slot.BoxCol.center;
            Vector3 colSize = slot.BoxCol.size;
            float mass = slot.Rb.mass;
            Vector3 grainAxis = slot.GrainAxisLocal;
            float intensity = Mathf.InverseLerp(slot.ShatterThreshold * 0.7f, slot.ShatterThreshold * 1.8f, impMag);
            int maxShards = slot.MaxShards;
            byte nextGen = (byte)(slot.Generation + 1);
            MaterialProfile profile = slot.Profile;

            Vector3 netImpulse = impulse * (1f - profile.FractureDamping);

            bool queued = EnqueueVoronoiFracture(
                tr, mesh, mats, colCenter, colSize, mass, grainAxis,
                inheritedVel, inheritedAngVel, hitPoint, netImpulse,
                intensity, maxShards, nextGen, profile);

            if (!queued) return;

            if (impactor != null)
            {
                float absorbed = Mathf.Min(impMag, slot.ShatterThreshold * 0.65f);
                impactor.ApplyFollowThrough(dir, absorbed);
            }

            Vector3 pos = tr.position;
            DeactivateSlot(ref slot);
            DestructionEvents.RaisePartBroken(new PartBrokenSignal(pos, netImpulse, true, BreakCause.SecondaryDebrisBreak));
        }

        private void Update()
        {
            // Process at most 1 procedural Voronoi shatter per frame and kick off worker-thread convex baking
            if (!_hasActiveBakeJob && _queueCount > 0)
            {
                ShatterRequest req = _requestQueue[_queueHead];
                _queueHead = (_queueHead + 1) % MaxPendingRequests;
                _queueCount--;
                BeginAsyncVoronoiBatch(in req);
            }
        }

        private void LateUpdate()
        {
            // Complete off-thread convex hull cooking in the same frame -> zero visual lag, zero main-thread PhysX stall
            if (_hasActiveBakeJob)
            {
                CompleteAndActivateStagedBatch();
            }
        }

        private void FixedUpdate()
        {
            if (_slots == null) return;
            float dt = Time.fixedDeltaTime;

            for (int i = 0; i < _slots.Length; i++)
            {
                ref DebrisSlot slot = ref _slots[i];
                if (!slot.Active) continue;

                slot.Age += dt;

                if (slot.PendingRelease && slot.Age >= slot.ReleaseDelay)
                {
                    slot.PendingRelease = false;
                    ReleaseSlotPhysics(ref slot);
                }

                if (slot.CanSecondaryBreak && !slot.Rb.isKinematic)
                {
                    slot.PreCollisionVel = slot.Rb.GetLinearVelocity();
                    slot.PreCollisionAngVel = slot.Rb.angularVelocity;
                }

                float shrinkStart = slot.Lifetime - slot.ShrinkDuration;
                if (slot.Age >= slot.Lifetime)
                {
                    DeactivateSlot(ref slot);
                }
                else if (slot.Age > shrinkStart)
                {
                    float t = 1f - ((slot.Age - shrinkStart) / Mathf.Max(0.01f, slot.ShrinkDuration));
                    slot.Transform.localScale = slot.InitialScale * t;
                }
            }
        }

        private void BeginAsyncVoronoiBatch(in ShatterRequest req)
        {
            MaterialProfile profile = req.Profile;
            int origSubmeshes = Mathf.Max(1, req.SourceMesh.subMeshCount);
            bool useInsideMat = profile.InsideMaterial != null;
            int capSubmesh = useInsideMat ? origSubmeshes : 0;
            int totalSubmeshes = useInsideMat ? origSubmeshes + 1 : origSubmeshes;

            int upperShards = req.MaxShardOverride > 0 ? req.MaxShardOverride : profile.MaxShardCount;
            int targetShards = Mathf.RoundToInt(Mathf.Lerp(Mathf.Min(profile.MinShardCount, upperShards), upperShards, req.Intensity01));

            // Anisotropic grain compression: shrink mesh along wood grain before Voronoi partitioning
            Vector3 comp = ComputeAnisotropicCompression(req.GrainAxisLocal, profile.GrainStretchFactor);
            Vector3 invComp = new Vector3(1f / comp.x, 1f / comp.y, 1f / comp.z);
            bool isAnisotropic = profile.GrainStretchFactor > 1.01f && req.GrainAxisLocal.sqrMagnitude > 1e-4f;

            Vector3 metricImpact = Quaternion.Inverse(req.Rotation) * (req.WorldImpactPoint - req.Position);
            Vector3 compressedScale = Vector3.Scale(req.LossyScale, comp);
            Vector3 compressedImpact = Vector3.Scale(metricImpact, comp);

            FractureConfig config = new FractureConfig
            {
                ShardCount = Mathf.Clamp(targetShards, 2, MaxShardsPerBatch),
                ImpactConcentration = Mathf.Lerp(profile.ImpactConcentration * 0.65f, profile.ImpactConcentration, req.Intensity01),
                RandomSeed = 0,
                SplitDisconnectedIslands = profile.SplitDisconnectedIslands,
                MinShardVolumeRatio = profile.MinShardVolumeRatio,
                CapSubmeshIndex = capSubmesh,
                TotalSubmeshCount = totalSubmeshes,
                InteriorUVScale = Mathf.Max(0.01f, profile.InteriorUVScale)
            };

            List<ShardData> shards = VoronoiFracturer.FractureMesh(
                req.SourceMesh,
                compressedScale,
                compressedImpact,
                config);
            
            // Fallback retry without anisotropic compression (handles non-manifold or ultra-thin FBX parts)
            if ((shards == null || shards.Count == 0) && isAnisotropic)
            {
                isAnisotropic = false;
                config.MinShardVolumeRatio = 0f;
                shards = VoronoiFracturer.FractureMesh(req.SourceMesh, req.LossyScale, metricImpact, config);
            }

            if (shards == null || shards.Count == 0)
            {
                Debug.LogWarning($"[DebrisRingBuffer] VoronoiFracturer produced 0 shards for '{req.SourceMesh.name}' (scale={req.LossyScale}). Check mesh geometry/winding.", req.SourceMesh);
                SpawnIntactChunk(
                    req.Position, req.Rotation, req.LossyScale, req.SourceMesh, req.OriginalMaterials,
                    req.ColliderCenter, req.ColliderSize, req.TotalMass, req.GrainAxisLocal,
                    10f, 999f, 0, req.Generation, req.InheritedVel, req.InheritedAngVel,
                    req.WorldImpactPoint, req.NetImpulse, profile);
                return;
            }

            // Un-stretch splinters back to true world dimensions & fix normals via inverse-transpose
            float minRealDist = float.MaxValue;
            float maxRealDist = 0f;
            float totalVol = 0f;

            for (int i = 0; i < shards.Count; i++)
            {
                ShardData sd = shards[i];
                if (isAnisotropic && sd.Mesh != null)
                {
                    UnstretchSplinterMesh(sd.Mesh, invComp, comp);
                    sd.LocalCentroid = Vector3.Scale(sd.LocalCentroid, invComp);
                    sd.Volume *= invComp.x * invComp.y * invComp.z;
                    sd.DistanceFromImpact = Vector3.Distance(sd.LocalCentroid, metricImpact);
                }
                if (sd.DistanceFromImpact < minRealDist) minRealDist = sd.DistanceFromImpact;
                if (sd.DistanceFromImpact > maxRealDist) maxRealDist = sd.DistanceFromImpact;
                totalVol += sd.Volume;
                shards[i] = sd;
            }

            totalVol = Mathf.Max(1e-6f, totalVol);
            float distRange = Mathf.Max(1e-5f, maxRealDist - minRealDist);

            // Re-normalize propagation distances in real metric space & compute momentum weights
            float netImpMag = req.NetImpulse.magnitude;
            Vector3 impactDir = netImpMag > 1e-5f ? req.NetImpulse / netImpMag : Vector3.forward;

            int validLimit = Mathf.Min(shards.Count, MaxShardsPerBatch);
            float weightSum = 0f;
            float[] weights = new float[validLimit];

            for (int i = 0; i < validLimit; i++)
            {
                ShardData sd = shards[i];
                sd.NormalizedDistance = Mathf.Clamp01((sd.DistanceFromImpact - minRealDist) / distRange);
                shards[i] = sd;

                float shardMass = Mathf.Max(0.03f, req.TotalMass * (sd.Volume / totalVol));
                float proximity = profile.ForceFalloff > 0f
                    ? Mathf.Pow(1f - sd.NormalizedDistance * 0.88f, profile.ForceFalloff)
                    : 1f;
                weights[i] = shardMass * Mathf.Max(0.01f, proximity);
                weightSum += weights[i];
            }

            // Destroy any overflow meshes beyond batch cap
            for (int i = validLimit; i < shards.Count; i++)
            {
                if (shards[i].Mesh != null) Destroy(shards[i].Mesh);
            }

            float invWeightSum = weightSum > 1e-6f ? 1f / weightSum : 1f / Mathf.Max(1, validLimit);
            float effectiveWaveDuration = profile.WaveDuration * Mathf.Lerp(1.1f, 0.45f, req.Intensity01);

            Material[] shardMats = new Material[totalSubmeshes];
            for (int i = 0; i < origSubmeshes; i++)
                shardMats[i] = (req.OriginalMaterials != null && i < req.OriginalMaterials.Length) ? req.OriginalMaterials[i] : null;
            if (useInsideMat)
                shardMats[capSubmesh] = profile.InsideMaterial;

            _stagedCount = 0;
            _stagedMaterials = shardMats;
            _stagedProfile = profile;
            _stagedInheritedVel = req.InheritedVel;
            _stagedInheritedAngVel = req.InheritedAngVel;

            for (int i = 0; i < validLimit; i++)
            {
                ShardData sd = shards[i];
                if (sd.Mesh == null || sd.Mesh.vertexCount < 4)
                {
                    if (sd.Mesh != null) Destroy(sd.Mesh);
                    continue;
                }

                Vector3 worldPos = req.Position + req.Rotation * sd.LocalCentroid;
                float shardMass = Mathf.Max(0.03f, req.TotalMass * (sd.Volume / totalVol));
                float shardImpMag = netImpMag * (weights[i] * invWeightSum);

                Vector3 leverArm = worldPos - req.WorldImpactPoint;
                Vector3 radialDir = leverArm.sqrMagnitude > 1e-6f ? leverArm.normalized : impactDir;

                Vector3 dirImp = impactDir * shardImpMag;
                Vector3 spallImp = radialDir * (shardImpMag * profile.RadialScatterRatio);
                Vector3 liftImp = Vector3.up * (shardImpMag * profile.UpwardScatterRatio);

                Vector3 deltaVel = (dirImp + spallImp + liftImp) / shardMass;
                if (deltaVel.sqrMagnitude > profile.MaxShardSpeed * profile.MaxShardSpeed)
                    deltaVel = deltaVel.normalized * profile.MaxShardSpeed;

                Vector3 torqueVel = Vector3.zero;
                if (profile.AngularTransfer > 0f && shardImpMag > 1e-5f)
                {
                    Vector3 physTorque = Vector3.Cross(leverArm, dirImp) * profile.AngularTransfer;
                    Vector3 microTumble = Random.insideUnitSphere * (deltaVel.magnitude * 0.25f * profile.AngularTransfer);
                    torqueVel = physTorque / shardMass + microTumble;
                }

                float curvedT = profile.WaveCurve != null
                    ? Mathf.Clamp01(profile.WaveCurve.Evaluate(sd.NormalizedDistance))
                    : sd.NormalizedDistance;
                float releaseDelay = effectiveWaveDuration > 0.005f ? curvedT * effectiveWaveDuration : 0f;

                _bakeMeshIds[_stagedCount] = sd.Mesh.GetEntityId();
                _stagedShards[_stagedCount] = new StagedShard
                {
                    Mesh = sd.Mesh,
                    WorldPos = worldPos,
                    WorldRot = req.Rotation,
                    Mass = shardMass,
                    DeltaVel = deltaVel,
                    TorqueVel = torqueVel,
                    ReleaseDelay = releaseDelay
                };
                _stagedCount++;
            }

            if (_stagedCount == 0) return;

            BakeConvexMeshJob job = new BakeConvexMeshJob { MeshIds = _bakeMeshIds };
            _bakeJobHandle = job.Schedule(_stagedCount, 1);
            JobHandle.ScheduleBatchedJobs();
            _hasActiveBakeJob = true;
        }

        private void CompleteAndActivateStagedBatch()
        {
            _bakeJobHandle.Complete();
            _hasActiveBakeJob = false;

            MaterialProfile profile = _stagedProfile;

            for (int i = 0; i < _stagedCount; i++)
            {
                ref StagedShard st = ref _stagedShards[i];
                ref DebrisSlot slot = ref AcquireSlot();

                slot.OwnedMesh = st.Mesh;
                slot.MeshFilter.sharedMesh = st.Mesh;
                slot.Renderer.sharedMaterials = _stagedMaterials;

                slot.BoxCol.enabled = false;
                // Convex hull is already cached in PhysX by BakeConvexMeshJob -> instant activation
                slot.MeshCol.sharedMesh = st.Mesh;
                slot.MeshCol.convex = true;
                slot.MeshCol.enabled = true;

                slot.Transform.SetPositionAndRotation(st.WorldPos, st.WorldRot);
                slot.InitialScale = Vector3.one;
                slot.Transform.localScale = Vector3.one;

                slot.Age = 0f;
                slot.Lifetime = profile.DebrisLifetime + st.ReleaseDelay;
                slot.ShrinkDuration = profile.DebrisShrinkDuration;
                slot.InheritedVel = _stagedInheritedVel;
                slot.InheritedAngVel = _stagedInheritedAngVel;
                slot.PendingDeltaVel = st.DeltaVel;
                slot.PendingTorqueVel = st.TorqueVel;
                slot.ReleaseDelay = st.ReleaseDelay;
                slot.CanSecondaryBreak = false;
                slot.Active = true;
                slot.Root.SetActive(true);

                slot.Rb.mass = st.Mass;
                slot.Rb.SetDamping(profile.LinearDamping, profile.AngularDamping);
                slot.Rb.ResetCenterOfMass();
                slot.Rb.ResetInertiaTensor();

                if (st.ReleaseDelay <= 0.002f)
                {
                    slot.PendingRelease = false;
                    ReleaseSlotPhysics(ref slot);
                }
                else
                {
                    slot.PendingRelease = true;
                    slot.Rb.isKinematic = true;
                }

                st.Mesh = null;
            }

            _stagedCount = 0;
        }

        private void DiscardStagedMeshes()
        {
            for (int i = 0; i < _stagedCount; i++)
            {
                if (_stagedShards[i].Mesh != null)
                {
                    if (Application.isPlaying) Destroy(_stagedShards[i].Mesh);
                    else DestroyImmediate(_stagedShards[i].Mesh);
                    _stagedShards[i].Mesh = null;
                }
            }
            _stagedCount = 0;
        }

        private ref DebrisSlot AcquireSlot()
        {
            int idx = _writeCursor;
            _writeCursor = (_writeCursor + 1) % _capacity;
            ref DebrisSlot slot = ref _slots[idx];
            DeactivateSlot(ref slot);
            return ref slot;
        }

        private static void DeactivateSlot(ref DebrisSlot slot)
        {
            if (slot.CanSecondaryBreak && slot.BoxCol != null && BreakableContactManager.TryGetInstance(out BreakableContactManager mgr))
                mgr.Unregister(slot.BoxCol);

            slot.CanSecondaryBreak = false;
            slot.Active = false;
            slot.PendingRelease = false;

            if (slot.Root != null) slot.Root.SetActive(false);
            if (slot.MeshCol != null) slot.MeshCol.sharedMesh = null;
            if (slot.MeshFilter != null) slot.MeshFilter.sharedMesh = null;

            if (slot.OwnedMesh != null)
            {
                if (Application.isPlaying) Destroy(slot.OwnedMesh);
                else DestroyImmediate(slot.OwnedMesh);
                slot.OwnedMesh = null;
            }
        }

        private static void ReleaseSlotPhysics(ref DebrisSlot slot)
        {
            slot.Rb.isKinematic = false;
            slot.Rb.SetLinearVelocity(slot.InheritedVel);
            slot.Rb.angularVelocity = slot.InheritedAngVel;

            if (slot.PendingDeltaVel.sqrMagnitude > 1e-8f)
                slot.Rb.AddForce(slot.PendingDeltaVel, ForceMode.VelocityChange);

            if (slot.PendingTorqueVel.sqrMagnitude > 1e-8f)
                slot.Rb.AddTorque(slot.PendingTorqueVel, ForceMode.VelocityChange);
        }

        private static Vector3 ComputeAnisotropicCompression(Vector3 grainAxisLocal, float grainStretch)
        {
            if (grainStretch <= 1.01f || grainAxisLocal.sqrMagnitude < 1e-4f)
                return Vector3.one;

            Vector3 axis = grainAxisLocal.normalized;
            float invStretch = 1f / grainStretch;
            return new Vector3(
                Mathf.Lerp(1f, invStretch, Mathf.Abs(axis.x)),
                Mathf.Lerp(1f, invStretch, Mathf.Abs(axis.y)),
                Mathf.Lerp(1f, invStretch, Mathf.Abs(axis.z)));
        }

        private static void UnstretchSplinterMesh(Mesh mesh, Vector3 invComp, Vector3 compForNormals)
        {
            Vector3[] verts = mesh.vertices;
            Vector3[] norms = mesh.normals;
            bool hasNorms = norms != null && norms.Length == verts.Length;

            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = Vector3.Scale(verts[i], invComp);
                if (hasNorms)
                {
                    Vector3 n = Vector3.Scale(norms[i], compForNormals);
                    float sqr = n.sqrMagnitude;
                    norms[i] = sqr > 1e-12f ? n / Mathf.Sqrt(sqr) : Vector3.up;
                }
            }

            mesh.vertices = verts;
            if (hasNorms) mesh.normals = norms;
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
        }
    }
}