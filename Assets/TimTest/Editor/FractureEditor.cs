using System.Collections.Generic;
using System.IO;
using TimTest.FractureSystem;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(Fracture))]
public class FractureEditor : Editor
{
    private List<Vector3> _cachedSeeds;
    private int _cachedSeedHash;
    private float _testImpactImpulse = -1f;

    public override void OnInspectorGUI()
    {
        Fracture fracture = (Fracture)target;

        EditorGUI.BeginChangeCheck();
        DrawDefaultInspector();
        bool changed = EditorGUI.EndChangeCheck();

        if (changed)
        {
            _cachedSeeds = null;
            if (fracture.EditorPreviewContainer != null)
                fracture.EditorPreviewContainer.SetPreviewExplode(fracture.previewExplodeAmount);
            SceneView.RepaintAll();
        }

        EditorGUILayout.Space(10f);
        EditorGUILayout.LabelField("Fracture Tools", EditorStyles.boldLabel);

        if (Application.isPlaying)
        {
            DrawPlayModeControls(fracture);
        }
        else
        {
            DrawEditModeControls(fracture);
        }
    }

    private void DrawPlayModeControls(Fracture fracture)
    {
        if (_testImpactImpulse < 0f)
            _testImpactImpulse = Mathf.Max(fracture.breakImpulseThreshold * 1.5f, 20f);

        _testImpactImpulse = EditorGUILayout.Slider(
            "Test Impulse (N*s)",
            _testImpactImpulse,
            0.5f,
            Mathf.Max(fracture.maxImpactImpulse * 1.5f, 50f));

        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(fracture.IsFractured))
            {
                if (GUILayout.Button("Apply Physical Impact", GUILayout.Height(28f)))
                {
                    Vector3 worldPoint = fracture.transform.TransformPoint(fracture.previewImpactLocalPoint);
                    Vector3 worldDir = fracture.transform.TransformDirection(fracture.previewImpactLocalDirection);
                    fracture.ApplyPhysicalImpact(worldPoint, worldDir, _testImpactImpulse, applySubThresholdKnock: true);
                }
            }

