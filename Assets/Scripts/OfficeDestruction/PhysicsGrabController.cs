using System;
using System.Collections.Generic;
using NPC;
using OfficeDestruction;
using UnityEngine;
using UnityEngine.AI;

namespace Player
{
    public sealed class PhysicsGrabController : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private PlayerInputSource _input;
        [SerializeField] private FirstPersonMotor _motor;
        [SerializeField] private FirstPersonCameraRig _cameraRig;
        [SerializeField] private CharacterController _playerCollider;
        [SerializeField] private Transform _cameraTransform;

        [Header("Detection")]
        [SerializeField] private LayerMask _interactMask = ~0;
        [SerializeField] private float _grabRange = 2.6f;
        [SerializeField] private float _grabSphereRadius = 0.12f;

        [Header("Hold Physics (Force-Clamped PD Spring)")]
        [SerializeField] private float _baseHoldDistance = 1.45f;
        [SerializeField] private float _maxCarryMass = 45f;
        [SerializeField] private float _positionSpring = 240f;
        [SerializeField] private float _positionDamper = 26f;
        [SerializeField] private float _maxHoldForce = 320f;
        [SerializeField] private float _rotationSpring = 65f;
        [SerializeField] private float _rotationDamper = 10f;
        [SerializeField] private float _maxTorque = 55f;
        [SerializeField] private float _heavySagPerKg = 0.006f;

        [Header("Throw")]
        [SerializeField] private bool _allowPrimaryFireThrow = true;
        [SerializeField] private float _minThrowImpulse = 16f;
        [SerializeField] private float _maxThrowImpulse = 52f;
        [SerializeField] private float _chargeDuration = 0.65f;
        [SerializeField] private float _throwTumbleTorque = 4.5f;

        public event Action<IGrabbable> OnObjectGrabbed;
        public event Action<IGrabbable, bool> OnObjectReleased;

        public bool IsHolding => _held != null;
        public float CarrySpeedMultiplier { get; private set; } = 1f;
        public float ChargeRatio => _chargeRatio;

        private IGrabbable _held;
        private Rigidbody _heldBody;
        private Quaternion _relativeHoldRot;
        private float _chargeRatio;
        private bool _isCharging;

        private readonly List<Collider> _ignoredColliders = new List<Collider>(16);

        private void HandleNpcGrabbed(IGrabbable grabbed)
        {
            if (grabbed == null || grabbed.Body == null)
                return;

            GameObject go = grabbed.Body.gameObject;

            if (go.TryGetComponent(out NPCRagdoll ragdoll))
            {
                ragdoll.OnGrabbedByPlayer(_playerCollider, transform.root);
                return;
            }

            if (go.TryGetComponent(out NavMeshWanderNPC npc))
            {
                ragdoll = go.AddComponent<NPCRagdoll>();
                ragdoll.OnGrabbedByPlayer(_playerCollider, transform.root);
            }
        }

        private void HandleNpcReleased(IGrabbable released, bool wasThrown)
        {
            if (released == null || released.Body == null)
                return;

            if (released.Body.TryGetComponent(out NPCRagdoll ragdoll))
            {
                ragdoll.OnReleasedByPlayer(wasThrown, _playerCollider, transform.root);
            }
        }

        private void Awake()
        {
            if (_input == null) _input = GetComponentInParent<PlayerInputSource>();
            if (_motor == null) _motor = GetComponentInParent<FirstPersonMotor>();
            if (_playerCollider == null) _playerCollider = GetComponentInParent<CharacterController>();
            if (_cameraRig == null) _cameraRig = GetComponentInChildren<FirstPersonCameraRig>();
            if (_cameraTransform == null && _cameraRig != null && _cameraRig.Cam != null)
                _cameraTransform = _cameraRig.Cam.transform;

            OnObjectGrabbed += HandleNpcGrabbed;
            OnObjectReleased += HandleNpcReleased;
        }

        private void OnDestroy()
        {
            OnObjectGrabbed -= HandleNpcGrabbed;
            OnObjectReleased -= HandleNpcReleased;
        }

        private void OnDisable()
        {
            ForceDrop();
        }

