using UnityEngine;

namespace OfficeDestruction
{
    [RequireComponent(typeof(Fracture))]
    public sealed class FractureImpactAdapter : MonoBehaviour, IImpactReceiver
    {
        [SerializeField] private ImpactSurfaceType _surface = ImpactSurfaceType.Wood;
        private Fracture _fracture;

        private void Awake() => _fracture = GetComponent<Fracture>();

        public ImpactResult ReceiveImpact(in ImpactPayload payload)
        {
            if (_fracture == null || _fracture.IsFractured)
                return new ImpactResult(true, false, _surface);

            _fracture.ApplyPhysicalImpact(payload.Point, payload.Impulse.normalized, payload.Impulse.magnitude, null, true);
            return new ImpactResult(_fracture.IsFractured, _fracture.IsFractured, _surface);
        }
    }
}