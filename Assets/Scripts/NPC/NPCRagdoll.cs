using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace NPC
{
    public class NPCRagdoll : MonoBehaviour
    {
        [Header("References (Auto-found if empty)")]
        [SerializeField] private NavMeshWanderNPC _roamAround;
        [SerializeField] private NavMeshAgent _agent;
        [SerializeField] private Animator _animator;
        [SerializeField] private Rigidbody _rootBody;
        [SerializeField] private Collider _rootCollider;

        [Header("Ragdoll Physics")]
        [SerializeField] private float _boneLinearDamping = 0.25f;
        [SerializeField] private float _boneAngularDamping = 1.5f;
        [SerializeField] private float _jointLimitSpring = 25f;
        [SerializeField] private float _jointLimitDamper = 4f;
        [SerializeField] private bool _buildMixamoRagdollIfMissing = true;

        [Header("Hold Orientation Constraint")]
        [SerializeField] private bool _constrainHoldOrientation = true;
        [SerializeField] private float _holdAngularSpring = 35f;
        [SerializeField] private float _holdAngularDamper = 6f;
        [SerializeField] private float _holdMaxAngularForce = 40f;

        [Header("Recovery (Optional)")]
        [SerializeField] private bool _recoverAfterRelease = false;
        [SerializeField] private float _recoverDelay = 3f;
        [SerializeField] private float _recoverMaxSpeed = 0.4f;

        public bool IsRagdollActive { get; private set; }

        private readonly List<Rigidbody> _ragdollBodies = new List<Rigidbody>(16);
        private readonly List<Collider> _ragdollColliders = new List<Collider>(16);

        private Transform _hipsTransform;
        private Rigidbody _hipsBody;
        private ConfigurableJoint _rootToHipsJoint;
        private Vector3 _hipsDefaultLocalPos;

        private bool _waitingToRecover;
        private float _recoverTimer;
        private Vector3 _lastThreatPos;
        private Transform _lastThreatTransform;
        private bool _selfCollisionsIgnored;

        private void Awake()
        {
            ResolveReferences();
            CollectExistingRagdollParts();

            if (_ragdollBodies.Count == 0 && _buildMixamoRagdollIfMissing)
                BuildMixamoRagdoll();

            if (_hipsTransform != null)
                _hipsDefaultLocalPos = transform.InverseTransformPoint(_hipsTransform.position);

            SetRagdollPartsActive(false, Vector3.zero);

            if (_rootBody != null)
            {
                _rootBody.constraints = RigidbodyConstraints.FreezeRotation;
                if (_hipsTransform != null)
                    _rootBody.centerOfMass = _hipsDefaultLocalPos;
            }
        }

        private void Update()
        {
            if (!_waitingToRecover || !IsRagdollActive)
                return;

            float speed = _hipsBody != null ? _hipsBody.linearVelocity.magnitude : 0f;
            if (speed <= _recoverMaxSpeed)
            {
                _recoverTimer -= Time.deltaTime;
                if (_recoverTimer <= 0f)
                {
                    _waitingToRecover = false;
                    DeactivateRagdoll(fleeAfterRecover: true);
                }
            }
            else
            {
                _recoverTimer = _recoverDelay;
            }
        }

        [ContextMenu("Bake Ragdoll In Editor")]
        public void BakeRagdollInEditor()
        {
            ResolveReferences();
            ClearBakedRagdoll();
            BuildMixamoRagdoll();
            SetRagdollPartsActive(false, Vector3.zero);

#if UNITY_EDITOR
            EditorUtility.SetDirty(gameObject);
#endif
        }

        [ContextMenu("Clear Baked Ragdoll")]
        public void ClearBakedRagdoll()
        {
            ResolveReferences();
            CollectExistingRagdollParts();

            for (int i = 0; i < _ragdollBodies.Count; i++)
            {
                Rigidbody rb = _ragdollBodies[i];
                if (rb == null) continue;

                GameObject boneGo = rb.gameObject;

                CharacterJoint cj = boneGo.GetComponent<CharacterJoint>();
                if (cj != null) DestroyComponentSafe(cj);

                ConfigurableJoint cfg = boneGo.GetComponent<ConfigurableJoint>();
                if (cfg != null) DestroyComponentSafe(cfg);

                Collider col = boneGo.GetComponent<Collider>();
                if (col != null) DestroyComponentSafe(col);

                DestroyComponentSafe(rb);
            }

            _ragdollBodies.Clear();
            _ragdollColliders.Clear();
            _hipsBody = null;
            _hipsTransform = null;

#if UNITY_EDITOR
            EditorUtility.SetDirty(gameObject);
#endif
        }

        public void OnGrabbedByPlayer(Collider playerCollider, Transform holderRoot = null)
        {
            _waitingToRecover = false;
            _lastThreatTransform = holderRoot;
            if (holderRoot != null)
                _lastThreatPos = holderRoot.position;

            ActivateRagdoll(playerCollider);
            SetHoldOrientationDrive(active: _constrainHoldOrientation);
        }

        public void OnReleasedByPlayer(bool wasThrown, Collider playerCollider, Transform holderRoot = null)
        {
            if (playerCollider != null)
                SetIgnoreCollider(playerCollider, ignore: false);

            // Release angular hold drive so the ragdoll tumbles freely when dropped or thrown
            SetHoldOrientationDrive(active: false);

            if (holderRoot != null)
            {
                _lastThreatTransform = holderRoot;
                _lastThreatPos = holderRoot.position;
            }

            if (_recoverAfterRelease && IsRagdollActive)
            {
                _waitingToRecover = true;
                _recoverTimer = _recoverDelay;
            }
        }

        public void ActivateRagdoll(Collider ignorePlayerCollider = null)
        {
            Vector3 inheritedVelocity = Vector3.zero;
            if (_agent != null && _agent.enabled)
                inheritedVelocity = _agent.velocity;
            else if (_rootBody != null)
                inheritedVelocity = _rootBody.linearVelocity;

            if (!IsRagdollActive)
            {
                IsRagdollActive = true;

                if (_roamAround != null)
                {
                    _roamAround.isGrabbed = true;
                    _roamAround.enabled = false;
                }

                if (_agent != null)
                    _agent.enabled = false;

                if (_animator != null)
                    _animator.enabled = false;

                if (_rootCollider != null)
                    _rootCollider.enabled = false;

                if (_rootBody != null)
                {
                    _rootBody.constraints = RigidbodyConstraints.None;
                    if (_hipsTransform != null)
                        _rootBody.centerOfMass = transform.InverseTransformPoint(_hipsTransform.position);
                }

                SetRagdollPartsActive(true, inheritedVelocity);
                if (!_selfCollisionsIgnored)
                {
                    IgnoreSelfCollisions();
                    _selfCollisionsIgnored = true;
                }
                AttachHipsToRoot();
            }

            if (ignorePlayerCollider != null)
                SetIgnoreCollider(ignorePlayerCollider, ignore: true);
        }

        public void DeactivateRagdoll(bool fleeAfterRecover = false)
        {
            if (!IsRagdollActive)
                return;

            IsRagdollActive = false;
            _waitingToRecover = false;

            DetachHipsFromRoot();

            Vector3 targetRootPos = _hipsTransform != null
                ? new Vector3(_hipsTransform.position.x, _hipsTransform.position.y - _hipsDefaultLocalPos.y, _hipsTransform.position.z)
                : transform.position;

            float yaw = _hipsTransform != null ? _hipsTransform.eulerAngles.y : transform.eulerAngles.y;

            SetRagdollPartsActive(false, Vector3.zero);

            if (NavMesh.SamplePosition(targetRootPos, out NavMeshHit hit, 3f, NavMesh.AllAreas))
                targetRootPos = hit.position;

            transform.SetPositionAndRotation(targetRootPos, Quaternion.Euler(0f, yaw, 0f));

            if (_rootBody != null)
            {
                _rootBody.linearVelocity = Vector3.zero;
                _rootBody.angularVelocity = Vector3.zero;
                _rootBody.constraints = RigidbodyConstraints.FreezeRotation;
                _rootBody.centerOfMass = _hipsDefaultLocalPos;
            }

            if (_rootCollider != null)
                _rootCollider.enabled = true;

            if (_animator != null)
                _animator.enabled = true;

            if (_agent != null)
            {
                _agent.enabled = true;
                _agent.Warp(targetRootPos);
            }

            if (_roamAround != null)
            {
                _roamAround.isGrabbed = false;
                _roamAround.enabled = true;

                if (fleeAfterRecover)
                {
                    Vector3 threatPos = _lastThreatTransform != null ? _lastThreatTransform.position : _lastThreatPos;
                    _roamAround.TriggerFlee(threatPos, _lastThreatTransform);
                }
            }
        }

        public void ApplyRagdollImpulse(Vector3 hitPoint, Vector3 impulse)
        {
            if (!IsRagdollActive)
                return;

            Rigidbody target = _hipsBody != null ? _hipsBody : _rootBody;
            if (target != null && !target.isKinematic)
                target.AddForceAtPosition(impulse, hitPoint, ForceMode.Impulse);
        }

        public void SetIgnoreCollider(Collider other, bool ignore)
        {
            if (other == null) return;

            for (int i = 0; i < _ragdollColliders.Count; i++)
            {
                Collider col = _ragdollColliders[i];
                if (col != null && col.enabled && col.gameObject.activeInHierarchy)
                    Physics.IgnoreCollision(other, col, ignore);
            }
        }

        private void ResolveReferences()
        {
            if (_roamAround == null) _roamAround = GetComponent<NavMeshWanderNPC>();
            if (_agent == null) _agent = GetComponent<NavMeshAgent>();
            if (_animator == null) _animator = GetComponentInChildren<Animator>();
            if (_rootBody == null) _rootBody = GetComponent<Rigidbody>();
            if (_rootCollider == null) _rootCollider = GetComponent<Collider>();
        }

        private void CollectExistingRagdollParts()
        {
            _ragdollBodies.Clear();
            _ragdollColliders.Clear();
            _hipsBody = null;
            _hipsTransform = null;

            Rigidbody[] allBodies = GetComponentsInChildren<Rigidbody>(includeInactive: true);
            for (int i = 0; i < allBodies.Length; i++)
            {
                Rigidbody rb = allBodies[i];
                if (rb == _rootBody) continue;

                _ragdollBodies.Add(rb);
                if (_hipsBody == null && rb.name.Contains("Hips"))
                {
                    _hipsBody = rb;
                    _hipsTransform = rb.transform;
                }

                Collider col = rb.GetComponent<Collider>();
                if (col != null)
                    _ragdollColliders.Add(col);
            }

            if (_hipsBody == null && _ragdollBodies.Count > 0)
            {
                _hipsBody = _ragdollBodies[0];
                _hipsTransform = _hipsBody.transform;
            }
        }

        private void BuildMixamoRagdoll()
        {
            Transform hips = FindBone("mixamorig:Hips");
            if (hips == null)
                return;

            Transform spine2 = FindBone("mixamorig:Spine2");
            if (spine2 == null) spine2 = FindBone("mixamorig:Spine1");
            if (spine2 == null) spine2 = FindBone("mixamorig:Spine");
            Transform head = FindBone("mixamorig:Head");
            Transform headTop = FindBone("mixamorig:HeadTop_End");

            Transform leftArm = FindBone("mixamorig:LeftArm");
            Transform leftForeArm = FindBone("mixamorig:LeftForeArm");
            Transform leftHand = FindBone("mixamorig:LeftHand");

            Transform rightArm = FindBone("mixamorig:RightArm");
            Transform rightForeArm = FindBone("mixamorig:RightForeArm");
            Transform rightHand = FindBone("mixamorig:RightHand");

            Transform leftUpLeg = FindBone("mixamorig:LeftUpLeg");
            Transform leftLeg = FindBone("mixamorig:LeftLeg");
            Transform leftFoot = FindBone("mixamorig:LeftFoot");

            Transform rightUpLeg = FindBone("mixamorig:RightUpLeg");
            Transform rightLeg = FindBone("mixamorig:RightLeg");
            Transform rightFoot = FindBone("mixamorig:RightFoot");

            _hipsTransform = hips;
            _hipsBody = AddBoneBox(hips, new Vector3(0.28f, 0.22f, 0.22f), new Vector3(0f, 0.06f, 0f), mass: 1.2f);

            // Torso (Spine): forward hunch up to 45 deg, slight back arch (-25 deg), modest side bend & twist
            Rigidbody torsoRb = _hipsBody;
            if (spine2 != null)
            {
                torsoRb = AddBoneBox(spine2, new Vector3(0.32f, 0.28f, 0.24f), new Vector3(0f, 0.08f, 0f), mass: 1.2f);
                ConnectJointAligned(
                    torsoRb, _hipsBody,
                    worldTwistAxis: transform.right,
                    worldSwingAxis: transform.forward,
                    lowTwist: -25f, highTwist: 45f, swing1: 25f, swing2: 30f);
            }

            // Head: chin-to-chest (+40 deg), look up (-30 deg), side tilt (25 deg), yaw turn (40 deg)
            if (head != null)
            {
                float headHeight = headTop != null ? headTop.localPosition.magnitude : 0.55f;
                float radius = Mathf.Clamp(headHeight * 0.42f, 0.16f, 0.30f);
                Rigidbody headRb = AddBoneSphere(head, radius, new Vector3(0f, headHeight * 0.48f, 0f), mass: 0.6f);
                ConnectJointAligned(
                    headRb, torsoRb,
                    worldTwistAxis: transform.right,
                    worldSwingAxis: transform.forward,
                    lowTwist: -30f, highTwist: 40f, swing1: 25f, swing2: 40f);
            }

            // Arms: shoulders swing forward more than backward; elbows only bend inward (no hyperextension)
            BuildArmChain(leftArm, leftForeArm, leftHand, torsoRb, isLeft: true);
            BuildArmChain(rightArm, rightForeArm, rightHand, torsoRb, isLeft: false);

            // Legs: thighs swing forward up to 90 deg, back 35 deg; knees only bend backward (0..125 deg)
            BuildLegChain(leftUpLeg, leftLeg, leftFoot, _hipsBody);
            BuildLegChain(rightUpLeg, rightLeg, rightFoot, _hipsBody);
        }

        private void BuildArmChain(Transform upper, Transform lower, Transform end, Rigidbody torsoBody, bool isLeft)
        {
            if (upper == null || torsoBody == null)
                return;

            const float radius = 0.08f;
            Vector3 inwardBendAxis = isLeft ? transform.up : -transform.up;

            float upperLen = lower != null ? Mathf.Max(lower.localPosition.magnitude, radius * 2.1f) : 0.25f;
            Rigidbody upperRb = AddBoneCapsuleY(upper, radius, upperLen, mass: 0.3f);
            ConnectJointAligned(
                upperRb, torsoBody,
                worldTwistAxis: inwardBendAxis,
                worldSwingAxis: transform.forward,
                lowTwist: -40f, highTwist: 100f, swing1: 75f, swing2: 45f);

            if (lower != null)
            {
                float lowerLen = end != null ? Mathf.Max(end.localPosition.magnitude, radius * 2.1f) : 0.20f;
                Rigidbody lowerRb = AddBoneCapsuleY(lower, radius * 0.88f, lowerLen, mass: 0.25f);
                ConnectJointAligned(
                    lowerRb, upperRb,
                    worldTwistAxis: inwardBendAxis,
                    worldSwingAxis: transform.forward,
                    lowTwist: -5f, highTwist: 130f, swing1: 10f, swing2: 15f);
            }
        }

        private void BuildLegChain(Transform upper, Transform lower, Transform end, Rigidbody hipsBody)
        {
            if (upper == null || hipsBody == null)
                return;

            const float radius = 0.09f;

            float upperLen = lower != null ? Mathf.Max(lower.localPosition.magnitude, radius * 2.1f) : 0.22f;
            Rigidbody upperRb = AddBoneCapsuleY(upper, radius, upperLen, mass: 0.35f);
            ConnectJointAligned(
                upperRb, hipsBody,
                worldTwistAxis: transform.right,
                worldSwingAxis: transform.forward,
                lowTwist: -90f, highTwist: 35f, swing1: 40f, swing2: 25f);

            if (lower != null)
            {
                float lowerLen = end != null ? Mathf.Max(end.localPosition.magnitude, radius * 2.1f) : 0.20f;
                Rigidbody lowerRb = AddBoneCapsuleY(lower, radius * 0.88f, lowerLen, mass: 0.3f);
                ConnectJointAligned(
                    lowerRb, upperRb,
                    worldTwistAxis: transform.right,
                    worldSwingAxis: transform.forward,
                    lowTwist: -5f, highTwist: 125f, swing1: 5f, swing2: 5f);
            }
        }

        private Rigidbody AddBoneBox(Transform bone, Vector3 size, Vector3 center, float mass)
        {
            BoxCollider col = GetOrAddComponent<BoxCollider>(bone.gameObject);
            col.size = size;
            col.center = center;
            return RegisterBoneBody(bone, col, mass);
        }

        private Rigidbody AddBoneSphere(Transform bone, float radius, Vector3 center, float mass)
        {
            SphereCollider col = GetOrAddComponent<SphereCollider>(bone.gameObject);
            col.radius = radius;
            col.center = center;
            return RegisterBoneBody(bone, col, mass);
        }

        private Rigidbody AddBoneCapsuleY(Transform bone, float radius, float length, float mass)
        {
            CapsuleCollider col = GetOrAddComponent<CapsuleCollider>(bone.gameObject);
            col.direction = 1; // Local Y axis
            col.radius = radius;
            col.height = Mathf.Max(length, radius * 2f);
            col.center = new Vector3(0f, length * 0.5f, 0f);
            return RegisterBoneBody(bone, col, mass);
        }

        private Rigidbody RegisterBoneBody(Transform bone, Collider col, float mass)
        {
            Rigidbody rb = GetOrAddComponent<Rigidbody>(bone.gameObject);
            rb.mass = mass;
            rb.linearDamping = _boneLinearDamping;
            rb.angularDamping = _boneAngularDamping;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            _ragdollBodies.Add(rb);
            _ragdollColliders.Add(col);
            return rb;
        }

        private void ConnectJointAligned(
            Rigidbody child,
            Rigidbody parent,
            Vector3 worldTwistAxis,
            Vector3 worldSwingAxis,
            float lowTwist,
            float highTwist,
            float swing1,
            float swing2)
        {
            CharacterJoint joint = GetOrAddComponent<CharacterJoint>(child.gameObject);
            joint.connectedBody = parent;
            joint.axis = child.transform.InverseTransformDirection(worldTwistAxis).normalized;
            joint.swingAxis = child.transform.InverseTransformDirection(worldSwingAxis).normalized;

            joint.lowTwistLimit = new SoftJointLimit { limit = lowTwist };
            joint.highTwistLimit = new SoftJointLimit { limit = highTwist };
            joint.swing1Limit = new SoftJointLimit { limit = swing1 };
            joint.swing2Limit = new SoftJointLimit { limit = swing2 };

            var limitSpring = new SoftJointLimitSpring
            {
                spring = _jointLimitSpring,
                damper = _jointLimitDamper
            };
            joint.twistLimitSpring = limitSpring;
            joint.swingLimitSpring = limitSpring;

            joint.enableProjection = true;
            joint.projectionDistance = 0.05f;
            joint.projectionAngle = 10f;
            joint.enableCollision = false;
        }

        private static T GetOrAddComponent<T>(GameObject go) where T : Component
        {
            if (go.TryGetComponent(out T existing))
                return existing;
            return go.AddComponent<T>();
        }

        private static void DestroyComponentSafe(Component comp)
        {
            if (comp == null) return;
            if (Application.isPlaying) Destroy(comp);
            else DestroyImmediate(comp);
        }

        private void AttachHipsToRoot()
        {
            if (_hipsBody == null || _rootBody == null)
                return;

            if (_rootToHipsJoint == null)
                _rootToHipsJoint = _hipsBody.gameObject.AddComponent<ConfigurableJoint>();

            _rootToHipsJoint.connectedBody = _rootBody;
            _rootToHipsJoint.autoConfigureConnectedAnchor = false;
            _rootToHipsJoint.anchor = Vector3.zero;
            _rootToHipsJoint.connectedAnchor = transform.InverseTransformPoint(_hipsTransform.position);
            _rootToHipsJoint.xMotion = ConfigurableJointMotion.Locked;
            _rootToHipsJoint.yMotion = ConfigurableJointMotion.Locked;
            _rootToHipsJoint.zMotion = ConfigurableJointMotion.Locked;
            _rootToHipsJoint.angularXMotion = ConfigurableJointMotion.Free;
            _rootToHipsJoint.angularYMotion = ConfigurableJointMotion.Free;
            _rootToHipsJoint.angularZMotion = ConfigurableJointMotion.Free;
            _rootToHipsJoint.rotationDriveMode = RotationDriveMode.Slerp;
            _rootToHipsJoint.targetRotation = Quaternion.identity;
            _rootToHipsJoint.projectionMode = JointProjectionMode.PositionAndRotation;
            _rootToHipsJoint.projectionDistance = 0.05f;
            _rootToHipsJoint.enableCollision = false;

            SetHoldOrientationDrive(active: _constrainHoldOrientation);
        }

        private void SetHoldOrientationDrive(bool active)
        {
            if (_rootToHipsJoint == null)
                return;

            _rootToHipsJoint.slerpDrive = active
                ? new JointDrive
                {
                    positionSpring = _holdAngularSpring,
                    positionDamper = _holdAngularDamper,
                    maximumForce = _holdMaxAngularForce
                }
                : new JointDrive
                {
                    positionSpring = 0f,
                    positionDamper = 0f,
                    maximumForce = 0f
                };
        }

        private void DetachHipsFromRoot()
        {
            if (_rootToHipsJoint != null)
            {
                DestroyComponentSafe(_rootToHipsJoint);
                _rootToHipsJoint = null;
            }
        }

        private void SetRagdollPartsActive(bool active, Vector3 initialVelocity)
        {
            for (int i = 0; i < _ragdollColliders.Count; i++)
            {
                if (_ragdollColliders[i] != null)
                    _ragdollColliders[i].enabled = active;
            }

            for (int i = 0; i < _ragdollBodies.Count; i++)
            {
                Rigidbody rb = _ragdollBodies[i];
                if (rb == null) continue;

                rb.isKinematic = !active;
                rb.detectCollisions = active;
                if (active)
                {
                    rb.linearVelocity = initialVelocity;
                    rb.angularVelocity = Vector3.zero;
                }
            }
        }

        private void IgnoreSelfCollisions()
        {
            for (int i = 0; i < _ragdollColliders.Count; i++)
            {
                Collider a = _ragdollColliders[i];
                if (a == null || !a.enabled) continue;

                if (_rootCollider != null && _rootCollider.enabled)
                    Physics.IgnoreCollision(_rootCollider, a, true);

                for (int j = i + 1; j < _ragdollColliders.Count; j++)
                {
                    Collider b = _ragdollColliders[j];
                    if (b != null && b.enabled)
                        Physics.IgnoreCollision(a, b, true);
                }
            }
        }

        private Transform FindBone(string boneName)
        {
            Transform[] children = GetComponentsInChildren<Transform>(includeInactive: true);
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i].name == boneName)
                    return children[i];
            }
            return null;
        }
    }
}