        public void ForceDrop()
        {
            if (_held != null)
                Release(wasThrown: false, Vector3.zero);
        }

        private void Update()
        {
            if (_input == null || _cameraTransform == null) return;
            PlayerInputFrame inp = _input.Current;

            if (_held != null && (_heldBody == null || !_heldBody.gameObject.activeInHierarchy || _heldBody.isKinematic))
            {
                ForceClearHeld(wasThrown: false);
                return;
            }

            if (inp.GrabPressed)
            {
                if (_held == null) TryGrab();
                else Release(wasThrown: false, Vector3.zero);
                return;
            }

            if (_held == null) return;

            bool throwInputHeld = inp.ThrowHeld || (_allowPrimaryFireThrow && inp.PrimaryHeld);

            if (throwInputHeld)
            {
                _isCharging = true;
                _chargeRatio = Mathf.Clamp01(_chargeRatio + Time.deltaTime / Mathf.Max(0.05f, _chargeDuration));
                if (_cameraRig != null) _cameraRig.SetChargeZoom(_chargeRatio);
            }
            else if (_isCharging)
            {
                ExecuteThrow();
            }
        }

        private void FixedUpdate()
        {
            if (_held == null || _heldBody == null) return;

            GrabbableProfile profile = _held.Profile;
            float mass = _heldBody.mass;
            float extraDist = profile != null ? profile.ExtraHoldDistance : 0f;
            float breakDist = profile != null ? profile.BreakDistance : 1.65f;

            float chargePullback = _isCharging ? -0.22f * _chargeRatio : 0f;
            float weightSag = Mathf.Min(mass * _heavySagPerKg, 0.25f);

            Vector3 localOffset = profile != null ? profile.LocalHoldOffset : Vector3.zero;
            Vector3 targetPos = _cameraTransform.position
                + _cameraTransform.forward * (_baseHoldDistance + extraDist + chargePullback)
                + _cameraTransform.TransformDirection(localOffset)
                - Vector3.up * weightSag;

            Vector3 posError = targetPos - _heldBody.worldCenterOfMass;

            if (posError.sqrMagnitude > breakDist * breakDist)
            {
                Release(wasThrown: false, Vector3.zero);
                return;
            }

            Vector3 desiredForce = (posError * _positionSpring - _heldBody.linearVelocity * _positionDamper) * Mathf.Min(mass, 12f);
            Vector3 clampedForce = Vector3.ClampMagnitude(desiredForce, _maxHoldForce);

            // Subtle gravity bleed on heavy props so they strain downward
            float heavyRatio = Mathf.Clamp01((mass - 10f) / Mathf.Max(1f, _maxCarryMass - 10f));
            clampedForce += Physics.gravity * (mass * heavyRatio * 0.18f);

            _heldBody.AddForce(clampedForce, ForceMode.Force);

            Quaternion targetRot = (profile != null && profile.AlignRotationToCamera)
                ? _cameraTransform.rotation * Quaternion.Euler(profile.HoldEulerOffset)
                : _cameraTransform.rotation * _relativeHoldRot;

            Quaternion rotError = targetRot * Quaternion.Inverse(_heldBody.rotation);
            rotError.ToAngleAxis(out float angleDeg, out Vector3 axis);
            if (angleDeg > 180f) angleDeg -= 360f;

            if (Mathf.Abs(angleDeg) > 0.01f && axis.sqrMagnitude > 1e-6f)
            {
                float stiffScale = profile != null ? profile.AngularStiffnessScale : 1f;
                Vector3 desiredTorque = axis.normalized * (angleDeg * Mathf.Deg2Rad * _rotationSpring * stiffScale)
                                        - _heldBody.angularVelocity * _rotationDamper;
                _heldBody.AddTorque(Vector3.ClampMagnitude(desiredTorque, _maxTorque), ForceMode.Force);
            }
        }

