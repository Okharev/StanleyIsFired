using UnityEngine;

namespace TimTest.FractureSystem
{
    /// <summary>
    /// Attach to a hammer, melee weapon, wrecking ball, or projectile to supply accurate
    /// physical impact velocity (including rotational swing tip velocity for kinematic/animated tools)
    /// and realistic post-fracture momentum follow-through.
    /// Note: Regular Rigidbodies WITHOUT this component still fracture assets automatically via OnCollisionEnter.
    /// </summary>
    [DisallowMultipleComponent]
    public class FractureImpactor : MonoBehaviour
    {
        [Header("Physical Properties")]
        [Tooltip("When enabled and a non-kinematic Rigidbody is attached, uses Rigidbody.mass automatically.")]
        public bool useRigidbodyMass = true;

        [Min(0.05f)]
        [Tooltip("Effective striking mass in kg (used for kinematic/animated hammers or when Use Rigidbody Mass is disabled).")]
        public float effectiveMass = 3f;

        [Min(0.1f)]
        [Tooltip("Multiplier for weapon geometry / hardness (e.g., >1 for a sharp pickaxe or heavy sledgehammer).")]
        public float impactMultiplier = 1f;

        [Header("Follow-Through")]
        [Tooltip("Allows a dynamic hammer to punch cleanly through an asset it breaks, losing only the momentum absorbed by fracturing.")]
        public bool allowFollowThrough = true;

        [Range(0f, 1f)]
        [Tooltip("How much excess pre-impact momentum the hammer retains when breaking through (1 = textbook conservation, 0 = PhysX default bounce).")]
        public float followThroughRetention = 0.85f;

        [Header("Kinematic / Animated Hammer Support")]
        [Tooltip("If this hammer's collider is set to IsTrigger (useful for animated/VR kinematic hammers hitting static walls), fracture on OnTriggerEnter.")]
        public bool fractureOnTrigger = true;

        private Rigidbody _rb;
        private Vector3 _prevPosition;
        private Quaternion _prevRotation;
        private bool _hasPrevTransform;

        private Vector3 _trackedLinearVelocity;
        private Vector3 _trackedAngularVelocity;
        private Vector3 _preCollisionVelocity;
        private Vector3 _preCollisionAngularVelocity;

        public float EffectiveMass
        {
            
            
            
            get
            {
                if (useRigidbodyMass && _rb != null && !_rb.isKinematic)
                    return Mathf.Max(0.05f, _rb.mass);
                return Mathf.Max(0.05f, effectiveMass);
            }
        }

        public Vector3 PreCollisionLinearVelocity =>
            (_rb != null && !_rb.isKinematic) ? _preCollisionVelocity : _trackedLinearVelocity;

        public Vector3 PreCollisionAngularVelocity =>
            (_rb != null && !_rb.isKinematic) ? _preCollisionAngularVelocity : _trackedAngularVelocity;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            

            
            _prevPosition = transform.position;
            _prevRotation = transform.rotation;
            _hasPrevTransform = true;
        }

        private void OnEnable()
        {
            _prevPosition = transform.position;
            _prevRotation = transform.rotation;
            _hasPrevTransform = true;
        }

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            if (dt <= 1e-6f)
                return;

            if (_rb != null && !_rb.isKinematic)
            {
#if UNITY_6000_0_OR_NEWER
                _preCollisionVelocity = _rb.linearVelocity;
#else
                _preCollisionVelocity = _rb.velocity;
#endif
                _preCollisionAngularVelocity = _rb.angularVelocity;
            }

            if (_hasPrevTransform)
            {
                _trackedLinearVelocity = (transform.position - _prevPosition) / dt;

                Quaternion deltaRot = transform.rotation * Quaternion.Inverse(_prevRotation);
                deltaRot.ToAngleAxis(out float angleDeg, out Vector3 axis);
                if (angleDeg > 180f) angleDeg -= 360f;
                if (axis.sqrMagnitude > 1e-6f && Mathf.Abs(angleDeg) > 1e-4f)
                    _trackedAngularVelocity = axis.normalized * (angleDeg * Mathf.Deg2Rad / dt);
                else
                    _trackedAngularVelocity = Vector3.zero;
            }

            _prevPosition = transform.position;
            _prevRotation = transform.rotation;
            _hasPrevTransform = true;
        }

        /// <summary>
        /// Computes the world-space velocity at <paramref name="worldContactPoint"/>,
        /// accounting for rotational swing speed (v_tip = v_linear + omega x r).
        /// </summary>
        public Vector3 GetImpactVelocityAt(Vector3 worldContactPoint)
        {
            Vector3 pivot = (_rb != null && !_rb.isKinematic) ? _rb.worldCenterOfMass : transform.position;
            Vector3 linVel = PreCollisionLinearVelocity;
            Vector3 angVel = PreCollisionAngularVelocity;

            // If pre-collision velocity was zero (e.g., impulse applied same frame), fall back to live Rigidbody velocity.
            if (_rb != null && !_rb.isKinematic && linVel.sqrMagnitude < 1e-6f && angVel.sqrMagnitude < 1e-6f)
            {
#if UNITY_6000_0_OR_NEWER
                linVel = _rb.linearVelocity;
#else
                linVel = _rb.velocity;
#endif
                angVel = _rb.angularVelocity;
            }

            Vector3 r = worldContactPoint - pivot;
            return linVel + Vector3.Cross(angVel, r);
        }

        /// <summary>
        /// Restores realistic post-fracture momentum to a dynamic hammer after shattering a target,
        /// subtracting the impulse absorbed by breaking the target.
        /// </summary>
        public void ApplyFollowThrough(Vector3 impactDirection, float absorbedImpulse)
        {
            if (!allowFollowThrough || _rb == null || _rb.isKinematic)
                return;

            float mass = Mathf.Max(0.05f, _rb.mass);
            Vector3 dir = impactDirection.sqrMagnitude > 1e-6f ? impactDirection.normalized : Vector3.zero;

            // Subtract absorbed impulse from pre-impact velocity so hammer slows realistically instead of bouncing back.
            Vector3 targetVel = _preCollisionVelocity - dir * (absorbedImpulse / mass);
            if (Vector3.Dot(targetVel, _preCollisionVelocity) < 0f)
                targetVel = Vector3.zero;

#if UNITY_6000_0_OR_NEWER
            _rb.linearVelocity = Vector3.Lerp(_rb.linearVelocity, targetVel, followThroughRetention);
#else
            _rb.velocity = Vector3.Lerp(_rb.velocity, targetVel, followThroughRetention);
#endif
            _rb.angularVelocity = Vector3.Lerp(_rb.angularVelocity, _preCollisionAngularVelocity * 0.7f, followThroughRetention);
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!fractureOnTrigger || other == null)
                return;

            Fracture fracture = other.GetComponentInParent<Fracture>();
            if (fracture == null || fracture.IsFractured || !fracture.enablePhysicsFracture)
                return;

            Vector3 contactPoint = other.ClosestPoint(transform.position);
            Vector3 tipVel = GetImpactVelocityAt(contactPoint);
            float speed = tipVel.magnitude;
            if (speed < 1e-4f)
                return;

            Vector3 impactDir = tipVel / speed;
            float impulse = EffectiveMass * speed * impactMultiplier;
            fracture.ApplyPhysicalImpact(contactPoint, impactDir, impulse, impactor: this, applySubThresholdKnock: true);
        }
    }
}
