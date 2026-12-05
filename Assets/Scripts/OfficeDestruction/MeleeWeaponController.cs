using System;
using System.Collections.Generic;
using Player;
using UnityEngine;

namespace OfficeDestruction
{
    public sealed class MeleeWeaponController : MonoBehaviour
    {
        private enum SwingState : byte { Idle, Windup, ActiveSwing, FollowThrough, RecoilBounce, Recovery }
        private enum SwingStyle : byte { RightToLeft, LeftToRight, Overhead }

        [Header("Data")]
        [SerializeField] private MeleeWeaponProfile _profile;

        [Header("Prefab References")]
        [SerializeField] private Transform _weaponPivot;
        [SerializeField] private Transform _headAnchor;

        [Header("Event Channels (Optional Cross-Prefab Broadcasts)")]
        [SerializeField] private MeleeHitEventChannelSO _onHitChannel;
        [SerializeField] private SwingStartedEventChannelSO _onSwingChannel;

        // Intra-prefab C# events (consumed by PlayerFeedbackBridge / Viewmodel VFX)
        public event Action<float> OnChargeChanged;
        public event Action<SwingStartedEvent> OnSwingStarted;
        public event Action<MeleeHitEvent> OnHitLanded;

        public bool IsIdle => _state == SwingState.Idle;

        private PlayerInputSource _input;
        private Transform _aimOrigin;
        private Transform _ownerRoot;

        private SwingState _state = SwingState.Idle;
        private SwingStyle _style = SwingStyle.RightToLeft;
        private bool _nextFlipped;

        private float _stateTimer;
        private float _chargeTimer;
        private float _chargeFactor;
        private float _lastReportedCharge = -1f;
        private float _comboTimer;
        private float _hitstopTimer;
        private float _remainingImpulse;

        private bool _hasPrevHeadPos;
        private Vector3 _prevHeadWorldPos;
        private Vector3 _swayOffset;

        private Vector3 _startPos;
        private Quaternion _startRot;
        private Vector3 _recoilTargetPos;
        private Quaternion _recoilTargetRot;

        private readonly RaycastHit[] _sweepBuffer = new RaycastHit[16];
        private readonly HashSet<EntityId> _hitColliderIds = new HashSet<EntityId>(16);

        private void Awake()
        {
            if (_weaponPivot == null) _weaponPivot = transform;
            if (_ownerRoot == null) _ownerRoot = transform.root;
            if (_input == null) _input = GetComponentInParent<PlayerInputSource>();

            if (_aimOrigin == null)
            {
                var cam = GetComponentInParent<Camera>();
                _aimOrigin = cam != null ? cam.transform : transform.parent;
            }

            if (_profile != null)
                ApplyPose(_profile.RestPose.Position, _profile.RestPose.Rotation);
        }

        private void OnDisable()
        {
            ResetState();
        }

        /// <summary>
        /// Explicit injection hook when equipping weapon prefabs dynamically at runtime.
        /// Safe to call while the weapon GameObject is inactive.
        /// </summary>
        public void Equip(PlayerInputSource input, Transform aimOrigin, Transform ownerRoot)
        {
            if (_weaponPivot == null) _weaponPivot = transform;
            _input = input;
            _aimOrigin = aimOrigin;
            _ownerRoot = ownerRoot;
            ResetState();
        }

        public void ResetState()
        {
            _state = SwingState.Idle;
            _stateTimer = 0f;
            _chargeTimer = 0f;
            _chargeFactor = 0f;
            _comboTimer = 0f;
            _hitstopTimer = 0f;
            _remainingImpulse = 0f;
            _nextFlipped = false;
            _hasPrevHeadPos = false;
            _swayOffset = Vector3.zero;
            _hitColliderIds.Clear();

            ReportCharge(0f);

            if (_weaponPivot != null && _profile != null)
                ApplyPose(_profile.RestPose.Position, _profile.RestPose.Rotation);
        }

        private void Update()
        {
            if (_profile == null || _input == null) return;
            float dt = Time.deltaTime;
            if (dt <= 1e-6f) return;

            if (_hitstopTimer > 0f)
            {
                _hitstopTimer -= dt;
                _weaponPivot.localPosition += UnityEngine.Random.insideUnitSphere * (0.008f * dt * 45f);
                return;
            }

            PlayerInputFrame inp = _input.Current;
            if (_comboTimer > 0f)
            {
                _comboTimer -= dt;
                if (_comboTimer <= 0f) _nextFlipped = false;
            }

            UpdateSway(in inp, dt);

            switch (_state)
            {
                case SwingState.Idle: TickIdle(in inp); break;
                case SwingState.Windup: TickWindup(in inp, dt); break;
                case SwingState.ActiveSwing: TickActiveSwing(dt); break;
                case SwingState.FollowThrough: TickFollowThrough(dt); break;
                case SwingState.RecoilBounce: TickRecoilBounce(dt); break;
                case SwingState.Recovery: TickRecovery(in inp, dt); break;
            }
        }

