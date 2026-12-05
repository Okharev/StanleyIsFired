using System;
using UnityEngine;

namespace OfficeDestruction
{
    [Serializable]
    public struct WeaponPose
    {
        public Vector3 Position;
        public Vector3 EulerAngles;

        public WeaponPose(Vector3 pos, Vector3 euler)
        {
            Position = pos;
            EulerAngles = euler;
        }

        public Quaternion Rotation => Quaternion.Euler(EulerAngles);
    }

    [CreateAssetMenu(menuName = "Office Destruction/Weapons/Melee Weapon Profile", fileName = "SO_Weapon_Sledgehammer")]
    public sealed class MeleeWeaponProfile : ScriptableObject
    {
        [Header("Strike Force (N*s)")]
        public float QuickHorizontalImpulse = 26f;
        public float ChargedHorizontalImpulse = 58f;
        public float QuickOverheadImpulse = 34f;
        public float ChargedOverheadImpulse = 72f;
        public float MaxChargeTime = 0.65f;
        [Range(0f, 1f)] public float CleaveImpulseRetention = 0.72f;

        [Header("Swing Timing (Seconds)")]
        public float WindupDuration = 0.14f;
        public float ActiveSwingDuration = 0.11f;
        public float FollowThroughDuration = 0.10f;
        public float RecoilDuration = 0.14f;
        public float RecoveryDuration = 0.22f;
        public float ComboResetWindow = 0.65f;
        public float WeaponHitstopDuration = 0.036f;

        [Header("Hitbox Sweep")]
        public float HeadSweepRadius = 0.18f;
        public float MaxCrosshairReach = 2.05f;
        public LayerMask HitMask = ~0;

        [Header("Idle Sway")]
        public float SwayAmount = 0.014f;
        public float SwaySmooth = 12f;

        [Header("Procedural Arc Poses (WeaponSocket Local Space)")]
        public WeaponPose RestPose = new WeaponPose(new Vector3(0.32f, -0.32f, 0.50f), new Vector3(10f, -16f, 6f));

        public WeaponPose RightToLeftWindup = new WeaponPose(new Vector3(0.64f, -0.20f, 0.30f), new Vector3(-8f, 48f, -68f));
        public WeaponPose RightToLeftApex   = new WeaponPose(new Vector3(0.02f, -0.14f, 0.96f), new Vector3(14f, -12f, 78f));
        public WeaponPose RightToLeftEnd    = new WeaponPose(new Vector3(-0.56f, -0.36f, 0.48f), new Vector3(22f, -72f, 96f));

        public WeaponPose LeftToRightWindup = new WeaponPose(new Vector3(-0.54f, -0.22f, 0.30f), new Vector3(-10f, -52f, 72f));
        public WeaponPose LeftToRightApex   = new WeaponPose(new Vector3(-0.02f, -0.14f, 0.96f), new Vector3(14f, 12f, -78f));
        public WeaponPose LeftToRightEnd    = new WeaponPose(new Vector3(0.62f, -0.34f, 0.48f), new Vector3(20f, 64f, -92f));

        public WeaponPose OverheadWindup    = new WeaponPose(new Vector3(0.24f, 0.34f, 0.22f), new Vector3(-74f, -8f, 6f));
        public WeaponPose OverheadApex      = new WeaponPose(new Vector3(0.02f, -0.06f, 0.98f), new Vector3(52f, -4f, 2f));
        public WeaponPose OverheadEnd       = new WeaponPose(new Vector3(0.02f, -0.48f, 0.62f), new Vector3(84f, -4f, 2f));
    }
}