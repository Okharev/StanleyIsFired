using System;
using System.Collections.Generic;
using TimTest.FractureSystem;
using UnityEngine;

namespace OfficeDestruction
{
    [Serializable]
    public struct PartNode
    {
        public BoxCollider Collider;
        public MeshFilter MeshFilter;
        public MeshRenderer Renderer;
        public MaterialProfile Profile;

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

// In CompoundPropAssembly.cs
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

            Assembly.ApplyDirectHit(PartIndex, payload.Point, payload.Impulse);
            bool broken = !gameObject.activeInHierarchy;
            return new ImpactResult(cleavedThrough: broken, shattered: broken, ImpactSurfaceType.Wood);
        }
    }

[RequireComponent(typeof(Rigidbody))]
    public sealed class CompoundPropAssembly : MonoBehaviour
    {
        [SerializeField] private PartNode[] _nodes;
        [SerializeField] private StructuralEdge[] _edges;
        [SerializeField] private bool _debugLogImpacts = false;

        private Rigidbody _rb;
        private ulong _activeMask;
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
            for (int i = 0; i < _nodes.Length; i++)
            {
                ref PartNode node = ref _nodes[i];
                if (node.Collider == null)
                {
                    _activeMask &= ~(1UL << i);
                    continue;
                }

                _colliderIdToIndex[node.Collider.GetEntityId()] = i;
                contactMgr.Register(node.Collider, ComputePreSolverCap(i));

                var proxy = node.Collider.GetComponent<BreakablePartProxy>();
                if (proxy == null) proxy = node.Collider.gameObject.AddComponent<BreakablePartProxy>();
                proxy.Bind(this, i);

                totalMass += node.Mass;
            }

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

        public void ApplyDirectHit(
            int partIndex,
            Vector3 hitPoint,
            Vector3 incomingImpulse,
            FractureImpactor impactor = null,
            BreakCause cause = BreakCause.DirectHit)
        {
            ProcessImpact(partIndex, hitPoint, incomingImpulse, false, false, Vector3.up, 0f, impactor, cause);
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
                    staticClosingSpeed: closingSpeed, impactor: null, BreakCause.PhysicsCollision);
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

            ProcessImpact(
                hitPartIndex, avgPoint, impactDir * dynImpactMag,
                fromPhysXCollision: true, isStaticSurface: false, surfaceNormal: avgNormal,
                staticClosingSpeed: 0f, impactor: impactor, BreakCause.PhysicsCollision);
        }

        private void ProcessImpact(
            int partIndex,
            Vector3 hitPoint,
            Vector3 incomingImpulse,
            bool fromPhysXCollision,
            bool isStaticSurface,
            Vector3 surfaceNormal,
            float staticClosingSpeed,
            FractureImpactor impactor,
            BreakCause cause)
        {
            if ((uint)partIndex >= (uint)_nodes.Length) return;
            if ((_activeMask & (1UL << partIndex)) == 0UL) return;

            float impulseMag = incomingImpulse.magnitude;
            if (impulseMag < 0.25f) return;

            Vector3 hitDir = incomingImpulse / impulseMag;
            ref PartNode node = ref _nodes[partIndex];
            if (node.Profile == null) return;

            // Bending/snap resists strongly along the grain; crushing/shattering only scales moderately (35%)
            float axialMult = ComputeAxialMult(in node, hitDir);
            float shatterAxialMult = Mathf.Lerp(1f, axialMult, 0.35f);

            float effBreak = node.BreakImpulseThreshold * axialMult;
            float effShatter = node.ShatterImpulseThreshold * shatterAxialMult;

            node.Durability -= impulseMag;

            bool shouldShatter = node.Profile.AllowVoronoiShatter &&
                                 (impulseMag >= effShatter || (node.Durability <= 0f && impulseMag >= effShatter * 0.55f));
            bool shouldBreakPart = shouldShatter || node.Durability <= 0f || impulseMag >= effBreak;

            if (_debugLogImpacts)
            {
                Debug.Log(
                    $"[CompoundProp] '{node.Collider.name}' hit={impulseMag:F1} N*s | " +
                    $"effBreak={effBreak:F1}, effShatter={effShatter:F1}, dur={node.Durability:F1} | " +
                    $"break={shouldBreakPart}, shatter={shouldShatter} | " +
                    $"readable={node.MeshFilter != null && node.MeshFilter.sharedMesh != null && node.MeshFilter.sharedMesh.isReadable}",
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
                if (overflow > 1.5f)
                    PropagateStress(partIndex, hitPoint, hitDir, overflow);

                SeverEdgesForPart(partIndex);
                float intensity = Mathf.InverseLerp(refThreshold * 0.7f, Mathf.Max(refThreshold + 2f, effShatter * 1.6f), impulseMag);
                EjectPart(partIndex, hitPoint, partImpulse, shouldShatter, intensity, fromPhysXCollision, isStaticSurface, surfaceNormal, cause);

                Vector3 islandScatter = isStaticSurface
                    ? surfaceNormal * (staticClosingSpeed * 0.35f)
                    : hitDir * (impulseMag * 0.15f);
                ResolveConnectedIslands(hitPoint, islandScatter, fromPhysXCollision);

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
                // Apply matching directional resistance to joints so angled hits don't bypass shattering
                bool severedJoint = TryShearConnectedEdges(partIndex, impulseMag, shatterAxialMult);
                if (!isStaticSurface && impulseMag > 3.0f)
                    PropagateStress(partIndex, hitPoint, hitDir, Mathf.Min(impulseMag * 0.50f, effBreak));

                if (severedJoint)
                {
                    anyStructuralChange = true;
                    ResolveConnectedIslands(hitPoint, hitDir * (impulseMag * 0.15f), fromPhysXCollision);
                }

                if (!fromPhysXCollision && _activeMask != 0UL)
                    _rb.AddForceAtPosition(incomingImpulse, hitPoint, ForceMode.Impulse);
            }

            if (anyStructuralChange && _activeMask != 0UL)
                RecalculateMassAndInertia();
        }

        private void PropagateStress(int originIndex, Vector3 hitPoint, Vector3 hitDir, float initialEnergy)
        {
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
                if (transmitted >= edge.JointStrength) edge.IsBroken = true;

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

                node.Durability -= energy;
                if (node.Durability <= 0f || energy >= effBreak || energy >= effShatter)
                {
                    bool shatter = node.Profile.AllowVoronoiShatter &&
                                   (energy >= effShatter || (node.Durability <= 0f && energy >= effShatter * 0.55f));
                    float intensity = Mathf.InverseLerp(effBreak * 0.7f, Mathf.Max(effBreak + 2f, effShatter * 1.5f), energy);
                    Vector3 residual = hitDir * (energy * (1f - node.Profile.FractureDamping));

                    float nextEnergyBase = Mathf.Max(0f, energy - Mathf.Min(effBreak, effShatter) * 0.45f);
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
                            if (hopEnergy > 1.5f)
                            {
                                visited |= bit;
                                _bfsQueue[tail] = next;
                                _bfsEnergy[tail] = hopEnergy;
                                tail++;
                            }
                        }
                    }

                    SeverEdgesForPart(idx);
                    EjectPart(idx, hitPoint, residual, shatter, intensity, false, false, Vector3.up, BreakCause.StressPropagation);
                }
            }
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
            Vector3 inheritedVel = fromPhysXCollision
                ? _preCollisionVel + Vector3.Cross(_preCollisionAngVel, center - _rb.worldCenterOfMass)
                : _rb.GetPointVelocity(center);
            Vector3 inheritedAngVel = fromPhysXCollision ? _preCollisionAngVel : _rb.angularVelocity;

            if (isStaticSurface)
            {
                float vn = Vector3.Dot(inheritedVel, surfaceNormal);
                if (vn < 0f)
                {
                    Vector3 normalComp = surfaceNormal * vn;
                    Vector3 tangentComp = inheritedVel - normalComp;
                    inheritedVel = tangentComp * 0.72f - normalComp * node.Profile.StaticBounceRatio;
                }
                inheritedAngVel *= 0.65f;
            }

            if (BreakableContactManager.TryGetInstance(out var contactMgr))
                contactMgr.Unregister(node.Collider);

            node.Collider.enabled = false;
            node.Collider.gameObject.SetActive(false);

            var pool = DebrisRingBuffer.EnsureExists();
            bool didShatter = false;

            if (shatterVoronoi && node.MeshFilter != null && node.MeshFilter.sharedMesh != null)
            {
                didShatter = pool.EnqueueVoronoiFracture(
                    node.Collider.transform,
                    node.MeshFilter.sharedMesh,
                    node.Renderer.sharedMaterials,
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

            if (!didShatter)
            {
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
                    generation: 0,
                    inheritedVel,
                    inheritedAngVel,
                    hitPoint,
                    partImpulse,
                    node.Profile);
            }

            DestructionEvents.RaisePartBroken(new PartBrokenSignal(center, partImpulse, didShatter, cause));
        }

        private void ResolveConnectedIslands(Vector3 origin, Vector3 residualImpulse, bool fromPhysXCollision)
        {
            if (_activeMask == 0UL)
            {
                gameObject.SetActive(false);
                return;
            }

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
            int heaviestIsland = 0;
            float heaviestMass = -1f;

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
                ulong mTmp = island;
                while (mTmp != 0UL)
                {
                    int idx = TrailingZeroCount(mTmp);
                    mTmp &= mTmp - 1UL;
                    mass += _nodes[idx].Mass;
                }

                _islandMasks[islandCount] = island;
                _islandMasses[islandCount] = mass;
                if (mass > heaviestMass)
                {
                    heaviestMass = mass;
                    heaviestIsland = islandCount;
                }
                islandCount++;
            }

            if (islandCount <= 1) return;

            for (int k = 0; k < islandCount; k++)
            {
                if (k == heaviestIsland) continue;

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
            splitAssembly._debugLogImpacts = _debugLogImpacts;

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

        private float ComputePreSolverCap(int partIndex)
        {
            float minCap = Mathf.Min(_nodes[partIndex].BreakImpulseThreshold, _nodes[partIndex].ShatterImpulseThreshold);
            for (int e = 0; e < _edges.Length; e++)
            {
                if (_edges[e].IsBroken) continue;
                if (_edges[e].NodeA == partIndex || _edges[e].NodeB == partIndex)
                    minCap = Mathf.Min(minCap, _edges[e].JointStrength);
            }
            return Mathf.Max(0.5f, minCap);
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