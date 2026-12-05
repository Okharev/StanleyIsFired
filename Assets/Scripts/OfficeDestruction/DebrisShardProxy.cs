using System.Collections.Generic;
using TimTest.FractureSystem;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace OfficeDestruction
{
    public sealed class DebrisShardProxy : MonoBehaviour
    {
        private DebrisRingBuffer _owner;
        private int _slotIndex;

        public void Bind(DebrisRingBuffer owner, int slotIndex)
        {
            _owner = owner;
            _slotIndex = slotIndex;
        }

        public void ApplyDirectHit(Vector3 hitPoint, Vector3 impulse, FractureImpactor impactor = null)
        {
            if (_owner != null)
                _owner.ApplyDirectHitOnDebris(_slotIndex, hitPoint, impulse, impactor);
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (_owner != null)
                _owner.HandleDebrisCollision(_slotIndex, collision);
        }
    }

}