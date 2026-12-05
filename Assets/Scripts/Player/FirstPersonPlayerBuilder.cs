using UnityEngine;

namespace Player
{
    public sealed class FirstPersonPlayerBuilder : MonoBehaviour
    {
        [SerializeField] private bool _buildOnStart = true;
        [SerializeField] private bool _showCrosshair = true;

        private bool _built;

        private void Start()
        {
            if (_buildOnStart && !_built) BuildPlayer();
        }

        [ContextMenu("Build FPS Hammer Player")]
        public void BuildPlayer()
        {
            if (_built) return;
            _built = true;

            // 1. CharacterController & Motor on root
            var cc = GetComponent<CharacterController>();
            if (cc == null) cc = gameObject.AddComponent<CharacterController>();
            cc.height = 1.80f;
            cc.radius = 0.34f;
            cc.center = new Vector3(0f, 0.90f, 0f);
            cc.stepOffset = 0.35f;

            var input = GetComponent<PlayerInputSource>() ?? gameObject.AddComponent<PlayerInputSource>();
            var motor = GetComponent<FirstPersonMotor>() ?? gameObject.AddComponent<FirstPersonMotor>();
            motor.BindInput(input);

            // 2. Camera Rig + Camera
            var rigObj = new GameObject("CameraRig");
            rigObj.transform.SetParent(transform, false);
            rigObj.transform.localPosition = new Vector3(0f, 1.62f, 0f);
            var camRig = rigObj.AddComponent<FirstPersonCameraRig>();

            Camera cam = Camera.main;
            if (cam == null)
            {
                var camObj = new GameObject("PlayerCamera");
                camObj.tag = "MainCamera";
                cam = camObj.AddComponent<Camera>();
                camObj.AddComponent<AudioListener>();
            }
            cam.nearClipPlane = 0.05f;
            cam.transform.SetParent(rigObj.transform, false);
            cam.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);

            camRig.Bind(input, motor, transform, cam);

            // 3. Grab
            var grab = GetComponent<PlayerGrab>() ?? gameObject.AddComponent<PlayerGrab>();
            grab.BindInput(input);

            // 4. Procedural Sledgehammer Hierarchy
            var weaponPivot = new GameObject("SledgehammerPivot").transform;
            weaponPivot.SetParent(rigObj.transform, false);

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material handleMat = CreateMat(shader, new Color(0.54f, 0.35f, 0.19f));
            Material gripMat = CreateMat(shader, new Color(0.14f, 0.14f, 0.15f));
            Material steelMat = CreateMat(shader, new Color(0.28f, 0.30f, 0.34f));

            // Hickory handle
            CreateVisual(PrimitiveType.Cylinder, "Handle", weaponPivot,
                new Vector3(0f, 0.34f, 0f), new Vector3(0.036f, 0.42f, 0.036f), Quaternion.identity, handleMat);

            // Rubber grip sleeve
            CreateVisual(PrimitiveType.Cylinder, "Grip", weaponPivot,
                new Vector3(0f, 0.08f, 0f), new Vector3(0.042f, 0.15f, 0.042f), Quaternion.identity, gripMat);

            // Heavy steel sledge head
            CreateVisual(PrimitiveType.Cube, "SteelHead", weaponPivot,
                new Vector3(0f, 0.74f, 0.01f), new Vector3(0.095f, 0.095f, 0.24f), Quaternion.identity, steelMat);

            // Steel collar
            CreateVisual(PrimitiveType.Cube, "Collar", weaponPivot,
                new Vector3(0f, 0.67f, 0f), new Vector3(0.058f, 0.05f, 0.068f), Quaternion.identity, gripMat);

            // Swept hitbox anchor at the center of the steel head
            var headAnchor = new GameObject("HeadSweepAnchor").transform;
            headAnchor.SetParent(weaponPivot, false);
            headAnchor.localPosition = new Vector3(0f, 0.74f, 0.08f);

            // 4. Sledgehammer Weapon Controller
            var weapon = GetComponent<SledgehammerWeapon>() ?? gameObject.AddComponent<SledgehammerWeapon>();
            weapon.Bind(input, motor, camRig, weaponPivot, headAnchor);
        }

        private static void CreateVisual(
            PrimitiveType type,
            string partName,
            Transform parent,
            Vector3 localPos,
            Vector3 localScale,
            Quaternion localRot,
            Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = partName;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;

            // Strip collider from viewmodel visuals so it never hits the player or triggers physics
            if (go.TryGetComponent(out Collider col))
            {
                if (Application.isPlaying) Destroy(col);
                else DestroyImmediate(col);
            }

            if (go.TryGetComponent(out MeshRenderer mr))
                mr.sharedMaterial = mat;
        }

        private static Material CreateMat(Shader shader, Color color)
        {
            var m = new Material(shader);
            m.color = color;
            return m;
        }

        private void OnGUI()
        {
            if (!_showCrosshair || Cursor.lockState != CursorLockMode.Locked) return;

            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            GUI.Box(new Rect(cx - 2f, cy - 2f, 4f, 4f), GUIContent.none);
            GUI.Label(
                new Rect(14f, 14f, 520f, 24f),
                "WASD: Move  |  Shift: Sprint  |  Space: Jump  |  LMB (Hold): Cleave  |  RMB (Hold): Overhead Slam  |  ESC: Cursor");
        }
    }
}