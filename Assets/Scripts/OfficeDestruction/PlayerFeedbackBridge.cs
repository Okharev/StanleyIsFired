using Player;
using UnityEngine;

namespace OfficeDestruction
{
    public sealed class PlayerFeedbackBridge : MonoBehaviour
    {
        [Header("Local Player References")]
        [SerializeField] private FirstPersonMotor _motor;
        [SerializeField] private FirstPersonCameraRig _cameraRig;
        [SerializeField] private MeleeWeaponController _activeWeapon;

        [Header("Tuning")]
        [SerializeField] private float _minChargeSpeedMult = 0.72f;
        [SerializeField] private float _referenceHeavyImpulse = 55f;

        private void OnEnable()
        {
            if (_activeWeapon != null) Subscribe(_activeWeapon);
        }

        private void OnDisable()
        {
            if (_activeWeapon != null) Unsubscribe(_activeWeapon);
        }

        public void SetActiveWeapon(MeleeWeaponController weapon)
        {
            if (_activeWeapon != null) Unsubscribe(_activeWeapon);
            _activeWeapon = weapon;
            if (isActiveAndEnabled && _activeWeapon != null) Subscribe(_activeWeapon);
        }

        private void Subscribe(MeleeWeaponController w)
        {
            w.OnChargeChanged += HandleChargeChanged;
            w.OnSwingStarted += HandleSwingStarted;
            w.OnHitLanded += HandleHitLanded;
        }

        private void Unsubscribe(MeleeWeaponController w)
        {
            w.OnChargeChanged -= HandleChargeChanged;
            w.OnSwingStarted -= HandleSwingStarted;
            w.OnHitLanded -= HandleHitLanded;
        }

        private void HandleChargeChanged(float charge01)
        {
            if (_motor != null)
                _motor.SpeedMultiplier = charge01 > 0.01f ? Mathf.Lerp(0.92f, _minChargeSpeedMult, charge01) : 1f;

            if (_cameraRig != null)
                _cameraRig.SetChargeZoom(charge01);
        }

        private void HandleSwingStarted(SwingStartedEvent evt)
        {
            if (_cameraRig == null) return;

            Vector3 kick = evt.IsOverhead
                ? new Vector3(14f, 0f, 0f)
                : new Vector3(4f, -12f * evt.SwingDirectionSign, 6f * evt.SwingDirectionSign);

            _cameraRig.AddImpactPunch(kick * Mathf.Lerp(0.6f, 1.3f, evt.ChargeNormalized), Mathf.Lerp(2f, 6f, evt.ChargeNormalized));
        }

        private void HandleHitLanded(MeleeHitEvent evt)
        {
            if (_cameraRig == null) return;

            float strength = Mathf.Clamp01(evt.Impulse.magnitude / _referenceHeavyImpulse);
            float dir = evt.SwingDirectionSign != 0 ? evt.SwingDirectionSign : 1f;

            Vector3 punch = evt.Result.CleavedThrough
                ? new Vector3(-28f * strength, 24f * dir * strength, 18f * dir * strength)
                : new Vector3(-42f * strength, -18f * dir * strength, -28f * dir * strength);

            _cameraRig.AddImpactPunch(punch, evt.Result.CleavedThrough ? 12f * strength : -8f * strength);
        }
    }
}