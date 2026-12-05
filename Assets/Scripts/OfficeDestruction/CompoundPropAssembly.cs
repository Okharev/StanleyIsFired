using System;
using System.Collections.Generic;
using TimTest.FractureSystem;
using UnityEngine;

namespace OfficeDestruction
{
    public enum PartBreakability : byte
    {
        BreakAndFracture = 0, // Default: can detach as intact chunk AND Voronoi-fracture
        DetachOnly       = 1, // Can break off as an intact chunk, never Voronoi-fractures
        FractureOnly     = 2, // Never detaches whole; only shatters (e.g. glass pane inside fixed frame)
        Indestructible   = 3  // Never detaches or fractures (still transmits stress unless blocked)
    }

    [Serializable]
    public struct PartNode
    {
        public BoxCollider Collider;
        public MeshFilter MeshFilter;
        public MeshRenderer Renderer;
        public MaterialProfile Profile;

        [Header("Destruction Rules")]
        public PartBreakability Breakability;
        [Tooltip("Prevents BFS structural stress from passing through this part to connected joints.")]
        public bool BlockStressTransmission;
        [Tooltip("Keeps the island containing this part on the root Rigidbody during island splits.")]
        public bool IsAssemblyAnchor;

        [Header("FBX Submesh Filtering")]
        [Tooltip("When enabled, only the selected submeshes of this part's mesh are Voronoi-fracturable; unselected submeshes remain intact.")]
        public bool UseSubmeshFilter;
        [SubmeshMask("MeshFilter", "Renderer")]
        public int FracturableSubmeshMask;

        [HideInInspector]
        public bool PartialFractureConsumed;

        [Header("Anisotropic Wood Strength & Grain")]
        public Vector3 StrongAxisLocal;
        public float AxialStrengthMult;
        public float Durability;
        public float BreakImpulseThreshold;
        public float ShatterImpulseThreshold;
        public float Mass;

        [Header("Voronoi Override")]
        public int MaxShardOverride;
    }

    [Serializable]
    public struct StructuralEdge
    {
        public int NodeA;
        public int NodeB;
        public float JointStrength;
        public float StressTransfer;
        public Vector3 JointLocalPos;
        public bool IsBroken;
    }

    public sealed class BreakablePartProxy : MonoBehaviour, IImpactReceiver
    {
        public CompoundPropAssembly Assembly { get; private set; }
        public int PartIndex { get; private set; }

        public void Bind(CompoundPropAssembly assembly, int partIndex)
        {
            Assembly = assembly;
            PartIndex = partIndex;
        }

        public ImpactResult ReceiveImpact(in ImpactPayload payload)
        {
            if (Assembly == null)
                return new ImpactResult(false, false, ImpactSurfaceType.GenericSolid);

            bool brokenOrShattered = Assembly.ApplyDirectHit(
                PartIndex,
                payload.Point,
                payload.Impulse,
                impactor: null,
                cause: BreakCause.DirectHit,
                instigator: payload.Instigator);

            return new ImpactResult(
                cleavedThrough: brokenOrShattered,
                shattered: brokenOrShattered,
                Assembly.Surface);
        }
    }
    
    public readonly struct PartBrokenContext
    {
        public readonly int PartIndex;
        public readonly BoxCollider Collider;
        public readonly Vector3 WorldPosition;
        public readonly bool Shattered;
        public readonly BreakCause Cause;

        public PartBrokenContext(int partIndex, BoxCollider collider, Vector3 worldPosition, bool shattered, BreakCause cause)
        {
            PartIndex = partIndex;
            Collider = collider;
            WorldPosition = worldPosition;
            Shattered = shattered;
            Cause = cause;
        }
    }

    [RequireComponent(typeof(Rigidbody))]
    public sealed class CompoundPropAssembly : MonoBehaviour, IBreakable
    {
        [Header("Scoring / Economy")]
        [SerializeField] private ImpactSurfaceType _surface = ImpactSurfaceType.Wood;
        [SerializeField, Range(0f, 1f)]
        [Tooltip("0 = award full DestructibleValue on the first broken/fractured part or sheared joint. >0 = require this fraction of initial breakable mass to be destroyed.")]
        private float _scoreBreakThreshold = 0f;

        [Header("Structure")]
        [SerializeField] private PartNode[] _nodes;
        [SerializeField] private StructuralEdge[] _edges;
        [SerializeField] private bool _debugLogImpacts = false;

        private Rigidbody _rb;
        private ulong _activeMask;
        private float _initialBreakableMass;
        private bool _isBroken;
        private Vector3 _preCollisionVel;
        private Vector3 _preCollisionAngVel;

        private readonly Dictionary<EntityId, int> _colliderIdToIndex = new Dictionary<EntityId, int>(32);

        private static readonly ContactPoint[] _contactBuffer = new ContactPoint[16];
        private static readonly int[] _bfsQueue = new int[64];
        private static readonly float[] _bfsEnergy = new float[64];
        private static readonly ulong[] _islandMasks = new ulong[64];
        private static readonly float[] _islandMasses = new float[64];
        private static readonly ulong[] _adjBuffer = new ulong[64];