            using (new EditorGUI.DisabledScope(!fracture.IsFractured))
            {
                if (GUILayout.Button("Reset Fracture", GUILayout.Height(28f)))
                {
                    fracture.ResetFracture();
                }
            }
        }
    }

    private void DrawEditModeControls(Fracture fracture)
    {
        bool hasPreview = fracture.EditorPreviewContainer != null;

        using (new EditorGUILayout.HorizontalScope())
        {
            string previewLabel = hasPreview ? "Regenerate Preview" : "Preview Fracture";
            if (GUILayout.Button(previewLabel, GUILayout.Height(28f)))
                GenerateEditorPreview(fracture);

            using (new EditorGUI.DisabledScope(!hasPreview))
            {
                if (GUILayout.Button("Clear Preview", GUILayout.Height(28f)))
                    ClearEditorPreview(fracture);
            }
        }

        if (hasPreview)
        {
            EditorGUI.BeginChangeCheck();
            float newExplode = EditorGUILayout.Slider("Explode Preview", fracture.previewExplodeAmount, 0f, 2f);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(fracture, "Change Fracture Explode Preview");
                fracture.previewExplodeAmount = newExplode;
                fracture.EditorPreviewContainer.SetPreviewExplode(newExplode);
                SceneView.RepaintAll();
            }

            int count = fracture.EditorPreviewContainer.shards != null ? fracture.EditorPreviewContainer.shards.Count : 0;
            EditorGUILayout.HelpBox(
                $"Preview active ({count} shards). Drag the impact handle in the Scene View and click 'Regenerate Preview' to iterate, or 'Clear Preview' to restore.",
                MessageType.Info);
        }

        EditorGUILayout.Space(4f);
        if (GUILayout.Button("Bake Fractured Prefab...", GUILayout.Height(30f)))
            BakeToPrefab(fracture);
    }

    private void OnSceneGUI()
    {
        Fracture fracture = (Fracture)target;
        if (fracture == null) return;

        Transform t = fracture.transform;
        Vector3 worldImpact = t.TransformPoint(fracture.previewImpactLocalPoint);

        EditorGUI.BeginChangeCheck();
        Vector3 newWorldImpact = Handles.PositionHandle(worldImpact, t.rotation);
        if (EditorGUI.EndChangeCheck())
        {
            Undo.RecordObject(fracture, "Move Fracture Impact Point");
            fracture.previewImpactLocalPoint = t.InverseTransformPoint(newWorldImpact);
            _cachedSeeds = null;
            EditorUtility.SetDirty(fracture);
        }

        float handleSize = HandleUtility.GetHandleSize(worldImpact);
        Handles.color = new Color(1f, 0.25f, 0.1f, 0.95f);
        Handles.SphereHandleCap(0, worldImpact, Quaternion.identity, handleSize * 0.14f, EventType.Repaint);

        Vector3 worldDir = t.TransformDirection(fracture.previewImpactLocalDirection);
        if (worldDir.sqrMagnitude > 1e-6f)
        {
            worldDir.Normalize();
            Handles.color = new Color(1f, 0.65f, 0.1f, 0.9f);
            Handles.ArrowHandleCap(
                0,
                worldImpact - worldDir * (handleSize * 0.65f),
                Quaternion.LookRotation(worldDir),
                handleSize * 0.55f,
                EventType.Repaint);
        }

        if (fracture.showSeedPreview && !Application.isPlaying)
        {
            DrawSeedHeatmap(fracture, handleSize);
        }
    }

    private void DrawSeedHeatmap(Fracture fracture, float handleSize)
    {
        int hash = ComputeSeedCacheHash(fracture);
        if (_cachedSeeds == null || _cachedSeedHash != hash)
        {
            _cachedSeeds = fracture.GetPreviewSeedsMetric();
            _cachedSeedHash = hash;
        }

        if (_cachedSeeds == null || _cachedSeeds.Count == 0)
            return;

        Transform t = fracture.transform;
        Vector3 impactMetric = fracture.GetPreviewImpactMetricPoint();

        float maxDist = 1e-4f;
        for (int i = 0; i < _cachedSeeds.Count; i++)
        {
            float d = Vector3.Distance(_cachedSeeds[i], impactMetric);
            if (d > maxDist) maxDist = d;
        }

        Color nearColor = new Color(1f, 0.22f, 0.1f, 0.9f);
        Color midColor = new Color(1f, 0.85f, 0.15f, 0.8f);
        Color farColor = new Color(0.15f, 0.72f, 1f, 0.7f);

        for (int i = 0; i < _cachedSeeds.Count; i++)
        {
            Vector3 metricPos = _cachedSeeds[i];
            Vector3 worldPos = t.position + t.rotation * metricPos;
            float norm = Mathf.Clamp01(Vector3.Distance(metricPos, impactMetric) / maxDist);

            Color c = norm < 0.5f
                ? Color.Lerp(nearColor, midColor, norm * 2f)
                : Color.Lerp(midColor, farColor, (norm - 0.5f) * 2f);

            Handles.color = c;
            float dotSize = Mathf.Lerp(0.055f, 0.085f, norm) * handleSize;
            Handles.SphereHandleCap(0, worldPos, Quaternion.identity, dotSize, EventType.Repaint);
        }
    }

    private static int ComputeSeedCacheHash(Fracture f)
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + f.fracturableSubmeshMask;
            h = h * 31 + f.shardCount;
            h = h * 31 + f.impactConcentration.GetHashCode();
            h = h * 31 + f.randomSeed;
            h = h * 31 + f.previewImpactLocalPoint.GetHashCode();
            h = h * 31 + f.transform.lossyScale.GetHashCode();
            return h;
        }
    }

    private static void GenerateEditorPreview(Fracture fracture)
    {
        ClearEditorPreview(fracture);

        int seedToUse = fracture.randomSeed != 0 ? fracture.randomSeed : 1337;
        Vector3 impactMetric = fracture.GetPreviewImpactMetricPoint();
        Vector3 dirMetric = fracture.previewImpactLocalDirection.sqrMagnitude > 1e-6f
            ? fracture.previewImpactLocalDirection.normalized
            : Vector3.forward;

        FractureWaveController preview = fracture.BuildFracturedContainer(
            impactMetric,
            dirMetric,
            seedToUse,
            parent: fracture.transform.parent,
            markRuntimeMeshesForCleanup: true);

        if (preview == null)
            return;

        preview.name = $"{fracture.name}_FracturePreview";
        preview.SetPreviewExplode(fracture.previewExplodeAmount);

        // If only a subset of submeshes fractured, display the intact remainder inside the preview container
        // without mutating the source object's serialized MeshFilter.
        PartitionedMeshResult partition = fracture.GetPartitionedSourceMesh();
        if (partition.HasIntact)
        {
            GameObject intactVis = new GameObject("IntactRemainder_Preview");
            intactVis.layer = fracture.gameObject.layer;
            intactVis.transform.SetParent(preview.transform, false);
            intactVis.transform.localPosition = Vector3.zero;
            intactVis.transform.localRotation = Quaternion.identity;
            intactVis.transform.localScale = fracture.transform.lossyScale;

            MeshFilter imf = intactVis.AddComponent<MeshFilter>();
            imf.sharedMesh = partition.IntactMesh;

            MeshRenderer imr = intactVis.AddComponent<MeshRenderer>();
            imr.sharedMaterials = partition.IntactMaterials;
        }

        Undo.RegisterCreatedObjectUndo(preview.gameObject, "Preview Fracture");
        Undo.RecordObject(fracture, "Assign Fracture Preview");
        fracture.EditorPreviewContainer = preview;

        MeshRenderer mr = fracture.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            Undo.RecordObject(mr, "Hide Original Renderer For Preview");
            mr.enabled = false;
        }

        EditorUtility.SetDirty(fracture);
        SceneView.RepaintAll();
    }

    private static void ClearEditorPreview(Fracture fracture)
    {
        if (fracture.EditorPreviewContainer != null)
        {
            GameObject previewObj = fracture.EditorPreviewContainer.gameObject;
            Undo.RecordObject(fracture, "Clear Fracture Preview");
            fracture.EditorPreviewContainer = null;
            Undo.DestroyObjectImmediate(previewObj);
        }

        MeshRenderer mr = fracture.GetComponent<MeshRenderer>();
        if (mr != null && !mr.enabled)
        {
            Undo.RecordObject(mr, "Restore Original Renderer");
            mr.enabled = true;
        }

        EditorUtility.SetDirty(fracture);
        SceneView.RepaintAll();
    }

    private static void BakeToPrefab(Fracture fracture)
    {
        string defaultName = $"{fracture.name}_Fractured";
        string prefabPath = EditorUtility.SaveFilePanelInProject(
            "Bake Fractured Prefab",
            defaultName,
            "prefab",
            "Choose where to save the baked fractured prefab and its shard meshes.");

        if (string.IsNullOrEmpty(prefabPath))
            return;

        int seedToUse = fracture.randomSeed != 0 ? fracture.randomSeed : 1337;
        Vector3 impactMetric = fracture.GetPreviewImpactMetricPoint();
        Vector3 dirMetric = fracture.previewImpactLocalDirection.sqrMagnitude > 1e-6f
            ? fracture.previewImpactLocalDirection.normalized
            : Vector3.forward;

        FractureWaveController tempRoot = fracture.BuildFracturedContainer(
            impactMetric,
            dirMetric,
            seedToUse,
            parent: null,
            markRuntimeMeshesForCleanup: false);

        if (tempRoot == null)
            return;

        try
        {
            string dir = Path.GetDirectoryName(prefabPath)?.Replace("\\", "/") ?? "Assets";
            string baseName = Path.GetFileNameWithoutExtension(prefabPath);
            string meshAssetPath = $"{dir}/{baseName}_Meshes.asset";

            if (AssetDatabase.LoadAssetAtPath<Object>(meshAssetPath) != null)
                AssetDatabase.DeleteAsset(meshAssetPath);

            bool createdMainAsset = false;
            for (int i = 0; i < tempRoot.shards.Count; i++)
            {
                Rigidbody rb = tempRoot.shards[i].Rigidbody;
                if (rb == null) continue;
                MeshFilter mf = rb.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                Mesh mesh = mf.sharedMesh;
                mesh.name = $"{baseName}_Shard_{i:000}";

                if (!createdMainAsset)
                {
                    AssetDatabase.CreateAsset(mesh, meshAssetPath);
                    createdMainAsset = true;
                }
                else
                {
                    AssetDatabase.AddObjectToAsset(mesh, meshAssetPath);
                }
            }

            AssetDatabase.SaveAssets();

            tempRoot.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            tempRoot.transform.localScale = Vector3.one;
            tempRoot.destroyMeshesOnDestroy = false;

            GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(tempRoot.gameObject, prefabPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            if (savedPrefab != null)
            {
                EditorGUIUtility.PingObject(savedPrefab);
                Debug.Log(
                    $"[Fracture] Baked {tempRoot.shards.Count} shards to '{prefabPath}' (meshes saved in '{meshAssetPath}').",
                    savedPrefab);
            }
        }
        finally
        {
            DestroyImmediate(tempRoot.gameObject);
        }
    }
}