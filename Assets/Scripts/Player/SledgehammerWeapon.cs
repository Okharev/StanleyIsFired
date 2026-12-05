using System.Collections.Generic;
using OfficeDestruction;
using UnityEngine;

namespace Player
{
    public sealed class SledgehammerWeapon : MonoBehaviour
    {
        private enum SwingState : byte
        {
            Idle,
            Windup,
            ActiveSwing,
            FollowThrough,
            RecoilBounce,
            Recovery
        }

        private enum SwingStyle : byte
        {
            HorizontalRightToLeft,
            HorizontalLeftToRight,
            OverheadSlam
        }

        private readonly struct SwingPose
        {
            public readonly Vector3 Pos;
            public readonly Quaternion Rot;

            public SwingPose(Vector3 pos, Vector3 euler)
            {
                Pos = pos;
                Rot = Quaternion.Euler(euler);
            }
        }

        [Header("Dependencies")]
        [SerializeField] private PlayerInputSource _input;
        [SerializeField] private FirstPersonMotor _motor;
        [SerializeField] private FirstPersonCameraRig _cameraRig;
        [SerializeField] private Transform _weaponPivot;  // Animated root of the hammer
        [SerializeField] private Transform _headAnchor;   // Point at the steel hammer head for swept hit detection

        [Header("Strike Force (N*s)")]
        [SerializeField] private float _quickHorizontalImpulse = 26f;
        [SerializeField] private float _chargedHorizontalImpulse = 58f;
        [SerializeField] private float _quickOverheadImpulse = 34f;
        [SerializeField] private float _chargedOverheadImpulse = 72f;
        [SerializeField] private float _maxChargeTime = 0.65f;
        [Range(0f, 1f)]
        [SerializeField] private float _cleaveImpulseRetention = 0.72f; // Remaining force after smashing through a limb

        [Header("Swing Timing (Seconds)")]
        [SerializeField] private float _windupDuration = 0.14f;
        [SerializeField] private float _activeSwingDuration = 0.11f;
        [SerializeField] private float _followThroughDuration = 0.10f;
        [SerializeField] private float _recoilDuration = 0.14f;
        [SerializeField] private float _recoveryDuration = 0.22f;
        [SerializeField] private float _comboResetWindow = 0.65f;
        [SerializeField] private float _weaponHitstopDuration = 0.036f;

        [Header("Hitbox Sweep")]
        [SerializeField] private float _headSweepRadius = 0.18f;
        [SerializeField] private float _maxCrosshairReach = 2.05f;
        [SerializeField] private LayerMask _hitMask = ~0;

        [Header("Idle Sway")]
        [SerializeField] private float _swayAmount = 0.014f;
        [SerializeField] private float _swaySmooth = 12f;

        // Static pose library (camera-relative WeaponMount local space)
        private static readonly SwingPose RestPose = new SwingPose(new Vector3(0.32f, -0.32f, 0.50f), new Vector3(10f, -16f, 6f));

        private static readonly SwingPose H_RL_Windup = new SwingPose(new Vector3(0.64f, -0.20f, 0.30f), new Vector3(-8f, 48f, -68f));
        private static readonly SwingPose H_RL_Apex   = new SwingPose(new Vector3(0.02f, -0.14f, 0.96f), new Vector3(14f, -12f, 78f));
        private static readonly SwingPose H_RL_End    = new SwingPose(new Vector3(-0.56f, -0.36f, 0.48f), new Vector3(22f, -72f, 96f));

        private static readonly SwingPose H_LR_Windup = new SwingPose(new Vector3(-0.54f, -0.22f, 0.30f), new Vector3(-10f, -52f, 72f));
        private static readonly SwingPose H_LR_Apex   = new SwingPose(new Vector3(-0.02f, -0.14f, 0.96f), new Vector3(14f, 12f, -78f));
        private static readonly SwingPose H_LR_End    = new SwingPose(new Vector3(0.62f, -0.34f, 0.48f), new Vector3(20f, 64f, -92f));

        private static readonly SwingPose OH_Windup   = new SwingPose(new Vector3(0.24f, 0.34f, 0.22f), new Vector3(-74f, -8f, 6f));
        private static readonly SwingPose OH_Apex     = new SwingPose(new Vector3(0.02f, -0.06f, 0.98f), new Vector3(52f, -4f, 2f));
        private static readonly SwingPose OH_End      = new SwingPose(new Vector3(0.02f, -0.48f, 0.62f), new Vector3(84f, -4f, 2f));

        private SwingState _state = SwingState.Idle;
        private SwingStyle _style = SwingStyle.HorizontalRightToLeft;
        private bool _nextHorizontalFlipped;