        public Rigidbody Body => _rb;
        public ImpactSurfaceType Surface => _surface;
        public bool IsBroken => _isBroken;
        public event Action<BreakContext> OnBroken;
        public event Action<PartBrokenContext> OnPartBroken;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            if (_nodes != null && _nodes.Length > 0 && _activeMask == 0UL)
                Initialize(_nodes, _edges ?? Array.Empty<StructuralEdge>(), sleepOnInit: true);
        }

        public void Initialize(PartNode[] nodes, StructuralEdge[] edges, bool sleepOnInit = false)
        {
            if (_rb == null) _rb = GetComponent<Rigidbody>();
            _nodes = nodes;
            _edges = edges ?? Array.Empty<StructuralEdge>();

            if (_nodes.Length > 64)
                throw new InvalidOperationException("CompoundPropAssembly supports up to 64 parts.");

            _activeMask = (_nodes.Length == 64) ? ulong.MaxValue : (1UL << _nodes.Length) - 1UL;
            _colliderIdToIndex.Clear();

            var contactMgr = BreakableContactManager.EnsureExists();
            DebrisRingBuffer.EnsureExists();

            float totalMass = 0f;
            float breakableMass = 0f;

            for (int i = 0; i < _nodes.Length; i++)
            {
                ref PartNode node = ref _nodes[i];
                if (node.Collider == null)
                {
                    _activeMask &= ~(1UL << i);
                    continue;
                }

                _colliderIdToIndex[node.Collider.GetEntityId()] = i;

                if (TryComputePreSolverCap(i, out float cap))
                    contactMgr.Register(node.Collider, cap);
                else
                    contactMgr.Unregister(node.Collider);

                var proxy = node.Collider.GetComponent<BreakablePartProxy>();
                if (proxy == null) proxy = node.Collider.gameObject.AddComponent<BreakablePartProxy>();
                proxy.Bind(this, i);

                totalMass += node.Mass;
                if (node.Breakability != PartBreakability.Indestructible)
                    breakableMass += node.Mass;
            }

            _initialBreakableMass = breakableMass;
            _rb.mass = Mathf.Max(0.25f, totalMass);
            _rb.ResetCenterOfMass();
            _rb.ResetInertiaTensor();
            if (sleepOnInit) _rb.Sleep();
        }

        private void FixedUpdate()
        {
            if (_rb != null && !_rb.isKinematic)
            {
                _preCollisionVel = _rb.GetLinearVelocity();
                _preCollisionAngVel = _rb.angularVelocity;
            }
        }

        private void OnDestroy()
        {
            if (_nodes == null || !BreakableContactManager.TryGetInstance(out var mgr)) return;

            for (int i = 0; i < _nodes.Length; i++)
            {
                if ((_activeMask & (1UL << i)) != 0UL && _nodes[i].Collider != null)
                    mgr.Unregister(_nodes[i].Collider);
            }
        }

        public bool ApplyDirectHit(
            int partIndex,
            Vector3 hitPoint,
            Vector3 incomingImpulse,
            FractureImpactor impactor = null,
            BreakCause cause = BreakCause.DirectHit,
            GameObject instigator = null)
        {
            return ProcessImpact(
                partIndex,
                hitPoint,
                incomingImpulse,
                fromPhysXCollision: false,
                isStaticSurface: false,
                surfaceNormal: Vector3.up,
                staticClosingSpeed: 0f,
                impactor: impactor,
                cause: cause,
                instigator: instigator);
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (_activeMask == 0UL || collision == null) return;

            int contactCount = collision.GetContacts(_contactBuffer);
            if (contactCount == 0) return;

            int hitPartIndex = -1;
            Vector3 avgPoint = Vector3.zero;
            Vector3 avgNormal = Vector3.zero;

            for (int i = 0; i < contactCount; i++)
            {
                avgPoint += _contactBuffer[i].point;
                avgNormal += _contactBuffer[i].normal;
                if (hitPartIndex < 0 &&
                    _contactBuffer[i].thisCollider != null &&
                    _colliderIdToIndex.TryGetValue(_contactBuffer[i].thisCollider.GetEntityId(), out int foundIdx))
                {
                    hitPartIndex = foundIdx;
                }
            }

            if (hitPartIndex < 0 || (_activeMask & (1UL << hitPartIndex)) == 0UL) return;

            avgPoint /= contactCount;
            avgNormal = avgNormal.sqrMagnitude > 1e-6f ? avgNormal.normalized : Vector3.up;

            ref PartNode node = ref _nodes[hitPartIndex];
            if (node.Profile == null) return;

            bool isStaticSurface = collision.rigidbody == null;

            if (isStaticSurface)
            {
                Vector3 pointVel = _preCollisionVel + Vector3.Cross(_preCollisionAngVel, avgPoint - _rb.worldCenterOfMass);
                float closingSpeed = Mathf.Max(0f, -Vector3.Dot(pointVel, avgNormal));

                if (closingSpeed < node.Profile.MinStaticImpactSpeed)
                    return;

                float localMass = Mathf.Min(_rb.mass, node.Mass * 2.2f);
                float solverMag = collision.impulse.magnitude;
                float localImpactMag = localMass * closingSpeed;
                float totalImpactMag = solverMag > 0.1f ? Mathf.Min(solverMag, localImpactMag) : localImpactMag;

                ProcessImpact(
                    hitPartIndex, avgPoint, avgNormal * totalImpactMag,
                    fromPhysXCollision: true, isStaticSurface: true, surfaceNormal: avgNormal,
                    staticClosingSpeed: closingSpeed, impactor: null, BreakCause.PhysicsCollision,
                    instigator: collision.gameObject);
                return;
            }

            FractureImpactor impactor = collision.collider != null
                ? collision.collider.GetComponentInParent<FractureImpactor>()
                : null;

            Vector3 relVel;
            float strikerMass;

            if (impactor != null)
            {
                relVel = impactor.GetImpactVelocityAt(avgPoint) - _preCollisionVel;
                strikerMass = impactor.EffectiveMass;
            }
            else
            {
                relVel = collision.relativeVelocity;
                strikerMass = Mathf.Max(0.05f, collision.rigidbody.mass);
            }

            float dynClosingSpeed = Mathf.Abs(Vector3.Dot(relVel, avgNormal));
            if (dynClosingSpeed < node.Profile.MinCollisionBreakSpeed && collision.relativeVelocity.magnitude < node.Profile.MinCollisionBreakSpeed)
                return;

            float effectiveMass = !_rb.isKinematic
                ? (strikerMass * _rb.mass) / (strikerMass + _rb.mass)
                : strikerMass;

            float mult = impactor != null ? impactor.impactMultiplier : 1f;
            float estimatedImpulse = effectiveMass * Mathf.Max(dynClosingSpeed, relVel.magnitude * 0.5f) * mult;
            float dynImpactMag = Mathf.Max(collision.impulse.magnitude, estimatedImpulse);

            Vector3 impactDir = relVel.sqrMagnitude > 1e-4f ? relVel.normalized : avgNormal;
            if (Vector3.Dot(impactDir, avgNormal) < 0f) impactDir = avgNormal;

            GameObject collisionInstigator = impactor != null
                ? impactor.gameObject
                : (collision.rigidbody != null ? collision.rigidbody.gameObject : collision.gameObject);

            ProcessImpact(
                hitPartIndex, avgPoint, impactDir * dynImpactMag,
                fromPhysXCollision: true, isStaticSurface: false, surfaceNormal: avgNormal,
                staticClosingSpeed: 0f, impactor: impactor, BreakCause.PhysicsCollision,
                instigator: collisionInstigator);
        }

