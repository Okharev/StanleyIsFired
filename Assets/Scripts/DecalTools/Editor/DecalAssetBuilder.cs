using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace DecalTools.Editor
{
    internal static class DecalAutomationSettings
    {
        private const string PrefPrefix = "StanleyIsFired.DecalTools.";

        public const string DefaultPsdPath = @"c:\Users\TimPIERRE\Downloads\Illustration_sans_titre 1.psd";
        public const string DefaultTextureFolder = "Assets/Materials/Decal/Textures";
        public const string DefaultMaterialFolder = "Assets/Materials/Decal";
        public const string DefaultPrefabFolder = "Assets/Prefab/Decals";
        public const string DefaultTexturePrefix = "T_Decal_";
        public const string DefaultMaterialPrefix = "M_Decal_";
        public const string DefaultPrefabPrefix = "Decal_";

        public static string PsdPath
        {
            get => EditorPrefs.GetString(PrefPrefix + "PsdPath", DefaultPsdPath);
            set => EditorPrefs.SetString(PrefPrefix + "PsdPath", value ?? string.Empty);
        }

        public static string TextureFolder
        {
            get => NormalizeAssetFolder(EditorPrefs.GetString(PrefPrefix + "TextureFolder", DefaultTextureFolder), DefaultTextureFolder);
            set => EditorPrefs.SetString(PrefPrefix + "TextureFolder", NormalizeAssetFolder(value, DefaultTextureFolder));
        }

        public static string MaterialFolder
        {
            get => NormalizeAssetFolder(EditorPrefs.GetString(PrefPrefix + "MaterialFolder", DefaultMaterialFolder), DefaultMaterialFolder);
            set => EditorPrefs.SetString(PrefPrefix + "MaterialFolder", NormalizeAssetFolder(value, DefaultMaterialFolder));
        }

        public static string PrefabFolder
        {
            get => NormalizeAssetFolder(EditorPrefs.GetString(PrefPrefix + "PrefabFolder", DefaultPrefabFolder), DefaultPrefabFolder);
            set => EditorPrefs.SetString(PrefPrefix + "PrefabFolder", NormalizeAssetFolder(value, DefaultPrefabFolder));
        }

        public static string TexturePrefix
        {
            get => EditorPrefs.GetString(PrefPrefix + "TexturePrefix", DefaultTexturePrefix);
            set => EditorPrefs.SetString(PrefPrefix + "TexturePrefix", value ?? string.Empty);
        }

        public static string MaterialPrefix
        {
            get => EditorPrefs.GetString(PrefPrefix + "MaterialPrefix", DefaultMaterialPrefix);
            set => EditorPrefs.SetString(PrefPrefix + "MaterialPrefix", value ?? string.Empty);
        }

        public static string PrefabPrefix
        {
            get => EditorPrefs.GetString(PrefPrefix + "PrefabPrefix", DefaultPrefabPrefix);
            set => EditorPrefs.SetString(PrefPrefix + "PrefabPrefix", value ?? string.Empty);
        }

        public static Vector3 DefaultSize
        {
            get => new Vector3(
                EditorPrefs.GetFloat(PrefPrefix + "SizeX", 0.25f),
                EditorPrefs.GetFloat(PrefPrefix + "SizeY", 0.25f),
                EditorPrefs.GetFloat(PrefPrefix + "SizeZ", 0.20f));
            set
            {
                EditorPrefs.SetFloat(PrefPrefix + "SizeX", Mathf.Max(0.01f, value.x));
                EditorPrefs.SetFloat(PrefPrefix + "SizeY", Mathf.Max(0.01f, value.y));
                EditorPrefs.SetFloat(PrefPrefix + "SizeZ", Mathf.Max(0.01f, value.z));
            }
        }

        public static bool CenterPivot
        {
            get => EditorPrefs.GetBool(PrefPrefix + "CenterPivot", true);
            set => EditorPrefs.SetBool(PrefPrefix + "CenterPivot", value);
        }

        public static bool AutoImportEnabled
        {
            get => EditorPrefs.GetBool(PrefPrefix + "AutoImportEnabled", true);
            set => EditorPrefs.SetBool(PrefPrefix + "AutoImportEnabled", value);
        }

        public static bool EnsureRendererFeature
        {
            get => EditorPrefs.GetBool(PrefPrefix + "EnsureRendererFeature", true);
            set => EditorPrefs.SetBool(PrefPrefix + "EnsureRendererFeature", value);
        }

        public static void ResetToDefaults()
        {
            PsdPath = DefaultPsdPath;
            TextureFolder = DefaultTextureFolder;
            MaterialFolder = DefaultMaterialFolder;
            PrefabFolder = DefaultPrefabFolder;
            TexturePrefix = DefaultTexturePrefix;
            MaterialPrefix = DefaultMaterialPrefix;
            PrefabPrefix = DefaultPrefabPrefix;
            DefaultSize = new Vector3(0.25f, 0.25f, 0.20f);
            CenterPivot = true;
            AutoImportEnabled = true;
            EnsureRendererFeature = true;
        }

        public static string NormalizeAssetFolder(string folder, string fallback)
        {
            if (string.IsNullOrWhiteSpace(folder))
                return fallback;

            string normalized = folder.Replace('\\', '/').Trim().TrimEnd('/');
            return normalized.StartsWith("Assets", StringComparison.Ordinal) ? normalized : fallback;
        }

        public static bool IsInsideTextureFolder(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || !assetPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                return false;

            string normalized = assetPath.Replace('\\', '/');
            string folder = TextureFolder + "/";
            return normalized.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal readonly struct DecalSyncSummary
    {
        public readonly int TexturesProcessed;
        public readonly int MaterialsCreated;
        public readonly int MaterialsUpdated;
        public readonly int PrefabsCreated;
        public readonly int PrefabsUpdated;
        public readonly int RendererFeaturesAdded;
        public readonly int RendererFeaturesActivated;

        public DecalSyncSummary(
            int texturesProcessed,
            int materialsCreated,
            int materialsUpdated,
            int prefabsCreated,
            int prefabsUpdated,
            int rendererFeaturesAdded,
            int rendererFeaturesActivated)
        {
            TexturesProcessed = texturesProcessed;
            MaterialsCreated = materialsCreated;
            MaterialsUpdated = materialsUpdated;
            PrefabsCreated = prefabsCreated;
            PrefabsUpdated = prefabsUpdated;
            RendererFeaturesAdded = rendererFeaturesAdded;
            RendererFeaturesActivated = rendererFeaturesActivated;
        }
    }

    internal static class DecalAssetBuilder
    {
        // URP built-in Decal.shadergraph and Decal.mat GUIDs (URP 17.x / Unity 6)
        private const string UrpDecalShaderGuid = "9b4e681081e2b4c469111bb649e2f7ee";
        private const string UrpDefaultDecalMatGuid = "31d0dcc6f2dd4e4408d18036a2c93862";

        private static readonly int BaseMapPropId = Shader.PropertyToID("Base_Map");
        private static readonly int AltBaseMapPropId = Shader.PropertyToID("_BaseMap");
        private static readonly int NormalBlendPropId = Shader.PropertyToID("Normal_Blend");

        [MenuItem("Tools/Decals/Sync Decal Textures Now", priority = 20)]
        public static void MenuSyncAll()
        {
            var summary = SyncAllDecals(forceResetProperties: false, ensureRendererFeature: DecalAutomationSettings.EnsureRendererFeature);
            LogSummary("Synced decals", summary);
        }

        [MenuItem("Tools/Decals/Rebuild All Decals (Reset Sizes & Defaults)", priority = 21)]
        public static void MenuRebuildAll()
        {
            var summary = SyncAllDecals(forceResetProperties: true, ensureRendererFeature: DecalAutomationSettings.EnsureRendererFeature);
            LogSummary("Rebuilt decals", summary);
        }

        [MenuItem("Tools/Decals/Enable URP Decal Renderer Feature", priority = 40)]
        public static void MenuEnableRendererFeature()
        {
            EnsureDecalRendererFeatures(out int added, out int activated);
            if (added > 0 || activated > 0)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[DecalTools] URP Decal Renderer Feature updated ({added} added, {activated} activated).");
            }
            else
            {
                Debug.Log("[DecalTools] All URP UniversalRendererData assets already have an active Decal Renderer Feature.");
            }
        }

        public static Shader FindUrpDecalShader()
        {
            string shaderPath = AssetDatabase.GUIDToAssetPath(UrpDecalShaderGuid);
            if (!string.IsNullOrEmpty(shaderPath))
            {
                Shader byGuid = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
                if (byGuid != null)
                    return byGuid;
            }

            Shader byName = Shader.Find("Shader Graphs/Decal");
            if (byName != null)
                return byName;

            string matPath = AssetDatabase.GUIDToAssetPath(UrpDefaultDecalMatGuid);
            if (!string.IsNullOrEmpty(matPath))
            {
                Material defaultMat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                if (defaultMat != null && defaultMat.shader != null)
                    return defaultMat.shader;
            }

            return null;
        }

        public static string ExtractLogicalName(string textureAssetPath)
        {
            string stem = Path.GetFileNameWithoutExtension(textureAssetPath);
            string prefix = DecalAutomationSettings.TexturePrefix;
            if (!string.IsNullOrEmpty(prefix) &&
                stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                stem.Length > prefix.Length)
            {
                return stem.Substring(prefix.Length);
            }
            return stem;
        }

        public static string GetMaterialAssetPath(string logicalName)
        {
            return $"{DecalAutomationSettings.MaterialFolder}/{DecalAutomationSettings.MaterialPrefix}{logicalName}.mat";
        }

        public static string GetPrefabAssetPath(string logicalName)
        {
            return $"{DecalAutomationSettings.PrefabFolder}/{DecalAutomationSettings.PrefabPrefix}{logicalName}.prefab";
        }

        public static bool ConfigureTextureImporter(TextureImporter importer)
        {
            if (importer == null)
                return false;

            bool changed = false;

            if (importer.textureType != TextureImporterType.Default)
            {
                importer.textureType = TextureImporterType.Default;
                changed = true;
            }
            if (!importer.sRGBTexture)
            {
                importer.sRGBTexture = true;
                changed = true;
            }
            if (importer.alphaSource != TextureImporterAlphaSource.FromInput)
            {
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                changed = true;
            }
            if (!importer.alphaIsTransparency)
            {
                importer.alphaIsTransparency = true;
                changed = true;
            }
            if (importer.wrapMode != TextureWrapMode.Clamp)
            {
                importer.wrapMode = TextureWrapMode.Clamp;
                changed = true;
            }
            if (!importer.mipmapEnabled)
            {
                importer.mipmapEnabled = true;
                changed = true;
            }

            return changed;
        }

        public static List<string> FindAllDecalTexturePaths()
        {
            var results = new List<string>();
            string folder = DecalAutomationSettings.TextureFolder;
            if (!AssetDatabase.IsValidFolder(folder))
                return results;

            string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folder });
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    results.Add(path);
            }
            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        public static bool HasMissingDecalAssets()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath) ?? string.Empty;
            var textures = FindAllDecalTexturePaths();
            for (int i = 0; i < textures.Count; i++)
            {
                string logical = ExtractLogicalName(textures[i]);
                string matFull = Path.Combine(projectRoot, GetMaterialAssetPath(logical));
                string prefabFull = Path.Combine(projectRoot, GetPrefabAssetPath(logical));
                if (!File.Exists(matFull) || !File.Exists(prefabFull))
                    return true;
            }
            return false;
        }

        public static DecalSyncSummary SyncAllDecals(bool forceResetProperties, bool ensureRendererFeature)
        {
            return SyncTextures(FindAllDecalTexturePaths(), forceResetProperties, ensureRendererFeature);
        }

        public static DecalSyncSummary SyncTextures(
            IEnumerable<string> textureAssetPaths,
            bool forceResetProperties,
            bool ensureRendererFeature)
        {
            var paths = new List<string>();
            foreach (string rawPath in textureAssetPaths)
            {
                if (string.IsNullOrEmpty(rawPath))
                    continue;
                string normalized = rawPath.Replace('\\', '/');
                if (File.Exists(ToAbsolutePath(normalized)))
                    paths.Add(normalized);
            }

            int rfAdded = 0;
            int rfActivated = 0;
            if (ensureRendererFeature)
                EnsureDecalRendererFeatures(out rfAdded, out rfActivated);

            if (paths.Count == 0)
            {
                if (rfAdded > 0 || rfActivated > 0)
                    AssetDatabase.SaveAssets();
                return new DecalSyncSummary(0, 0, 0, 0, 0, rfAdded, rfActivated);
            }

            Shader decalShader = FindUrpDecalShader();
            if (decalShader == null)
            {
                Debug.LogError("[DecalTools] Could not locate URP 'Shader Graphs/Decal' shader. Check that Universal RP is installed.");
                return new DecalSyncSummary(0, 0, 0, 0, 0, rfAdded, rfActivated);
            }

            EnsureAssetFolderExists(DecalAutomationSettings.MaterialFolder);
            EnsureAssetFolderExists(DecalAutomationSettings.PrefabFolder);

            int matsCreated = 0;
            int matsUpdated = 0;
            int prefabsCreated = 0;
            int prefabsUpdated = 0;
            int processed = 0;

            Vector3 defaultSize = DecalAutomationSettings.DefaultSize;
            Vector3 defaultPivot = DecalAutomationSettings.CenterPivot
                ? Vector3.zero
                : new Vector3(0f, 0f, defaultSize.z * 0.5f);

            for (int i = 0; i < paths.Count; i++)
            {
                string texPath = paths[i];
                var importer = AssetImporter.GetAtPath(texPath) as TextureImporter;
                if (importer != null && ConfigureTextureImporter(importer))
                    importer.SaveAndReimport();

                Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
                if (texture == null)
                    continue;

                string logicalName = ExtractLogicalName(texPath);
                string matPath = GetMaterialAssetPath(logicalName);
                string prefabPath = GetPrefabAssetPath(logicalName);

                Material mat = EnsureMaterial(matPath, decalShader, texture, forceResetProperties, out bool matCreated, out bool matUpdated);
                if (matCreated) matsCreated++;
                else if (matUpdated) matsUpdated++;

                EnsurePrefab(prefabPath, mat, defaultSize, defaultPivot, forceResetProperties, out bool pfCreated, out bool pfUpdated);
                if (pfCreated) prefabsCreated++;
                else if (pfUpdated) prefabsUpdated++;

                processed++;
            }

            AssetDatabase.SaveAssets();
            return new DecalSyncSummary(processed, matsCreated, matsUpdated, prefabsCreated, prefabsUpdated, rfAdded, rfActivated);
        }

        public static List<UniversalRendererData> GetRenderersMissingDecalFeature()
        {
            var missing = new List<UniversalRendererData>();
            string[] guids = AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets" });
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (renderer == null)
                    continue;

                if (!HasActiveDecalFeature(renderer, out _))
                    missing.Add(renderer);
            }
            return missing;
        }

        public static void EnsureDecalRendererFeatures(out int addedCount, out int activatedCount)
        {
            addedCount = 0;
            activatedCount = 0;

            string[] guids = AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets" });
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (renderer == null)
                    continue;

                if (HasActiveDecalFeature(renderer, out DecalRendererFeature existing))
                    continue;

                if (existing != null)
                {
                    existing.SetActive(true);
                    EditorUtility.SetDirty(existing);
                    EditorUtility.SetDirty(renderer);
                    renderer.SetDirty();
                    activatedCount++;
                    continue;
                }

                var so = new SerializedObject(renderer);
                SerializedProperty featuresProp = so.FindProperty("m_RendererFeatures");
                SerializedProperty mapProp = so.FindProperty("m_RendererFeatureMap");
                if (featuresProp == null || mapProp == null)
                    continue;

                var feature = ScriptableObject.CreateInstance<DecalRendererFeature>();
                feature.name = nameof(DecalRendererFeature);
                AssetDatabase.AddObjectToAsset(feature, renderer);
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

                // Ensure nested [Serializable] settings structs/classes serialize cleanly
                var featureSo = new SerializedObject(feature);
                featureSo.ApplyModifiedPropertiesWithoutUndo();

                int featureIdx = featuresProp.arraySize;
                featuresProp.arraySize = featureIdx + 1;
                featuresProp.GetArrayElementAtIndex(featureIdx).objectReferenceValue = feature;

                int mapIdx = mapProp.arraySize;
                mapProp.arraySize = mapIdx + 1;
                mapProp.GetArrayElementAtIndex(mapIdx).longValue = localId;

                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(feature);
                EditorUtility.SetDirty(renderer);
                renderer.SetDirty();
                addedCount++;
            }
        }

        public static void EnsureAssetFolderExists(string assetFolder)
        {
            string normalized = assetFolder.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(normalized))
                return;

            string[] parts = normalized.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }

        public static string ToAbsolutePath(string assetPath)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath) ?? string.Empty;
            return Path.GetFullPath(Path.Combine(projectRoot, assetPath));
        }

        public static void LogSummary(string verb, DecalSyncSummary summary)
        {
            string rfPart = summary.RendererFeaturesAdded > 0 || summary.RendererFeaturesActivated > 0
                ? $", URP Decal Feature: +{summary.RendererFeaturesAdded} added / {summary.RendererFeaturesActivated} activated"
                : string.Empty;

            Debug.Log(
                $"[DecalTools] {verb}: {summary.TexturesProcessed} texture(s) -> " +
                $"Materials ({summary.MaterialsCreated} created, {summary.MaterialsUpdated} updated), " +
                $"Prefabs ({summary.PrefabsCreated} created, {summary.PrefabsUpdated} updated){rfPart}.");
        }

        private static bool HasActiveDecalFeature(UniversalRendererData renderer, out DecalRendererFeature existing)
        {
            existing = null;
            var features = renderer.rendererFeatures;
            if (features == null)
                return false;

            for (int i = 0; i < features.Count; i++)
            {
                if (features[i] is DecalRendererFeature decalFeature)
                {
                    existing = decalFeature;
                    return decalFeature.isActive;
                }
            }
            return false;
        }

        private static Material EnsureMaterial(
            string matPath,
            Shader decalShader,
            Texture2D texture,
            bool forceReset,
            out bool created,
            out bool updated)
        {
            created = false;
            updated = false;

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                mat = new Material(decalShader);
                ApplyMaterialTexture(mat, texture);
                if (mat.HasProperty(NormalBlendPropId))
                    mat.SetFloat(NormalBlendPropId, 0f);
                mat.enableInstancing = true;
                AssetDatabase.CreateAsset(mat, matPath);
                created = true;
                return mat;
            }

            bool dirty = false;
            if (mat.shader == null || (forceReset && mat.shader != decalShader))
            {
                mat.shader = decalShader;
                dirty = true;
            }

            if (ApplyMaterialTexture(mat, texture))
                dirty = true;

            if (forceReset)
            {
                if (mat.HasProperty(NormalBlendPropId) && !Mathf.Approximately(mat.GetFloat(NormalBlendPropId), 0f))
                {
                    mat.SetFloat(NormalBlendPropId, 0f);
                    dirty = true;
                }
                if (!mat.enableInstancing)
                {
                    mat.enableInstancing = true;
                    dirty = true;
                }
            }

            if (dirty)
            {
                EditorUtility.SetDirty(mat);
                updated = true;
            }

            return mat;
        }

        private static bool ApplyMaterialTexture(Material mat, Texture2D texture)
        {
            bool changed = false;
            if (mat.HasProperty(BaseMapPropId) && mat.GetTexture(BaseMapPropId) != texture)
            {
                mat.SetTexture(BaseMapPropId, texture);
                changed = true;
            }
            if (mat.HasProperty(AltBaseMapPropId) && mat.GetTexture(AltBaseMapPropId) != texture)
            {
                mat.SetTexture(AltBaseMapPropId, texture);
                changed = true;
            }
            return changed;
        }

        private static void EnsurePrefab(
            string prefabPath,
            Material material,
            Vector3 defaultSize,
            Vector3 defaultPivot,
            bool forceReset,
            out bool created,
            out bool updated)
        {
            created = false;
            updated = false;

            if (!File.Exists(ToAbsolutePath(prefabPath)))
            {
                string goName = Path.GetFileNameWithoutExtension(prefabPath);
                var go = new GameObject(goName);
                try
                {
                    var projector = go.AddComponent<DecalProjector>();
                    projector.material = material;
                    projector.size = defaultSize;
                    projector.pivot = defaultPivot;
                    projector.scaleMode = DecalScaleMode.InheritFromHierarchy;
                    PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                    created = true;
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
                return;
            }

            GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                bool dirty = false;
                var projector = root.GetComponent<DecalProjector>();
                if (projector == null)
                {
                    projector = root.AddComponent<DecalProjector>();
                    dirty = true;
                }

                if (projector.material != material)
                {
                    projector.material = material;
                    dirty = true;
                }

                if (forceReset)
                {
                    if (projector.size != defaultSize)
                    {
                        projector.size = defaultSize;
                        dirty = true;
                    }
                    if (projector.pivot != defaultPivot)
                    {
                        projector.pivot = defaultPivot;
                        dirty = true;
                    }
                    if (projector.scaleMode != DecalScaleMode.InheritFromHierarchy)
                    {
                        projector.scaleMode = DecalScaleMode.InheritFromHierarchy;
                        dirty = true;
                    }
                }

                if (dirty)
                {
                    PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
                    updated = true;
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }

    internal sealed class DecalTexturePostprocessor : AssetPostprocessor
    {
        private static readonly HashSet<string> PendingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _flushScheduled;

        private void OnPreprocessTexture()
        {
            if (!DecalAutomationSettings.AutoImportEnabled)
                return;
            if (!DecalAutomationSettings.IsInsideTextureFolder(assetPath))
                return;

            DecalAssetBuilder.ConfigureTextureImporter(assetImporter as TextureImporter);
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (!DecalAutomationSettings.AutoImportEnabled)
                return;

            bool queued = false;
            if (importedAssets != null)
            {
                for (int i = 0; i < importedAssets.Length; i++)
                {
                    if (DecalAutomationSettings.IsInsideTextureFolder(importedAssets[i]))
                        queued |= PendingPaths.Add(importedAssets[i]);
                }
            }

            if (movedAssets != null)
            {
                for (int i = 0; i < movedAssets.Length; i++)
                {
                    if (DecalAutomationSettings.IsInsideTextureFolder(movedAssets[i]))
                        queued |= PendingPaths.Add(movedAssets[i]);
                }
            }

            if (queued && !_flushScheduled)
            {
                _flushScheduled = true;
                EditorApplication.delayCall += FlushPending;
            }
        }

        private static void FlushPending()
        {
            _flushScheduled = false;
            if (PendingPaths.Count == 0 || !DecalAutomationSettings.AutoImportEnabled)
                return;

            var batch = new List<string>(PendingPaths);
            PendingPaths.Clear();

            var summary = DecalAssetBuilder.SyncTextures(
                batch,
                forceResetProperties: false,
                ensureRendererFeature: DecalAutomationSettings.EnsureRendererFeature);

            if (summary.MaterialsCreated > 0 || summary.MaterialsUpdated > 0 ||
                summary.PrefabsCreated > 0 || summary.PrefabsUpdated > 0 ||
                summary.RendererFeaturesAdded > 0 || summary.RendererFeaturesActivated > 0)
            {
                DecalAssetBuilder.LogSummary("Auto-imported decals", summary);
            }
        }
    }

    [InitializeOnLoad]
    internal static class DecalAutoSyncBootstrap
    {
        static DecalAutoSyncBootstrap()
        {
            EditorApplication.delayCall += SyncMissingOnLoad;
        }

        private static void SyncMissingOnLoad()
        {
            if (!DecalAutomationSettings.AutoImportEnabled)
                return;
            if (Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                return;
            if (!DecalAssetBuilder.HasMissingDecalAssets())
                return;

            var summary = DecalAssetBuilder.SyncAllDecals(
                forceResetProperties: false,
                ensureRendererFeature: DecalAutomationSettings.EnsureRendererFeature);

            if (summary.MaterialsCreated > 0 || summary.PrefabsCreated > 0 ||
                summary.RendererFeaturesAdded > 0 || summary.RendererFeaturesActivated > 0)
            {
                DecalAssetBuilder.LogSummary("Initial decal sync", summary);
            }
        }
    }
}
