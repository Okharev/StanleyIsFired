using System;
using System.Collections.Generic;
using UnityEngine;

namespace TimTest.FractureSystem
{
    /// <summary>
    /// Controls time-delayed outward shockwave detachment and physically-based momentum-conserving
    /// shard impulses. Works identically for runtime-generated fractures and Editor-baked prefabs.
    /// </summary>
    public class FractureWaveController : MonoBehaviour
    {
        [Serializable]
        public struct ShardEntry
        {
            public Rigidbody Rigidbody;
            public Vector3 RestLocalPosition;
            public float DistanceFromImpact;
            public float NormalizedDistance;
        }

        [Header("Wave Timing")]
        [Min(0f)]
        [Tooltip("Base time (seconds) for the fracture wave to propagate from impact to the farthest shard. 0 = instant.")]
        public float propagationDuration = 0.3f;

        [Tooltip("Maps normalized distance from impact [0..1] to release time [0..1].")]
        public AnimationCurve propagationCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Header("Physical Momentum Transfer")]
        [Min(0f)]
        [Tooltip("How sharply impact momentum concentrates near the strike point (higher = crater shards fly fast while far chunks crumble).")]
        public float forceFalloff = 1.8f;

        [Min(0f)]
        [Tooltip("Fraction of net physical impact momentum transferred into shard velocities (1 = textbook conservation).")]
        public float momentumTransfer = 1f;

        [Range(0f, 0.9f)]
        [Tooltip("Fraction of the break impulse threshold dissipated into creating fracture surfaces.")]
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
        [Tooltip("Maximum initial delta speed (m/s) applied to any individual shard to prevent PhysX tunneling.")]
        public float maxShardSpeed = 28f;

        [Header("Cleanup")]
        [Min(0f)]
        [Tooltip("Seconds after full propagation before destroying the shards. 0 = keep forever.")]
        public float shardLifetime = 0f;

        [Header("Baked / Runtime Data")]
        public Vector3 impactLocalPoint;
        public Vector3 impactLocalDirection = Vector3.forward;
        public List<ShardEntry> shards = new List<ShardEntry>();

        [HideInInspector]
        public bool destroyMeshesOnDestroy;

        private bool _isPlaying;
        private float _elapsed;
        private int _releasedCount;
        private bool[] _released;
        private float[] _detachDelays;
        private float[] _shardImpulseWeights;

        private Vector3 _worldImpactPoint;
        private Vector3 _worldImpactDir;
        private float _netTransferredImpulse;
        private float _activeWaveDuration;
        private Vector3 _inheritedVelocity;
        private Vector3 _inheritedAngularVelocity;
        private float _cleanupTimer = -1f;

        /// <summary>
        /// Triggers a physical fracture wave using the stored local impact point and direction.
        /// </summary>
        public void TriggerWave(float impactImpulse = 15f)
        {
            Vector3 worldPoint = transform.TransformPoint(impactLocalPoint);
            Vector3 worldDir = transform.TransformDirection(impactLocalDirection);
            TriggerPhysicalWave(
                worldPoint,
                worldDir,
                impactImpulse,
                breakThreshold: impactImpulse * 0.4f,
                effectiveWaveDuration: propagationDuration,
                Vector3.zero,
                Vector3.zero,
                recalculateDistances: false);
        }

        /// <summary>
        /// Triggers a physically-based, momentum-conserving fracture propagation wave driven by
        /// real impact impulse (in N*s).
        /// </summary>
        public void TriggerPhysicalWave(
            Vector3 worldImpactPoint,
            Vector3 worldImpactDirection,
            float impactImpulse,
            float breakThreshold,
            float effectiveWaveDuration,
            Vector3 inheritedVelocity,
            Vector3 inheritedAngularVelocity,
            bool recalculateDistances = true)
        {
            if (shards == null || shards.Count == 0)
                return;

            _worldImpactPoint = worldImpactPoint;
            _worldImpactDir = worldImpactDirection.sqrMagnitude > 1e-6f
                ? worldImpactDirection.normalized
                : Vector3.forward;
            _inheritedVelocity = inheritedVelocity;
            _inheritedAngularVelocity = inheritedAngularVelocity;
            _activeWaveDuration = Mathf.Max(0f, effectiveWaveDuration);

            // Net linear momentum transferred after subtracting energy lost to breaking bonds.
            float absorbed = Mathf.Max(0f, breakThreshold) * Mathf.Clamp01(fractureEnergyLoss);
            _netTransferredImpulse = Mathf.Max(impactImpulse * 0.35f, impactImpulse - absorbed) * Mathf.Max(0f, momentumTransfer);

            if (recalculateDistances)
                RecalculateNormalizedDistances(transform.InverseTransformPoint(worldImpactPoint));

            int count = shards.Count;
            _released = new bool[count];
            _detachDelays = new float[count];
            _shardImpulseWeights = new float[count];
            _releasedCount = 0;
            _elapsed = 0f;
            _cleanupTimer = -1f;

            // Compute proximity-weighted mass shares so total linear impulse across all shards equals _netTransferredImpulse.
            float weightSum = 0f;
            for (int i = 0; i < count; i++)
            {
                ShardEntry entry = shards[i];
                float mass = entry.Rigidbody != null ? Mathf.Max(0.02f, entry.Rigidbody.mass) : 0.1f;
                if (entry.Rigidbody != null)
                    entry.Rigidbody.isKinematic = true;

                float t = Mathf.Clamp01(entry.NormalizedDistance);
                float curved = propagationCurve != null ? Mathf.Clamp01(propagationCurve.Evaluate(t)) : t;
                _detachDelays[i] = _activeWaveDuration > 0f ? curved * _activeWaveDuration : 0f;

                float proximity = forceFalloff > 0f
                    ? Mathf.Pow(1f - t * 0.88f, forceFalloff)
                    : 1f;
                float weight = mass * Mathf.Max(0.01f, proximity);
                _shardImpulseWeights[i] = weight;
                weightSum += weight;
            }

            float invWeightSum = weightSum > 1e-6f ? 1f / weightSum : 1f / count;
            for (int i = 0; i < count; i++)
                _shardImpulseWeights[i] *= invWeightSum;

            _isPlaying = true;
            StepWave(0f);
        }