        private bool ProcessImpact(
            int partIndex,
            Vector3 hitPoint,
            Vector3 incomingImpulse,
            bool fromPhysXCollision,
            bool isStaticSurface,
            Vector3 surfaceNormal,
            float staticClosingSpeed,
            FractureImpactor impactor,
            BreakCause cause,
            GameObject instigator)
        {
            if ((uint)partIndex >= (uint)_nodes.Length) return false;
            if ((_activeMask & (1UL << partIndex)) == 0UL) return false;

            float impulseMag = incomingImpulse.magnitude;
            if (impulseMag < 0.25f) return false;

            Vector3 hitDir = incomingImpulse / impulseMag;
            ref PartNode node = ref _nodes[partIndex];
            if (node.Profile == null) return false;

            float axialMult = ComputeAxialMult(in node, hitDir);
            float shatterAxialMult = Mathf.Lerp(1f, axialMult, 0.35f);

            float effBreak = node.BreakImpulseThreshold * axialMult;
            float effShatter = node.ShatterImpulseThreshold * shatterAxialMult;

            bool canDetach = CanNodeDetach(in node);
            bool canVoronoi = CanNodeVoronoiFracture(in node);

            if (canDetach || canVoronoi)
                node.Durability -= impulseMag;

            bool shouldShatter = canVoronoi &&
                                 (impulseMag >= effShatter || (node.Durability <= 0f && impulseMag >= effShatter * 0.55f));
            bool shouldBreakPart = shouldShatter || (canDetach && (node.Durability <= 0f || impulseMag >= effBreak));

            if (_debugLogImpacts)
            {
                Debug.Log(
                    $"[CompoundProp] '{node.Collider.name}' mode={node.Breakability} hit={impulseMag:F1} N*s | " +
                    $"effBreak={effBreak:F1}, effShatter={effShatter:F1}, dur={node.Durability:F1} | " +
                    $"break={shouldBreakPart}, shatter={shouldShatter}, submeshFilter={node.UseSubmeshFilter}",
                    node.Collider);
            }

            Vector3 socketWorld = ComputeAverageSocketWorld(partIndex, hitPoint);
            bool anyStructuralChange = false;

            if (shouldBreakPart)
            {
                anyStructuralChange = true;

                float refThreshold = Mathf.Min(effBreak, effShatter);
                float clampedTransfer = Mathf.Min(impulseMag, refThreshold) * node.Profile.ImpulseTransferRatio;
                Vector3 parentImpulse = hitDir * clampedTransfer;

                Vector3 partImpulse = isStaticSurface
                    ? surfaceNormal * (node.Mass * staticClosingSpeed * node.Profile.StaticScatterScale)
                    : (incomingImpulse - parentImpulse) * (1f - node.Profile.FractureDamping);

                float overflow = Mathf.Min(Mathf.Max(0f, impulseMag - refThreshold * 0.35f), refThreshold * 1.5f);
                if (!node.BlockStressTransmission && overflow > 1.5f)
                    PropagateStress(partIndex, hitPoint, hitDir, overflow);

                float intensity = Mathf.InverseLerp(refThreshold * 0.7f, Mathf.Max(refThreshold + 2f, effShatter * 1.6f), impulseMag);

                bool handledAsPartialSubmesh = shouldShatter && TryShatterPartialSubmesh(
                    partIndex, hitPoint, partImpulse, intensity, fromPhysXCollision, isStaticSurface, surfaceNormal, cause);

                if (!handledAsPartialSubmesh)
                {
                    SeverEdgesForPart(partIndex);
                    EjectPart(partIndex, hitPoint, partImpulse, shouldShatter, intensity, fromPhysXCollision, isStaticSurface, surfaceNormal, cause);

                    Vector3 islandScatter = isStaticSurface
                        ? surfaceNormal * (staticClosingSpeed * 0.35f)
                        : hitDir * (impulseMag * 0.15f);
                    ResolveConnectedIslands(hitPoint, islandScatter, fromPhysXCollision);
                }

                if (!fromPhysXCollision && _activeMask != 0UL)
                    _rb.AddForceAtPosition(parentImpulse, socketWorld, ForceMode.Impulse);

                if (impactor != null)
                {
                    float absorbed = Mathf.Min(impulseMag, refThreshold * Mathf.Lerp(0.45f, 0.9f, node.Profile.FractureDamping));
                    impactor.ApplyFollowThrough(hitDir, absorbed);
                }
            }
            else
            {
                bool severedJoint = TryShearConnectedEdges(partIndex, impulseMag, shatterAxialMult);
                bool stressBrokeSomething = false;

                if (!node.BlockStressTransmission && !isStaticSurface && impulseMag > 3.0f)
                    stressBrokeSomething = PropagateStress(partIndex, hitPoint, hitDir, Mathf.Min(impulseMag * 0.50f, effBreak));

                if (severedJoint || stressBrokeSomething)
                {
                    anyStructuralChange = true;
                    ResolveConnectedIslands(hitPoint, hitDir * (impulseMag * 0.15f), fromPhysXCollision);
                }

                if (!fromPhysXCollision && _activeMask != 0UL)
                    _rb.AddForceAtPosition(incomingImpulse, hitPoint, ForceMode.Impulse);
            }

            if (anyStructuralChange)
            {
                TryReportAssemblyBroken(hitPoint, instigator);

                if (_activeMask == 0UL)
                {
                    _rb.isKinematic = true;
                    _rb.detectCollisions = false;
                    enabled = false;
                }
                else
                {
                    RecalculateMassAndInertia();
                }
            }
            
            return anyStructuralChange;
        }