        private void TickIdle(in PlayerInputFrame inp)
        {
            ReportCharge(0f);
            ApplyPose(_profile.RestPose.Position + _swayOffset, _profile.RestPose.Rotation);

            if (inp.PrimaryPressed)
                BeginWindup(_nextFlipped ? SwingStyle.LeftToRight : SwingStyle.RightToLeft);
            else if (inp.SecondaryPressed)
                BeginWindup(SwingStyle.Overhead);
        }

        private void BeginWindup(SwingStyle style)
        {
            _style = style;
            _state = SwingState.Windup;
            _stateTimer = 0f;
            _chargeTimer = 0f;
            _chargeFactor = 0f;
            CaptureStartPose();
        }

        private void TickWindup(in PlayerInputFrame inp, float dt)
        {
            _stateTimer += dt;
            bool holding = _style == SwingStyle.Overhead ? inp.SecondaryHeld : inp.PrimaryHeld;

            if (holding)
            {
                _chargeTimer = Mathf.Min(_chargeTimer + dt, _profile.MaxChargeTime);
                _chargeFactor = Mathf.Clamp01((_chargeTimer - _profile.WindupDuration * 0.5f) / Mathf.Max(0.05f, _profile.MaxChargeTime));
            }

            ReportCharge(_chargeFactor);

            float t = SmoothStep(Mathf.Clamp01(_stateTimer / _profile.WindupDuration));
            WeaponPose wp = GetWindup(_style);

            Vector3 chargePull = new Vector3(0f, _style == SwingStyle.Overhead ? 0.08f : 0f, -0.10f) * _chargeFactor;
            Vector3 tremble = _chargeFactor > 0.75f
                ? UnityEngine.Random.insideUnitSphere * (0.004f * (_chargeFactor - 0.75f) * 4f)
                : Vector3.zero;

            Vector3 pos = Vector3.LerpUnclamped(_startPos, wp.Position + chargePull, t) + _swayOffset * 0.4f + tremble;
            Quaternion rot = Quaternion.SlerpUnclamped(_startRot, wp.Rotation, t);
            ApplyPose(pos, rot);

            if (_stateTimer >= _profile.WindupDuration && !holding)
                BeginActiveSwing();
        }

        private void BeginActiveSwing()
        {
            _state = SwingState.ActiveSwing;
            _stateTimer = 0f;
            _hitColliderIds.Clear();

            _remainingImpulse = _style == SwingStyle.Overhead
                ? Mathf.Lerp(_profile.QuickOverheadImpulse, _profile.ChargedOverheadImpulse, _chargeFactor)
                : Mathf.Lerp(_profile.QuickHorizontalImpulse, _profile.ChargedHorizontalImpulse, _chargeFactor);

            CaptureStartPose();
            ReportCharge(0f);

            var swingEvt = new SwingStartedEvent(_chargeFactor, GetDirectionSign(_style), _style == SwingStyle.Overhead);
            OnSwingStarted?.Invoke(swingEvt);
            if (_onSwingChannel != null) _onSwingChannel.Raise(in swingEvt);

            _prevHeadWorldPos = _headAnchor != null ? _headAnchor.position : _weaponPivot.position;
            _hasPrevHeadPos = true;
        }

        private void TickActiveSwing(float dt)
        {
            _stateTimer += dt;
            float duration = _profile.ActiveSwingDuration * Mathf.Lerp(1f, 0.85f, _chargeFactor);
            float t = Mathf.Clamp01(_stateTimer / duration);
            float curved = SmoothStep(t);

            WeaponPose apex = GetApex(_style);
            WeaponPose end = GetEnd(_style);

            EvaluateBezier(_startPos, _startRot, apex.Position, apex.Rotation, end.Position, end.Rotation, curved,
                out Vector3 curPos, out Quaternion curRot);
            ApplyPose(curPos, curRot);

            if (PerformSweptHitCheck()) return;

            if (t >= 1f)
            {
                _state = SwingState.FollowThrough;
                _stateTimer = 0f;
                CaptureStartPose();
                _hasPrevHeadPos = false;
            }
        }

