using System.Collections.Generic;
using UnityEngine;

namespace OfficeDestruction
{
    [RequireComponent(typeof(Rigidbody))]
    public sealed class ThrownImpactRelay : MonoBehaviour
    {
        [Header("Fallback Defaults (Used when GrabbableProfile is null)")]
        [SerializeField] private float _defaultMinImpactSpeed = 5.5f;
        [SerializeField] private float _defaultImpulseMultiplier = 1.35f;
        [SerializeField] private float _defaultCleaveRetention = 0.65f;
        [SerializeField] private int _defaultMaxHits = 3;
        [SerializeField] private float _defaultArmedDuration = 3.5f;
        [SerializeField] private bool _defaultSelfShatter = true;
        [SerializeField] private float _defaultSelfImpactScale = 0.85f;

        private Rigidbody _rb;
        private GameObject _instigator;
        private GrabbableProfile _profile;
        private CollisionDetectionMode _restoreCcd;

        private bool _armed;
        private float _armedTimer;
        private int _hitsDelivered;
        private Vector3 _lastVelocity;

        private readonly HashSet<EntityId> _hitColliderIds = new HashSet<EntityId>(8);

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            enabled = false;
        }

        public void Arm(
            GameObject instigator,
            GrabbableProfile profile,
            Vector3 expectedInitialVelocity,
            CollisionDetectionMode restoreCcd)
        {
            if (_rb == null) _rb = GetComponent<Rigidbody>();

            _instigator = instigator;
            _profile = profile;
            _restoreCcd = restoreCcd;
            _armed = true;
            _armedTimer = 0f;
            _hitsDelivered = 0;
            _lastVelocity = expectedInitialVelocity;
            _hitColliderIds.Clear();

            _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            enabled = true;
        }

        public void Disarm()
        {
            if (!_armed) return;
            _armed = false;
            _instigator = null;
            _hitColliderIds.Clear();

            if (_rb != null && !_rb.isKinematic)
                _rb.collisionDetectionMode = _restoreCcd;

            enabled = false;
        }

        private void FixedUpdate()
        {
            if (!_armed || _rb == null || _rb.isKinematic)
            {
                Disarm();
                return;
            }

            _armedTimer += Time.fixedDeltaTime;
            _lastVelocity = _rb.linearVelocity;

            float maxDuration = _profile != null ? _profile.ArmedMaxDuration : _defaultArmedDuration;
            float minSpeed = _profile != null ? _profile.MinImpactSpeed : _defaultMinImpactSpeed;

            // Allow a brief grace window on tick 1 before checking slow-down disarm
            if (_armedTimer >= maxDuration || (_armedTimer > 0.12f && _lastVelocity.sqrMagnitude < minSpeed * minSpeed * 0.35f))
            {
                Disarm();
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!_armed || _rb == null || collision.contactCount == 0) return;

            Collider otherCol = collision.collider;
            if (otherCol == null) return;
            if (_instigator != null && otherCol.transform.IsChildOf(_instigator.transform)) return;

            float minSpeed = _profile != null ? _profile.MinImpactSpeed : _defaultMinImpactSpeed;
            float impactSpeed = Mathf.Max(collision.relativeVelocity.magnitude, _lastVelocity.magnitude);
            if (impactSpeed < minSpeed) return;

            if (!_hitColliderIds.Add(otherCol.GetEntityId())) return;

            ContactPoint contact = collision.GetContact(0);
            Vector3 impactDir = _lastVelocity.sqrMagnitude > 1e-4f ? _lastVelocity.normalized : -contact.normal;

            float impulseMult = _profile != null ? _profile.ImpactImpulseMultiplier : _defaultImpulseMultiplier;
            float impulseMag = Mathf.Max(_rb.mass * impactSpeed * impulseMult, collision.impulse.magnitude);
            Vector3 impulseVec = impactDir * impulseMag;

            var payload = new ImpactPayload(contact.point, contact.normal, impulseVec, _instigator != null ? _instigator : gameObject);
            ImpactResult targetResult = DispatchImpact(otherCol, in payload, out IImpactReceiver targetReceiver);

            // Optional: shatter the thrown prop itself on high-energy impact (e.g., CRT monitor into wall)
            bool canSelfShatter = _profile != null ? _profile.CanShatterSelfOnImpact : _defaultSelfShatter;
            if (canSelfShatter)
            {
                IImpactReceiver selfReceiver = GetComponentInParent<IImpactReceiver>();
                if (selfReceiver != null && !ReferenceEquals(selfReceiver, targetReceiver))
                {
                    float selfScale = _profile != null ? _profile.SelfImpactScale : _defaultSelfImpactScale;
                    var selfPayload = new ImpactPayload(contact.point, -contact.normal, -impulseVec * selfScale, otherCol.gameObject);
                    selfReceiver.ReceiveImpact(in selfPayload);

                    // If self shattered / deactivated, stop immediately
                    if (!gameObject.activeInHierarchy || _rb.isKinematic)
                    {
                        Disarm();
                        return;
                    }
                }
            }

            _hitsDelivered++;
            int maxHits = _profile != null ? _profile.MaxImpactHitsPerThrow : _defaultMaxHits;

            if (targetResult.CleavedThrough && _hitsDelivered < maxHits)
            {
                float retain = _profile != null ? _profile.CleaveVelocityRetention : _defaultCleaveRetention;
                _rb.linearVelocity = _lastVelocity * retain;
                _lastVelocity = _rb.linearVelocity;
            }
            else if (_hitsDelivered >= maxHits || !targetResult.CleavedThrough)
            {
                Disarm();
            }
        }

        private static ImpactResult DispatchImpact(Collider col, in ImpactPayload payload, out IImpactReceiver resolvedReceiver)
        {
            if (col.TryGetComponent(out resolvedReceiver))
                return resolvedReceiver.ReceiveImpact(in payload);

            resolvedReceiver = col.GetComponentInParent<IImpactReceiver>();
            if (resolvedReceiver != null)
                return resolvedReceiver.ReceiveImpact(in payload);

            Rigidbody otherRb = col.attachedRigidbody;
            if (otherRb != null && !otherRb.isKinematic)
            {
                otherRb.AddForceAtPosition(payload.Impulse, payload.Point, ForceMode.Impulse);
                return new ImpactResult(cleavedThrough: otherRb.mass <= 8f, shattered: false, ImpactSurfaceType.GenericSolid);
            }

            return new ImpactResult(cleavedThrough: false, shattered: false, ImpactSurfaceType.GenericSolid);
        }
    }
}