        /// <summary>
        /// Editor utility: separates shards radially from the impact point to inspect internal fracture density.
        /// </summary>
        public void SetPreviewExplode(float amount)
        {
            if (shards == null) return;
            amount = Mathf.Max(0f, amount);

            for (int i = 0; i < shards.Count; i++)
            {
                ShardEntry entry = shards[i];
                if (entry.Rigidbody == null) continue;

                Vector3 dir = entry.RestLocalPosition - impactLocalPoint;
                if (dir.sqrMagnitude < 1e-6f)
                    dir = Vector3.up;
                else
                    dir.Normalize();

                float offsetScale = Mathf.Lerp(0.35f, 1f, entry.NormalizedDistance);
                entry.Rigidbody.transform.localPosition = entry.RestLocalPosition + dir * (amount * offsetScale);
            }
        }

        private void FixedUpdate()
        {
            if (_isPlaying)
            {
                _elapsed += Time.fixedDeltaTime;
                StepWave(_elapsed);
            }
            else if (_cleanupTimer > 0f)
            {
                _cleanupTimer -= Time.fixedDeltaTime;
                if (_cleanupTimer <= 0f)
                    Destroy(gameObject);
            }
        }

        private void StepWave(float currentTime)
        {
            int count = shards.Count;
            for (int i = 0; i < count; i++)
            {
                if (_released[i]) continue;
                if (currentTime + 1e-5f < _detachDelays[i]) continue;

                _released[i] = true;
                _releasedCount++;
                ReleaseShard(shards[i], _shardImpulseWeights[i]);
            }

            if (_releasedCount >= count)
            {
                _isPlaying = false;
                if (shardLifetime > 0f)
                    _cleanupTimer = shardLifetime;
            }
        }

        private void ReleaseShard(in ShardEntry entry, float impulseShare)
        {
            Rigidbody rb = entry.Rigidbody;
            if (rb == null) return;

            rb.isKinematic = false;

#if UNITY_6000_0_OR_NEWER
            rb.linearVelocity = _inheritedVelocity;
#else
            rb.velocity = _inheritedVelocity;
#endif
            rb.angularVelocity = _inheritedAngularVelocity;

            float mass = Mathf.Max(0.02f, rb.mass);
            float shardImpulseMag = _netTransferredImpulse * impulseShare;

            Vector3 shardWorldPos = rb.worldCenterOfMass;
            Vector3 leverArm = shardWorldPos - _worldImpactPoint;
            Vector3 radialDir = leverArm.sqrMagnitude > 1e-6f
                ? leverArm.normalized
                : _worldImpactDir;

            // Directional momentum transfer + natural radial spall cone + subtle upward scatter.
            Vector3 dirImpulse = _worldImpactDir * shardImpulseMag;
            Vector3 spallImpulse = radialDir * (shardImpulseMag * radialScatterRatio);
            Vector3 liftImpulse = Vector3.up * (shardImpulseMag * upwardScatterRatio);

            Vector3 deltaVelocity = (dirImpulse + spallImpulse + liftImpulse) / mass;
            float speedSq = deltaVelocity.sqrMagnitude;
            if (speedSq > maxShardSpeed * maxShardSpeed)
                deltaVelocity = deltaVelocity.normalized * maxShardSpeed;

            if (speedSq > 1e-8f)
                rb.AddForce(deltaVelocity, ForceMode.VelocityChange);

            // Physically-derived angular velocity from off-center impact lever arm (r x J) plus subtle micro-tumble.
            if (angularTransfer > 0f && shardImpulseMag > 1e-5f)
            {
                Vector3 physicalTorque = Vector3.Cross(leverArm, dirImpulse) * angularTransfer;
                Vector3 microTumble = UnityEngine.Random.insideUnitSphere * (deltaVelocity.magnitude * 0.25f * angularTransfer);
                rb.AddTorque(physicalTorque / mass + microTumble, ForceMode.VelocityChange);
            }
        }

        private void RecalculateNormalizedDistances(Vector3 localImpact)
        {
            impactLocalPoint = localImpact;
            float minDist = float.MaxValue;
            float maxDist = 0f;

            for (int i = 0; i < shards.Count; i++)
            {
                ShardEntry e = shards[i];
                e.DistanceFromImpact = Vector3.Distance(e.RestLocalPosition, localImpact);
                if (e.DistanceFromImpact < minDist) minDist = e.DistanceFromImpact;
                if (e.DistanceFromImpact > maxDist) maxDist = e.DistanceFromImpact;
                shards[i] = e;
            }

            float range = Mathf.Max(1e-5f, maxDist - minDist);
            for (int i = 0; i < shards.Count; i++)
            {
                ShardEntry e = shards[i];
                e.NormalizedDistance = Mathf.Clamp01((e.DistanceFromImpact - minDist) / range);
                shards[i] = e;
            }
        }

        private void OnDestroy()
        {
            if (!destroyMeshesOnDestroy || shards == null)
                return;

            for (int i = 0; i < shards.Count; i++)
            {
                if (shards[i].Rigidbody == null) continue;
                MeshFilter mf = shards[i].Rigidbody.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    if (Application.isPlaying)
                        Destroy(mf.sharedMesh);
                    else
                        DestroyImmediate(mf.sharedMesh);
                }
            }
        }
    }
}