        private void TryReportAssemblyBroken(Vector3 worldPoint, GameObject instigator)
        {
            if (_isBroken) return;

            if (_scoreBreakThreshold > 0f && _initialBreakableMass > 1e-4f && _activeMask != 0UL)
            {
                float remainingBreakableMass = 0f;
                ulong tmp = _activeMask;
                while (tmp != 0UL)
                {
                    int idx = TrailingZeroCount(tmp);
                    tmp &= tmp - 1UL;
                    if (_nodes[idx].Breakability != PartBreakability.Indestructible)
                        remainingBreakableMass += _nodes[idx].Mass;
                }

                float brokenRatio = 1f - (remainingBreakableMass / _initialBreakableMass);
                if (brokenRatio < _scoreBreakThreshold)
                    return;
            }

            _isBroken = true;
            OnBroken?.Invoke(new BreakContext(worldPoint, BreakReason.Fractured, _surface, instigator));
        }

        private bool PropagateStress(int originIndex, Vector3 hitPoint, Vector3 hitDir, float initialEnergy)
        {
            bool anyChange = false;
            int head = 0, tail = 0;
            ulong visited = 1UL << originIndex;

            for (int e = 0; e < _edges.Length; e++)
            {
                ref StructuralEdge edge = ref _edges[e];
                if (edge.IsBroken) continue;

                int neighbor = edge.NodeA == originIndex ? edge.NodeB : (edge.NodeB == originIndex ? edge.NodeA : -1);
                if (neighbor < 0) continue;

                ulong bit = 1UL << neighbor;
                if ((_activeMask & bit) == 0UL || (visited & bit) != 0UL) continue;

                float transmitted = initialEnergy * edge.StressTransfer;
                if (transmitted >= edge.JointStrength)
                {
                    edge.IsBroken = true;
                    anyChange = true;
                }

                if (transmitted > 1.5f)
                {
                    visited |= bit;
                    _bfsQueue[tail] = neighbor;
                    _bfsEnergy[tail] = transmitted;
                    tail++;
                }
            }

            while (head < tail)
            {
                int idx = _bfsQueue[head];
                float energy = _bfsEnergy[head];
                head++;

                if ((_activeMask & (1UL << idx)) == 0UL) continue;
                ref PartNode node = ref _nodes[idx];
                if (node.Profile == null) continue;

                float axialMult = ComputeAxialMult(in node, hitDir);
                float effBreak = node.BreakImpulseThreshold * axialMult;
                float effShatter = node.ShatterImpulseThreshold * Mathf.Lerp(1f, axialMult, 0.35f);

                bool canDetach = CanNodeDetach(in node);
                bool canVoronoi = CanNodeVoronoiFracture(in node);

                if (canDetach || canVoronoi)
                    node.Durability -= energy;

                bool shatter = canVoronoi &&
                               (energy >= effShatter || (node.Durability <= 0f && energy >= effShatter * 0.55f));
                bool breaks = shatter || (canDetach && (node.Durability <= 0f || energy >= effBreak));

                if (!node.BlockStressTransmission)
                {
                    float nextEnergyBase = breaks
                        ? Mathf.Max(0f, energy - Mathf.Min(effBreak, effShatter) * 0.45f)
                        : energy * 0.65f;

                    if (nextEnergyBase > 1.5f)
                    {
                        for (int e = 0; e < _edges.Length; e++)
                        {
                            ref StructuralEdge edge = ref _edges[e];
                            if (edge.IsBroken) continue;

                            int next = edge.NodeA == idx ? edge.NodeB : (edge.NodeB == idx ? edge.NodeA : -1);
                            if (next < 0) continue;

                            ulong bit = 1UL << next;
                            if ((_activeMask & bit) == 0UL || (visited & bit) != 0UL) continue;

                            float hopEnergy = nextEnergyBase * edge.StressTransfer;
                            if (hopEnergy >= edge.JointStrength)
                            {
                                edge.IsBroken = true;
                                anyChange = true;
                            }
                            if (hopEnergy > 1.5f)
                            {
                                visited |= bit;
                                _bfsQueue[tail] = next;
                                _bfsEnergy[tail] = hopEnergy;
                                tail++;
                            }
                        }
                    }
                }

                if (breaks)
                {
                    anyChange = true;
                    float intensity = Mathf.InverseLerp(effBreak * 0.7f, Mathf.Max(effBreak + 2f, effShatter * 1.5f), energy);
                    Vector3 residual = hitDir * (energy * (1f - node.Profile.FractureDamping));

                    bool handledPartial = shatter && TryShatterPartialSubmesh(
                        idx, hitPoint, residual, intensity, false, false, Vector3.up, BreakCause.StressPropagation);

                    if (!handledPartial)
                    {
                        SeverEdgesForPart(idx);
                        EjectPart(idx, hitPoint, residual, shatter, intensity, false, false, Vector3.up, BreakCause.StressPropagation);
                    }
                }
            }

            return anyChange;
        }