        private void TryGrab()
        {
            if (!Physics.SphereCast(
                    _cameraTransform.position,
                    _grabSphereRadius,
                    _cameraTransform.forward,
                    out RaycastHit hit,
                    _grabRange,
                    _interactMask,
                    QueryTriggerInteraction.Ignore))
                return;

            IGrabbable grabbable = hit.collider.GetComponentInParent<IGrabbable>();
            if (grabbable == null || !grabbable.CanBeGrabbed) return;

            Rigidbody rb = grabbable.Body != null ? grabbable.Body : hit.collider.attachedRigidbody;
            if (rb == null || rb.isKinematic || rb.mass > _maxCarryMass) return;

            _held = grabbable;
            _heldBody = rb;
            _relativeHoldRot = Quaternion.Inverse(_cameraTransform.rotation) * rb.rotation;

            SetPlayerCollisionIgnored(rb, ignore: true);
            _held.OnGrabbed(new GrabContext(transform.root, _cameraTransform));

            float perceivedMass = rb.mass * (_held.Profile != null ? _held.Profile.PerceivedMassScale : 1f);
            float weightNorm = Mathf.Clamp01(perceivedMass / _maxCarryMass);
            CarrySpeedMultiplier = Mathf.Lerp(1f, 0.58f, weightNorm);

            if (_cameraRig != null)
                _cameraRig.AddImpactPunch(new Vector3(Mathf.Lerp(4f, 18f, weightNorm), 0f, 0f), 0f);

            OnObjectGrabbed?.Invoke(_held);
        }

        private void ExecuteThrow()
        {
            float impulseMag = Mathf.Lerp(_minThrowImpulse, _maxThrowImpulse, _chargeRatio);
            Vector3 throwDir = (_cameraTransform.forward + Vector3.up * 0.06f).normalized;
            Vector3 impulse = throwDir * impulseMag;

            if (_motor != null)
                impulse += _motor.Velocity * (_heldBody.mass * 0.35f);

            Rigidbody thrownBody = _heldBody;
            float chargeSnapshot = _chargeRatio;

            Release(wasThrown: true, impulse);

            if (thrownBody != null)
                thrownBody.AddTorque(_cameraTransform.right * (_throwTumbleTorque * Mathf.Lerp(0.5f, 1.5f, chargeSnapshot)), ForceMode.Impulse);

            if (_cameraRig != null)
                _cameraRig.AddImpactPunch(new Vector3(-Mathf.Lerp(8f, 24f, chargeSnapshot), 0f, 0f), Mathf.Lerp(3f, 8f, chargeSnapshot));
        }

        private void Release(bool wasThrown, Vector3 throwImpulse)
        {
            IGrabbable prev = _held;
            Rigidbody prevBody = _heldBody;

            if (prevBody != null)
                SetPlayerCollisionIgnored(prevBody, ignore: false);

            ForceClearHeld(wasThrown);
            prev?.OnReleased(wasThrown, throwImpulse);
        }

        private void ForceClearHeld(bool wasThrown)
        {
            IGrabbable prev = _held;
            _held = null;
            _heldBody = null;
            _isCharging = false;
            _chargeRatio = 0f;
            CarrySpeedMultiplier = 1f;

            if (_cameraRig != null) _cameraRig.SetChargeZoom(0f);
            if (prev != null) OnObjectReleased?.Invoke(prev, wasThrown);
        }

        private void SetPlayerCollisionIgnored(Rigidbody targetRb, bool ignore)
        {
            if (_playerCollider == null) return;

            if (ignore)
            {
                _ignoredColliders.Clear();
                targetRb.GetComponentsInChildren(includeInactive: false, _ignoredColliders);
                for (int i = 0; i < _ignoredColliders.Count; i++)
                {
                    Collider col = _ignoredColliders[i];
                    if (col != null && col.enabled && col.gameObject.activeInHierarchy)
                        Physics.IgnoreCollision(_playerCollider, col, true);
                }
            }
            else
            {
                for (int i = 0; i < _ignoredColliders.Count; i++)
                {
                    Collider col = _ignoredColliders[i];
                    if (col != null && col.enabled && col.gameObject.activeInHierarchy)
                        Physics.IgnoreCollision(_playerCollider, col, false);
                }
                _ignoredColliders.Clear();
            }
        }
    }
}