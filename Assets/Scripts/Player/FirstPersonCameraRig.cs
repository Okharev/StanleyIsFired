using UnityEngine;

namespace Player
{
    public sealed class FirstPersonCameraRig : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private PlayerInputSource _input;
        [SerializeField] private FirstPersonMotor _motor;
        [SerializeField] private Transform _playerBody;
        [SerializeField] private Camera _camera;

        [Header("Look Limits")]
        [SerializeField] private float _minPitch = -85f;
        [SerializeField] private float _maxPitch = 85f;
        [SerializeField] private float _eyeHeight = 1.62f;

        [Header("Bob & Landing")]
        [SerializeField] private float _bobFrequency = 9.5f;
        [SerializeField] private float _bobAmplitudeY = 0.032f;
        [SerializeField] private float _bobAmplitudeX = 0.020f;
        [SerializeField] private float _landingDipStrength = 0.018f;

        [Header("Trauma & FOV Spring")]
        [SerializeField] private float _baseFov = 75f;
        [SerializeField] private float _punchStiffness = 180f;
        [SerializeField] private float _punchDamping = 18f;

        private float _pitch;
        private float _bobPhase;
        private float _landingDip;
        private float _landingDipVel;

        // Damped second-order spring for crisp angular camera punch
        private Vector3 _punchAngles;
        private Vector3 _punchAngularVel;
        private float _fovOffset;
        private float _fovVel;
        private float _targetChargeFov;

        public Camera Cam => _camera;
        public Vector2 SmoothedLookDelta { get; private set; }

        public void Bind(PlayerInputSource input, FirstPersonMotor motor, Transform body, Camera cam)
        {
            _input = input;
            _motor = motor;
            _playerBody = body;
            _camera = cam;
            if (_motor != null) _motor.OnLanded += HandleLanded;
        }

        private void Awake()
        {
            if (_camera == null) _camera = GetComponentInChildren<Camera>();
            if (_motor != null) _motor.OnLanded += HandleLanded;
            if (_camera != null) _camera.fieldOfView = _baseFov;
        }

        private void OnDestroy()
        {
            if (_motor != null) _motor.OnLanded -= HandleLanded;
        }

        public void AddImpactPunch(Vector3 eulerKick, float fovKick)
        {
            _punchAngularVel += eulerKick;
            _fovVel += fovKick;
        }

        public void SetChargeZoom(float normalizedCharge)
        {
            _targetChargeFov = Mathf.Lerp(0f, -5.5f, Mathf.Clamp01(normalizedCharge));
        }

        private void HandleLanded(float fallSpeed)
        {
            _landingDipVel -= Mathf.Clamp(fallSpeed * _landingDipStrength, 0.05f, 0.35f) * 14f;
        }

        private void LateUpdate()
        {
            if (_input == null || _playerBody == null) return;
            float dt = Time.deltaTime;
            if (dt <= 1e-6f) return;

            Vector2 look = _input.Current.LookDelta;
            SmoothedLookDelta = Vector2.Lerp(SmoothedLookDelta, look, 1f - Mathf.Exp(-14f * dt));

            // Yaw on player root, Pitch on camera rig
            _playerBody.Rotate(Vector3.up, look.x, Space.Self);
            _pitch = Mathf.Clamp(_pitch - look.y, _minPitch, _maxPitch);

            // Second-order spring integration for rotational punch
            Vector3 springAccel = (-_punchStiffness * _punchAngles) - (_punchDamping * _punchAngularVel);
            _punchAngularVel += springAccel * dt;
            _punchAngles += _punchAngularVel * dt;

            // Landing dip spring
            float dipAccel = (-160f * _landingDip) - (16f * _landingDipVel);
            _landingDipVel += dipAccel * dt;
            _landingDip += _landingDipVel * dt;

            // Walk bob
            Vector3 bobOffset = Vector3.zero;
            if (_motor != null && _motor.IsGrounded && _motor.HorizontalSpeed > 0.35f)
            {
                float speedNorm = Mathf.Clamp01(_motor.HorizontalSpeed / 6f);
                _bobPhase += dt * _bobFrequency * Mathf.Lerp(0.75f, 1.35f, speedNorm);
                bobOffset.x = Mathf.Cos(_bobPhase * 0.5f) * _bobAmplitudeX * speedNorm;
                bobOffset.y = Mathf.Sin(_bobPhase) * _bobAmplitudeY * speedNorm;
            }
            else
            {
                _bobPhase = 0f;
            }

            transform.localPosition = new Vector3(bobOffset.x, _eyeHeight + bobOffset.y + _landingDip, 0f);
            transform.localRotation = Quaternion.Euler(_pitch + _punchAngles.x, _punchAngles.y, _punchAngles.z);

            // FOV spring
            if (_camera != null)
            {
                float fovErr = _fovOffset - _targetChargeFov;
                float fovAccel = (-140f * fovErr) - (16f * _fovVel);
                _fovVel += fovAccel * dt;
                _fovOffset += _fovVel * dt;
                _camera.fieldOfView = Mathf.Clamp(_baseFov + _fovOffset, 50f, 105f);
            }
        }
    }
}