        private bool TryShatterPartialSubmesh(
            int partIndex,
            Vector3 hitPoint,
            Vector3 partImpulse,
            float shatterIntensity,
            bool fromPhysXCollision,
            bool isStaticSurface,
            Vector3 surfaceNormal,
            BreakCause cause)
        {
            ref PartNode node = ref _nodes[partIndex];
            if (!node.UseSubmeshFilter || node.PartialFractureConsumed)
                return false;
            if (node.MeshFilter == null || node.MeshFilter.sharedMesh == null || node.Renderer == null)
                return false;

            PartitionedMeshResult partition = SubmeshFracturePartitioner.GetOrBuild(
                node.MeshFilter.sharedMesh,
                node.Renderer.sharedMaterials,
                node.FracturableSubmeshMask);

            if (!partition.IsPartialSplit)
                return false;

            Vector3 center = node.Collider.bounds.center;
            ComputeInheritedVelocities(center, fromPhysXCollision, isStaticSurface, surfaceNormal, node.Profile,
                out Vector3 inheritedVel, out Vector3 inheritedAngVel);

            float fracturableMass = Mathf.Max(0.05f, node.Mass * Mathf.Clamp(partition.FracturableAreaRatio, 0.05f, 0.95f));
            bool queued = DebrisRingBuffer.EnsureExists().EnqueueVoronoiFracture(
                node.Collider.transform,
                partition.FracturableMesh,
                partition.FracturableMaterials,
                node.Collider.center,
                node.Collider.size,
                fracturableMass,
                node.StrongAxisLocal,
                inheritedVel,
                inheritedAngVel,
                hitPoint,
                partImpulse,
                Mathf.Clamp01(shatterIntensity),
                node.MaxShardOverride,
                generation: 1,
                node.Profile);

            // Swap this live part to the intact remainder without removing it from the assembly
            node.MeshFilter.sharedMesh = partition.IntactMesh;
            node.Renderer.sharedMaterials = partition.IntactMaterials;
            node.PartialFractureConsumed = true;
            node.Mass = Mathf.Max(0.05f, node.Mass - fracturableMass);
            node.Durability = node.BreakImpulseThreshold;

            if (BreakableContactManager.TryGetInstance(out var contactMgr))
            {
                if (TryComputePreSolverCap(partIndex, out float newCap))
                    contactMgr.Register(node.Collider, newCap);
                else
                    contactMgr.Unregister(node.Collider);
            }

            DestructionEvents.RaisePartBroken(new PartBrokenSignal(center, partImpulse, queued, cause));
            OnPartBroken?.Invoke(new PartBrokenContext(partIndex, node.Collider, hitPoint, queued, cause));
            return true;
        }

