using System.Collections.Generic;
using TimTest.FractureSystem;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace OfficeDestruction
{
    public sealed class ProceduralOfficeTable : MonoBehaviour
    {
        [Header("Thick Solid-Wood Dimensions (Meters)")]
        [SerializeField] private float _width = 1.80f;
        [SerializeField] private float _depth = 0.90f;
        [SerializeField] private float _height = 0.78f;
        [SerializeField] private float _topThickness = 0.08f;
        [SerializeField] private float _legThickness = 0.10f;

        [Header("Optional Profile Override")]
        [SerializeField] private MaterialProfile _woodProfile;
        [SerializeField] private bool _buildOnStart = true;

        private static Mesh _cachedCubeMesh;
        private static Material _woodTopMat;
        private static Material _woodLegMat;
        private static Material _woodInsideMat;
        private static Material _drawerMat;

        private void Start()
        {
            if (_buildOnStart) BuildTable();
        }

        [ContextMenu("Build Thick Wood Table")]
        public CompoundPropAssembly BuildTable()
        {
            EnsureAssets();

            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                if (Application.isPlaying) Destroy(transform.GetChild(i).gameObject);
                else DestroyImmediate(transform.GetChild(i).gameObject);
            }

            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb == null) rb = gameObject.AddComponent<Rigidbody>();
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;

            CompoundPropAssembly assembly = GetComponent<CompoundPropAssembly>();
            if (assembly == null) assembly = gameObject.AddComponent<CompoundPropAssembly>();

            const int TOP_L = 0, TOP_C = 1, TOP_R = 2;
            const int LEG_FL = 3, LEG_FR = 4, LEG_BL = 5, LEG_BR = 6;
            const int STR_L = 7, STR_R = 8, DRAWER = 9;

            float legH = _height - _topThickness;
            float legY = legH * 0.5f;
            float topY = legH + _topThickness * 0.5f;
            float segW = _width / 3f;
            float xOff = (_width * 0.5f) - (_legThickness * 0.5f) - 0.05f;
            float zOff = (_depth * 0.5f) - (_legThickness * 0.5f) - 0.05f;
            float strY = legH * 0.28f;
            float strLen = (zOff * 2f) - _legThickness;

            PartNode[] nodes = new PartNode[10];

            // Thick 8 cm tabletop slabs (grain along X -> long horizontal splinters)
            nodes[TOP_L] = CreatePart("Top_Left", new Vector3(-segW, topY, 0f), new Vector3(segW, _topThickness, _depth),
                _woodTopMat, Vector3.right, axialMult: 2.2f, durability: 56f, breakImp: 38f, shatterImp: 34f, mass: 10.0f, maxShards: 14);
            nodes[TOP_C] = CreatePart("Top_Center", new Vector3(0f, topY, 0f), new Vector3(segW, _topThickness, _depth),
                _woodTopMat, Vector3.right, axialMult: 1.9f, durability: 44f, breakImp: 32f, shatterImp: 28f, mass: 9.0f, maxShards: 16);
            nodes[TOP_R] = CreatePart("Top_Right", new Vector3(segW, topY, 0f), new Vector3(segW, _topThickness, _depth),
                _woodTopMat, Vector3.right, axialMult: 2.2f, durability: 56f, breakImp: 38f, shatterImp: 34f, mass: 10.0f, maxShards: 14);

            // Thick 10 cm square timber legs (vertical grain -> snaps at 19 N*s, splinters at 35 N*s)
            nodes[LEG_FL] = CreatePart("Leg_FL", new Vector3(-xOff, legY, zOff), new Vector3(_legThickness, legH, _legThickness),
                _woodLegMat, Vector3.up, axialMult: 3.2f, durability: 30f, breakImp: 19f, shatterImp: 35f, mass: 4.0f, maxShards: 8);
            nodes[LEG_FR] = CreatePart("Leg_FR", new Vector3(xOff, legY, zOff), new Vector3(_legThickness, legH, _legThickness),
                _woodLegMat, Vector3.up, axialMult: 3.2f, durability: 30f, breakImp: 19f, shatterImp: 35f, mass: 4.0f, maxShards: 8);
            nodes[LEG_BL] = CreatePart("Leg_BL", new Vector3(-xOff, legY, -zOff), new Vector3(_legThickness, legH, _legThickness),
                _woodLegMat, Vector3.up, axialMult: 3.2f, durability: 30f, breakImp: 19f, shatterImp: 35f, mass: 4.0f, maxShards: 8);
            nodes[LEG_BR] = CreatePart("Leg_BR", new Vector3(xOff, legY, -zOff), new Vector3(_legThickness, legH, _legThickness),
                _woodLegMat, Vector3.up, axialMult: 3.2f, durability: 30f, breakImp: 19f, shatterImp: 35f, mass: 4.0f, maxShards: 8);

            // Side stretchers (grain along Z)
            nodes[STR_L] = CreatePart("Stretcher_L", new Vector3(-xOff, strY, 0f), new Vector3(0.06f, 0.07f, strLen),
                _woodLegMat, Vector3.forward, axialMult: 2.4f, durability: 20f, breakImp: 13f, shatterImp: 24f, mass: 1.8f, maxShards: 6);
            nodes[STR_R] = CreatePart("Stretcher_R", new Vector3(xOff, strY, 0f), new Vector3(0.06f, 0.07f, strLen),
                _woodLegMat, Vector3.forward, axialMult: 2.4f, durability: 20f, breakImp: 13f, shatterImp: 24f, mass: 1.8f, maxShards: 6);

            // Under-desk wooden drawer box
            nodes[DRAWER] = CreatePart("DrawerUnit", new Vector3(segW * 0.82f, legH - 0.14f, 0f), new Vector3(0.45f, 0.25f, _depth * 0.74f),
                _drawerMat, Vector3.forward, axialMult: 1.5f, durability: 28f, breakImp: 20f, shatterImp: 30f, mass: 5.0f, maxShards: 9);

            StructuralEdge[] edges = new[]
            {
                // Thick tabletop seams
                MakeEdge(TOP_L, TOP_C, jointStrength: 34f, transfer: 0.65f, new Vector3(-segW * 0.5f, topY, 0f)),
                MakeEdge(TOP_C, TOP_R, jointStrength: 34f, transfer: 0.65f, new Vector3( segW * 0.5f, topY, 0f)),

                // Heavy mortise/bolt leg joints
                MakeEdge(TOP_L, LEG_FL, jointStrength: 20f, transfer: 0.48f, new Vector3(-xOff, legH,  zOff)),
                MakeEdge(TOP_L, LEG_BL, jointStrength: 20f, transfer: 0.48f, new Vector3(-xOff, legH, -zOff)),
                MakeEdge(TOP_R, LEG_FR, jointStrength: 20f, transfer: 0.48f, new Vector3( xOff, legH,  zOff)),
                MakeEdge(TOP_R, LEG_BR, jointStrength: 20f, transfer: 0.48f, new Vector3( xOff, legH, -zOff)),

                // Side stretcher tenon joints
                MakeEdge(LEG_FL, STR_L, jointStrength: 14f, transfer: 0.72f, new Vector3(-xOff, strY,  zOff * 0.75f)),
                MakeEdge(LEG_BL, STR_L, jointStrength: 14f, transfer: 0.72f, new Vector3(-xOff, strY, -zOff * 0.75f)),
                MakeEdge(LEG_FR, STR_R, jointStrength: 14f, transfer: 0.72f, new Vector3( xOff, strY,  zOff * 0.75f)),
                MakeEdge(LEG_BR, STR_R, jointStrength: 14f, transfer: 0.72f, new Vector3( xOff, strY, -zOff * 0.75f)),

                // Drawer rail joint
                MakeEdge(TOP_R, DRAWER, jointStrength: 15f, transfer: 0.35f, new Vector3(segW * 0.82f, legH, 0f))
            };

            assembly.Initialize(nodes, edges, sleepOnInit: false);
            return assembly;
        }

        private PartNode CreatePart(
            string partName,
            Vector3 localPos,
            Vector3 size,
            Material mat,
            Vector3 strongAxisLocal,
            float axialMult,
            float durability,
            float breakImp,
            float shatterImp,
            float mass,
            int maxShards)
        {
            GameObject child = new GameObject(partName);
            child.transform.SetParent(transform, false);
            child.transform.localPosition = localPos;
            child.transform.localScale = size;

            MeshFilter mf = child.AddComponent<MeshFilter>();
            mf.sharedMesh = _cachedCubeMesh;

            MeshRenderer mr = child.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;

            BoxCollider col = child.AddComponent<BoxCollider>();
            col.size = Vector3.one;

            return new PartNode
            {
                Collider = col,
                MeshFilter = mf,
                Renderer = mr,
                Profile = _woodProfile,
                StrongAxisLocal = strongAxisLocal,
                AxialStrengthMult = axialMult,
                Durability = durability,
                BreakImpulseThreshold = breakImp,
                ShatterImpulseThreshold = shatterImp,
                Mass = mass,
                MaxShardOverride = maxShards
            };
        }

        private static StructuralEdge MakeEdge(int a, int b, float jointStrength, float transfer, Vector3 socketLocal)
        {
            return new StructuralEdge
            {
                NodeA = a,
                NodeB = b,
                JointStrength = jointStrength,
                StressTransfer = transfer,
                JointLocalPos = socketLocal,
                IsBroken = false
            };
        }

        private void EnsureAssets()
        {
            if (_cachedCubeMesh == null)
            {
                GameObject temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
                _cachedCubeMesh = temp.GetComponent<MeshFilter>().sharedMesh;
                DestroyImmediate(temp);
            }

            if (_woodTopMat == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                _woodTopMat = CreateMat(shader, new Color(0.55f, 0.36f, 0.21f));
                _woodLegMat = CreateMat(shader, new Color(0.38f, 0.24f, 0.14f));
                _woodInsideMat = CreateMat(shader, new Color(0.82f, 0.69f, 0.49f));
                _drawerMat = CreateMat(shader, new Color(0.28f, 0.21f, 0.16f));
            }

            if (_woodProfile == null)
            {
                _woodProfile = ScriptableObject.CreateInstance<MaterialProfile>();
                _woodProfile.InsideMaterial = _woodInsideMat;
            }
        }

        private static Material CreateMat(Shader shader, Color color)
        {
            Material m = new Material(shader);
            m.color = color;
            return m;
        }
    }

    public sealed class DestructionClickTester : MonoBehaviour
    {
        [SerializeField] private float _strikerMass = 4.2f;
        [SerializeField] private float _strikerSpeed = 8.5f;
        [SerializeField] private float _minSpeed = 2.0f;
        [SerializeField] private float _maxSpeed = 28.0f;
        [SerializeField] private float _scrollStep = 1.5f;
        [SerializeField] private bool _launchProjectileMode = false;

        private Camera _cam;
        private readonly List<GameObject> _spawnedTables = new List<GameObject>();

        private void Awake() => _cam = GetComponent<Camera>();

        private void Update()
        {
            float scroll = GetScrollDelta();
            if (Mathf.Abs(scroll) > 0.01f)
                _strikerSpeed = Mathf.Clamp(_strikerSpeed + Mathf.Sign(scroll) * _scrollStep, _minSpeed, _maxSpeed);

            if (WasKeyPressed(KeyCode.M))
                _launchProjectileMode = !_launchProjectileMode;

            if (WasKeyPressed(KeyCode.R))
                SpawnFreshTable();

            if (WasLeftClickPressed())
                FireStrike();
        }

        private void FireStrike()
        {
            Camera cam = _cam != null ? _cam : Camera.main;
            if (cam == null) return;

            Ray ray = cam.ScreenPointToRay(GetPointerPosition());

            if (_launchProjectileMode)
            {
                GameObject proj = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                proj.transform.position = ray.origin + ray.direction * 0.7f;
                proj.transform.localScale = Vector3.one * 0.28f;

                Rigidbody rb = proj.AddComponent<Rigidbody>();
                rb.mass = _strikerMass;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                rb.SetLinearVelocity(ray.direction * _strikerSpeed);

                FractureImpactor impactor = proj.AddComponent<FractureImpactor>();
                impactor.useRigidbodyMass = true;
                impactor.allowFollowThrough = true;

                Destroy(proj, 5f);
                return;
            }

            if (!Physics.Raycast(ray, out RaycastHit hit, 100f)) return;

            float effMass = _strikerMass;
            if (hit.rigidbody != null && !hit.rigidbody.isKinematic)
                effMass = (_strikerMass * hit.rigidbody.mass) / (_strikerMass + hit.rigidbody.mass);

            Vector3 impulse = ray.direction * (effMass * _strikerSpeed);

            if (hit.collider.TryGetComponent(out BreakablePartProxy proxy))
            {
                proxy.Assembly.ApplyDirectHit(proxy.PartIndex, hit.point, impulse);
            }
            else if (hit.collider.TryGetComponent(out DebrisShardProxy debrisProxy))
            {
                // Allows splintering snapped-off intact wood legs on the floor
                debrisProxy.ApplyDirectHit(hit.point, impulse);
            }
            else if (hit.rigidbody != null && !hit.rigidbody.isKinematic)
            {
                hit.rigidbody.AddForceAtPosition(impulse, hit.point, ForceMode.Impulse);
            }
        }

        private void SpawnFreshTable()
        {
            Camera cam = _cam != null ? _cam : Camera.main;
            Vector3 forward = cam != null ? Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up).normalized : Vector3.forward;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            Vector3 spawnPos = (cam != null ? cam.transform.position : Vector3.zero) + forward * 3.2f;
            spawnPos.y = 0.02f;

            GameObject go = new GameObject("ThickWoodTable");
            go.transform.SetPositionAndRotation(spawnPos, Quaternion.LookRotation(-forward));
            ProceduralOfficeTable builder = go.AddComponent<ProceduralOfficeTable>();
            builder.BuildTable();
            _spawnedTables.Add(go);
        }

        private void OnGUI()
        {
            string mode = _launchProjectileMode ? "Physical FractureImpactor Sphere" : "Direct Impulse";
            float nominal = _strikerMass * _strikerSpeed;
            GUI.Box(
                new Rect(14f, 14f, 560f, 48f),
                $"Mode [M]: {mode}  |  Force: {nominal:F1} N*s ({_strikerMass:F1} kg @ {_strikerSpeed:F1} m/s)\n" +
                "LMB: Strike (or splinter floor legs)  |  Scroll: Speed  |  R: Spawn Table");
        }

        private static bool WasLeftClickPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
            return Input.GetMouseButtonDown(0);
#endif
        }

        private static bool WasKeyPressed(KeyCode key)
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current == null) return false;
            return key == KeyCode.M ? Keyboard.current.mKey.wasPressedThisFrame : Keyboard.current.rKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(key);
#endif
        }

        private static float GetScrollDelta()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
#else
            return Input.mouseScrollDelta.y;
#endif
        }

        private static Vector2 GetPointerPosition()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
            return Input.mousePosition;
#endif
        }
    }
}