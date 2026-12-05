using System;
using OfficeDestruction;
using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public sealed class ImpactThresholdBreakable : MonoBehaviour, IImpactReceiver, IBreakable
{
    [Header("Break Identity")]
    [SerializeField] private BreakReason _breakReason = BreakReason.Ruptured;
    [SerializeField] private ImpactSurfaceType _surface = ImpactSurfaceType.Metal;

    [Header("Impact Thresholds (N*s)")]
    [Tooltip("Single-hit impulse required to trigger break immediately. (Sledgehammer quick hit ~26 N*s, charged ~58 N*s)")]
    [SerializeField] private float _breakImpulseThreshold = 18f;

    [Tooltip("Optional cumulative durability pool. 0 = single hard hit only; >0 = accumulates hits above MinDamageImpulse until depleted.")]
    [SerializeField] private float _durability = 0f;

    [Tooltip("Impulses below this are ignored when chipping away at Durability.")]
    [SerializeField] private float _minDamageImpulse = 6f;

    [Header("Physics Collision Filtering")]
    [Tooltip("Minimum relative impact speed (m/s) for raw PhysX collisions to count.")]
    [SerializeField] private float _minCollisionSpeed = 4.5f;

    [Tooltip("Ignore physics collisions for this many seconds after spawn to prevent settle-frame breaks.")]
    [SerializeField] private float _spawnGraceSeconds = 0.2f;

    [Header("Direct Hit Physics (Melee / Raycast)")]
    [Tooltip("Applies incoming IImpactReceiver impulse to the Rigidbody so melee hits knock the prop back.")]
    [SerializeField] private bool _applyImpulseOnDirectHit = true;
    [SerializeField] private float _directHitImpulseScale = 1f;
    [SerializeField] private bool _cleaveThroughOnBreak = false;

    [Header("Optional Weak Spot (e.g. Extinguisher Valve)")]
    [Tooltip("Optional collider (such as the top valve). Hits near it multiply effective impulse.")]
    [SerializeField] private Collider _weakSpotCollider;
    [SerializeField] private float _weakSpotMultiplier = 2.0f;
    [SerializeField] private float _weakSpotTolerance = 0.08f;

    [SerializeField] private bool _debugLogImpacts = false;

    private Rigidbody _rb;
    private bool _isBroken;
    private float _remainingDurability;
    private float _graceUntil;

    public bool IsBroken => _isBroken;
    public event Action<BreakContext> OnBroken;

    private void Awake()
    {
        _rb = GetComponent<Rigidbody>();
        _remainingDurability = _durability;
        _graceUntil = Time.time + _spawnGraceSeconds;
    }

    public ImpactResult ReceiveImpact(in ImpactPayload payload)
    {
        if (_applyImpulseOnDirectHit && _rb != null && !_rb.isKinematic)
            _rb.AddForceAtPosition(payload.Impulse * _directHitImpulseScale, payload.Point, ForceMode.Impulse);

        if (_isBroken)
            return new ImpactResult(cleavedThrough: false, shattered: false, _surface);

        float impulseMag = EvaluateEffectiveImpulse(payload.Impulse.magnitude, payload.Point);
        bool brokeNow = ApplyImpactEnergy(impulseMag, payload.Point, payload.Instigator, "DirectHit");

        return new ImpactResult(
            cleavedThrough: brokeNow && _cleaveThroughOnBreak,
            shattered: brokeNow,
            _surface);
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (_isBroken || Time.time < _graceUntil || collision == null || collision.contactCount == 0)
            return;

        float relSpeed = collision.relativeVelocity.magnitude;
        if (relSpeed < _minCollisionSpeed)
            return;

        ContactPoint contact = collision.GetContact(0);
        float rawImpulse = collision.impulse.magnitude;

        // Fallback estimate if solver clamped or zeroed impulse against a kinematic/static body
        if (rawImpulse < 0.1f && _rb != null)
        {
            float otherMass = collision.rigidbody != null ? collision.rigidbody.mass : float.PositiveInfinity;
            float effectiveMass = float.IsPositiveInfinity(otherMass)
                ? _rb.mass
                : (_rb.mass * otherMass) / (_rb.mass + otherMass);
            rawImpulse = effectiveMass * relSpeed;
        }

        float impulseMag = EvaluateEffectiveImpulse(rawImpulse, contact.point);
        GameObject instigator = collision.rigidbody != null ? collision.rigidbody.gameObject : collision.gameObject;

        ApplyImpactEnergy(impulseMag, contact.point, instigator, "Collision");
    }

    /// <summary>
    /// Programmatic break hook (e.g. chain-reaction blasts, heat, scripted triggers).
    /// </summary>
    public void ForceBreak(Vector3 worldPosition, GameObject instigator = null)
    {
        if (_isBroken) return;
        TriggerBreak(worldPosition, instigator);
    }

    private float EvaluateEffectiveImpulse(float rawImpulse, Vector3 hitPoint)
    {
        if (_weakSpotCollider == null || !_weakSpotCollider.enabled || _weakSpotMultiplier <= 1f)
            return rawImpulse;

        Vector3 closest = _weakSpotCollider.ClosestPoint(hitPoint);
        float sqrDist = (closest - hitPoint).sqrMagnitude;
        if (sqrDist <= _weakSpotTolerance * _weakSpotTolerance)
            return rawImpulse * _weakSpotMultiplier;

        return rawImpulse;
    }

    private bool ApplyImpactEnergy(float effectiveImpulse, Vector3 hitPoint, GameObject instigator, string source)
    {
        if (_debugLogImpacts)
        {
            Debug.Log(
                $"[ImpactThresholdBreakable] '{name}' ({source}) effImpulse={effectiveImpulse:F1} N*s | " +
                $"threshold={_breakImpulseThreshold:F1} | remDur={_remainingDurability:F1}",
                this);
        }

        if (effectiveImpulse >= _breakImpulseThreshold)
        {
            TriggerBreak(hitPoint, instigator);
            return true;
        }

        if (_durability > 0f && effectiveImpulse >= _minDamageImpulse)
        {
            _remainingDurability -= effectiveImpulse;
            if (_remainingDurability <= 0f)
            {
                TriggerBreak(hitPoint, instigator);
                return true;
            }
        }

        return false;
    }

    private void TriggerBreak(Vector3 worldPosition, GameObject instigator)
    {
        _isBroken = true;
        OnBroken?.Invoke(new BreakContext(worldPosition, _breakReason, _surface, instigator));
    }
}