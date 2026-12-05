using System.Collections.Generic;
using TimTest.FractureSystem;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace OfficeDestruction
{
// In DebrisRingBuffer.cs
    public sealed class DebrisShardProxy : MonoBehaviour, IImpactReceiver
    {
        private DebrisRingBuffer _owner;
        private int _slotIndex;

        public void Bind(DebrisRingBuffer owner, int slotIndex)
        {
            _owner = owner;
            _slotIndex = slotIndex;
        }

        public ImpactResult ReceiveImpact(in ImpactPayload payload)
        {
            if (_owner == null)
                return new ImpactResult(false, false, ImpactSurfaceType.GenericSolid);

            _owner.ApplyDirectHitOnDebris(_slotIndex, payload.Point, payload.Impulse, impactor: null);
            bool broken = !gameObject.activeInHierarchy;
            return new ImpactResult(cleavedThrough: broken, shattered: broken, ImpactSurfaceType.Wood);
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (_owner != null) _owner.HandleDebrisCollision(_slotIndex, collision);
        }
    }
}