        private void EjectPart(
            int partIndex,
            Vector3 hitPoint,
            Vector3 partImpulse,
            bool shatterVoronoi,
            float shatterIntensity,
            bool fromPhysXCollision,
            bool isStaticSurface,
            Vector3 surfaceNormal,
            BreakCause cause)
        {
            _activeMask &= ~(1UL << partIndex);
            ref PartNode node = ref _nodes[partIndex];

            Vector3 center = node.Collider.bounds.center;
            ComputeInheritedVelocities(center, fromPhysXCollision, isStaticSurface, surfaceNormal, node.Profile,
                out Vector3 inheritedVel, out Vector3 inheritedAngVel);

            if (BreakableContactManager.TryGetInstance(out var contactMgr))
                contactMgr.Unregister(node.Collider);

            node.Collider.enabled = false;
            node.Collider.gameObject.SetActive(false);

            var pool = DebrisRingBuffer.EnsureExists();
            bool didShatter = false;

            if (shatterVoronoi && CanNodeVoronoiFracture(in node) && node.MeshFilter != null && node.MeshFilter.sharedMesh != null)
            {
                Mesh meshToSlice = node.MeshFilter.sharedMesh;
                Material[] matsToSlice = node.Renderer.sharedMaterials;

                if (node.UseSubmeshFilter)
                {
                    PartitionedMeshResult partition = SubmeshFracturePartitioner.GetOrBuild(
                        meshToSlice, matsToSlice, node.FracturableSubmeshMask);
                    meshToSlice = partition.FracturableMesh;
                    matsToSlice = partition.FracturableMaterials;
                }

                if (meshToSlice != null)
                {
                    didShatter = pool.EnqueueVoronoiFracture(
                        node.Collider.transform,
                        meshToSlice,
                        matsToSlice,
                        node.Collider.center,
                        node.Collider.size,
                        node.Mass,
                        node.StrongAxisLocal,
                        inheritedVel,
                        inheritedAngVel,
                        hitPoint,
                        partImpulse,
                        Mathf.Clamp01(shatterIntensity),
                        node.MaxShardOverride,
                        generation: 1,
                        node.Profile);
                }
            }

            if (!didShatter)
            {
                bool disableSecondaryBreak = node.Breakability == PartBreakability.DetachOnly ||
                                             node.Breakability == PartBreakability.Indestructible ||
                                             node.PartialFractureConsumed ||
                                             node.UseSubmeshFilter;

                byte spawnGeneration = disableSecondaryBreak ? byte.MaxValue : (byte)0;
                Transform tr = node.Collider.transform;

                pool.SpawnIntactChunk(
                    tr.position,
                    tr.rotation,
                    tr.lossyScale,
                    node.MeshFilter.sharedMesh,
                    node.Renderer.sharedMaterials,
                    node.Collider.center,
                    node.Collider.size,
                    node.Mass,
                    node.StrongAxisLocal,
                    Mathf.Max(node.Durability, node.ShatterImpulseThreshold * 0.65f),
                    node.ShatterImpulseThreshold * 0.85f,
                    node.MaxShardOverride,
                    generation: spawnGeneration,
                    inheritedVel,
                    inheritedAngVel,
                    hitPoint,
                    partImpulse,
                    node.Profile);
            }

            OnPartBroken?.Invoke(new PartBrokenContext(partIndex, node.Collider, hitPoint, didShatter, cause));
            DestructionEvents.RaisePartBroken(new PartBrokenSignal(center, partImpulse, didShatter, cause));
        }

        private void ComputeInheritedVelocities(
            Vector3 worldPoint,
            bool fromPhysXCollision,
            bool isStaticSurface,
            Vector3 surfaceNormal,
            MaterialProfile profile,
            out Vector3 inheritedVel,
            out Vector3 inheritedAngVel)
        {
            inheritedVel = fromPhysXCollision
                ? _preCollisionVel + Vector3.Cross(_preCollisionAngVel, worldPoint - _rb.worldCenterOfMass)
                : _rb.GetPointVelocity(worldPoint);
            inheritedAngVel = fromPhysXCollision ? _preCollisionAngVel : _rb.angularVelocity;

            if (isStaticSurface)
            {
                float vn = Vector3.Dot(inheritedVel, surfaceNormal);
                if (vn < 0f)
                {
                    Vector3 normalComp = surfaceNormal * vn;
                    Vector3 tangentComp = inheritedVel - normalComp;
                    inheritedVel = tangentComp * 0.72f - normalComp * profile.StaticBounceRatio;
                }
                inheritedAngVel *= 0.65f;
            }
        }

