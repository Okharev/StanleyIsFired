using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DecalTools.Editor
{
    /// <summary>
    /// Ensures transient live previews never pollute saved scenes, Play Mode, or script reloads,
    /// and temporarily restores hidden baked decals during Ctrl+S saves.
    /// </summary>
    [InitializeOnLoad]
    internal static class VerticalDecalPreviewLifecycle
    {
        private static readonly List<ProceduralVerticalDecalGenerator> RestoredForSave = new List<ProceduralVerticalDecalGenerator>();

        static VerticalDecalPreviewLifecycle()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneSaved += OnSceneSaved;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode)
                ClearAllPreviews(restoreBaked: true);
        }

        private static void OnBeforeAssemblyReload()
        {
            ClearAllPreviews(restoreBaked: true);
        }

        private static void OnSceneSaving(Scene scene, string path)
        {
            RestoredForSave.Clear();
            var all = UnityEngine.Object.FindObjectsByType<ProceduralVerticalDecalGenerator>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                ProceduralVerticalDecalGenerator g = all[i];
                if (g != null && g.gameObject.scene == scene && g.IsPreviewActive)
                {
                    RestoredForSave.Add(g);
                    g.ClearPreview(restoreBaked: true);
                }
            }
        }

        private static void OnSceneSaved(Scene scene)
        {
            if (RestoredForSave.Count == 0)
                return;

            var toRestore = new List<ProceduralVerticalDecalGenerator>(RestoredForSave);
            RestoredForSave.Clear();

            EditorApplication.delayCall += () =>
            {
                if (Application.isPlaying)
                    return;
                for (int i = 0; i < toRestore.Count; i++)
                {
                    if (toRestore[i] != null)
                        toRestore[i].GeneratePreview(forceRescan: false);
                }
                SceneView.RepaintAll();
            };
        }

        private static void ClearAllPreviews(bool restoreBaked)
        {
            var all = UnityEngine.Object.FindObjectsByType<ProceduralVerticalDecalGenerator>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].IsPreviewActive)
                    all[i].ClearPreview(restoreBaked);
            }
        }
    }

    [CustomEditor(typeof(ProceduralVerticalDecalGenerator))]
    public sealed class ProceduralVerticalDecalGeneratorEditor : UnityEditor.Editor
    {
        private const double SliderDebounceSeconds = 0.06;
        private static readonly string[] ExcludedProperties = { "m_Script", "_decalPool" };

        private readonly BoxBoundsHandle _boundsHandle = new BoxBoundsHandle();
        private List<DiscoveredDecalPack> _discoveredPacks = new List<DiscoveredDecalPack>();
        private readonly HashSet<string> _selectedPacks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private string _searchFilter = string.Empty;
        private Vector2 _poolScroll;
        private bool _showPoolSection = true;
        private bool _showPackSizes = true;
        private bool _showRawPool;
        private readonly Dictionary<string, Vector2> _packSizeDrafts = new Dictionary<string, Vector2>(StringComparer.OrdinalIgnoreCase);

        private bool _previewRefreshQueued;
        private bool _previewForceRescan;
        private double _nextPreviewRefreshTime;
        private Vector3 _lastGeneratorPosition;
        private bool _hasLastPosition;

        [MenuItem("Tools/Decals/Create Vertical Decal Generator", priority = 10)]
        [MenuItem("GameObject/Effects/Procedural Vertical Decal Generator", false, 15)]
        public static void CreateGenerator()
        {
            var existing = FindObjectsByType<ProceduralVerticalDecalGenerator>(FindObjectsInactive.Include);
            string goName = existing.Length == 0
                ? "VerticalDecalGenerator"
                : $"VerticalDecalGenerator_{existing.Length + 1}";

            var go = new GameObject(goName);
            Undo.RegisterCreatedObjectUndo(go, "Create Vertical Decal Generator");
            go.AddComponent<ProceduralVerticalDecalGenerator>();
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
            EditorSceneManager.MarkSceneDirty(go.scene);
        }

        [MenuItem("Tools/Decals/Bake All Active Previews", priority = 11)]
        public static void BakeAllActivePreviews()
        {
            var all = FindObjectsByType<ProceduralVerticalDecalGenerator>(FindObjectsInactive.Exclude);
            var previewing = new List<ProceduralVerticalDecalGenerator>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].IsPreviewActive)
                    previewing.Add(all[i]);
            }

            if (previewing.Count == 0)
            {
                Debug.Log("[DecalTools] No active decal previews to bake.");
                return;
            }

            previewing.Sort((a, b) => a.transform.GetSiblingIndex().CompareTo(b.transform.GetSiblingIndex()));

            Undo.SetCurrentGroupName("Bake All Decal Previews");
            int group = Undo.GetCurrentGroup();
            int total = 0;

            for (int i = 0; i < previewing.Count; i++)
            {
                ProceduralVerticalDecalGenerator g = previewing[i];
                Undo.RecordObject(g, "Bake Decal Preview");
                GenerationStats s = g.BakePreview(recordUndo: true, forceRescan: false);
                total += s.PlacedCount;
                EditorUtility.SetDirty(g);
                if (!Application.isPlaying)
                    EditorSceneManager.MarkSceneDirty(g.gameObject.scene);
            }

            Undo.CollapseUndoOperations(group);
            SceneView.RepaintAll();
            Debug.Log($"[DecalTools] Baked {previewing.Count} preview(s): {total} total decal(s) committed to scene.");
        }

        [MenuItem("Tools/Decals/Regenerate All Generators in Scene", priority = 12)]
        public static void RegenerateAllInScene()
        {
            var all = FindObjectsByType<ProceduralVerticalDecalGenerator>(FindObjectsInactive.Exclude);
            if (all.Length == 0)
            {
                Debug.LogWarning("[DecalTools] No active ProceduralVerticalDecalGenerator found in loaded scenes.");
                return;
            }

            Undo.SetCurrentGroupName("Regenerate All Vertical Decals");
            int group = Undo.GetCurrentGroup();

            for (int i = 0; i < all.Length; i++)
            {
                Undo.RecordObject(all[i], "Clear Vertical Decals");
                all[i].ClearPreview(restoreBaked: true);
                all[i].ClearGenerated(recordUndo: true);
                all[i].InvalidateSurfaceCache();
            }

            // Place in hierarchy order (tip: put Poster generator above PostIt generator!)
            Array.Sort(all, (a, b) => a.transform.GetSiblingIndex().CompareTo(b.transform.GetSiblingIndex()));

            int totalPlaced = 0;
            for (int i = 0; i < all.Length; i++)
            {
                Undo.RecordObject(all[i], "Generate Vertical Decals");
                GenerationStats s = all[i].Generate(recordUndo: true);
                totalPlaced += s.PlacedCount;
                EditorUtility.SetDirty(all[i]);
                if (!Application.isPlaying)
                    EditorSceneManager.MarkSceneDirty(all[i].gameObject.scene);
            }

            Undo.CollapseUndoOperations(group);
            SceneView.RepaintAll();
            Debug.Log($"[DecalTools] Regenerated {all.Length} generator(s): {totalPlaced} total decal(s) placed.");
        }

        private void OnEnable()
        {
            var gen = target as ProceduralVerticalDecalGenerator;
            if (gen != null)
            {
                if (gen.MigrateLegacyPoolIfNeeded())
                    EditorUtility.SetDirty(gen);
                _lastGeneratorPosition = gen.transform.position;
                _hasLastPosition = true;
            }

            RefreshDiscoveredPacks(selectAllIfEmpty: true);
            EditorApplication.update += OnEditorUpdate;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorUpdate;
            Undo.undoRedoPerformed -= OnUndoRedo;

            // Never run DestroyImmediate synchronously inside OnDisable (selection changes / domain reloads
            // destroy Inspectors mid-transition and can leave GameObjectInspector with null m_Targets).
            if (_previewRefreshQueued)
            {
                _previewRefreshQueued = false;
                bool forceRescan = _previewForceRescan;
                _previewForceRescan = false;
                var gen = target as ProceduralVerticalDecalGenerator;
                if (gen != null && gen.IsPreviewActive && !Application.isPlaying)
                {
                    EditorApplication.delayCall += () =>
                    {
                        if (gen != null && gen.IsPreviewActive && !Application.isPlaying && !EditorApplication.isCompiling)
                        {
                            gen.GeneratePreview(forceRescan);
                            SceneView.RepaintAll();
                        }
                    };
                }
            }
        }

        private void OnEditorUpdate()
        {
            var gen = target as ProceduralVerticalDecalGenerator;
            if (gen == null || Application.isPlaying)
                return;

            // Detect moving the generator Transform while InsideBoundsVolume preview is active
            if (gen.IsPreviewActive && gen.ScanScope == SurfaceScanScope.InsideBoundsVolume)
            {
                Vector3 currentPos = gen.transform.position;
                if (!_hasLastPosition || (currentPos - _lastGeneratorPosition).sqrMagnitude > 1e-6f)
                {
                    _lastGeneratorPosition = currentPos;
                    _hasLastPosition = true;
                    QueuePreviewRefresh(SliderDebounceSeconds, forceRescan: false);
                }
            }

            if (!_previewRefreshQueued || EditorApplication.timeSinceStartup < _nextPreviewRefreshTime)
                return;

            _previewRefreshQueued = false;
            bool forceRescan = _previewForceRescan;
            _previewForceRescan = false;

            if (gen.IsPreviewActive)
            {
                gen.GeneratePreview(forceRescan);
                SceneView.RepaintAll();
                Repaint();
            }
        }

        private void OnUndoRedo()
        {
            var gen = target as ProceduralVerticalDecalGenerator;
            if (gen != null && gen.IsPreviewActive && !Application.isPlaying)
                QueuePreviewRefresh(0.0, forceRescan: false);
        }

        private void QueuePreviewRefresh(double delaySeconds, bool forceRescan)
        {
            if (Application.isPlaying)
                return;

            _previewForceRescan |= forceRescan;
            double targetTime = EditorApplication.timeSinceStartup + Math.Max(0.0, delaySeconds);
            if (!_previewRefreshQueued || delaySeconds <= 0.0)
                _nextPreviewRefreshTime = targetTime;
            else
                _nextPreviewRefreshTime = targetTime;

            _previewRefreshQueued = true;
        }

        private void RefreshIfPreviewing(ProceduralVerticalDecalGenerator gen, double delaySeconds = 0.0, bool forceRescan = false)
        {
            if (gen != null && gen.IsPreviewActive && !Application.isPlaying)
                QueuePreviewRefresh(delaySeconds, forceRescan);
        }

        public override void OnInspectorGUI()
        {
            var gen = target as ProceduralVerticalDecalGenerator;
            if (gen == null)
                return;

            if (gen.MigrateLegacyPoolIfNeeded())
            {
                EditorUtility.SetDirty(gen);
                serializedObject.Update();
            }

            DrawActionPanel(gen);
            EditorGUILayout.Space(6f);
            DrawPresets(gen);
            EditorGUILayout.Space(6f);
            DrawStats(gen);
            EditorGUILayout.Space(6f);
            DrawPackAndPoolPanel(gen);
            EditorGUILayout.Space(6f);

            serializedObject.Update();
            EditorGUI.BeginChangeCheck();
            DrawPropertiesExcluding(serializedObject, ExcludedProperties);

            _showRawPool = EditorGUILayout.Foldout(_showRawPool, "Advanced: Raw Pool Slots", true);
            if (_showRawPool)
            {
                SerializedProperty poolProp = serializedObject.FindProperty("_decalPool");
                if (poolProp != null)
                    EditorGUILayout.PropertyField(poolProp, new GUIContent("Decal Pool"), includeChildren: true);
            }

            bool paramsChanged = EditorGUI.EndChangeCheck();
            serializedObject.ApplyModifiedProperties();

            if (paramsChanged)
                RefreshIfPreviewing(gen, SliderDebounceSeconds, forceRescan: false);
        }

        private void DrawActionPanel(ProceduralVerticalDecalGenerator gen)
        {
            int activeCount = gen.CountActivePoolEntries();
            bool isPreviewing = gen.IsPreviewActive;
            int previewCount = gen.PreviewCount;
            int bakedCount = gen.SpawnedCount;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Procedural Vertical Decal Generator", EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();

                    Color prevColor = GUI.color;
                    if (isPreviewing)
                    {
                        GUI.color = new Color(0.45f, 1f, 0.55f);
                        GUILayout.Label($"● LIVE ({previewCount})", EditorStyles.miniBoldLabel);
                    }
                    else if (bakedCount > 0)
                    {
                        GUI.color = new Color(0.6f, 0.85f, 1f);
                        GUILayout.Label($"✓ BAKED ({bakedCount})", EditorStyles.miniBoldLabel);
                    }
                    else
                    {
                        GUI.color = new Color(0.75f, 0.75f, 0.75f);
                        GUILayout.Label("IDLE", EditorStyles.miniLabel);
                    }
                    GUI.color = prevColor;
                }

                if (activeCount == 0)
                {
                    EditorGUILayout.HelpBox(
                        gen.DecalPool.Count == 0
                            ? "Pool is empty. Pick one or more packs below (e.g. Poster or PostIt) and click Replace / Add, or drop assets into the drop box."
                            : $"No enabled items are usable in {gen.SpawnMode} mode. Check item toggles or switch Spawn Mode.",
                        MessageType.Warning);
                }

                if (Application.isPlaying)
                {
                    using (new EditorGUI.DisabledScope(activeCount == 0))
                    {
                        if (GUILayout.Button("Generate (Runtime)", GUILayout.Height(28f)))
                            gen.Generate(recordUndo: false);
                    }
                    return;
                }

                // Row 1: Live Preview toggle + Randomize Seed + Rescan Walls
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(activeCount == 0 && !isPreviewing))
                    {
                        Color prevBg = GUI.backgroundColor;
                        if (isPreviewing)
                            GUI.backgroundColor = new Color(0.45f, 0.95f, 0.55f);

                        string toggleLabel = isPreviewing ? "● Live Preview: ON" : "Start Live Preview";
                        if (GUILayout.Button(toggleLabel, GUILayout.Height(28f)))
                        {
                            if (isPreviewing)
                            {
                                _previewRefreshQueued = false;
                                gen.ClearPreview(restoreBaked: true);
                                SceneView.RepaintAll();
                            }
                            else
                            {
                                gen.GeneratePreview(forceRescan: false);
                                SceneView.RepaintAll();
                            }
                        }
                        GUI.backgroundColor = prevBg;
                    }

                    using (new EditorGUI.DisabledScope(activeCount == 0))
                    {
                        if (GUILayout.Button(new GUIContent("Randomize Seed", "Pick a new random seed and update immediately."), GUILayout.Width(112f), GUILayout.Height(28f)))
                        {
                            Undo.RecordObject(gen, "Randomize Decal Seed");
                            gen.RandomizeSeed();
                            EditorUtility.SetDirty(gen);
                            serializedObject.Update();
                            if (gen.IsPreviewActive)
                                QueuePreviewRefresh(0.0, forceRescan: false);
                            else
                                RunBake(gen, forceRescan: false);
                        }
                    }

                    if (GUILayout.Button(new GUIContent("Rescan", "Force rescan vertical surfaces after moving or editing scene walls."), GUILayout.Width(60f), GUILayout.Height(28f)))
                    {
                        gen.InvalidateSurfaceCache();
                        if (gen.IsPreviewActive)
                            QueuePreviewRefresh(0.0, forceRescan: true);
                        else
                            Debug.Log($"[DecalTools] Surface scan cache cleared for '{gen.name}'.", gen);
                    }
                }

                EditorGUILayout.Space(2f);

                // Row 2: Bake / Discard actions
                if (isPreviewing)
                {
                    EditorGUILayout.HelpBox(
                        "Live Preview is active (transient — not saved to the scene). Tweak any slider, preset, checkbox, or volume handle, then click Bake." +
                        (bakedCount > 0 ? $" Previous baked decals ({bakedCount}) are temporarily hidden until you Bake or Discard." : string.Empty),
                        MessageType.None);

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        Color prevBg = GUI.backgroundColor;
                        GUI.backgroundColor = new Color(0.55f, 0.82f, 1f);
                        using (new EditorGUI.DisabledScope(activeCount == 0))
                        {
                            if (GUILayout.Button("Bake to Scene", GUILayout.Height(30f)))
                            {
                                FlushPendingPreview(gen);
                                RunBake(gen, forceRescan: false);
                            }
                        }
                        GUI.backgroundColor = prevBg;

                        if (gen.SpawnMode == DecalSpawnMode.QuadPlane)
                        {
                            using (new EditorGUI.DisabledScope(previewCount == 0))
                            {
                                if (GUILayout.Button(new GUIContent("Bake Merged Mesh...", "Combine all preview quads into 1 single submeshed Mesh asset (1 draw call per material)."), GUILayout.Width(138f), GUILayout.Height(30f)))
                                {
                                    FlushPendingPreview(gen);
                                    BakeMergedMesh(gen);
                                }
                            }
                        }

                        if (GUILayout.Button("Discard", GUILayout.Width(66f), GUILayout.Height(30f)))
                        {
                            _previewRefreshQueued = false;
                            gen.ClearPreview(restoreBaked: true);
                            SceneView.RepaintAll();
                        }
                    }
                }
                else
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(activeCount == 0))
                        {
                            if (GUILayout.Button(bakedCount > 0 ? "Re-Bake to Scene" : "Bake to Scene", GUILayout.Height(24f)))
                                RunBake(gen, forceRescan: false);
                        }

                        if (gen.SpawnMode == DecalSpawnMode.QuadPlane && bakedCount > 1)
                        {
                            if (GUILayout.Button(new GUIContent("Merge Baked Mesh...", "Combine existing baked quads into 1 single Mesh asset."), GUILayout.Width(138f), GUILayout.Height(24f)))
                                BakeMergedMesh(gen);
                        }

                        using (new EditorGUI.DisabledScope(bakedCount == 0))
                        {
                            if (GUILayout.Button($"Clear ({bakedCount})", GUILayout.Width(80f), GUILayout.Height(24f)))
                                ClearBakedWithUndo(gen);
                        }
                    }
                }
            }
        }

        private void DrawPresets(ProceduralVerticalDecalGenerator gen)
        {
            EditorGUILayout.LabelField("Quick Presets", EditorStyles.miniBoldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Post-it Subtle", EditorStyles.miniButtonLeft))
                {
                    ApplyPresetWithUndo(gen, DistributionMode.Clustered, 0.25f, 250,
                        new Vector2(0.16f, 0.24f), 10f, new Vector2Int(2, 4), 0.42f, 0.22f,
                        minHeight: 0.65f, maxHeight: 2.35f, edgeMargin: 0.03f, minPatchArea: 0.25f);
                }
                if (GUILayout.Button("Post-it Chaos", EditorStyles.miniButtonMid))
                {
                    ApplyPresetWithUndo(gen, DistributionMode.Clustered, 1.2f, 600,
                        new Vector2(0.18f, 0.30f), 22f, new Vector2Int(4, 9), 0.65f, 0.18f,
                        minHeight: 0.45f, maxHeight: 2.55f, edgeMargin: 0.02f, minPatchArea: 0.20f);
                }
                if (GUILayout.Button("Posters", EditorStyles.miniButtonMid))
                {
                    ApplyPresetWithUndo(gen, DistributionMode.UniformRandom, 0.08f, 80,
                        new Vector2(0.75f, 1.15f), 3.5f, new Vector2Int(1, 1), 0.8f, 1.2f,
                        minHeight: 1.25f, maxHeight: 2.35f, edgeMargin: 0.08f, minPatchArea: 1.2f);
                }
                if (GUILayout.Button("Bulletin Grid", EditorStyles.miniButtonRight))
                {
                    ApplyPresetWithUndo(gen, DistributionMode.Grid, 6.0f, 400,
                        new Vector2(0.18f, 0.22f), 5f, new Vector2Int(1, 1), 0.3f, 0.24f,
                        minHeight: 0.65f, maxHeight: 2.35f, edgeMargin: 0.03f, minPatchArea: 0.25f);
                }
            }
        }

        private void DrawPackAndPoolPanel(ProceduralVerticalDecalGenerator gen)
        {
            int activeCount = gen.CountActivePoolEntries();
            int totalCount = gen.DecalPool.Count;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    _showPoolSection = EditorGUILayout.Foldout(
                        _showPoolSection,
                        $"Decal Packs & Pool  ({activeCount}/{totalCount} active)",
                        true,
                        EditorStyles.foldoutHeader);

                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Refresh Packs", EditorStyles.miniButton, GUILayout.Width(92f)))
                        RefreshDiscoveredPacks(selectAllIfEmpty: false);
                }

                if (!_showPoolSection)
                    return;

                EditorGUILayout.Space(4f);
                DrawDiscoveredPacksPicker(gen);

                EditorGUILayout.Space(4f);
                DrawDropZone(gen);

                if (gen.DecalPool.Count > 0)
                {
                    EditorGUILayout.Space(6f);
                    DrawPoolChecklist(gen);
                }
            }
        }

        private void DrawDiscoveredPacksPicker(ProceduralVerticalDecalGenerator gen)
        {
            if (_discoveredPacks.Count == 0)
            {
                EditorGUILayout.LabelField(
                    $"No pack subfolders found under {DecalAssetBuilder.GetMaterialRootFolder()}.",
                    EditorStyles.centeredGreyMiniLabel);

                if (GUILayout.Button("Add Folder...", EditorStyles.miniButton, GUILayout.Height(22f)))
                    PickAndAddCustomFolder(gen);
                return;
            }

            EditorGUILayout.LabelField("Detected Packs", EditorStyles.miniBoldLabel);

            int col = 0;
            const int maxPerRow = 3;
            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < _discoveredPacks.Count; i++)
            {
                DiscoveredDecalPack pack = _discoveredPacks[i];
                bool isSelected = _selectedPacks.Contains(pack.Name);
                string label = $"{pack.DisplayName} ({pack.Items.Count})";

                bool next = GUILayout.Toggle(isSelected, label, EditorStyles.miniButton, GUILayout.Height(22f));
                if (next != isSelected)
                {
                    if (next) _selectedPacks.Add(pack.Name);
                    else _selectedPacks.Remove(pack.Name);
                }

                col++;
                if (col >= maxPerRow && i + 1 < _discoveredPacks.Count)
                {
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.BeginHorizontal();
                    col = 0;
                }
            }
            EditorGUILayout.EndHorizontal();

            using (new EditorGUILayout.HorizontalScope())
            {
                bool anySelected = _selectedPacks.Count > 0;
                using (new EditorGUI.DisabledScope(!anySelected))
                {
                    if (GUILayout.Button("Replace Pool", EditorStyles.miniButtonLeft, GUILayout.Height(22f)))
                        LoadSelectedPacks(gen, replace: true);

                    if (GUILayout.Button("Add to Pool", EditorStyles.miniButtonMid, GUILayout.Height(22f)))
                        LoadSelectedPacks(gen, replace: false);
                }

                if (GUILayout.Button("Add Folder...", EditorStyles.miniButtonRight, GUILayout.Height(22f)))
                    PickAndAddCustomFolder(gen);
            }
        }

        private void DrawDropZone(ProceduralVerticalDecalGenerator gen)
        {
            Rect dropRect = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
            GUI.Box(dropRect, "Drop Folders, Materials, Prefabs, or Textures here to add", EditorStyles.helpBox);

            Event evt = Event.current;
            if ((evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) ||
                !dropRect.Contains(evt.mousePosition))
                return;

            UnityEngine.Object[] dragged = DragAndDrop.objectReferences;
            if (dragged == null || dragged.Length == 0)
                return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                AddDroppedObjects(gen, dragged);
            }
            evt.Use();
        }

        private void DrawPoolChecklist(ProceduralVerticalDecalGenerator gen)
        {
            List<DecalPoolEntry> pool = gen.DecalPool;

            var packsInPool = new List<string>();
            var packSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i] == null) continue;
                string p = string.IsNullOrEmpty(pool[i].PackName) ? "(Custom)" : pool[i].PackName;
                if (packSet.Add(p))
                    packsInPool.Add(p);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _searchFilter = EditorGUILayout.TextField(_searchFilter, EditorStyles.toolbarSearchField);
                if (!string.IsNullOrEmpty(_searchFilter) && GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20f)))
                {
                    _searchFilter = string.Empty;
                    GUI.FocusControl(null);
                }

                if (GUILayout.Button("All", EditorStyles.miniButtonLeft, GUILayout.Width(34f)))
                {
                    SetAllEnabled(gen, true);
                    RefreshIfPreviewing(gen);
                }
                if (GUILayout.Button("None", EditorStyles.miniButtonMid, GUILayout.Width(42f)))
                {
                    SetAllEnabled(gen, false);
                    RefreshIfPreviewing(gen);
                }
                if (GUILayout.Button("Clear", EditorStyles.miniButtonRight, GUILayout.Width(44f)))
                {
                    Undo.RecordObject(gen, "Clear Decal Pool");
                    pool.Clear();
                    EditorUtility.SetDirty(gen);
                    serializedObject.Update();
                    RefreshIfPreviewing(gen);
                    return;
                }
            }

            if (packsInPool.Count > 1)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Toggle:", EditorStyles.miniLabel, GUILayout.Width(44f));
                    for (int i = 0; i < packsInPool.Count; i++)
                    {
                        string pk = packsInPool[i];
                        bool allOn = AreAllInPackEnabled(pool, pk);
                        if (GUILayout.Button(allOn ? $"✓ {pk}" : pk, EditorStyles.miniButton))
                        {
                            SetPackEnabled(gen, pk, !allOn);
                            RefreshIfPreviewing(gen);
                        }
                    }
                }
            }

            DrawPoolSizeControls(gen, packsInPool);

            float listHeight = Mathf.Clamp(pool.Count * 26f + 8f, 64f, 240f);
            int removeIndex = -1;

            using (var scroll = new EditorGUILayout.ScrollViewScope(_poolScroll, EditorStyles.helpBox, GUILayout.Height(listHeight)))
            {
                _poolScroll = scroll.scrollPosition;
                for (int i = 0; i < pool.Count; i++)
                {
                    DecalPoolEntry entry = pool[i];
                    if (entry == null)
                        continue;

                    string display = entry.DisplayName;
                    string packTag = string.IsNullOrEmpty(entry.PackName) ? "Custom" : entry.PackName;

                    if (!string.IsNullOrEmpty(_searchFilter) &&
                        display.IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                        packTag.IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    bool hasRequiredAsset = gen.SpawnMode == DecalSpawnMode.QuadPlane
                        ? (entry.PlaneMaterial != null || entry.Texture != null)
                        : entry.DecalPrefab != null;

                    using (new EditorGUILayout.HorizontalScope(GUILayout.Height(24f)))
                    {
                        bool nextEnabled = EditorGUILayout.Toggle(entry.Enabled, GUILayout.Width(18f));
                        if (nextEnabled != entry.Enabled)
                        {
                            Undo.RecordObject(gen, "Toggle Decal Entry");
                            entry.Enabled = nextEnabled;
                            EditorUtility.SetDirty(gen);
                            RefreshIfPreviewing(gen);
                        }

                        Rect thumbRect = GUILayoutUtility.GetRect(22f, 22f, GUILayout.Width(22f), GUILayout.Height(22f));
                        Texture tex = entry.ResolveTexture();
                        if (tex != null)
                            GUI.DrawTexture(thumbRect, tex, ScaleMode.ScaleToFit, alphaBlend: true);
                        else
                            EditorGUI.DrawRect(thumbRect, new Color(0.2f, 0.2f, 0.2f, 0.5f));

                        using (new EditorGUI.DisabledScope(!entry.Enabled))
                        {
                            if (GUILayout.Button(display, EditorStyles.label, GUILayout.ExpandWidth(true)))
                                PingEntryAsset(entry, gen.SpawnMode);

                            if (!hasRequiredAsset)
                            {
                                GUIContent warn = EditorGUIUtility.IconContent("console.warnicon.sml");
                                warn.tooltip = gen.SpawnMode == DecalSpawnMode.QuadPlane
                                    ? "Missing PlaneMaterial / Texture for QuadPlane mode"
                                    : "Missing DecalPrefab for DecalProjector mode";
                                GUILayout.Label(warn, GUILayout.Width(20f), GUILayout.Height(20f));
                            }

                            GUI.color = new Color(0.75f, 0.85f, 1f, 0.9f);
                            GUILayout.Label(packTag, EditorStyles.miniLabel, GUILayout.Width(48f));
                            GUI.color = Color.white;

                            if (entry.OverrideSize)
                            {
                                float sMin = EditorGUILayout.FloatField(entry.SizeRange.x, GUILayout.Width(36f));
                                GUILayout.Label("–", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(9f));
                                float sMax = EditorGUILayout.FloatField(entry.SizeRange.y, GUILayout.Width(36f));
                                sMin = Mathf.Max(0.02f, sMin);
                                sMax = Mathf.Max(0.02f, sMax);
                                if (!Mathf.Approximately(sMin, entry.SizeRange.x) || !Mathf.Approximately(sMax, entry.SizeRange.y))
                                {
                                    Undo.RecordObject(gen, "Change Decal Size Override");
                                    entry.SizeRange = new Vector2(sMin, sMax);
                                    EditorUtility.SetDirty(gen);
                                    RefreshIfPreviewing(gen, SliderDebounceSeconds);
                                }
                                if (GUILayout.Button(new GUIContent("↺", "Reset to default pool size"), EditorStyles.miniButton, GUILayout.Width(18f)))
                                {
                                    Undo.RecordObject(gen, "Reset Decal Size Override");
                                    entry.OverrideSize = false;
                                    EditorUtility.SetDirty(gen);
                                    RefreshIfPreviewing(gen);
                                }
                            }
                            else
                            {
                                if (GUILayout.Button(new GUIContent("size", "Override min/max size (m) for this decal"), EditorStyles.miniButton, GUILayout.Width(34f)))
                                {
                                    Undo.RecordObject(gen, "Enable Decal Size Override");
                                    entry.OverrideSize = true;
                                    entry.SizeRange = gen.DefaultSizeRange;
                                    EditorUtility.SetDirty(gen);
                                    RefreshIfPreviewing(gen);
                                }
                            }

                            GUILayout.Label("w", EditorStyles.miniLabel, GUILayout.Width(12f));
                            float nextWeight = EditorGUILayout.FloatField(entry.Weight, GUILayout.Width(32f));
                            nextWeight = Mathf.Max(0f, nextWeight);
                            if (!Mathf.Approximately(nextWeight, entry.Weight))
                            {
                                Undo.RecordObject(gen, "Change Decal Weight");
                                entry.Weight = nextWeight;
                                EditorUtility.SetDirty(gen);
                                RefreshIfPreviewing(gen, SliderDebounceSeconds);
                            }
                        }

                        if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20f)))
                            removeIndex = i;
                    }
                }
            }

            if (removeIndex >= 0)
            {
                Undo.RecordObject(gen, "Remove Decal Entry");
                pool.RemoveAt(removeIndex);
                EditorUtility.SetDirty(gen);
                serializedObject.Update();
                RefreshIfPreviewing(gen);
            }
        }

        private void DrawPoolSizeControls(ProceduralVerticalDecalGenerator gen, List<string> packsInPool)
        {
            List<DecalPoolEntry> pool = gen.DecalPool;
            int overrideCount = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i] != null && pool[i].OverrideSize)
                    overrideCount++;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(
                        new GUIContent("Pool Size (m)", "Default min/max size for items without a custom override."),
                        EditorStyles.miniBoldLabel,
                        GUILayout.Width(82f));

                    Vector2 curDefault = gen.DefaultSizeRange;
                    float dMin = EditorGUILayout.FloatField(curDefault.x, GUILayout.Width(44f));
                    GUILayout.Label("–", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(10f));
                    float dMax = EditorGUILayout.FloatField(curDefault.y, GUILayout.Width(44f));
                    GUILayout.Label("m", EditorStyles.miniLabel, GUILayout.Width(14f));

                    dMin = Mathf.Max(0.02f, dMin);
                    dMax = Mathf.Max(0.02f, dMax);
                    if (!Mathf.Approximately(dMin, curDefault.x) || !Mathf.Approximately(dMax, curDefault.y))
                    {
                        Undo.RecordObject(gen, "Change Default Pool Size");
                        gen.DefaultSizeRange = new Vector2(dMin, dMax);
                        EditorUtility.SetDirty(gen);
                        serializedObject.Update();
                        RefreshIfPreviewing(gen, SliderDebounceSeconds);
                    }

                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(overrideCount == 0))
                    {
                        if (GUILayout.Button(
                            new GUIContent(overrideCount > 0 ? $"Reset ({overrideCount})" : "Reset", "Clear all per-item size overrides back to Pool Size."),
                            EditorStyles.miniButton,
                            GUILayout.Width(66f)))
                        {
                            Undo.RecordObject(gen, "Reset All Size Overrides");
                            for (int i = 0; i < pool.Count; i++)
                            {
                                if (pool[i] != null)
                                    pool[i].OverrideSize = false;
                            }
                            EditorUtility.SetDirty(gen);
                            RefreshIfPreviewing(gen);
                        }
                    }
                }

                if (packsInPool.Count > 1)
                {
                    _showPackSizes = EditorGUILayout.Foldout(_showPackSizes, "Per-Pack Size Overrides (live)", true);
                    if (_showPackSizes)
                    {
                        for (int p = 0; p < packsInPool.Count; p++)
                        {
                            string pk = packsInPool[p];
                            bool anyOverridden = TryGetPackSizeInfo(pool, pk, out Vector2 existingRange, out bool mixed);
                            if (!_packSizeDrafts.TryGetValue(pk, out Vector2 draft))
                                draft = anyOverridden ? existingRange : gen.DefaultSizeRange;
                            else if (anyOverridden && !mixed)
                                draft = existingRange;

                            using (new EditorGUILayout.HorizontalScope())
                            {
                                GUILayout.Space(12f);
                                EditorGUILayout.LabelField(pk, EditorStyles.miniLabel, GUILayout.Width(70f));

                                float pMin = EditorGUILayout.FloatField(draft.x, GUILayout.Width(44f));
                                GUILayout.Label("–", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(10f));
                                float pMax = EditorGUILayout.FloatField(draft.y, GUILayout.Width(44f));
                                pMin = Mathf.Max(0.02f, pMin);
                                pMax = Mathf.Max(0.02f, pMax);

                                bool edited = !Mathf.Approximately(pMin, draft.x) || !Mathf.Approximately(pMax, draft.y);
                                draft = new Vector2(pMin, pMax);
                                _packSizeDrafts[pk] = draft;

                                if (edited)
                                {
                                    ApplyPackSizeOverride(gen, pk, draft, overrideEnabled: true);
                                    RefreshIfPreviewing(gen, SliderDebounceSeconds);
                                }

                                if (mixed)
                                    GUILayout.Label("(mixed)", EditorStyles.miniLabel, GUILayout.Width(44f));
                                else if (!anyOverridden)
                                    GUILayout.Label("(default)", EditorStyles.miniLabel, GUILayout.Width(46f));
                                else
                                    GUILayout.Label("m", EditorStyles.miniLabel, GUILayout.Width(14f));

                                GUILayout.FlexibleSpace();
                                if (!anyOverridden || mixed)
                                {
                                    if (GUILayout.Button("Set", EditorStyles.miniButton, GUILayout.Width(34f)))
                                    {
                                        ApplyPackSizeOverride(gen, pk, draft, overrideEnabled: true);
                                        RefreshIfPreviewing(gen);
                                    }
                                }
                                if (anyOverridden)
                                {
                                    if (GUILayout.Button("↺", EditorStyles.miniButton, GUILayout.Width(20f)))
                                    {
                                        ApplyPackSizeOverride(gen, pk, gen.DefaultSizeRange, overrideEnabled: false);
                                        _packSizeDrafts.Remove(pk);
                                        RefreshIfPreviewing(gen);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private static bool TryGetPackSizeInfo(List<DecalPoolEntry> pool, string packLabel, out Vector2 range, out bool mixed)
        {
            range = Vector2.zero;
            mixed = false;
            bool foundOverride = false;
            bool foundDefault = false;

            for (int i = 0; i < pool.Count; i++)
            {
                DecalPoolEntry e = pool[i];
                if (e == null) continue;
                string label = string.IsNullOrEmpty(e.PackName) ? "(Custom)" : e.PackName;
                if (!string.Equals(label, packLabel, StringComparison.OrdinalIgnoreCase)) continue;

                if (e.OverrideSize)
                {
                    if (!foundOverride)
                    {
                        range = e.SizeRange;
                        foundOverride = true;
                    }
                    else if (!Mathf.Approximately(e.SizeRange.x, range.x) || !Mathf.Approximately(e.SizeRange.y, range.y))
                    {
                        mixed = true;
                    }
                }
                else
                {
                    foundDefault = true;
                }
            }

            if (foundOverride && foundDefault)
                mixed = true;
            return foundOverride;
        }

        private static void ApplyPackSizeOverride(ProceduralVerticalDecalGenerator gen, string packLabel, Vector2 sizeRange, bool overrideEnabled)
        {
            Undo.RecordObject(gen, overrideEnabled ? $"Set {packLabel} Decal Size" : $"Reset {packLabel} Decal Size");
            for (int i = 0; i < gen.DecalPool.Count; i++)
            {
                DecalPoolEntry e = gen.DecalPool[i];
                if (e == null) continue;
                string label = string.IsNullOrEmpty(e.PackName) ? "(Custom)" : e.PackName;
                if (!string.Equals(label, packLabel, StringComparison.OrdinalIgnoreCase)) continue;

                e.OverrideSize = overrideEnabled;
                if (overrideEnabled)
                    e.SizeRange = sizeRange;
            }
            EditorUtility.SetDirty(gen);
        }

        private static void DrawStats(ProceduralVerticalDecalGenerator gen)
        {
            GenerationStats s = gen.LastStats;
            int visibleCount = gen.IsPreviewActive ? gen.PreviewCount : gen.SpawnedCount;
            if (s.RenderersScanned == 0 && visibleCount == 0)
                return;

            string stateLabel = gen.IsPreviewActive ? "Previewing" : "Baked";
            string cacheTag = gen.LastUsedSurfaceCache ? " [cached walls]" : " [fresh scan]";
            string fallbackInfo = s.BoxFallbacksUsed > 0 ? $" ({s.BoxFallbacksUsed} via BoxCollider)" : string.Empty;
            string parentInfo = s.NonUniformParentFallback > 0
                ? $"\n• {s.NonUniformParentFallback} decal(s) kept in container (non-uniform parent scale)"
                : string.Empty;

            string msg =
                $"{stateLabel}: {visibleCount}  |  Vertical patches: {s.VerticalPatches} ({s.TotalVerticalAreaSqM:F1} m²){cacheTag}\n" +
                $"Meshes scanned: {s.RenderersScanned}{fallbackInfo}\n" +
                $"Rejected → edge/support: {s.RejectedSupport}, occlusion: {s.RejectedOcclusion}, spacing: {s.RejectedSpacing}, height: {s.RejectedHeight}" +
                (s.RejectedBounds > 0 ? $", volume: {s.RejectedBounds}" : string.Empty) +
                parentInfo;

            EditorGUILayout.HelpBox(msg, MessageType.Info);
        }

        private void OnSceneGUI()
        {
            var gen = (ProceduralVerticalDecalGenerator)target;
            if (gen == null || gen.ScanScope != SurfaceScanScope.InsideBoundsVolume)
                return;

            _boundsHandle.center = gen.transform.position + gen.VolumeCenter;
            _boundsHandle.size = gen.VolumeSize;
            _boundsHandle.wireframeColor = gen.IsPreviewActive
                ? new Color(0.35f, 1f, 0.55f, 0.95f)
                : new Color(0.15f, 0.85f, 1f, 0.95f);
            _boundsHandle.handleColor = _boundsHandle.wireframeColor;

            EditorGUI.BeginChangeCheck();
            _boundsHandle.DrawHandle();
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(gen, "Resize Decal Scan Volume");
                gen.VolumeCenter = _boundsHandle.center - gen.transform.position;
                gen.VolumeSize = _boundsHandle.size;
                EditorUtility.SetDirty(gen);
                RefreshIfPreviewing(gen, SliderDebounceSeconds, forceRescan: false);
            }
        }

        private void RefreshDiscoveredPacks(bool selectAllIfEmpty)
        {
            _discoveredPacks = DecalAssetBuilder.DiscoverDecalPacks(ensureMissingPlaneMaterials: false);
            if (selectAllIfEmpty && _selectedPacks.Count == 0)
            {
                for (int i = 0; i < _discoveredPacks.Count; i++)
                    _selectedPacks.Add(_discoveredPacks[i].Name);
            }
            else
            {
                var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < _discoveredPacks.Count; i++)
                    valid.Add(_discoveredPacks[i].Name);
                _selectedPacks.IntersectWith(valid);
            }
        }

        private void LoadSelectedPacks(ProceduralVerticalDecalGenerator gen, bool replace)
        {
            foreach (string packName in _selectedPacks)
                DecalAssetBuilder.EnsureAllPlaneMaterials(packName);

            _discoveredPacks = DecalAssetBuilder.DiscoverDecalPacks(ensureMissingPlaneMaterials: false);

            var items = new List<DiscoveredDecalItem>();
            for (int i = 0; i < _discoveredPacks.Count; i++)
            {
                if (_selectedPacks.Contains(_discoveredPacks[i].Name))
                    items.AddRange(_discoveredPacks[i].Items);
            }

            Undo.RecordObject(gen, replace ? "Replace Decal Pool" : "Add Packs to Decal Pool");
            if (replace)
                gen.DecalPool.Clear();

            int added = MergeItemsIntoPool(gen.DecalPool, items);
            EditorUtility.SetDirty(gen);
            serializedObject.Update();
            Debug.Log($"[DecalTools] {(replace ? "Loaded" : "Added")} {added} decal(s) into '{gen.name}' (total: {gen.DecalPool.Count}).", gen);

            TriggerPreviewAfterPoolPopulate(gen);
        }

        private void PickAndAddCustomFolder(ProceduralVerticalDecalGenerator gen)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/');
            string chosen = EditorUtility.OpenFolderPanel("Select Decal Folder inside Assets/", Application.dataPath, string.Empty);
            if (string.IsNullOrEmpty(chosen))
                return;

            string normalized = Path.GetFullPath(chosen).Replace('\\', '/');
            if (!normalized.StartsWith(projectRoot + "/Assets", StringComparison.OrdinalIgnoreCase))
            {
                EditorUtility.DisplayDialog("Invalid Folder", "Please select a folder inside this project's Assets/ directory.", "OK");
                return;
            }

            string assetFolder = normalized.Substring(projectRoot.Length + 1);
            List<DiscoveredDecalItem> items = DecalAssetBuilder.CollectItemsFromFolder(assetFolder, ensureMissingPlaneMaterials: true);
            if (items.Count == 0)
            {
                Debug.LogWarning($"[DecalTools] No decal textures, materials, or prefabs found in '{assetFolder}'.");
                return;
            }

            Undo.RecordObject(gen, "Add Decal Folder to Pool");
            int added = MergeItemsIntoPool(gen.DecalPool, items);
            EditorUtility.SetDirty(gen);
            serializedObject.Update();
            Debug.Log($"[DecalTools] Added {added} decal(s) from '{assetFolder}' into '{gen.name}'.", gen);

            TriggerPreviewAfterPoolPopulate(gen);
        }

        private void AddDroppedObjects(ProceduralVerticalDecalGenerator gen, UnityEngine.Object[] objects)
        {
            var items = new List<DiscoveredDecalItem>();
            for (int i = 0; i < objects.Length; i++)
            {
                UnityEngine.Object obj = objects[i];
                if (obj == null) continue;

                string path = AssetDatabase.GetAssetPath(obj);
                if (!string.IsNullOrEmpty(path) && AssetDatabase.IsValidFolder(path))
                {
                    items.AddRange(DecalAssetBuilder.CollectItemsFromFolder(path, ensureMissingPlaneMaterials: true));
                }
                else
                {
                    DiscoveredDecalItem item = DecalAssetBuilder.ResolveItemFromAsset(obj, ensurePlaneMaterial: true);
                    if (item != null)
                        items.Add(item);
                }
            }

            if (items.Count == 0)
                return;

            Undo.RecordObject(gen, "Drop Decals into Pool");
            int added = MergeItemsIntoPool(gen.DecalPool, items);
            EditorUtility.SetDirty(gen);
            serializedObject.Update();
            Debug.Log($"[DecalTools] Added {added} decal(s) to '{gen.name}' (total: {gen.DecalPool.Count}).", gen);

            TriggerPreviewAfterPoolPopulate(gen);
        }

        private void TriggerPreviewAfterPoolPopulate(ProceduralVerticalDecalGenerator gen)
        {
            if (Application.isPlaying || gen.CountActivePoolEntries() == 0)
                return;

            // Auto-start live preview on fresh (unbaked) generators for instant feedback
            if (!gen.IsPreviewActive && gen.SpawnedCount == 0)
            {
                gen.GeneratePreview(forceRescan: false);
                SceneView.RepaintAll();
            }
            else if (gen.IsPreviewActive)
            {
                QueuePreviewRefresh(0.0, forceRescan: false);
            }
        }

        private void FlushPendingPreview(ProceduralVerticalDecalGenerator gen)
        {
            if (!_previewRefreshQueued)
                return;

            _previewRefreshQueued = false;
            bool forceRescan = _previewForceRescan;
            _previewForceRescan = false;
            if (gen != null && gen.IsPreviewActive)
                gen.GeneratePreview(forceRescan);
        }

        private void RunBake(ProceduralVerticalDecalGenerator gen, bool forceRescan)
        {
            _previewRefreshQueued = false;
            _previewForceRescan = false;

            Undo.SetCurrentGroupName("Bake Vertical Decals");
            int group = Undo.GetCurrentGroup();
            Undo.RecordObject(gen, "Bake Vertical Decals");

            GenerationStats stats = gen.BakePreview(recordUndo: true, forceRescan: forceRescan);
            EditorUtility.SetDirty(gen);
            serializedObject.Update();

            if (!Application.isPlaying)
                EditorSceneManager.MarkSceneDirty(gen.gameObject.scene);

            Undo.CollapseUndoOperations(group);
            SceneView.RepaintAll();

            Debug.Log(
                $"[DecalTools] Baked {stats.PlacedCount} decal(s) across {stats.VerticalPatches} vertical surface(s) " +
                $"({stats.TotalVerticalAreaSqM:F1} m², seed={gen.Seed}, mode={gen.SpawnMode}).",
                gen);
        }

        private void BakeMergedMesh(ProceduralVerticalDecalGenerator gen)
        {
            IReadOnlyList<GameObject> source = gen.ActiveVisibleDecals;
            if (source == null || source.Count == 0)
                return;

            string defaultFileName = PsdReader.SanitizeFileName($"{gen.name}_BakedDecals", "BakedDecals");
            string assetPath = EditorUtility.SaveFilePanelInProject(
                "Save Merged Decal Mesh",
                defaultFileName,
                "asset",
                "Choose where to save the merged static decal Mesh asset.");

            if (string.IsNullOrEmpty(assetPath))
                return;

            // Compute un-sheared world->local matrix anchored at generator origin with identity scale
            Matrix4x4 targetLocalToWorld = Matrix4x4.TRS(gen.transform.position, gen.transform.rotation, Vector3.one);
            Matrix4x4 targetWorldToLocal = targetLocalToWorld.inverse;

            var materials = new List<Material>();
            var matToSubmesh = new Dictionary<Material, int>();
            var submeshIndices = new List<List<int>>();
            var verts = new List<Vector3>(source.Count * 4);
            var normals = new List<Vector3>(source.Count * 4);
            var uvs = new List<Vector2>(source.Count * 4);

            int mergedCount = 0;
            for (int i = 0; i < source.Count; i++)
            {
                GameObject go = source[i];
                if (go == null) continue;

                var mf = go.GetComponent<MeshFilter>();
                var mr = go.GetComponent<MeshRenderer>();
                if (mf == null || mr == null || mf.sharedMesh == null || mr.sharedMaterial == null)
                    continue;

                Material mat = mr.sharedMaterial;
                if (!matToSubmesh.TryGetValue(mat, out int smIdx))
                {
                    smIdx = materials.Count;
                    matToSubmesh.Add(mat, smIdx);
                    materials.Add(mat);
                    submeshIndices.Add(new List<int>());
                }

                Mesh srcMesh = mf.sharedMesh;
                Vector3[] srcV = srcMesh.vertices;
                Vector3[] srcN = srcMesh.normals;
                Vector2[] srcUv = srcMesh.uv;
                int[] srcT = srcMesh.triangles;

                Matrix4x4 toBaked = targetWorldToLocal * go.transform.localToWorldMatrix;
                Matrix4x4 normalMat = toBaked.inverse.transpose;
                bool flipWinding = toBaked.determinant < 0f;

                int baseVertex = verts.Count;
                for (int v = 0; v < srcV.Length; v++)
                {
                    verts.Add(toBaked.MultiplyPoint3x4(srcV[v]));
                    Vector3 n = (srcN != null && v < srcN.Length) ? srcN[v] : -Vector3.forward;
                    normals.Add(normalMat.MultiplyVector(n).normalized);
                    uvs.Add((srcUv != null && v < srcUv.Length) ? srcUv[v] : Vector2.zero);
                }

                List<int> dstTris = submeshIndices[smIdx];
                for (int t = 0; t + 2 < srcT.Length; t += 3)
                {
                    dstTris.Add(baseVertex + srcT[t]);
                    dstTris.Add(baseVertex + srcT[flipWinding ? t + 2 : t + 1]);
                    dstTris.Add(baseVertex + srcT[flipWinding ? t + 1 : t + 2]);
                }

                mergedCount++;
            }

            if (mergedCount == 0 || verts.Count == 0)
            {
                Debug.LogWarning("[DecalTools] No valid QuadPlane meshes found to merge.", gen);
                return;
            }

            var builtMesh = new Mesh
            {
                name = Path.GetFileNameWithoutExtension(assetPath),
                indexFormat = verts.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            builtMesh.SetVertices(verts);
            builtMesh.SetNormals(normals);
            builtMesh.SetUVs(0, uvs);
            builtMesh.subMeshCount = materials.Count;
            for (int sm = 0; sm < materials.Count; sm++)
                builtMesh.SetTriangles(submeshIndices[sm], sm, calculateBounds: false);
            builtMesh.RecalculateBounds();
            MeshUtility.Optimize(builtMesh);

            Mesh existingAsset = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            Mesh savedMesh;
            if (existingAsset != null)
            {
                EditorUtility.CopySerialized(builtMesh, existingAsset);
                DestroyImmediate(builtMesh);
                EditorUtility.SetDirty(existingAsset);
                savedMesh = existingAsset;
            }
            else
            {
                AssetDatabase.CreateAsset(builtMesh, assetPath);
                savedMesh = builtMesh;
            }
            AssetDatabase.SaveAssets();

            Undo.SetCurrentGroupName("Bake Merged Decal Mesh");
            int group = Undo.GetCurrentGroup();
            Undo.RecordObject(gen, "Bake Merged Decal Mesh");

            gen.ClearPreview(restoreBaked: true);
            gen.ClearGenerated(recordUndo: true);

            var bakedGo = new GameObject($"Baked_{gen.name}_Mesh");
            bakedGo.layer = 2; // Ignore Raycast
            bakedGo.transform.SetParent(gen.transform, worldPositionStays: false);
            bakedGo.transform.localPosition = Vector3.zero;
            bakedGo.transform.localRotation = Quaternion.identity;
            Vector3 ps = gen.transform.lossyScale;
            bakedGo.transform.localScale = new Vector3(
                Mathf.Abs(ps.x) > 1e-4f ? 1f / ps.x : 1f,
                Mathf.Abs(ps.y) > 1e-4f ? 1f / ps.y : 1f,
                Mathf.Abs(ps.z) > 1e-4f ? 1f / ps.z : 1f);

            var outMf = bakedGo.AddComponent<MeshFilter>();
            outMf.sharedMesh = savedMesh;

            var outMr = bakedGo.AddComponent<MeshRenderer>();
            outMr.sharedMaterials = materials.ToArray();
            outMr.shadowCastingMode = ShadowCastingMode.Off;
            outMr.receiveShadows = gen.ReceiveShadows;
            outMr.lightProbeUsage = LightProbeUsage.BlendProbes;
            outMr.reflectionProbeUsage = ReflectionProbeUsage.Off;

            Undo.RegisterCreatedObjectUndo(bakedGo, "Bake Merged Decal Mesh");
            gen.RegisterExternallyBakedObject(bakedGo);
            EditorUtility.SetDirty(gen);
            EditorSceneManager.MarkSceneDirty(gen.gameObject.scene);
            Undo.CollapseUndoOperations(group);
            SceneView.RepaintAll();

            Debug.Log($"[DecalTools] Merged {mergedCount} quad(s) into 1 mesh ({materials.Count} submesh/material(s)) saved at '{assetPath}'.", savedMesh);
        }

        private void ClearBakedWithUndo(ProceduralVerticalDecalGenerator gen)
        {
            Undo.SetCurrentGroupName("Clear Baked Vertical Decals");
            int group = Undo.GetCurrentGroup();
            Undo.RecordObject(gen, "Clear Baked Vertical Decals");
            gen.ClearGenerated(recordUndo: true);
            EditorUtility.SetDirty(gen);
            if (!Application.isPlaying)
                EditorSceneManager.MarkSceneDirty(gen.gameObject.scene);
            Undo.CollapseUndoOperations(group);
            SceneView.RepaintAll();
        }

        private static int MergeItemsIntoPool(List<DecalPoolEntry> pool, List<DiscoveredDecalItem> items)
        {
            int added = 0;
            for (int i = 0; i < items.Count; i++)
            {
                DiscoveredDecalItem src = items[i];
                if (src == null) continue;
                if (src.PlaneMaterial == null && src.Prefab == null && src.Texture == null) continue;

                DecalPoolEntry existing = FindMatchingEntry(pool, src);
                if (existing != null)
                {
                    if (existing.PlaneMaterial == null) existing.PlaneMaterial = src.PlaneMaterial;
                    if (existing.DecalPrefab == null) existing.DecalPrefab = src.Prefab;
                    if (existing.Texture == null) existing.Texture = src.Texture;
                    if (string.IsNullOrEmpty(existing.PackName)) existing.PackName = src.PackName ?? string.Empty;
                    continue;
                }

                pool.Add(new DecalPoolEntry
                {
                    Enabled = true,
                    Weight = 1f,
                    PackName = src.PackName ?? string.Empty,
                    PlaneMaterial = src.PlaneMaterial,
                    DecalPrefab = src.Prefab,
                    Texture = src.Texture
                });
                added++;
            }
            return added;
        }

        private static DecalPoolEntry FindMatchingEntry(List<DecalPoolEntry> pool, DiscoveredDecalItem item)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                DecalPoolEntry e = pool[i];
                if (e == null) continue;
                if (item.PlaneMaterial != null && e.PlaneMaterial == item.PlaneMaterial) return e;
                if (item.Prefab != null && e.DecalPrefab == item.Prefab) return e;
                if (item.Texture != null && e.Texture == item.Texture) return e;
            }
            return null;
        }

        private static void SetAllEnabled(ProceduralVerticalDecalGenerator gen, bool enabled)
        {
            Undo.RecordObject(gen, enabled ? "Enable All Decals" : "Disable All Decals");
            for (int i = 0; i < gen.DecalPool.Count; i++)
            {
                if (gen.DecalPool[i] != null)
                    gen.DecalPool[i].Enabled = enabled;
            }
            EditorUtility.SetDirty(gen);
        }

        private static bool AreAllInPackEnabled(List<DecalPoolEntry> pool, string packLabel)
        {
            bool any = false;
            for (int i = 0; i < pool.Count; i++)
            {
                DecalPoolEntry e = pool[i];
                if (e == null) continue;
                string label = string.IsNullOrEmpty(e.PackName) ? "(Custom)" : e.PackName;
                if (!string.Equals(label, packLabel, StringComparison.OrdinalIgnoreCase)) continue;
                any = true;
                if (!e.Enabled) return false;
            }
            return any;
        }

        private static void SetPackEnabled(ProceduralVerticalDecalGenerator gen, string packLabel, bool enabled)
        {
            Undo.RecordObject(gen, $"Toggle Pack {packLabel}");
            for (int i = 0; i < gen.DecalPool.Count; i++)
            {
                DecalPoolEntry e = gen.DecalPool[i];
                if (e == null) continue;
                string label = string.IsNullOrEmpty(e.PackName) ? "(Custom)" : e.PackName;
                if (string.Equals(label, packLabel, StringComparison.OrdinalIgnoreCase))
                    e.Enabled = enabled;
            }
            EditorUtility.SetDirty(gen);
        }

        private static void PingEntryAsset(DecalPoolEntry entry, DecalSpawnMode mode)
        {
            UnityEngine.Object targetObj = null;
            if (mode == DecalSpawnMode.QuadPlane)
            {
                if (entry.PlaneMaterial != null) targetObj = entry.PlaneMaterial;
                else if (entry.Texture != null) targetObj = entry.Texture;
                else if (entry.DecalPrefab != null) targetObj = entry.DecalPrefab;
            }
            else
            {
                if (entry.DecalPrefab != null) targetObj = entry.DecalPrefab;
                else if (entry.PlaneMaterial != null) targetObj = entry.PlaneMaterial;
                else if (entry.Texture != null) targetObj = entry.Texture;
            }

            if (targetObj != null)
                EditorGUIUtility.PingObject(targetObj);
        }

        private void ApplyPresetWithUndo(
            ProceduralVerticalDecalGenerator gen,
            DistributionMode mode,
            float density,
            int maxTotal,
            Vector2 sizeRange,
            float rollDeg,
            Vector2Int clusterSize,
            float clusterSpread,
            float minSpacing,
            float minHeight,
            float maxHeight,
            float edgeMargin,
            float minPatchArea)
        {
            Undo.RecordObject(gen, "Apply Decal Generator Preset");
            gen.ApplyPreset(mode, density, maxTotal, sizeRange, rollDeg, clusterSize, clusterSpread, minSpacing, minHeight, maxHeight, edgeMargin, minPatchArea);
            EditorUtility.SetDirty(gen);
            serializedObject.Update();
            RefreshIfPreviewing(gen, 0.0, forceRescan: false);
        }
    }
}
