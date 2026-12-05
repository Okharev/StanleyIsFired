using System.Collections.Generic;
using System.IO;
using TimTest.FractureSystem;
using UnityEditor;
using UnityEngine;

namespace OfficeDestruction.Editor
{
    [CustomEditor(typeof(CompoundPropAssembly))]
    public sealed class CompoundPropAssemblyEditor : UnityEditor.Editor
    {
        private enum PropPreset
        {
            ThickWood,
            ThinLaminate,
            GlassCeramic,
            SheetMetal,
            HardPlastic
        }

        private enum SceneToolMode
        {
            Inspect,
            LinkJoints,
            UnlinkJoints
        }

        private struct PresetTuning
        {
            public float BaseBreak;
            public float BaseShatter;
            public float BaseDurability;
            public float JointMultiplier;
            public float StressTransfer;
            public float BeamAxialMult;
            public float SlabAxialMult;
            public int BeamShards;
            public int SlabShards;
            public float ImpulseTransferRatio;
            public float FractureDamping;
            public float GrainStretch;
            public float MinStaticSpeed;
        }

        // Serialized backing properties (native Undo + Prefab Override safe)
        private SerializedProperty _nodesProp;
        private SerializedProperty _edgesProp;

        // Authoring tool settings (per-inspector session)
        private PropPreset _preset = PropPreset.ThickWood;
        private MaterialProfile _defaultProfile;
        private float _targetTotalMass = 45f;
        private float _contactTolerance = 0.025f;
        private bool _addMissingColliders = true;
        private bool _includeInactiveChildren = false;

        // Scene View state
        private SceneToolMode _toolMode = SceneToolMode.Inspect;
        private int _selectedNode = -1;
        private int _selectedEdge = -1;
        private int _linkSourceNode = -1;
        private bool _showGraphOverlay = true;
        private bool _showGrainArrows = true;
        private bool _showLabels = false;
        private bool _showRawArrays = false;

        // Play mode test controls
        private float _testImpulse = 26f;
        private Vector3 _testDirection = Vector3.forward;

        private void OnEnable()
        {
            _nodesProp = serializedObject.FindProperty("_nodes");
            _edgesProp = serializedObject.FindProperty("_edges");

            // Adopt an already-assigned MaterialProfile from the first node if present
            if (_nodesProp != null && _nodesProp.arraySize > 0)
            {
                var firstProfile = _nodesProp.GetArrayElementAtIndex(0).FindPropertyRelative("Profile").objectReferenceValue as MaterialProfile;
                if (firstProfile != null) _defaultProfile = firstProfile;
            }
        }

        [MenuItem("GameObject/Office Destruction/Setup Compound Prop", false, 10)]
        private static void MenuSetupCompoundProp(MenuCommand command)
        {
            GameObject go = command.context as GameObject ?? Selection.activeGameObject;
            if (go == null) return;

            var rb = go.GetComponent<Rigidbody>();
            if (rb == null)
            {
                rb = Undo.AddComponent<Rigidbody>(go);
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            }

            if (go.GetComponent<CompoundPropAssembly>() == null)
                Undo.AddComponent<CompoundPropAssembly>(go);

            Selection.activeGameObject = go;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var assembly = (CompoundPropAssembly)target;

            DrawHeaderSummary();
            DrawValidationDiagnostics(assembly);

            EditorGUILayout.Space(6f);

            if (Application.isPlaying)
            {
                DrawPlayModeTester(assembly);
            }
            else
            {
                DrawAutoBuilderPanel(assembly);
                EditorGUILayout.Space(6f);
                DrawSceneToolBar();
                DrawSelectionInspector(assembly);
            }

            EditorGUILayout.Space(6f);
            _showRawArrays = EditorGUILayout.Foldout(_showRawArrays, "Raw Serialized Graph Data", true);
            if (_showRawArrays)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(_nodesProp, true);
                EditorGUILayout.PropertyField(_edgesProp, true);
                EditorGUI.indentLevel--;
            }

            if (serializedObject.ApplyModifiedProperties())
                SceneView.RepaintAll();
        }

        // ====================================================================
        // INSPECTOR SECTIONS
        // ====================================================================

