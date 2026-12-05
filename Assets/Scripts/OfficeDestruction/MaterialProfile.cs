using System;
using UnityEngine;

namespace OfficeDestruction
{
    public enum BreakCause : byte
    {
        DirectHit,
        PhysicsCollision,
        StressPropagation,
        StructuralCollapse,
        SecondaryDebrisBreak
    }

    [CreateAssetMenu(menuName = "Destruction/Material Profile", fileName = "MatProfile_ThickWood")]
    public sealed class MaterialProfile : ScriptableObject
    {
        [Header("Impulse Partitioning & Collision")]
        [Range(0f, 1f)] public float ImpulseTransferRatio = 0.38f;
        [Range(0f, 0.9f)] public float FractureDamping = 0.28f;
        public float MinCollisionBreakSpeed = 2.0f;    // Dynamic weapons / thrown props
        public float MinStaticImpactSpeed = 5.0f;      // Floor / wall slam speed required to break
        [Range(0f, 0.5f)] public float StaticBounceRatio = 0.14f;
        [Range(0.05f, 1f)] public float StaticScatterScale = 0.28f;

        [Header("Anisotropic Wood Voronoi Shatter")]
        public bool AllowVoronoiShatter = true;
        [Range(1f, 8f)] public float GrainStretchFactor = 3.8f; // >1 elongates shards along StrongAxisLocal
        [Range(0, 2)] public int MaxFractureGenerations = 1;    // 1 = intact broken limbs can splinter once more
        [Range(4, 64)] public int MinShardCount = 6;
        [Range(4, 64)] public int MaxShardCount = 14;
        [Range(0f, 5f)] public float ImpactConcentration = 2.6f;
        public bool SplitDisconnectedIslands = true;
        [Range(0f, 0.01f)] public float MinShardVolumeRatio = 0.0005f;
        public float InteriorUVScale = 1.2f;
        public Material InsideMaterial;

        [Header("Shockwave & Shard Momentum")]
        [Min(0f)] public float WaveDuration = 0.12f;
        public AnimationCurve WaveCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        [Min(0f)] public float ForceFalloff = 1.7f;
        [Range(0f, 1.5f)] public float RadialScatterRatio = 0.22f;
        [Range(0f, 0.5f)] public float UpwardScatterRatio = 0.06f;
        [Min(0f)] public float AngularTransfer = 0.75f;
        [Min(1f)] public float MaxShardSpeed = 24f;

        [Header("Debris Pool")]
        public float DebrisAngularBoost = 1.25f;
        public float DebrisLifetime = 10.0f;
        public float DebrisShrinkDuration = 0.35f;
        public float LinearDamping = 0.06f;
        public float AngularDamping = 0.06f;
    }

    public readonly struct PartBrokenSignal
    {
        public readonly Vector3 Position;
        public readonly Vector3 Impulse;
        public readonly bool Shattered;
        public readonly BreakCause Cause;

        public PartBrokenSignal(Vector3 position, Vector3 impulse, bool shattered, BreakCause cause)
        {
            Position = position;
            Impulse = impulse;
            Shattered = shattered;
            Cause = cause;
        }
    }

    public static class DestructionEvents
    {
        public static event Action<PartBrokenSignal> OnPartBroken;

        public static void RaisePartBroken(in PartBrokenSignal signal)
        {
            OnPartBroken?.Invoke(signal);
        }
    }

    internal static class RigidbodyCompat
    {
        public static Vector3 GetLinearVelocity(this Rigidbody rb) => rb.linearVelocity;
        public static void SetLinearVelocity(this Rigidbody rb, Vector3 velocity) => rb.linearVelocity = velocity;

        public static void SetDamping(this Rigidbody rb, float linear, float angular)
        {
            rb.linearDamping = linear;
            rb.angularDamping = angular;
        }
    }
}