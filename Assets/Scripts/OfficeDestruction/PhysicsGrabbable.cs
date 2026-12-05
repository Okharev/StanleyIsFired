using UnityEngine;
using UnityEngine.Events;

namespace OfficeDestruction
{
    [RequireComponent(typeof(Rigidbody))]
    [RequireComponent(typeof(ThrownImpactRelay))]
    public sealed class PhysicsGrabbable : MonoBehaviour, IGrabbable
    {
        [SerializeField] private GrabbableProfile _profile;
        [SerializeField] private bool _canBeGrabbed = true;

        private Rigidbody _rb;
        private ThrownImpactRelay _impactRelay;
        private GameObject _currentHolder;

        private CollisionDetectionMode _defaultCcd;
        private RigidbodyInterpolation _defaultInterp;
        private float _defaultLinearDamping;
        private float _defaultAngularDamping;
        private bool _defaultUseGravity;
        
        UnityEvent<GameObject> OnGrab;

        public bool CanBeGrabbed => _canBeGrabbed && _rb != null && !_rb.isKinematic;
        public Rigidbody Body => _rb;
        public GrabbableProfile Profile => _profile;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _impactRelay = GetComponent<ThrownImpactRelay>();
        }

        public void OnGrabbed(in GrabContext context)
        {
            _impactRelay.Disarm();

            _currentHolder = context.HolderRoot != null ? context.HolderRoot.gameObject : null;
            _defaultCcd = _rb.collisionDetectionMode;
            _defaultInterp = _rb.interpolation;
            _defaultLinearDamping = _rb.linearDamping;
            _defaultAngularDamping = _rb.angularDamping;
            _defaultUseGravity = _rb.useGravity;

            _rb.useGravity = false;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            _rb.linearDamping = 2.5f;
            _rb.angularDamping = 4f;

            OnGrab?.Invoke(this.gameObject);
        }

        public void OnReleased(bool wasThrown, Vector3 throwImpulse)
        {
            _rb.useGravity = _defaultUseGravity;
            _rb.interpolation = _defaultInterp;
            _rb.linearDamping = _defaultLinearDamping;
            _rb.angularDamping = _defaultAngularDamping;

            if (wasThrown)
            {
                Vector3 expectedVel = _rb.linearVelocity + (throwImpulse / Mathf.Max(0.01f, _rb.mass));
                _rb.AddForce(throwImpulse, ForceMode.Impulse);
                _impactRelay.Arm(_currentHolder, _profile, expectedVel, _defaultCcd);
            }
            else
            {
                _rb.collisionDetectionMode = _defaultCcd;
            }

            _currentHolder = null;
        }
    }
}