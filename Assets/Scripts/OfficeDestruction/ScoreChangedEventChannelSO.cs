using System;
using UnityEngine;

namespace OfficeDestruction
{
    [CreateAssetMenu(menuName = "Office Destruction/Events/Score Changed Channel", fileName = "SO_Event_ScoreChanged")]
    public sealed class ScoreChangedEventChannelSo : ScriptableObject
    {
        public event Action<ScoreChangedEvent> OnRaised;

        public void Raise(in ScoreChangedEvent evt) => OnRaised?.Invoke(evt);
    }
}