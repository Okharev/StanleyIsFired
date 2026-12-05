using UnityEngine;

namespace OfficeDestruction
{
    [CreateAssetMenu(menuName = "OfficeDestruction/Grabbable Profile")]
    public sealed class GrabbableProfile : ScriptableObject
    {
        [Header("Hold Tuning")]
        public Vector3 LocalHoldOffset = Vector3.zero;
        public Vector3 HoldEulerOffset = Vector3.zero;
        public bool AlignRotationToCamera = true;
        public float ExtraHoldDistance = 0f;

        [Header("Weight Feel")]
        [Tooltip("Multiplies Rigidbody mass for carry speed penalty & pickup camera dip.")]
        public float PerceivedMassScale = 1f;
        public float AngularStiffnessScale = 1f;
        public float BreakDistance = 1.65f;

        [Header("Thrown Destruction")]
        public float MinImpactSpeed = 5.5f;
        [Tooltip("Scales (mass * impactSpeed) into ImpactPayload impulse (N*s).")]
        public float ImpactImpulseMultiplier = 1.35f;
        [Range(0f, 1f)]
        public float CleaveVelocityRetention = 0.65f;
        public int MaxImpactHitsPerThrow = 3;
        public float ArmedMaxDuration = 3.5f;

        [Header("Self-Destruction On Impact")]
        public bool CanShatterSelfOnImpact = true;
        public float SelfImpactScale = 0.85f;
    }
}