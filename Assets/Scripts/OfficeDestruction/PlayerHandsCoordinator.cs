using System;
using OfficeDestruction;
using UnityEngine;

namespace Player
{
    public sealed class PlayerHandsCoordinator : MonoBehaviour
    {
        [Serializable]
        public struct WeaponSlot
        {
            [Range(1, 3)] public int SlotKey;
            public MeleeWeaponController Weapon;
        }

        [Header("Dependencies")]
        [SerializeField] private PlayerInputSource _input;
        [SerializeField] private FirstPersonMotor _motor;
        [SerializeField] private FirstPersonCameraRig _cameraRig;
        [SerializeField] private PhysicsGrabController _grabController;

        [Header("Weapon Slots")]
        [SerializeField] private WeaponSlot[] _weaponSlots;
        [SerializeField] private bool _startUnarmed = true;
        [SerializeField] private bool _toggleSameSlotToHolster = true;
        [SerializeField] private bool _reEquipWeaponAfterDrop = false;

        [Header("Movement Speed Arbitration")]
        [Tooltip("Disable if another bridge (e.g. PlayerFeedbackBridge) already writes Motor.SpeedMultiplier.")]
        [SerializeField] private bool _driveMotorSpeedMultiplier = true;
        [SerializeField] private float _minWeaponChargeSpeedMultiplier = 0.72f;

        private int _activeSlotIndex = -1;
        private int _stashedSlotIndex = -1;
        private float _weaponChargeSpeedMultiplier = 1f;

        public bool IsUnarmed => _activeSlotIndex < 0;
        public MeleeWeaponController ActiveWeapon =>
            _activeSlotIndex >= 0 ? _weaponSlots[_activeSlotIndex].Weapon : null;

        private void Awake()
        {
            if (_input == null) _input = GetComponentInParent<PlayerInputSource>();
            if (_motor == null) _motor = GetComponentInParent<FirstPersonMotor>();
            if (_cameraRig == null) _cameraRig = GetComponentInChildren<FirstPersonCameraRig>();
            if (_grabController == null) _grabController = GetComponentInChildren<PhysicsGrabController>();
        }

        private void Start()
        {
            Transform aimOrigin = _cameraRig != null && _cameraRig.Cam != null
                ? _cameraRig.Cam.transform
                : transform;

            for (int i = 0; i < _weaponSlots.Length; i++)
            {
                MeleeWeaponController weapon = _weaponSlots[i].Weapon;
                if (weapon == null) continue;

                weapon.Equip(_input, aimOrigin, transform.root);
                weapon.OnChargeChanged += HandleWeaponChargeChanged;
                weapon.gameObject.SetActive(false);
            }

            if (_grabController != null)
            {
                _grabController.OnObjectGrabbed += HandleObjectGrabbed;
                _grabController.OnObjectReleased += HandleObjectReleased;
            }

            if (!_startUnarmed && _weaponSlots.Length > 0)
                EquipSlotIndex(0);
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _weaponSlots.Length; i++)
            {
                if (_weaponSlots[i].Weapon != null)
                    _weaponSlots[i].Weapon.OnChargeChanged -= HandleWeaponChargeChanged;
            }

            if (_grabController != null)
            {
                _grabController.OnObjectGrabbed -= HandleObjectGrabbed;
                _grabController.OnObjectReleased -= HandleObjectReleased;
            }
        }

        private void Update()
        {
            if (_input == null) return;
            PlayerInputFrame inp = _input.Current;

            if (inp.HolsterPressed)
            {
                _stashedSlotIndex = -1;
                HolsterActiveWeapon();
            }
            else if (inp.SlotPressed > 0)
            {
                HandleSlotRequest(inp.SlotPressed);
            }

            if (_driveMotorSpeedMultiplier && _motor != null)
            {
                float carryMult = _grabController != null ? _grabController.CarrySpeedMultiplier : 1f;
                _motor.SpeedMultiplier = _weaponChargeSpeedMultiplier * carryMult;
            }
        }

        private void HandleSlotRequest(int slotKey)
        {
            int targetIdx = FindSlotIndex(slotKey);
            if (targetIdx < 0) return;

            if (targetIdx == _activeSlotIndex)
            {
                if (_toggleSameSlotToHolster)
                    HolsterActiveWeapon();
                return;
            }

            // Drop any held prop before drawing a weapon
            if (_grabController != null && _grabController.IsHolding)
                _grabController.ForceDrop();

            _stashedSlotIndex = -1;
            EquipSlotIndex(targetIdx);
        }

        private void EquipSlotIndex(int index)
        {
            if (_activeSlotIndex == index) return;

            HolsterActiveWeapon();

            MeleeWeaponController next = _weaponSlots[index].Weapon;
            if (next == null) return;

            _activeSlotIndex = index;
            next.gameObject.SetActive(true);
        }

        public void HolsterActiveWeapon()
        {
            if (_activeSlotIndex < 0) return;

            MeleeWeaponController current = _weaponSlots[_activeSlotIndex].Weapon;
            _activeSlotIndex = -1;
            _weaponChargeSpeedMultiplier = 1f;

            if (current != null)
                current.gameObject.SetActive(false);
        }

        private void HandleObjectGrabbed(IGrabbable _)
        {
            if (_activeSlotIndex < 0) return;

            _stashedSlotIndex = _reEquipWeaponAfterDrop ? _activeSlotIndex : -1;
            HolsterActiveWeapon();
        }

        private void HandleObjectReleased(IGrabbable _, bool __)
        {
            if (_reEquipWeaponAfterDrop && _stashedSlotIndex >= 0)
            {
                int restore = _stashedSlotIndex;
                _stashedSlotIndex = -1;
                EquipSlotIndex(restore);
            }
        }

        private void HandleWeaponChargeChanged(float chargeFactor)
        {
            _weaponChargeSpeedMultiplier = Mathf.Lerp(1f, _minWeaponChargeSpeedMultiplier, chargeFactor);
        }

        private int FindSlotIndex(int slotKey)
        {
            for (int i = 0; i < _weaponSlots.Length; i++)
            {
                if (_weaponSlots[i].SlotKey == slotKey && _weaponSlots[i].Weapon != null)
                    return i;
            }
            return -1;
        }
    }
}