        private void ResolveConnectedIslands(Vector3 origin, Vector3 residualImpulse, bool fromPhysXCollision)
        {
            if (_activeMask == 0UL) return;
            
            int count = _nodes.Length;
            for (int i = 0; i < count; i++) _adjBuffer[i] = 0UL;

            for (int e = 0; e < _edges.Length; e++)
            {
                if (_edges[e].IsBroken) continue;
                int a = _edges[e].NodeA;
                int b = _edges[e].NodeB;
                if ((_activeMask & (1UL << a)) == 0UL || (_activeMask & (1UL << b)) == 0UL) continue;
                _adjBuffer[a] |= 1UL << b;
                _adjBuffer[b] |= 1UL << a;
            }

            ulong unvisited = _activeMask;
            int islandCount = 0;
            int retainedIsland = 0;
            bool retainedHasAnchor = false;
            float retainedMass = -1f;

            while (unvisited != 0UL)
            {
                int seed = TrailingZeroCount(unvisited);
                ulong frontier = 1UL << seed;
                ulong island = 0UL;

                while (frontier != 0UL)
                {
                    island |= frontier;
                    ulong next = 0UL;
                    ulong tmp = frontier;
                    while (tmp != 0UL)
                    {
                        int u = TrailingZeroCount(tmp);
                        tmp &= tmp - 1UL;
                        next |= _adjBuffer[u] & _activeMask & ~island;
                    }
                    frontier = next;
                }

                unvisited &= ~island;

                float mass = 0f;
                bool hasAnchor = false;
                ulong mTmp = island;
                while (mTmp != 0UL)
                {
                    int idx = TrailingZeroCount(mTmp);
                    mTmp &= mTmp - 1UL;
                    mass += _nodes[idx].Mass;
                    if (_nodes[idx].IsAssemblyAnchor) hasAnchor = true;
                }

                _islandMasks[islandCount] = island;
                _islandMasses[islandCount] = mass;

                bool beatsCurrent = (hasAnchor && !retainedHasAnchor) ||
                                    (hasAnchor == retainedHasAnchor && mass > retainedMass);
                if (beatsCurrent)
                {
                    retainedHasAnchor = hasAnchor;
                    retainedMass = mass;
                    retainedIsland = islandCount;
                }
                islandCount++;
            }

            if (islandCount <= 1) return;

            for (int k = 0; k < islandCount; k++)
            {
                if (k == retainedIsland) continue;

                ulong mask = _islandMasks[k];
                int partCount = PopCount(mask);

                if (partCount == 1)
                {
                    int soloIdx = TrailingZeroCount(mask);
                    SeverEdgesForPart(soloIdx);
                    EjectPart(soloIdx, origin, residualImpulse, false, 0f, fromPhysXCollision, false, Vector3.up, BreakCause.StructuralCollapse);
                }
                else
                {
                    SpawnSplitIsland(mask, partCount, residualImpulse, fromPhysXCollision);
                }
            }
        }

        private void SpawnSplitIsland(ulong islandMask, int partCount, Vector3 residualImpulse, bool fromPhysXCollision)
        {
            Vector3 weightedCenter = Vector3.zero;
            float totalMass = 0f;
            ulong tmp = islandMask;
            while (tmp != 0UL)
            {
                int idx = TrailingZeroCount(tmp);
                tmp &= tmp - 1UL;
                weightedCenter += _nodes[idx].Collider.bounds.center * _nodes[idx].Mass;
                totalMass += _nodes[idx].Mass;
            }
            weightedCenter /= Mathf.Max(0.01f, totalMass);

            Vector3 inheritedVel = fromPhysXCollision
                ? _preCollisionVel + Vector3.Cross(_preCollisionAngVel, weightedCenter - _rb.worldCenterOfMass)
                : _rb.GetPointVelocity(weightedCenter);
            Vector3 inheritedAngVel = fromPhysXCollision ? _preCollisionAngVel : _rb.angularVelocity;

            var splitObj = new GameObject($"{name}_Split");
            splitObj.layer = gameObject.layer;
            splitObj.transform.SetPositionAndRotation(weightedCenter, transform.rotation);

            var splitRb = splitObj.AddComponent<Rigidbody>();
            splitRb.collisionDetectionMode = _rb.collisionDetectionMode;

            var splitAssembly = splitObj.AddComponent<CompoundPropAssembly>();
            splitAssembly._surface = _surface;
            splitAssembly._debugLogImpacts = _debugLogImpacts;
            splitAssembly._isBroken = true; // Never re-score split sub-assemblies

            Span<int> oldToNew = stackalloc int[64];
            oldToNew.Fill(-1);

            var newNodes = new PartNode[partCount];
            int write = 0;
            tmp = islandMask;
            while (tmp != 0UL)
            {
                int oldIdx = TrailingZeroCount(tmp);
                tmp &= tmp - 1UL;

                oldToNew[oldIdx] = write;
                _activeMask &= ~(1UL << oldIdx);

                PartNode transferred = _nodes[oldIdx];
                transferred.Collider.transform.SetParent(splitObj.transform, worldPositionStays: true);
                newNodes[write++] = transferred;
            }

            int edgeCount = 0;
            for (int e = 0; e < _edges.Length; e++)
            {
                if (!_edges[e].IsBroken && oldToNew[_edges[e].NodeA] >= 0 && oldToNew[_edges[e].NodeB] >= 0)
                    edgeCount++;
            }

            var newEdges = new StructuralEdge[edgeCount];
            int eWrite = 0;
            for (int e = 0; e < _edges.Length; e++)
            {
                if (_edges[e].IsBroken) continue;
                int newA = oldToNew[_edges[e].NodeA];
                int newB = oldToNew[_edges[e].NodeB];

                if (newA >= 0 && newB >= 0)
                {
                    Vector3 worldSocket = transform.TransformPoint(_edges[e].JointLocalPos);
                    newEdges[eWrite++] = new StructuralEdge
                    {
                        NodeA = newA,
                        NodeB = newB,
                        JointStrength = _edges[e].JointStrength,
                        StressTransfer = _edges[e].StressTransfer,
                        JointLocalPos = splitObj.transform.InverseTransformPoint(worldSocket),
                        IsBroken = false
                    };
                    _edges[e].IsBroken = true;
                }
                else if (newA >= 0 || newB >= 0)
                {
                    _edges[e].IsBroken = true;
                }
            }

            splitAssembly.Initialize(newNodes, newEdges, sleepOnInit: false);
            splitRb.SetLinearVelocity(inheritedVel);
            splitRb.angularVelocity = inheritedAngVel;
            if (residualImpulse.sqrMagnitude > 1e-4f)
                splitRb.AddForce(residualImpulse, ForceMode.Impulse);
        }