        private float _stateTimer;
        private float _chargeTimer;
        private float _chargeFactor;
        private float _comboTimer;
        private float _hitstopTimer;
        private float _remainingImpulse;
        private int _cleaveHitCount;

        private bool _hasPrevHeadPos;
        private Vector3 _prevHeadWorldPos;
        private Vector3 _swayOffset;

        private SwingPose _transitionStartPose;
        private SwingPose _recoilTargetPose;

        // Pre-allocated zero-GC sweep buffers
        private readonly RaycastHit[] _sweepBuffer = new RaycastHit[16];
        private readonly HashSet<EntityId> _hitColliderIds = new HashSet<EntityId>(16);

        public void Bind(
            PlayerInputSource input,
            FirstPersonMotor motor,
            FirstPersonCameraRig camRig,
            Transform weaponPivot,
            Transform headAnchor)
        {
            _input = input;
            _motor = motor;
            _cameraRig = camRig;
            _weaponPivot = weaponPivot;
            _headAnchor = headAnchor;
            if (_weaponPivot != null) ApplyPose(RestPose, Vector3.zero);
        }

        private void Start()
        {
            if (_weaponPivot != null) ApplyPose(RestPose, Vector3.zero);
        }

        private void Update()
        {
            if (_input == null || _weaponPivot == null) return;
            float dt = Time.deltaTime;
            if (dt <= 1e-6f) return;

            // Weapon-local hitstop: brief freeze + micro-vibration on impact without freezing camera look
            if (_hitstopTimer > 0f)
            {
                _hitstopTimer -= dt;
                Vector3 jitter = Random.insideUnitSphere * 0.008f;
                _weaponPivot.localPosition += jitter * (dt * 45f);
                return;
            }

            PlayerInputFrame inp = _input.Current;
            if (_comboTimer > 0f)
            {
                _comboTimer -= dt;
                if (_comboTimer <= 0f) _nextHorizontalFlipped = false;
            }

            UpdateIdleSway(dt);

            switch (_state)
            {
                case SwingState.Idle:
                    TickIdle(in inp);
                    break;
                case SwingState.Windup:
                    TickWindup(in inp, dt);
                    break;
                case SwingState.ActiveSwing:
                    TickActiveSwing(dt);
                    break;
                case SwingState.FollowThrough:
                    TickFollowThrough(dt);
                    break;
                case SwingState.RecoilBounce:
                    TickRecoilBounce(dt);
                    break;
                case SwingState.Recovery:
                    TickRecovery(in inp, dt);
                    break;
            }
        }

        private void TickIdle(in PlayerInputFrame inp)
        {
            if (_motor != null) _motor.SpeedMultiplier = 1f;
            if (_cameraRig != null) _cameraRig.SetChargeZoom(0f);

            ApplyPose(RestPose, _swayOffset);

            if (inp.PrimaryPressed)
            {
                BeginWindup(_nextHorizontalFlipped ? SwingStyle.HorizontalLeftToRight : SwingStyle.HorizontalRightToLeft);
            }
            else if (inp.SecondaryPressed)
            {
                BeginWindup(SwingStyle.OverheadSlam);
            }
        }

        private void BeginWindup(SwingStyle style)
        {
            _style = style;
            _state = SwingState.Windup;
            _stateTimer = 0f;
            _chargeTimer = 0f;
            _chargeFactor = 0f;
            _transitionStartPose = CaptureCurrentPose();
        }

        private void TickWindup(in PlayerInputFrame inp, float dt)
        {
            _stateTimer += dt;
            bool holding = _style == SwingStyle.OverheadSlam ? inp.SecondaryHeld : inp.PrimaryHeld;

            if (holding)
            {
                _chargeTimer = Mathf.Min(_chargeTimer + dt, _maxChargeTime);
                _chargeFactor = Mathf.Clamp01((_chargeTimer - _windupDuration * 0.5f) / Mathf.Max(0.05f, _maxChargeTime));
            }

            if (_motor != null) _motor.SpeedMultiplier = Mathf.Lerp(0.92f, 0.72f, _chargeFactor);
            if (_cameraRig != null) _cameraRig.SetChargeZoom(_chargeFactor);

            float windupT = SmoothStep(Mathf.Clamp01(_stateTimer / _windupDuration));
            SwingPose windupPose = GetWindupPose(_style);

            // Extra pull-back + subtle tension tremble while holding a full charge
            Vector3 chargePull = new Vector3(0f, _style == SwingStyle.OverheadSlam ? 0.08f : 0f, -0.10f) * _chargeFactor;
            Vector3 chargeTremble = _chargeFactor > 0.75f
                ? Random.insideUnitSphere * (0.004f * (_chargeFactor - 0.75f) * 4f)
                : Vector3.zero;

            SwingPose target = new SwingPose(windupPose.Pos + chargePull, windupPose.Rot.eulerAngles);
            ApplyPose(LerpPose(_transitionStartPose, target, windupT), _swayOffset * 0.4f + chargeTremble);

            // Release swing once minimum windup finishes and button is released (or auto-hold until released)
            if (_stateTimer >= _windupDuration && !holding)
            {
                BeginActiveSwing();
            }
        }

