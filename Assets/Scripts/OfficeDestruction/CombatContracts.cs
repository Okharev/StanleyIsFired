using System;
using UnityEngine;

namespace OfficeDestruction
{
    public enum ImpactSurfaceType : byte
    {
        GenericSolid,
        Wood,
        Glass,
        Metal,
        Plastic
    }

    public readonly struct ImpactPayload
    {
        public readonly Vector3 Point;
        public readonly Vector3 Normal;
        public readonly Vector3 Impulse;
        public readonly GameObject Instigator;

        public ImpactPayload(Vector3 point, Vector3 normal, Vector3 impulse, GameObject instigator)
        {
            Point = point;
            Normal = normal;
            Impulse = impulse;
            Instigator = instigator;
        }
    }

    public readonly struct ImpactResult
    {
        public readonly bool CleavedThrough;
        public readonly bool Shattered;
        public readonly ImpactSurfaceType Surface;

        public ImpactResult(bool cleavedThrough, bool shattered, ImpactSurfaceType surface)
        {
            CleavedThrough = cleavedThrough;
            Shattered = shattered;
            Surface = surface;
        }
    }
    
    /// <summary>
    /// Draws a TypeCache-backed concrete type picker dropdown for any [SerializeReference]
    /// field, array, or List&lt;T&gt;.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SubclassSelectorAttribute : PropertyAttribute
    {
        public readonly bool StripCommonSuffix;

        public SubclassSelectorAttribute(bool stripCommonSuffix = true)
        {
            StripCommonSuffix = stripCommonSuffix;
        }
    }

    public readonly struct MeleeHitEvent
    {
        public readonly Vector3 Point;
        public readonly Vector3 Normal;
        public readonly Vector3 Impulse;
        public readonly ImpactResult Result;
        public readonly int SwingDirectionSign; // +1 right-to-left, -1 left-to-right, 0 overhead

        public MeleeHitEvent(Vector3 point, Vector3 normal, Vector3 impulse, ImpactResult result, int swingDirSign)
        {
            Point = point;
            Normal = normal;
            Impulse = impulse;
            Result = result;
            SwingDirectionSign = swingDirSign;
        }
    }
    
    public readonly struct GrabContext
    {
        public readonly Transform HolderRoot;
        public readonly Transform HoldAnchor;

        public GrabContext(Transform holderRoot, Transform holdAnchor)
        {
            HolderRoot = holderRoot;
            HoldAnchor = holdAnchor;
        }
    }

    public interface IGrabbable
    {
        bool CanBeGrabbed { get; }
        Rigidbody Body { get; }
        GrabbableProfile Profile { get; }

        void OnGrabbed(in GrabContext context);
        void OnReleased(bool wasThrown, Vector3 throwImpulse);
    }

    public readonly struct SwingStartedEvent
    {
        public readonly float ChargeNormalized;
        public readonly int SwingDirectionSign;
        public readonly bool IsOverhead;

        public SwingStartedEvent(float chargeNormalized, int swingDirectionSign, bool isOverhead)
        {
            ChargeNormalized = chargeNormalized;
            SwingDirectionSign = swingDirectionSign;
            IsOverhead = isOverhead;
        }
    }

    /// <summary>
    /// Implemented by any destructible or reactive prop component.
    /// Completely decouples melee weapons and projectiles from prop internals.
    /// </summary>
    public interface IImpactReceiver
    {
        ImpactResult ReceiveImpact(in ImpactPayload payload);
    }
}