        private bool TryShearConnectedEdges(int partIndex, float impulseMag, float resistanceMult)
        {
            bool anySevered = false;
            for (int e = 0; e < _edges.Length; e++)
            {
                ref StructuralEdge edge = ref _edges[e];
                if (edge.IsBroken) continue;
                if (edge.NodeA != partIndex && edge.NodeB != partIndex) continue;

                if (impulseMag >= edge.JointStrength * resistanceMult)
                {
                    edge.IsBroken = true;
                    anySevered = true;
                }
            }
            return anySevered;
        }

        private void SeverEdgesForPart(int partIndex)
        {
            for (int e = 0; e < _edges.Length; e++)
            {
                if (_edges[e].NodeA == partIndex || _edges[e].NodeB == partIndex)
                    _edges[e].IsBroken = true;
            }
        }

        private static bool CanNodeDetach(in PartNode node)
        {
            return node.Breakability == PartBreakability.BreakAndFracture ||
                   node.Breakability == PartBreakability.DetachOnly;
        }

        private static bool CanNodeVoronoiFracture(in PartNode node)
        {
            if (node.Profile == null || !node.Profile.AllowVoronoiShatter)
                return false;
            if (node.PartialFractureConsumed)
                return false;
            if (node.Breakability != PartBreakability.BreakAndFracture &&
                node.Breakability != PartBreakability.FractureOnly)
                return false;
            if (node.UseSubmeshFilter && node.FracturableSubmeshMask == 0)
                return false;
            return true;
        }

        private static float ComputeAxialMult(in PartNode node, Vector3 hitDir)
        {
            if (node.AxialStrengthMult <= 1f || node.StrongAxisLocal.sqrMagnitude < 1e-4f)
                return 1f;

            Vector3 strongWorld = node.Collider.transform.TransformDirection(node.StrongAxisLocal).normalized;
            return Mathf.Lerp(1f, node.AxialStrengthMult, Mathf.Abs(Vector3.Dot(hitDir, strongWorld)));
        }

        private Vector3 ComputeAverageSocketWorld(int partIndex, Vector3 fallback)
        {
            Vector3 sum = Vector3.zero;
            int count = 0;
            for (int e = 0; e < _edges.Length; e++)
            {
                if (_edges[e].IsBroken) continue;
                if (_edges[e].NodeA == partIndex || _edges[e].NodeB == partIndex)
                {
                    sum += transform.TransformPoint(_edges[e].JointLocalPos);
                    count++;
                }
            }
            return count > 0 ? sum / count : fallback;
        }

        private bool TryComputePreSolverCap(int partIndex, out float cap)
        {
            ref readonly PartNode node = ref _nodes[partIndex];
            cap = float.PositiveInfinity;

            if (CanNodeDetach(in node))
                cap = Mathf.Min(cap, node.BreakImpulseThreshold);
            if (CanNodeVoronoiFracture(in node))
                cap = Mathf.Min(cap, node.ShatterImpulseThreshold);

            for (int e = 0; e < _edges.Length; e++)
            {
                if (_edges[e].IsBroken) continue;
                if (_edges[e].NodeA == partIndex || _edges[e].NodeB == partIndex)
                    cap = Mathf.Min(cap, _edges[e].JointStrength);
            }

            if (float.IsPositiveInfinity(cap))
                return false;

            cap = Mathf.Max(0.5f, cap);
            return true;
        }

        private void RecalculateMassAndInertia()
        {
            if (_activeMask == 0UL)
            {
                gameObject.SetActive(false);
                return;
            }

            float remainingMass = 0f;
            ulong tmp = _activeMask;
            while (tmp != 0UL)
            {
                int idx = TrailingZeroCount(tmp);
                tmp &= tmp - 1UL;
                remainingMass += _nodes[idx].Mass;
            }

            _rb.mass = Mathf.Max(0.25f, remainingMass);
            _rb.ResetCenterOfMass();
            _rb.ResetInertiaTensor();
        }

        private static int TrailingZeroCount(ulong value)
        {
            int count = 0;
            while ((value & 1UL) == 0UL) { value >>= 1; count++; }
            return count;
        }

        private static int PopCount(ulong value)
        {
            int count = 0;
            while (value != 0UL) { value &= value - 1UL; count++; }
            return count;
        }
    }
}