        private bool PerformSweptHitCheck()
        {
            if (_headAnchor == null || _remainingImpulse < 2f) return false;

            Vector3 currentHeadPos = _headAnchor.position;
            if (!_hasPrevHeadPos)
            {
                _prevHeadWorldPos = currentHeadPos;
                _hasPrevHeadPos = true;
                return false;
            }

            Vector3 delta = currentHeadPos - _prevHeadWorldPos;
            float dist = delta.magnitude;
            if (dist < 1e-4f) return false;

            Vector3 sweepDir = delta / dist;
            Transform aim = _aimOrigin != null ? _aimOrigin : transform;

            int hitCount = Physics.SphereCastNonAlloc(
                _prevHeadWorldPos, _profile.HeadSweepRadius, sweepDir, _sweepBuffer, dist, _profile.HitMask, QueryTriggerInteraction.Ignore);

            if (hitCount == 0 && _stateTimer >= _profile.ActiveSwingDuration * 0.25f && _stateTimer <= _profile.ActiveSwingDuration * 0.78f)
            {
                hitCount = Physics.SphereCastNonAlloc(
                    aim.position, _profile.HeadSweepRadius * 0.85f, aim.forward, _sweepBuffer, _profile.MaxCrosshairReach, _profile.HitMask, QueryTriggerInteraction.Ignore);
            }

            _prevHeadWorldPos = currentHeadPos;
            if (hitCount <= 0) return false;

            SortHitsByDistance(_sweepBuffer, hitCount);
            Vector3 strikeDir = (sweepDir * 0.55f + aim.forward * 0.45f).normalized;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = _sweepBuffer[i];
                Collider col = hit.collider;
                if (col == null || (_ownerRoot != null && col.transform.IsChildOf(_ownerRoot))) continue;
                if (!_hitColliderIds.Add(col.GetEntityId())) continue;

                Vector3 hitPoint = hit.point.sqrMagnitude > 1e-6f ? hit.point : col.ClosestPoint(currentHeadPos);
                Vector3 impulseVec = strikeDir * _remainingImpulse;
                var payload = new ImpactPayload(hitPoint, hit.normal, impulseVec, _ownerRoot != null ? _ownerRoot.gameObject : gameObject);

                ImpactResult result = DispatchImpact(col, in payload);

                float strength = Mathf.Clamp01(_remainingImpulse / Mathf.Max(1f, _profile.ChargedHorizontalImpulse));
                _hitstopTimer = _profile.WeaponHitstopDuration * Mathf.Lerp(0.65f, 1.35f, strength);

                var hitEvt = new MeleeHitEvent(hitPoint, hit.normal, impulseVec, result, GetDirectionSign(_style));
                OnHitLanded?.Invoke(hitEvt);
                if (_onHitChannel != null) _onHitChannel.Raise(in hitEvt);

                if (result.CleavedThrough)
                {
                    _remainingImpulse *= _profile.CleaveImpulseRetention;
                    if (_remainingImpulse < 6f) break;
                }
                else
                {
                    BeginRecoilBounce();
                    return true;
                }
            }

            return false;
        }

        private static ImpactResult DispatchImpact(Collider col, in ImpactPayload payload)
        {
            // Pure interface dispatch: zero knowledge of CompoundPropAssembly, Debris, or Fracture
            if (col.TryGetComponent(out IImpactReceiver receiver))
                return receiver.ReceiveImpact(in payload);

            IImpactReceiver parentReceiver = col.GetComponentInParent<IImpactReceiver>();
            if (parentReceiver != null)
                return parentReceiver.ReceiveImpact(in payload);

            // Fallback for plain dynamic Rigidbodies without a receiver component
            Rigidbody rb = col.attachedRigidbody;
            if (rb != null && !rb.isKinematic)
            {
                rb.AddForceAtPosition(payload.Impulse, payload.Point, ForceMode.Impulse);
                return new ImpactResult(cleavedThrough: rb.mass <= 8f, shattered: false, ImpactSurfaceType.GenericSolid);
            }

            return new ImpactResult(cleavedThrough: false, shattered: false, ImpactSurfaceType.GenericSolid);
        }

        private void BeginRecoilBounce()
        {
            _state = SwingState.RecoilBounce;
            _stateTimer = 0f;
            _hasPrevHeadPos = false;
            CaptureStartPose();

            WeaponPose wp = GetWindup(_style);
            _recoilTargetPos = Vector3.LerpUnclamped(_startPos, wp.Position, 0.35f);
            _recoilTargetRot = Quaternion.SlerpUnclamped(_startRot, wp.Rotation, 0.35f);
        }

        private void TickFollowThrough(float dt)
        {
            _stateTimer += dt;
            float t = SmoothStep(Mathf.Clamp01(_stateTimer / _profile.FollowThroughDuration));
            WeaponPose end = GetEnd(_style);
            ApplyPose(Vector3.LerpUnclamped(_startPos, end.Position, t), Quaternion.SlerpUnclamped(_startRot, end.Rotation, t));
            if (t >= 1f) EnterRecovery();
        }