        private void BeginActiveSwing()
        {
            _state = SwingState.ActiveSwing;
            _stateTimer = 0f;
            _cleaveHitCount = 0;
            _hitColliderIds.Clear();

            float baseImp = _style == SwingStyle.OverheadSlam
                ? Mathf.Lerp(_quickOverheadImpulse, _chargedOverheadImpulse, _chargeFactor)
                : Mathf.Lerp(_quickHorizontalImpulse, _chargedHorizontalImpulse, _chargeFactor);

            _remainingImpulse = baseImp;
            _transitionStartPose = CaptureCurrentPose();

            if (_motor != null) _motor.SpeedMultiplier = 1f;
            if (_cameraRig != null)
            {
                _cameraRig.SetChargeZoom(0f);
                // Subtle forward anticipation kick when committing to a heavy swing
                Vector3 swingKick = _style switch
                {
                    SwingStyle.HorizontalRightToLeft => new Vector3(4f, -12f, 6f),
                    SwingStyle.HorizontalLeftToRight => new Vector3(4f, 12f, -6f),
                    _ => new Vector3(14f, 0f, 0f)
                };
                _cameraRig.AddImpactPunch(swingKick * Mathf.Lerp(0.6f, 1.3f, _chargeFactor), Mathf.Lerp(2f, 6f, _chargeFactor));
            }

            _prevHeadWorldPos = _headAnchor != null ? _headAnchor.position : _weaponPivot.position;
            _hasPrevHeadPos = true;
        }

        private void TickActiveSwing(float dt)
        {
            _stateTimer += dt;
            float duration = _activeSwingDuration * Mathf.Lerp(1.0f, 0.85f, _chargeFactor);
            float t = Mathf.Clamp01(_stateTimer / duration);

            // Fast snap curve: accelerates rapidly through the middle apex
            float curvedT = t * t * (3f - 2f * t);
            SwingPose apex = GetApexPose(_style);
            SwingPose end = GetEndPose(_style);

            SwingPose cur = EvaluateQuadraticBezier(_transitionStartPose, apex, end, curvedT);
            ApplyPose(cur, Vector3.zero);

            bool bounced = PerformSweptHitCheck();
            if (bounced) return;

            if (t >= 1f)
            {
                _state = SwingState.FollowThrough;
                _stateTimer = 0f;
                _transitionStartPose = cur;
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

            Vector3 sweepDelta = currentHeadPos - _prevHeadWorldPos;
            float sweepDist = sweepDelta.magnitude;
            if (sweepDist < 1e-4f) return false;

            Vector3 sweepDir = sweepDelta / sweepDist;
            Transform camT = _cameraRig != null && _cameraRig.Cam != null ? _cameraRig.Cam.transform : transform;

            // 1. Primary sweep along the actual 3D hammer head arc
            int hitCount = Physics.SphereCastNonAlloc(
                _prevHeadWorldPos,
                _headSweepRadius,
                sweepDir,
                _sweepBuffer,
                sweepDist,
                _hitMask,
                QueryTriggerInteraction.Ignore);

            // 2. Fallback center-aim probe near the apex so crosshair-aligned targets always connect cleanly
            if (hitCount == 0 && _stateTimer >= _activeSwingDuration * 0.25f && _stateTimer <= _activeSwingDuration * 0.78f)
            {
                hitCount = Physics.SphereCastNonAlloc(
                    camT.position,
                    _headSweepRadius * 0.85f,
                    camT.forward,
                    _sweepBuffer,
                    _maxCrosshairReach,
                    _hitMask,
                    QueryTriggerInteraction.Ignore);
            }

            _prevHeadWorldPos = currentHeadPos;
            if (hitCount <= 0) return false;

            SortHitsByDistance(_sweepBuffer, hitCount);

            // Blend swing tangent (55%) + camera forward (45%) so horizontal swings shear legs sideways
            Vector3 strikeDir = (sweepDir * 0.55f + camT.forward * 0.45f).normalized;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = _sweepBuffer[i];
                Collider col = hit.collider;
                if (col == null) continue;
                if (col.transform.IsChildOf(transform.root)) continue; // Ignore player's own CharacterController

                EntityId colId = col.GetEntityId();
                if (!_hitColliderIds.Add(colId)) continue;

                Vector3 hitPoint = hit.point.sqrMagnitude > 1e-6f ? hit.point : col.ClosestPoint(currentHeadPos);
                bool cleavedThrough = DeliverImpact(col, hitPoint, hit.normal, strikeDir * _remainingImpulse);

                TriggerImpactFeedback(cleavedThrough, _remainingImpulse);

                if (cleavedThrough)
                {
                    _cleaveHitCount++;
                    _remainingImpulse *= _cleaveImpulseRetention;
                    if (_remainingImpulse < 6f) break;
                }
                else
                {
                    // Hit solid wall or heavy unbroken part -> recoil bounce back
                    BeginRecoilBounce();
                    return true;
                }
            }

            return false;
        }

