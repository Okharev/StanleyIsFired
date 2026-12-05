using System;
using UnityEngine;

namespace OfficeDestruction
{
    [RequireComponent(typeof(Fracture))]
    public sealed class FractureImpactAdapter : MonoBehaviour, IImpactReceiver, IBreakable
    {
        [SerializeField] private ImpactSurfaceType _surface = ImpactSurfaceType.Wood;

        private Fracture _fracture;
        private bool _reportedBroken;
        private Vector3 _lastImpactPoint;
        private GameObject _lastInstigator;

        public bool IsBroken => _reportedBroken || (_fracture != null && _fracture.IsFractured);
        public event Action<BreakContext> OnBroken;

        private void Awake() => _fracture = GetComponent<Fracture>();

        // If your Fracture script exposes an OnFractured event, hook it in Awake/OnDestroy
        // and route it into NotifyBroken() so non-weapon physics shatters also score.

        public ImpactResult ReceiveImpact(in ImpactPayload payload)
        {
            if (_fracture == null || _fracture.IsFractured)
                return new ImpactResult(true, false, _surface);

            _lastImpactPoint = payload.Point;
            _lastInstigator = payload.Instigator;

            _fracture.ApplyPhysicalImpact(
                payload.Point,
                payload.Impulse.normalized,
                payload.Impulse.magnitude,
                null,
                true);

            bool fractured = _fracture.IsFractured;
            if (fractured)
                NotifyBroken(_lastImpactPoint, _lastInstigator);

            return new ImpactResult(fractured, fractured, _surface);
        }

        private void NotifyBroken(Vector3 point, GameObject instigator)
        {
            if (_reportedBroken) return;
            _reportedBroken = true;

            OnBroken?.Invoke(new BreakContext(point, BreakReason.Fractured, _surface, instigator));
        }
    }
}