        private void TickRecoilBounce(float dt)
        {
            _stateTimer += dt;
            float t = SmoothStep(Mathf.Clamp01(_stateTimer / _profile.RecoilDuration));
            ApplyPose(Vector3.LerpUnclamped(_startPos, _recoilTargetPos, t), Quaternion.SlerpUnclamped(_startRot, _recoilTargetRot, t));
            if (t >= 1f) EnterRecovery();
        }

        private void EnterRecovery()
        {
            _state = SwingState.Recovery;
            _stateTimer = 0f;
            CaptureStartPose();

            if (_style != SwingStyle.Overhead)
            {
                _nextFlipped = !_nextFlipped;
                _comboTimer = _profile.ComboResetWindow;
            }
        }

        private void TickRecovery(in PlayerInputFrame inp, float dt)
        {
            _stateTimer += dt;
            float t = SmoothStep(Mathf.Clamp01(_stateTimer / _profile.RecoveryDuration));
            ApplyPose(
                Vector3.LerpUnclamped(_startPos, _profile.RestPose.Position, t) + _swayOffset * t,
                Quaternion.SlerpUnclamped(_startRot, _profile.RestPose.Rotation, t));

            if (t >= 0.65f)
            {
                if (inp.PrimaryPressed) { BeginWindup(_nextFlipped ? SwingStyle.LeftToRight : SwingStyle.RightToLeft); return; }
                if (inp.SecondaryPressed) { BeginWindup(SwingStyle.Overhead); return; }
            }

            if (t >= 1f) _state = SwingState.Idle;
        }

        private void UpdateSway(in PlayerInputFrame inp, float dt)
        {
            Vector3 target = new Vector3(
                Mathf.Clamp(-inp.LookDelta.x * _profile.SwayAmount, -0.045f, 0.045f),
                Mathf.Clamp(-inp.LookDelta.y * _profile.SwayAmount, -0.045f, 0.045f),
                0f);
            _swayOffset = Vector3.Lerp(_swayOffset, target, 1f - Mathf.Exp(-_profile.SwaySmooth * dt));
        }

        private void ReportCharge(float value)
        {
            if (Mathf.Approximately(_lastReportedCharge, value)) return;
            _lastReportedCharge = value;
            OnChargeChanged?.Invoke(value);
        }

        private void CaptureStartPose()
        {
            _startPos = _weaponPivot.localPosition;
            _startRot = _weaponPivot.localRotation;
        }

        private void ApplyPose(Vector3 pos, Quaternion rot)
        {
            _weaponPivot.localPosition = pos;
            _weaponPivot.localRotation = rot;
        }

        private WeaponPose GetWindup(SwingStyle s) => s switch
        {
            SwingStyle.LeftToRight => _profile.LeftToRightWindup,
            SwingStyle.Overhead => _profile.OverheadWindup,
            _ => _profile.RightToLeftWindup
        };

        private WeaponPose GetApex(SwingStyle s) => s switch
        {
            SwingStyle.LeftToRight => _profile.LeftToRightApex,
            SwingStyle.Overhead => _profile.OverheadApex,
            _ => _profile.RightToLeftApex
        };

        private WeaponPose GetEnd(SwingStyle s) => s switch
        {
            SwingStyle.LeftToRight => _profile.LeftToRightEnd,
            SwingStyle.Overhead => _profile.OverheadEnd,
            _ => _profile.RightToLeftEnd
        };

        private static int GetDirectionSign(SwingStyle s) => s switch
        {
            SwingStyle.RightToLeft => 1,
            SwingStyle.LeftToRight => -1,
            _ => 0
        };

        private static void EvaluateBezier(
            Vector3 p0, Quaternion r0, Vector3 p1, Quaternion r1, Vector3 p2, Quaternion r2, float t,
            out Vector3 pos, out Quaternion rot)
        {
            float u = 1f - t;
            pos = (u * u) * p0 + (2f * u * t) * p1 + (t * t) * p2;
            rot = Quaternion.SlerpUnclamped(Quaternion.SlerpUnclamped(r0, r1, t), Quaternion.SlerpUnclamped(r1, r2, t), t);
        }

        private static float SmoothStep(float x) => x * x * (3f - 2f * x);

        private static void SortHitsByDistance(RaycastHit[] hits, int count)
        {
            for (int i = 1; i < count; i++)
            {
                RaycastHit key = hits[i];
                int j = i - 1;
                while (j >= 0 && hits[j].distance > key.distance) { hits[j + 1] = hits[j]; j--; }
                hits[j + 1] = key;
            }
        }
    }
}