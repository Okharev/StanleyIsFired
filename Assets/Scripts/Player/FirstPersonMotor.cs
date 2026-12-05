using System;
using OfficeDestruction;
using UnityEngine;

namespace Player
{
    [RequireComponent(typeof(CharacterController))]
    public sealed class FirstPersonMotor : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private PlayerInputSource _input;

        [Header("Movement")]
        [SerializeField] private float _walkSpeed = 5.2f;
        [SerializeField] private float _sprintSpeed = 7.8f;
        [SerializeField] private float _groundAccel = 48f;
        [SerializeField] private float _groundFriction = 38f;
        [SerializeField] private float _airAccel = 14f;

        [Header("Jump & Gravity")]
        [SerializeField] private float _jumpHeight = 1.25f;
        [SerializeField] private float _gravity = -24f;
        [SerializeField] private float _coyoteTime = 0.12f;
        [SerializeField] private float _jumpBufferTime = 0.12f;

        [Header("Debris Interaction")]
        [SerializeField] private float _pushImpulseScale = 1.6f;
        [SerializeField] private float _maxPushBodyMass = 12f;

        private CharacterController _cc;
        private Vector3 _planarVelocity;
        private float _verticalVelocity;
        private float _coyoteTimer;
        private float _jumpBufferTimer;
        private bool _wasGrounded;

        public Vector3 Velocity => new Vector3(_planarVelocity.x, _verticalVelocity, _planarVelocity.z);
        public float HorizontalSpeed => _planarVelocity.magnitude;
        public bool IsGrounded => _cc.isGrounded;
        public float SpeedMultiplier { get; set; } = 1f; // Modified by weapon charge

        public event Action<float> OnLanded;

        public void BindInput(PlayerInputSource input) => _input = input ;

        private void Awake()
        {
            _cc = GetComponent<CharacterController>();
            if (_input == null) _input = GetComponent<PlayerInputSource>();
        }

        private void Update()
        {
            if (_input == null) return;
            PlayerInputFrame inp = _input.Current;
            float dt = Time.deltaTime;
            if (dt <= 1e-6f) return;

            bool grounded = _cc.isGrounded;
            if (grounded && !_wasGrounded && _verticalVelocity < -3.5f)
            {
                OnLanded?.Invoke(Mathf.Abs(_verticalVelocity));
            }
            _wasGrounded = grounded;

            if (grounded)
            {
                _coyoteTimer = _coyoteTime;
                if (_verticalVelocity < 0f) _verticalVelocity = -2.5f;
            }
            else
            {
                _coyoteTimer -= dt;
            }

            if (inp.JumpPressed) _jumpBufferTimer = _jumpBufferTime;
            else _jumpBufferTimer -= dt;

            // Desired planar velocity in world space
            Vector3 wishDir = transform.right * inp.Move.x + transform.forward * inp.Move.y;
            if (wishDir.sqrMagnitude > 1f) wishDir.Normalize();

            float targetSpeed = (inp.SprintHeld && inp.Move.y > 0.1f ? _sprintSpeed : _walkSpeed) * SpeedMultiplier;
            Vector3 targetPlanar = wishDir * targetSpeed;

            float rate = grounded
                ? (wishDir.sqrMagnitude > 0.01f ? _groundAccel : _groundFriction)
                : _airAccel;

            _planarVelocity = Vector3.MoveTowards(_planarVelocity, targetPlanar, rate * dt);

            if (_jumpBufferTimer > 0f && _coyoteTimer > 0f)
            {
                _verticalVelocity = Mathf.Sqrt(-2f * _gravity * _jumpHeight);
                _jumpBufferTimer = 0f;
                _coyoteTimer = 0f;
            }

            _verticalVelocity += _gravity * dt;

            Vector3 motion = new Vector3(_planarVelocity.x, _verticalVelocity, _planarVelocity.z) * dt;
            _cc.Move(motion);
        }

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            Rigidbody body = hit.collider.attachedRigidbody;
            if (body == null || body.isKinematic) return;
            if (hit.moveDirection.y < -0.35f) return; // Don't crush objects underfoot
            if (body.mass > _maxPushBodyMass) return;

            Vector3 pushDir = new Vector3(hit.moveDirection.x, 0f, hit.moveDirection.z);
            if (pushDir.sqrMagnitude < 1e-4f) return;

            float massFactor = Mathf.Clamp01(1f - (body.mass / (_maxPushBodyMass * 1.4f)));
            body.AddForceAtPosition(
                pushDir.normalized * (_pushImpulseScale * massFactor * HorizontalSpeed * Time.deltaTime * 12f),
                hit.point,
                ForceMode.Impulse);
        }
    }
}