        private bool DeliverImpact(Collider col, Vector3 hitPoint, Vector3 hitNormal, Vector3 impulse)
        {
            // 0. Generic IImpactReceiver (NPCs, FractureImpactAdapter, BreakablePartProxy, DebrisShardProxy, etc.)
            if (col.TryGetComponent(out IImpactReceiver receiver) ||
                (receiver = col.GetComponentInParent<IImpactReceiver>()) != null)
            {
                var payload = new ImpactPayload(hitPoint, hitNormal, impulse, transform.root.gameObject);
                return receiver.ReceiveImpact(in payload).CleavedThrough;
            }

            // 1. Compound destructible assembly part
            if (col.TryGetComponent(out BreakablePartProxy partProxy) && partProxy.Assembly != null)
            {
                partProxy.Assembly.ApplyDirectHit(partProxy.PartIndex, hitPoint, impulse);
                // If collider disabled/deactivated, the part snapped or shattered -> cleave through!
                return !col.enabled || !col.gameObject.activeInHierarchy;
            }

            // 2. Intact floor debris limb (secondary Voronoi splintering)
            if (col.TryGetComponent(out DebrisShardProxy debrisProxy))
            {
                // debrisProxy.ApplyDirectHit(hitPoint, impulse);
                return !col.enabled || !col.gameObject.activeInHierarchy;
            }

            // 3. Standalone Fracture component compatibility
            Fracture standalone = col.GetComponentInParent<Fracture>();
            if (standalone != null && !standalone.IsFractured)
            {
                standalone.ApplyPhysicalImpact(hitPoint, impulse.normalized, impulse.magnitude, impactor: null, applySubThresholdKnock: true);
                return standalone.IsFractured;
            }

            // 4. Generic dynamic Rigidbody
            Rigidbody rb = col.attachedRigidbody;
            if (rb != null && !rb.isKinematic)
            {
                rb.AddForceAtPosition(impulse, hitPoint, ForceMode.Impulse);
                return rb.mass <= 8f; // Cleave past light loose objects, bounce off heavy boulders
            }

            // 5. Static world wall / floor
            return false;
        }

        private void TriggerImpactFeedback(bool cleavedThrough, float deliveredImpulse)
        {
            float strength = Mathf.Clamp01(deliveredImpulse / 55f);
            _hitstopTimer = _weaponHitstopDuration * Mathf.Lerp(0.65f, 1.35f, strength);

            if (_cameraRig != null)
            {
                float dirSign = _style == SwingStyle.HorizontalLeftToRight ? -1f : 1f;
                Vector3 punch = cleavedThrough
                    ? new Vector3(-28f * strength, 24f * dirSign * strength, 18f * dirSign * strength)
                    : new Vector3(-42f * strength, -18f * dirSign * strength, -28f * dirSign * strength);

                _cameraRig.AddImpactPunch(punch, cleavedThrough ? 12f * strength : -8f * strength);
            }
        }

        private void BeginRecoilBounce()
        {
            _state = SwingState.RecoilBounce;
            _stateTimer = 0f;
            _hasPrevHeadPos = false;
            _transitionStartPose = CaptureCurrentPose();

            // Pull back slightly along the incoming arc for a snappy solid clang bounce
            SwingPose windup = GetWindupPose(_style);
            _recoilTargetPose = LerpPose(_transitionStartPose, windup, 0.35f);
        }

        private void TickFollowThrough(float dt)
        {
            _stateTimer += dt;
            float t = SmoothStep(Mathf.Clamp01(_stateTimer / _followThroughDuration));
            SwingPose end = GetEndPose(_style);
            ApplyPose(LerpPose(_transitionStartPose, end, t), Vector3.zero);

            if (t >= 1f) EnterRecovery();
        }

