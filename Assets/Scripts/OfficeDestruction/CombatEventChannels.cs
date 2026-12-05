using System;
using UnityEngine;

namespace OfficeDestruction
{
    [CreateAssetMenu(menuName = "Office Destruction/Events/Melee Hit Channel", fileName = "SO_Event_MeleeHit")]
    public sealed class MeleeHitEventChannelSO : ScriptableObject
    {
        public event Action<MeleeHitEvent> OnRaised;

        public void Raise(in MeleeHitEvent evt) => OnRaised?.Invoke(evt);
    }

    [CreateAssetMenu(menuName = "Office Destruction/Events/Swing Started Channel", fileName = "SO_Event_SwingStarted")]
    public sealed class SwingStartedEventChannelSO : ScriptableObject
    {
        public event Action<SwingStartedEvent> OnRaised;

        public void Raise(in SwingStartedEvent evt) => OnRaised?.Invoke(evt);
    }
}