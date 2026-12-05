using System;
using UnityEngine;

namespace OfficeDestruction
{
    public enum BreakReason : byte
    {
        Fractured,
        Ruptured,        // Pressurized canister / extinguisher valve blown
        DamagedInPlace,  // Cracked screen, snapped hinge, shorted electronics
        Environmental
    }

    public readonly struct BreakContext
    {
        public readonly Vector3 WorldPosition;
        public readonly BreakReason Reason;
        public readonly ImpactSurfaceType Surface;
        public readonly GameObject Instigator;

        public BreakContext(Vector3 worldPosition, BreakReason reason, ImpactSurfaceType surface, GameObject instigator)
        {
            WorldPosition = worldPosition;
            Reason = reason;
            Surface = surface;
            Instigator = instigator;
        }
    }

    public readonly struct PropBrokenEvent
    {
        public readonly int MonetaryValue;
        public readonly Vector3 WorldPosition;
        public readonly EntityId SourceEntityId;
        public readonly BreakReason Reason;
        public readonly ImpactSurfaceType Surface;
        public readonly GameObject Instigator;

        public PropBrokenEvent(
            int monetaryValue,
            Vector3 worldPosition,
            EntityId sourceEntityId,
            BreakReason reason,
            ImpactSurfaceType surface,
            GameObject instigator)
        {
            MonetaryValue = monetaryValue;
            WorldPosition = worldPosition;
            SourceEntityId = sourceEntityId;
            Reason = reason;
            Surface = surface;
            Instigator = instigator;
        }
    }

    public readonly struct ScoreChangedEvent
    {
        public readonly int NewTotal;
        public readonly int Delta;
        public readonly Vector3 SourcePosition;

        public ScoreChangedEvent(int newTotal, int delta, Vector3 sourcePosition)
        {
            NewTotal = newTotal;
            Delta = delta;
            SourcePosition = sourcePosition;
        }
    }

    /// <summary>
    /// Implemented by any mechanic that transitions a prop from intact to broken
    /// (fracturing, rupturing, short-circuiting, etc.). Knows nothing about money or UI.
    /// </summary>
    public interface IBreakable
    {
        bool IsBroken { get; }
        event Action<BreakContext> OnBroken;
    }
    
    [CreateAssetMenu(menuName = "Office Destruction/Events/Prop Broken Channel", fileName = "SO_Event_PropBroken")]
    public sealed class PropBrokenEventChannelSO : ScriptableObject
    {
        public event Action<PropBrokenEvent> OnRaised;

        public void Raise(in PropBrokenEvent evt) => OnRaised?.Invoke(evt);
    }
}