        private void TickRecoilBounce(float dt)
        {
            _stateTimer += dt;
            float t = SmoothStep(Mathf.Clamp01(_stateTimer / _recoilDuration));
            ApplyPose(LerpPose(_transitionStartPose, _recoilTargetPose, t), Vector3.zero);

            if (t >= 1f) EnterRecovery();
        }

        private void EnterRecovery()
        {
            _state = SwingState.Recovery;
            _stateTimer = 0f;
            _transitionStartPose = CaptureCurrentPose();

            if (_style != SwingStyle.OverheadSlam)
            {
                _nextHorizontalFlipped = !_nextHorizontalFlipped;
                _comboTimer = _comboResetWindow;
            }
        }

        private void TickRecovery(in PlayerInputFrame inp, float dt)
        {
            _stateTimer += dt;
            float t = SmoothStep(Mathf.Clamp01(_stateTimer / _recoveryDuration));
            ApplyPose(LerpPose(_transitionStartPose, RestPose, t), _swayOffset * t);

            // Allow responsive combo chaining during the last 35% of recovery
            if (t >= 0.65f)
            {
                if (inp.PrimaryPressed)
                {
                    BeginWindup(_nextHorizontalFlipped ? SwingStyle.HorizontalLeftToRight : SwingStyle.HorizontalRightToLeft);
                    return;
                }
                if (inp.SecondaryPressed)
                {
                    BeginWindup(SwingStyle.OverheadSlam);
                    return;
                }
            }

            if (t >= 1f) _state = SwingState.Idle;
        }

        private void UpdateIdleSway(float dt)
        {
            if (_cameraRig == null) return;
            Vector2 look = _cameraRig.SmoothedLookDelta;
            Vector3 targetSway = new Vector3(
                Mathf.Clamp(-look.x * _swayAmount, -0.045f, 0.045f),
                Mathf.Clamp(-look.y * _swayAmount, -0.045f, 0.045f),
                0f);
            _swayOffset = Vector3.Lerp(_swayOffset, targetSway, 1f - Mathf.Exp(-_swaySmooth * dt));
        }

        private SwingPose CaptureCurrentPose()
        {
            return new SwingPose(_weaponPivot.localPosition, _weaponPivot.localRotation.eulerAngles);
        }

        private void ApplyPose(in SwingPose pose, Vector3 extraOffset)
        {
            _weaponPivot.localPosition = pose.Pos + extraOffset;
            _weaponPivot.localRotation = pose.Rot;
        }

        private static SwingPose LerpPose(in SwingPose a, in SwingPose b, float t)
        {
            return new SwingPose(Vector3.LerpUnclamped(a.Pos, b.Pos, t), Quaternion.SlerpUnclamped(a.Rot, b.Rot, t).eulerAngles);
        }

        private static SwingPose EvaluateQuadraticBezier(in SwingPose p0, in SwingPose p1, in SwingPose p2, float t)
        {
            float u = 1f - t;
            Vector3 pos = (u * u) * p0.Pos + (2f * u * t) * p1.Pos + (t * t) * p2.Pos;
            Quaternion q01 = Quaternion.SlerpUnclamped(p0.Rot, p1.Rot, t);
            Quaternion q12 = Quaternion.SlerpUnclamped(p1.Rot, p2.Rot, t);
            return new SwingPose(pos, Quaternion.SlerpUnclamped(q01, q12, t).eulerAngles);
        }

        private static SwingPose GetWindupPose(SwingStyle style) => style switch
        {
            SwingStyle.HorizontalLeftToRight => H_LR_Windup,
            SwingStyle.OverheadSlam => OH_Windup,
            _ => H_RL_Windup
        };

        private static SwingPose GetApexPose(SwingStyle style) => style switch
        {
            SwingStyle.HorizontalLeftToRight => H_LR_Apex,
            SwingStyle.OverheadSlam => OH_Apex,
            _ => H_RL_Apex
        };

        private static SwingPose GetEndPose(SwingStyle style) => style switch
        {
            SwingStyle.HorizontalLeftToRight => H_LR_End,
            SwingStyle.OverheadSlam => OH_End,
            _ => H_RL_End
        };

        private static float SmoothStep(float x) => x * x * (3f - 2f * x);

        private static void SortHitsByDistance(RaycastHit[] hits, int count)
        {
            for (int i = 1; i < count; i++)
            {
                RaycastHit key = hits[i];
                int j = i - 1;
                while (j >= 0 && hits[j].distance > key.distance)
                {
                    hits[j + 1] = hits[j];
                    j--;
                }
                hits[j + 1] = key;
            }
        }
    }
}