        private void DrawHeaderSummary()
        {
            int nodeCount = _nodesProp.arraySize;
            int edgeCount = _edgesProp.arraySize;
            float totalMass = 0f;
            for (int i = 0; i < nodeCount; i++)
                totalMass += _nodesProp.GetArrayElementAtIndex(i).FindPropertyRelative("Mass").floatValue;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    $"Compound Prop Graph  |  {nodeCount} Parts  |  {edgeCount} Joints  |  {totalMass:F1} kg",
                    EditorStyles.boldLabel);
            }
        }

        private void DrawAutoBuilderPanel(CompoundPropAssembly assembly)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Auto-Build From Child Meshes", EditorStyles.boldLabel);

                _preset = (PropPreset)EditorGUILayout.EnumPopup("Material Preset", _preset);

                using (new EditorGUILayout.HorizontalScope())
                {
                    _defaultProfile = (MaterialProfile)EditorGUILayout.ObjectField(
                        "Material Profile", _defaultProfile, typeof(MaterialProfile), false);

                    if (GUILayout.Button("New Asset", GUILayout.Width(80f)))
                        CreatePresetProfileAsset(_preset);
                }

                _targetTotalMass = Mathf.Max(0.5f, EditorGUILayout.FloatField("Target Total Mass (kg)", _targetTotalMass));
                _contactTolerance = EditorGUILayout.Slider("Joint Snap Tolerance (m)", _contactTolerance, 0.002f, 0.12f);

                using (new EditorGUILayout.HorizontalScope())
                {
                    _addMissingColliders = EditorGUILayout.ToggleLeft("Add Missing BoxColliders", _addMissingColliders);
                    _includeInactiveChildren = EditorGUILayout.ToggleLeft("Include Inactive", _includeInactiveChildren);
                }

                EditorGUILayout.Space(4f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Auto-Build Parts & Joints", GUILayout.Height(28f)))
                    {
                        AutoBuildAssembly(assembly);
                    }

                    using (new EditorGUI.DisabledScope(_nodesProp.arraySize < 2))
                    {
                        if (GUILayout.Button("Rebuild Joints Only", GUILayout.Height(28f), GUILayout.Width(135f)))
                        {
                            RebuildEdgesFromCurrentNodes(assembly);
                        }
                    }
                }
            }
        }

        private void DrawSceneToolBar()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Scene View Graph Editor", EditorStyles.boldLabel);

                EditorGUI.BeginChangeCheck();
                _toolMode = (SceneToolMode)GUILayout.Toolbar(
                    (int)_toolMode,
                    new[] { "Inspect / Move Socket", "Link Joints", "Unlink Joints" },
                    GUILayout.Height(24f));
                if (EditorGUI.EndChangeCheck())
                {
                    _linkSourceNode = -1;
                    SceneView.RepaintAll();
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    _showGraphOverlay = EditorGUILayout.ToggleLeft("Graph Overlay", _showGraphOverlay, GUILayout.Width(115f));
                    _showGrainArrows = EditorGUILayout.ToggleLeft("Grain Axes", _showGrainArrows, GUILayout.Width(95f));
                    _showLabels = EditorGUILayout.ToggleLeft("Labels", _showLabels, GUILayout.Width(70f));
                    if (EditorGUI.EndChangeCheck())
                        SceneView.RepaintAll();
                }

                if (_toolMode == SceneToolMode.LinkJoints)
                {
                    string hint = _linkSourceNode < 0
                        ? "Click Node A in the Scene View to start a new joint."
                        : $"Node A = [{_linkSourceNode}] {GetNodeName(_linkSourceNode)}. Click Node B to connect (ESC to cancel).";
                    EditorGUILayout.HelpBox(hint, MessageType.Info);
                }
                else if (_toolMode == SceneToolMode.UnlinkJoints)
                {
                    EditorGUILayout.HelpBox("Click any joint socket sphere in the Scene View to delete that edge.", MessageType.Warning);
                }
            }
        }

        private void DrawSelectionInspector(CompoundPropAssembly assembly)
        {
            if (_selectedNode >= 0 && _selectedNode < _nodesProp.arraySize)
            {
                SerializedProperty nodeProp = _nodesProp.GetArrayElementAtIndex(_selectedNode);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField($"Selected Part [{_selectedNode}]: {GetNodeName(_selectedNode)}", EditorStyles.boldLabel);
                        if (GUILayout.Button("Ping", GUILayout.Width(48f)))
                        {
                            var col = nodeProp.FindPropertyRelative("Collider").objectReferenceValue;
                            if (col != null) EditorGUIUtility.PingObject(col);
                        }
                        if (GUILayout.Button("X", GUILayout.Width(24f))) _selectedNode = -1;
                    }

                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("Profile"));
                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("Mass"));
                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("Durability"));
                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("BreakImpulseThreshold"));
                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("ShatterImpulseThreshold"));
                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("StrongAxisLocal"), new GUIContent("Grain / Strong Axis"));
                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("AxialStrengthMult"));
                    EditorGUILayout.PropertyField(nodeProp.FindPropertyRelative("MaxShardOverride"));

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("Grain: X")) SetVector(nodeProp, "StrongAxisLocal", Vector3.right);
                        if (GUILayout.Button("Grain: Y")) SetVector(nodeProp, "StrongAxisLocal", Vector3.up);
                        if (GUILayout.Button("Grain: Z")) SetVector(nodeProp, "StrongAxisLocal", Vector3.forward);
                    }
                }
            }
            else if (_selectedEdge >= 0 && _selectedEdge < _edgesProp.arraySize)
            {
                SerializedProperty edgeProp = _edgesProp.GetArrayElementAtIndex(_selectedEdge);
                int a = edgeProp.FindPropertyRelative("NodeA").intValue;
                int b = edgeProp.FindPropertyRelative("NodeB").intValue;

                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField($"Selected Joint [{_selectedEdge}]: {GetNodeName(a)} <-> {GetNodeName(b)}", EditorStyles.boldLabel);
                        if (GUILayout.Button("Delete", GUILayout.Width(58f)))
                        {
                            _edgesProp.DeleteArrayElementAtIndex(_selectedEdge);
                            _selectedEdge = -1;
                            SceneView.RepaintAll();
                            return;
                        }
                        if (GUILayout.Button("X", GUILayout.Width(24f))) _selectedEdge = -1;
                    }

                    EditorGUILayout.PropertyField(edgeProp.FindPropertyRelative("JointStrength"));
                    EditorGUILayout.Slider(edgeProp.FindPropertyRelative("StressTransfer"), 0f, 1f, new GUIContent("Stress Transfer"));
                    EditorGUILayout.PropertyField(edgeProp.FindPropertyRelative("JointLocalPos"), new GUIContent("Socket Local Pos"));
                }
            }
        }

        private void DrawValidationDiagnostics(CompoundPropAssembly assembly)
        {
            int count = _nodesProp.arraySize;
            if (count == 0)
            {
                EditorGUILayout.HelpBox("No parts configured. Click 'Auto-Build Parts & Joints' to scan child meshes.", MessageType.Info);
                return;
            }

            if (count > 64)
            {
                EditorGUILayout.HelpBox($"Assembly has {count} parts. CompoundPropAssembly supports at most 64 parts (bitmask limit).", MessageType.Error);
            }

            int missingProfiles = 0;
            var unreadableMeshes = new List<Mesh>();

            for (int i = 0; i < count; i++)
            {
                SerializedProperty np = _nodesProp.GetArrayElementAtIndex(i);
                var profile = np.FindPropertyRelative("Profile").objectReferenceValue as MaterialProfile;
                if (profile == null) missingProfiles++;

                var mf = np.FindPropertyRelative("MeshFilter").objectReferenceValue as MeshFilter;
                if (mf != null && mf.sharedMesh != null && !mf.sharedMesh.isReadable)
                {
                    if (profile == null || profile.AllowVoronoiShatter)
                        unreadableMeshes.Add(mf.sharedMesh);
                }
            }

            if (missingProfiles > 0)
            {
                EditorGUILayout.HelpBox($"{missingProfiles} part(s) have no MaterialProfile assigned.", MessageType.Error);
            }

            if (unreadableMeshes.Count > 0)
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField(
                        $"{unreadableMeshes.Count} mesh(es) lack Read/Write (Voronoi shatter disabled on them).",
                        EditorStyles.wordWrappedMiniLabel);

                    if (!Application.isPlaying && GUILayout.Button("Fix Read/Write", GUILayout.Width(100f), GUILayout.Height(24f)))
                        FixUnreadableMeshes(unreadableMeshes);
                }
            }

            int islands = CountConnectedIslands(out int orphanedNodes);
            if (islands > 1)
            {
                EditorGUILayout.HelpBox(
                    $"Graph has {islands} disconnected islands ({orphanedNodes} part(s) outside the main cluster). " +
                    "Increase Joint Snap Tolerance or use Link Joints in the Scene View.",
                    MessageType.Warning);
            }
        }

        private void DrawPlayModeTester(CompoundPropAssembly assembly)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Play Mode Impact Tester", EditorStyles.boldLabel);
                _testImpulse = EditorGUILayout.Slider("Test Impulse (N*s)", _testImpulse, 1f, 80f);
                _testDirection = EditorGUILayout.Vector3Field("World Direction", _testDirection);

                string targetName = (_selectedNode >= 0 && _selectedNode < _nodesProp.arraySize)
                    ? $"[{_selectedNode}] {GetNodeName(_selectedNode)}"
                    : "Click a part in Scene View";

                EditorGUILayout.LabelField("Target Part", targetName);

                using (new EditorGUI.DisabledScope(_selectedNode < 0 || _selectedNode >= _nodesProp.arraySize))
                {
                    if (GUILayout.Button("Strike Selected Part", GUILayout.Height(28f)))
                    {
                        var col = _nodesProp.GetArrayElementAtIndex(_selectedNode)
                            .FindPropertyRelative("Collider").objectReferenceValue as BoxCollider;
                        if (col != null && col.gameObject.activeInHierarchy)
                        {
                            Vector3 dir = _testDirection.sqrMagnitude > 1e-4f ? _testDirection.normalized : Vector3.forward;
                            assembly.ApplyDirectHit(_selectedNode, col.bounds.center, dir * _testImpulse);
                        }
                    }
                }
            }
        }

        // ====================================================================
        // SCENE VIEW GRAPH OVERLAY & INTERACTION
        // ====================================================================

        private void OnSceneGUI()
        {
            if (!_showGraphOverlay) return;

            serializedObject.Update();
            var assembly = (CompoundPropAssembly)target;
            if (assembly == null) return;

            int nodeCount = _nodesProp.arraySize;
            int edgeCount = _edgesProp.arraySize;
            if (nodeCount == 0) return;

            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                _linkSourceNode = -1;
                _toolMode = SceneToolMode.Inspect;
                Repaint();
                Event.current.Use();
            }

            // Cache node world centers for fast line drawing
            Vector3[] centers = new Vector3[nodeCount];
            bool[] validNode = new bool[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                var col = _nodesProp.GetArrayElementAtIndex(i).FindPropertyRelative("Collider").objectReferenceValue as BoxCollider;
                if (col != null)
                {
                    centers[i] = col.transform.TransformPoint(col.center);
                    validNode[i] = true;
                }
            }

            // 1. Draw Structural Edges (color-coded by JointStrength)
            for (int e = 0; e < edgeCount; e++)
            {
                SerializedProperty ep = _edgesProp.GetArrayElementAtIndex(e);
                if (ep.FindPropertyRelative("IsBroken").boolValue) continue;

                int a = ep.FindPropertyRelative("NodeA").intValue;
                int b = ep.FindPropertyRelative("NodeB").intValue;
                if ((uint)a >= (uint)nodeCount || (uint)b >= (uint)nodeCount) continue;
                if (!validNode[a] || !validNode[b]) continue;

                float strength = ep.FindPropertyRelative("JointStrength").floatValue;
                Vector3 socketLocal = ep.FindPropertyRelative("JointLocalPos").vector3Value;
                Vector3 socketWorld = assembly.transform.TransformPoint(socketLocal);

                bool isSelected = (e == _selectedEdge);
                Color edgeColor = isSelected ? Color.white : EvaluateStrengthColor(strength);

                Handles.color = edgeColor;
                float thickness = isSelected ? 4.5f : 2.5f;
                Handles.DrawAAPolyLine(thickness, centers[a], socketWorld, centers[b]);

                float handleSize = HandleUtility.GetHandleSize(socketWorld) * (isSelected ? 0.095f : 0.07f);
                if (_toolMode == SceneToolMode.UnlinkJoints)
                    Handles.color = new Color(1f, 0.2f, 0.2f, 0.95f);

                if (Handles.Button(socketWorld, Quaternion.identity, handleSize, handleSize * 1.25f, Handles.CubeHandleCap))
                {
                    if (_toolMode == SceneToolMode.UnlinkJoints)
                    {
                        _edgesProp.DeleteArrayElementAtIndex(e);
                        if (_selectedEdge == e) _selectedEdge = -1;
                        else if (_selectedEdge > e) _selectedEdge--;
                        serializedObject.ApplyModifiedProperties();
                        Repaint();
                        return;
                    }
                    else
                    {
                        _selectedEdge = e;
                        _selectedNode = -1;
                        Repaint();
                    }
                }

                if (_showLabels)
                    Handles.Label(socketWorld + Vector3.up * 0.04f, $"J{e}: {strength:F0} N*s");
            }

            // 2. Draggable socket PositionHandle for selected edge
            if (!Application.isPlaying && _toolMode == SceneToolMode.Inspect && _selectedEdge >= 0 && _selectedEdge < _edgesProp.arraySize)
            {
                SerializedProperty ep = _edgesProp.GetArrayElementAtIndex(_selectedEdge);
                SerializedProperty posProp = ep.FindPropertyRelative("JointLocalPos");
                Vector3 socketWorld = assembly.transform.TransformPoint(posProp.vector3Value);

                EditorGUI.BeginChangeCheck();
                Vector3 movedWorld = Handles.PositionHandle(socketWorld, assembly.transform.rotation);
                if (EditorGUI.EndChangeCheck())
                {
                    posProp.vector3Value = assembly.transform.InverseTransformPoint(movedWorld);
                    serializedObject.ApplyModifiedProperties();
                }
            }

            // 3. Draw Part Nodes & Grain Axis Arrows
            for (int i = 0; i < nodeCount; i++)
            {
                if (!validNode[i]) continue;
                SerializedProperty np = _nodesProp.GetArrayElementAtIndex(i);
                var col = np.FindPropertyRelative("Collider").objectReferenceValue as BoxCollider;

                bool isSelected = (i == _selectedNode);
                bool isLinkSource = (i == _linkSourceNode);

                float dotSize = HandleUtility.GetHandleSize(centers[i]) * (isSelected || isLinkSource ? 0.11f : 0.08f);
                Handles.color = isLinkSource
                    ? new Color(0.2f, 1f, 0.95f, 1f)
                    : (isSelected ? new Color(1f, 0.85f, 0.15f, 1f) : new Color(0.25f, 0.65f, 1f, 0.85f));

                if (Handles.Button(centers[i], Quaternion.identity, dotSize, dotSize * 1.2f, Handles.SphereHandleCap))
                {
                    HandleNodeSceneClick(assembly, i);
                }

                if (_showGrainArrows && col != null)
                {
                    Vector3 grainLocal = np.FindPropertyRelative("StrongAxisLocal").vector3Value;
                    if (grainLocal.sqrMagnitude > 1e-4f)
                    {
                        Vector3 grainWorld = col.transform.TransformDirection(grainLocal).normalized;
                        float arrowLen = HandleUtility.GetHandleSize(centers[i]) * 0.35f;
                        Handles.color = new Color(0.15f, 0.9f, 1f, isSelected ? 0.95f : 0.45f);
                        Handles.ArrowHandleCap(0, centers[i], Quaternion.LookRotation(grainWorld), arrowLen, EventType.Repaint);
                    }
                }

                if (_showLabels)
                {
                    float brk = np.FindPropertyRelative("BreakImpulseThreshold").floatValue;
                    float shat = np.FindPropertyRelative("ShatterImpulseThreshold").floatValue;
                    Handles.Label(centers[i] + Vector3.up * 0.06f, $"[{i}] {col.name} (B:{brk:F0} / S:{shat:F0})");
                }
            }
        }

        private void HandleNodeSceneClick(CompoundPropAssembly assembly, int clickedIndex)
        {
            if (_toolMode == SceneToolMode.LinkJoints)
            {
                if (_linkSourceNode < 0)
                {
                    _linkSourceNode = clickedIndex;
                }
                else if (_linkSourceNode == clickedIndex)
                {
                    _linkSourceNode = -1;
                }
                else
                {
                    AddOrSelectEdge(assembly, _linkSourceNode, clickedIndex);
                    _linkSourceNode = -1;
                }
                Repaint();
                return;
            }

            _selectedNode = clickedIndex;
            _selectedEdge = -1;
            Repaint();
        }

        // ====================================================================
        // AUTO-BUILDER & OBB JOINT SOLVER
        // ====================================================================

        private void AutoBuildAssembly(CompoundPropAssembly assembly)
        {
            Transform root = assembly.transform;
            var filters = assembly.GetComponentsInChildren<MeshFilter>(_includeInactiveChildren);
            var candidates = new List<MeshFilter>(filters.Length);

            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf.gameObject == assembly.gameObject) continue; // Compound parts must be children
                if (mf.sharedMesh == null) continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null) continue;
                candidates.Add(mf);
                if (candidates.Count == 64) break;
            }

            if (candidates.Count == 0)
            {
                Debug.LogWarning("[CompoundPropAssemblyEditor] No child MeshFilter + MeshRenderer parts found.", assembly);
                return;
            }

            if (_defaultProfile == null)
            {
                CreatePresetProfileAsset(_preset);
            }

            PresetTuning tuning = GetPresetTuning(_preset);

            // Ensure BoxColliders and compute per-part volumes & cross-sections
            int n = candidates.Count;
            var colliders = new BoxCollider[n];
            var volumes = new float[n];
            var crossSections = new float[n];
            var isSlenderBeam = new bool[n];
            var grainAxes = new Vector3[n];

            float totalVolume = 0f;
            float avgCrossSection = 0f;

            for (int i = 0; i < n; i++)
            {
                MeshFilter mf = candidates[i];
                BoxCollider col = mf.GetComponent<BoxCollider>();
                if (col == null && _addMissingColliders)
                {
                    col = Undo.AddComponent<BoxCollider>(mf.gameObject);
                    Bounds mb = mf.sharedMesh.bounds;
                    col.center = mb.center;
                    col.size = mb.size;
                }
                colliders[i] = col;

                Vector3 worldDims = col != null
                    ? AbsVec(Vector3.Scale(col.size, mf.transform.lossyScale))
                    : AbsVec(Vector3.Scale(mf.sharedMesh.bounds.size, mf.transform.lossyScale));

                // Accurate mesh volume via MeshSlicer when readable, fallback to OBB volume
                float vol;
                if (mf.sharedMesh.isReadable)
                {
                    var sm = MeshSlicer.FromUnityMesh(mf.sharedMesh, mf.transform.lossyScale);
                    vol = Mathf.Max(1e-5f, MeshSlicer.ComputeVolume(sm));
                }
                else
                {
                    vol = Mathf.Max(1e-5f, worldDims.x * worldDims.y * worldDims.z);
                }

                volumes[i] = vol;
                totalVolume += vol;

                // Infer StrongAxisLocal (grain / beam axis) from longest dimension
                grainAxes[i] = LongestAxis(worldDims);

                Sort3(worldDims.x, worldDims.y, worldDims.z, out float dMin, out float dMid, out float dMax);
                float cross = Mathf.Sqrt(Mathf.Max(1e-4f, dMin * dMid));
                crossSections[i] = cross;
                avgCrossSection += cross;

                // Slender rod/leg if longest dim is > 2.2x middle dim
                isSlenderBeam[i] = (dMax / Mathf.Max(1e-4f, dMid)) > 2.2f;
            }

            totalVolume = Mathf.Max(1e-5f, totalVolume);
            avgCrossSection = Mathf.Max(1e-4f, avgCrossSection / n);

            _nodesProp.arraySize = n;
            for (int i = 0; i < n; i++)
            {
                SerializedProperty np = _nodesProp.GetArrayElementAtIndex(i);
                MeshFilter mf = candidates[i];
                var mr = mf.GetComponent<MeshRenderer>();

                float mass = Mathf.Max(0.25f, _targetTotalMass * (volumes[i] / totalVolume));
                float thickScale = Mathf.Clamp(crossSections[i] / avgCrossSection, 0.45f, 1.85f);

                bool beam = isSlenderBeam[i];
                float breakImp = Mathf.Round(tuning.BaseBreak * thickScale * (beam ? 0.72f : 1.15f));
                float shatterImp = Mathf.Round(tuning.BaseShatter * thickScale * (beam ? 1.25f : 0.92f));
                float durability = Mathf.Round(tuning.BaseDurability * thickScale);

                np.FindPropertyRelative("Collider").objectReferenceValue = colliders[i];
                np.FindPropertyRelative("MeshFilter").objectReferenceValue = mf;
                np.FindPropertyRelative("Renderer").objectReferenceValue = mr;
                np.FindPropertyRelative("Profile").objectReferenceValue = _defaultProfile;
                np.FindPropertyRelative("StrongAxisLocal").vector3Value = grainAxes[i];
                np.FindPropertyRelative("AxialStrengthMult").floatValue = beam ? tuning.BeamAxialMult : tuning.SlabAxialMult;
                np.FindPropertyRelative("Durability").floatValue = Mathf.Max(4f, durability);
                np.FindPropertyRelative("BreakImpulseThreshold").floatValue = Mathf.Max(3f, breakImp);
                np.FindPropertyRelative("ShatterImpulseThreshold").floatValue = Mathf.Max(3f, shatterImp);
                np.FindPropertyRelative("Mass").floatValue = mass;
                np.FindPropertyRelative("MaxShardOverride").intValue = beam ? tuning.BeamShards : tuning.SlabShards;
            }

            RebuildEdgesFromCurrentNodes(assembly);
            _selectedNode = -1;
            _selectedEdge = -1;
            serializedObject.ApplyModifiedProperties();
            SceneView.RepaintAll();
        }

        private void RebuildEdgesFromCurrentNodes(CompoundPropAssembly assembly)
        {
            int n = _nodesProp.arraySize;
            PresetTuning tuning = GetPresetTuning(_preset);

            var newEdges = new List<StructuralEdge>(n * 2);

            for (int i = 0; i < n; i++)
            {
                var colA = _nodesProp.GetArrayElementAtIndex(i).FindPropertyRelative("Collider").objectReferenceValue as BoxCollider;
                if (colA == null) continue;
                Bounds boundsA = colA.bounds;
                boundsA.Expand(_contactTolerance * 2f);

                float breakA = _nodesProp.GetArrayElementAtIndex(i).FindPropertyRelative("BreakImpulseThreshold").floatValue;

                for (int j = i + 1; j < n; j++)
                {
                    var colB = _nodesProp.GetArrayElementAtIndex(j).FindPropertyRelative("Collider").objectReferenceValue as BoxCollider;
                    if (colB == null) continue;

                    // Broadphase world AABB reject
                    if (!boundsA.Intersects(colB.bounds)) continue;

                    // Narrowphase OBB closest-point convergence (handles rotated legs/braces accurately)
                    if (!TryFindOBBContact(colA, colB, _contactTolerance, out Vector3 socketWorld))
                        continue;

                    float breakB = _nodesProp.GetArrayElementAtIndex(j).FindPropertyRelative("BreakImpulseThreshold").floatValue;
                    float jointStrength = Mathf.Round(Mathf.Min(breakA, breakB) * tuning.JointMultiplier);

                    newEdges.Add(new StructuralEdge
                    {
                        NodeA = i,
                        NodeB = j,
                        JointStrength = Mathf.Max(3f, jointStrength),
                        StressTransfer = tuning.StressTransfer,
                        JointLocalPos = assembly.transform.InverseTransformPoint(socketWorld),
                        IsBroken = false
                    });
                }
            }

            _edgesProp.arraySize = newEdges.Count;
            for (int e = 0; e < newEdges.Count; e++)
                WriteEdgeProperty(_edgesProp.GetArrayElementAtIndex(e), newEdges[e]);

            serializedObject.ApplyModifiedProperties();
            SceneView.RepaintAll();
        }

        private void AddOrSelectEdge(CompoundPropAssembly assembly, int nodeA, int nodeB)
        {
            // Check if edge already exists
            for (int e = 0; e < _edgesProp.arraySize; e++)
            {
                SerializedProperty ep = _edgesProp.GetArrayElementAtIndex(e);
                int a = ep.FindPropertyRelative("NodeA").intValue;
                int b = ep.FindPropertyRelative("NodeB").intValue;
                if ((a == nodeA && b == nodeB) || (a == nodeB && b == nodeA))
                {
                    _selectedEdge = e;
                    _selectedNode = -1;
                    return;
                }
            }

            var colA = _nodesProp.GetArrayElementAtIndex(nodeA).FindPropertyRelative("Collider").objectReferenceValue as BoxCollider;
            var colB = _nodesProp.GetArrayElementAtIndex(nodeB).FindPropertyRelative("Collider").objectReferenceValue as BoxCollider;

            Vector3 socketWorld;
            if (colA != null && colB != null)
            {
                TryFindOBBContact(colA, colB, float.MaxValue, out socketWorld);
            }
            else
            {
                socketWorld = assembly.transform.position;
            }

            float breakA = _nodesProp.GetArrayElementAtIndex(nodeA).FindPropertyRelative("BreakImpulseThreshold").floatValue;
            float breakB = _nodesProp.GetArrayElementAtIndex(nodeB).FindPropertyRelative("BreakImpulseThreshold").floatValue;
            PresetTuning tuning = GetPresetTuning(_preset);

            int idx = _edgesProp.arraySize;
            _edgesProp.InsertArrayElementAtIndex(idx);
            WriteEdgeProperty(_edgesProp.GetArrayElementAtIndex(idx), new StructuralEdge
            {
                NodeA = nodeA,
                NodeB = nodeB,
                JointStrength = Mathf.Max(3f, Mathf.Round(Mathf.Min(breakA, breakB) * tuning.JointMultiplier)),
                StressTransfer = tuning.StressTransfer,
                JointLocalPos = assembly.transform.InverseTransformPoint(socketWorld),
                IsBroken = false
            });

            _selectedEdge = idx;
            _selectedNode = -1;
            serializedObject.ApplyModifiedProperties();
        }

        // ====================================================================
        // HELPERS & PRESETS
        // ====================================================================

        private static bool TryFindOBBContact(BoxCollider a, BoxCollider b, float tolerance, out Vector3 contactWorld)
        {
            Vector3 pA = a.transform.TransformPoint(a.center);
            Vector3 pB = b.transform.TransformPoint(b.center);

            // Alternating projection converges to exact contact patch between two convex OBBs
            for (int iter = 0; iter < 4; iter++)
            {
                pB = ClosestPointOnOBB(b, pA);
                pA = ClosestPointOnOBB(a, pB);
            }

            contactWorld = (pA + pB) * 0.5f;
            return (pA - pB).sqrMagnitude <= tolerance * tolerance;
        }

        private static Vector3 ClosestPointOnOBB(BoxCollider box, Vector3 worldPoint)
        {
            Vector3 local = box.transform.InverseTransformPoint(worldPoint);
            Vector3 half = box.size * 0.5f;
            Vector3 min = box.center - half;
            Vector3 max = box.center + half;

            Vector3 clamped = new Vector3(
                Mathf.Clamp(local.x, min.x, max.x),
                Mathf.Clamp(local.y, min.y, max.y),
                Mathf.Clamp(local.z, min.z, max.z));

            return box.transform.TransformPoint(clamped);
        }

        private void CreatePresetProfileAsset(PropPreset preset)
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "Create Material Profile",
                $"MatProfile_{preset}",
                "asset",
                "Save new MaterialProfile asset for this prop preset.");

            if (string.IsNullOrEmpty(path)) return;

            PresetTuning t = GetPresetTuning(preset);
            var profile = CreateInstance<MaterialProfile>();
            profile.ImpulseTransferRatio = t.ImpulseTransferRatio;
            profile.FractureDamping = t.FractureDamping;
            profile.GrainStretchFactor = t.GrainStretch;
            profile.MinStaticImpactSpeed = t.MinStaticSpeed;
            profile.MaxShardCount = t.SlabShards;
            profile.MinShardCount = Mathf.Max(4, t.BeamShards - 2);

            AssetDatabase.CreateAsset(profile, path);
            AssetDatabase.SaveAssets();
            _defaultProfile = profile;
            EditorGUIUtility.PingObject(profile);
        }

        private static void FixUnreadableMeshes(List<Mesh> meshes)
        {
            var uniquePaths = new HashSet<string>();
            for (int i = 0; i < meshes.Count; i++)
            {
                string path = AssetDatabase.GetAssetPath(meshes[i]);
                if (!string.IsNullOrEmpty(path)) uniquePaths.Add(path);
            }

            int fixedCount = 0;
            foreach (string path in uniquePaths)
            {
                if (AssetImporter.GetAtPath(path) is ModelImporter importer && !importer.isReadable)
                {
                    importer.isReadable = true;
                    importer.SaveAndReimport();
                    fixedCount++;
                }
            }

            if (fixedCount > 0)
                Debug.Log($"[CompoundPropAssemblyEditor] Enabled Read/Write on {fixedCount} model asset(s).");
        }

        private int CountConnectedIslands(out int orphanedCount)
        {
            int n = _nodesProp.arraySize;
            orphanedCount = 0;
            if (n <= 1) return n;

            var adj = new ulong[n];
            for (int e = 0; e < _edgesProp.arraySize; e++)
            {
                SerializedProperty ep = _edgesProp.GetArrayElementAtIndex(e);
                if (ep.FindPropertyRelative("IsBroken").boolValue) continue;
                int a = ep.FindPropertyRelative("NodeA").intValue;
                int b = ep.FindPropertyRelative("NodeB").intValue;
                if ((uint)a >= (uint)n || (uint)b >= (uint)n) continue;
                adj[a] |= 1UL << b;
                adj[b] |= 1UL << a;
            }

            ulong unvisited = (n == 64) ? ulong.MaxValue : (1UL << n) - 1UL;
            int islands = 0;
            int largestSize = 0;

            while (unvisited != 0UL)
            {
                int seed = TrailingZeroCount(unvisited);
                ulong frontier = 1UL << seed;
                ulong comp = 0UL;
                while (frontier != 0UL)
                {
                    comp |= frontier;
                    ulong next = 0UL;
                    ulong tmp = frontier;
                    while (tmp != 0UL)
                    {
                        int u = TrailingZeroCount(tmp);
                        tmp &= tmp - 1UL;
                        next |= adj[u] & ~comp;
                    }
                    frontier = next;
                }
                unvisited &= ~comp;
                islands++;

                int size = PopCount(comp);
                if (size > largestSize) largestSize = size;
            }

            orphanedCount = n - largestSize;
            return islands;
        }

        private string GetNodeName(int index)
        {
            if ((uint)index >= (uint)_nodesProp.arraySize) return "Invalid";
            var col = _nodesProp.GetArrayElementAtIndex(index).FindPropertyRelative("Collider").objectReferenceValue;
            return col != null ? col.name : $"Part_{index}";
        }

        private static void WriteEdgeProperty(SerializedProperty ep, in StructuralEdge edge)
        {
            ep.FindPropertyRelative("NodeA").intValue = edge.NodeA;
            ep.FindPropertyRelative("NodeB").intValue = edge.NodeB;
            ep.FindPropertyRelative("JointStrength").floatValue = edge.JointStrength;
            ep.FindPropertyRelative("StressTransfer").floatValue = edge.StressTransfer;
            ep.FindPropertyRelative("JointLocalPos").vector3Value = edge.JointLocalPos;
            ep.FindPropertyRelative("IsBroken").boolValue = edge.IsBroken;
        }

        private static void SetVector(SerializedProperty parent, string relName, Vector3 val)
        {
            parent.FindPropertyRelative(relName).vector3Value = val;
        }

        private static Color EvaluateStrengthColor(float strength)
        {
            float t = Mathf.InverseLerp(6f, 36f, strength);
            return t < 0.5f
                ? Color.Lerp(new Color(1f, 0.25f, 0.15f), new Color(1f, 0.85f, 0.15f), t * 2f)
                : Color.Lerp(new Color(1f, 0.85f, 0.15f), new Color(0.2f, 0.9f, 0.35f), (t - 0.5f) * 2f);
        }

        private static PresetTuning GetPresetTuning(PropPreset preset)
        {
            return preset switch
            {
                PropPreset.ThickWood => new PresetTuning
                {
                    BaseBreak = 26f, BaseShatter = 30f, BaseDurability = 42f,
                    JointMultiplier = 1.05f, StressTransfer = 0.55f,
                    BeamAxialMult = 3.2f, SlabAxialMult = 2.0f,
                    BeamShards = 8, SlabShards = 14,
                    ImpulseTransferRatio = 0.38f, FractureDamping = 0.28f,
                    GrainStretch = 3.8f, MinStaticSpeed = 5.0f
                },
                PropPreset.ThinLaminate => new PresetTuning
                {
                    BaseBreak = 12f, BaseShatter = 16f, BaseDurability = 20f,
                    JointMultiplier = 0.95f, StressTransfer = 0.45f,
                    BeamAxialMult = 2.4f, SlabAxialMult = 1.6f,
                    BeamShards = 7, SlabShards = 12,
                    ImpulseTransferRatio = 0.28f, FractureDamping = 0.20f,
                    GrainStretch = 2.6f, MinStaticSpeed = 4.0f
                },
                PropPreset.GlassCeramic => new PresetTuning
                {
                    BaseBreak = 6f, BaseShatter = 5f, BaseDurability = 8f,
                    JointMultiplier = 0.90f, StressTransfer = 0.70f,
                    BeamAxialMult = 1.2f, SlabAxialMult = 1.1f,
                    BeamShards = 10, SlabShards = 20,
                    ImpulseTransferRatio = 0.10f, FractureDamping = 0.08f,
                    GrainStretch = 1.0f, MinStaticSpeed = 2.2f
                },
                PropPreset.SheetMetal => new PresetTuning
                {
                    BaseBreak = 32f, BaseShatter = 55f, BaseDurability = 65f,
                    JointMultiplier = 0.85f, StressTransfer = 0.65f,
                    BeamAxialMult = 2.2f, SlabAxialMult = 1.8f,
                    BeamShards = 6, SlabShards = 8,
                    ImpulseTransferRatio = 0.68f, FractureDamping = 0.35f,
                    GrainStretch = 1.3f, MinStaticSpeed = 7.0f
                },
                _ => new PresetTuning // HardPlastic
                {
                    BaseBreak = 11f, BaseShatter = 15f, BaseDurability = 18f,
                    JointMultiplier = 0.90f, StressTransfer = 0.40f,
                    BeamAxialMult = 1.9f, SlabAxialMult = 1.4f,
                    BeamShards = 6, SlabShards = 11,
                    ImpulseTransferRatio = 0.22f, FractureDamping = 0.16f,
                    GrainStretch = 1.2f, MinStaticSpeed = 4.2f
                }
            };
        }

        private static Vector3 AbsVec(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        private static Vector3 LongestAxis(Vector3 dims)
        {
            if (dims.y >= dims.x && dims.y >= dims.z) return Vector3.up;
            if (dims.x >= dims.z) return Vector3.right;
            return Vector3.forward;
        }

        private static void Sort3(float a, float b, float c, out float min, out float mid, out float max)
        {
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            min = a; mid = b; max = c;
        }

        private static int TrailingZeroCount(ulong value)
        {
            int c = 0;
            while ((value & 1UL) == 0UL) { value >>= 1; c++; }
            return c;
        }

        private static int PopCount(ulong value)
        {
            int c = 0;
            while (value != 0UL) { value &= value - 1UL; c++; }
            return c;
        }
    }
}