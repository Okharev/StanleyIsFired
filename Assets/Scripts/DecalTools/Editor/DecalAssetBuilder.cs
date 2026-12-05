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
        public const string DefaultPlaneMaterialFolder = "Assets/Materials/Decal/PlaneMaterials";
        public const string DefaultPrefabFolder = "Assets/Prefab/Decals";
        public const string DefaultTexturePrefix = "T_Decal_";
        public const string DefaultMaterialPrefix = "M_Decal_";
        public const string DefaultPlaneMaterialPrefix = "M_DecalPlane_";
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

        public static string PlaneMaterialFolder
        {
            get => NormalizeAssetFolder(EditorPrefs.GetString(PrefPrefix + "PlaneMaterialFolder", DefaultPlaneMaterialFolder), DefaultPlaneMaterialFolder);
            set => EditorPrefs.SetString(PrefPrefix + "PlaneMaterialFolder", NormalizeAssetFolder(value, DefaultPlaneMaterialFolder));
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
            string configuredTexFolder = TextureFolder + "/";
            if (normalized.StartsWith(configuredTexFolder, StringComparison.OrdinalIgnoreCase))
                return true;

            // Also match flat or pack-scoped subfolders: Assets/Materials/Decal[/<PackName>]/Textures/*.png
            return DecalAssetBuilder.TryParsePackFromTexturePath(normalized, out _, out _);
        }

        public static string PackName
        {
            get => EditorPrefs.GetString(PrefPrefix + "PackName", string.Empty);
            set => EditorPrefs.SetString(PrefPrefix + "PackName", (value ?? string.Empty).Trim());
        }
    }

    internal sealed class DiscoveredDecalItem
    {
        public string LogicalName;
        public string PackName;
        public Texture2D Texture;
        public Material DecalMaterial;
        public Material PlaneMaterial;
        public GameObject Prefab;
    }

    internal sealed class DiscoveredDecalPack
    {
        public string Name; // Empty string => root folder
        public string DisplayName => string.IsNullOrEmpty(Name) ? "(Root)" : Name;
        public List<DiscoveredDecalItem> Items = new List<DiscoveredDecalItem>();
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
        // URP built-in shader/material GUIDs (URP 17.x / Unity 6)
        private const string UrpDecalShaderGuid = "9b4e681081e2b4c469111bb649e2f7ee";
        private const string UrpDefaultDecalMatGuid = "31d0dcc6f2dd4e4408d18036a2c93862";
        private const string UrpLitShaderGuid = "933532a4fcc9baf4fa0491de14d08ed7";

        private static readonly int BaseMapPropId = Shader.PropertyToID("Base_Map");
        private static readonly int AltBaseMapPropId = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColorPropId = Shader.PropertyToID("_BaseColor");
        private static readonly int NormalBlendPropId = Shader.PropertyToID("Normal_Blend");
        private static readonly int SurfacePropId = Shader.PropertyToID("_Surface");
        private static readonly int BlendPropId = Shader.PropertyToID("_Blend");
        private static readonly int PreserveSpecularPropId = Shader.PropertyToID("_BlendModePreserveSpecular");
        private static readonly int SrcBlendPropId = Shader.PropertyToID("_SrcBlend");
        private static readonly int DstBlendPropId = Shader.PropertyToID("_DstBlend");
        private static readonly int SrcBlendAlphaPropId = Shader.PropertyToID("_SrcBlendAlpha");
        private static readonly int DstBlendAlphaPropId = Shader.PropertyToID("_DstBlendAlpha");
        private static readonly int ZWritePropId = Shader.PropertyToID("_ZWrite");
        private static readonly int AlphaClipPropId = Shader.PropertyToID("_AlphaClip");
        private static readonly int CullPropId = Shader.PropertyToID("_Cull");
        private static readonly int SmoothnessPropId = Shader.PropertyToID("_Smoothness");
        private static readonly int MetallicPropId = Shader.PropertyToID("_Metallic");
        private static readonly int ReceiveShadowsPropId = Shader.PropertyToID("_ReceiveShadows");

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

        public static string GetMaterialRootFolder()
        {
            string configured = DecalAutomationSettings.MaterialFolder;
            if (AssetDatabase.IsValidFolder(DecalAutomationSettings.DefaultMaterialFolder) &&
                configured.StartsWith(DecalAutomationSettings.DefaultMaterialFolder + "/", StringComparison.OrdinalIgnoreCase))
            {
                return DecalAutomationSettings.DefaultMaterialFolder;
            }
            return configured;
        }

        public static string GetPrefabRootFolder()
        {
            string configured = DecalAutomationSettings.PrefabFolder;
            if (AssetDatabase.IsValidFolder(DecalAutomationSettings.DefaultPrefabFolder) &&
                configured.StartsWith(DecalAutomationSettings.DefaultPrefabFolder + "/", StringComparison.OrdinalIgnoreCase))
            {
                return DecalAutomationSettings.DefaultPrefabFolder;
            }
            return configured;
        }

        public static string GetTextureFolderForPack(string packName)
        {
            string clean = SanitizePackSegment(packName);
            string root = GetMaterialRootFolder();
            return string.IsNullOrEmpty(clean) ? $"{root}/Textures" : $"{root}/{clean}/Textures";
        }

        public static string GetMaterialFolderForPack(string packName)
        {
            string clean = SanitizePackSegment(packName);
            string root = GetMaterialRootFolder();
            return string.IsNullOrEmpty(clean) ? root : $"{root}/{clean}";
        }

        public static string GetPlaneMaterialFolderForPack(string packName)
        {
            return $"{GetMaterialFolderForPack(packName)}/PlaneMaterials";
        }

        public static string GetPrefabFolderForPack(string packName)
        {
            string clean = SanitizePackSegment(packName);
            string root = GetPrefabRootFolder();
            return string.IsNullOrEmpty(clean) ? root : $"{root}/{clean}";
        }

        public static string SanitizePackSegment(string packName)
        {
            if (string.IsNullOrWhiteSpace(packName))
                return string.Empty;
            string cleaned = PsdReader.SanitizeFileName(packName.Trim(), string.Empty);
            if (string.Equals(cleaned, "Textures", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "PlaneMaterials", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            return cleaned;
        }

        public static bool TryParsePackFromTexturePath(string assetPath, out string matRoot, out string packName)
        {
            matRoot = GetMaterialRootFolder();
            packName = string.Empty;
            if (string.IsNullOrEmpty(assetPath))
                return false;

            string normalized = assetPath.Replace('\\', '/');
            string prefix = matRoot + "/";
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string defPrefix = DecalAutomationSettings.DefaultMaterialFolder + "/";
                if (normalized.StartsWith(defPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    matRoot = DecalAutomationSettings.DefaultMaterialFolder;
                    prefix = defPrefix;
                }
                else
                {
                    return false;
                }
            }

            string rel = normalized.Substring(prefix.Length);
            string[] parts = rel.Split('/');
            // Flat: Textures/<file>.png
            if (parts.Length == 2 && string.Equals(parts[0], "Textures", StringComparison.OrdinalIgnoreCase))
            {
                packName = string.Empty;
                return true;
            }
            // Pack subfolder: <PackName>/Textures/<file>.png
            if (parts.Length == 3 &&
                string.Equals(parts[1], "Textures", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parts[0], "PlaneMaterials", StringComparison.OrdinalIgnoreCase))
            {
                packName = parts[0];
                return true;
            }
            return false;
        }

        public static string ResolvePackNameForTexture(string textureAssetPath)
        {
            return TryParsePackFromTexturePath(textureAssetPath, out _, out string packName) ? packName : string.Empty;
        }

        public static string GetMaterialAssetPath(string logicalName, string packName = "")
        {
            string folder = string.IsNullOrEmpty(packName)
                ? GetMaterialRootFolder()
                : GetMaterialFolderForPack(packName);
            return $"{folder}/{DecalAutomationSettings.MaterialPrefix}{logicalName}.mat";
        }

        public static string GetPlaneMaterialAssetPath(string logicalName, string packName = "")
        {
            string folder = GetPlaneMaterialFolderForPack(packName);
            return $"{folder}/{DecalAutomationSettings.DefaultPlaneMaterialPrefix}{logicalName}.mat";
        }

        public static string GetPrefabAssetPath(string logicalName, string packName = "")
        {
            string folder = GetPrefabFolderForPack(packName);
            return $"{folder}/{DecalAutomationSettings.PrefabPrefix}{logicalName}.prefab";
        }

        public static string StripKnownAssetPrefix(string fileNameNoExt)
        {
            if (string.IsNullOrEmpty(fileNameNoExt))
                return string.Empty;

            string[] prefixes =
            {
                DecalAutomationSettings.DefaultPlaneMaterialPrefix,
                DecalAutomationSettings.MaterialPrefix,
                DecalAutomationSettings.TexturePrefix,
                DecalAutomationSettings.PrefabPrefix
            };

            for (int i = 0; i < prefixes.Length; i++)
            {
                string p = prefixes[i];
                if (!string.IsNullOrEmpty(p) &&
                    fileNameNoExt.StartsWith(p, StringComparison.OrdinalIgnoreCase) &&
                    fileNameNoExt.Length > p.Length)
                {
                    return fileNameNoExt.Substring(p.Length);
                }
            }
            return fileNameNoExt;
        }

        public static Shader FindUrpLitShader()
        {
            string shaderPath = AssetDatabase.GUIDToAssetPath(UrpLitShaderGuid);
            if (!string.IsNullOrEmpty(shaderPath))
            {
                Shader byGuid = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
                if (byGuid != null)
                    return byGuid;
            }
            return Shader.Find("Universal Render Pipeline/Lit");
        }

        [MenuItem("Tools/Decals/Generate Quad Plane Materials", priority = 22)]
        public static void MenuGeneratePlaneMaterials()
        {
            var mats = EnsureAllPlaneMaterials();
            if (mats.Count == 0)
                Debug.LogWarning($"[DecalTools] No decal PNGs found under {GetMaterialRootFolder()}.");
        }

        public static List<Material> EnsureAllPlaneMaterials(string onlyPackName = null)
        {
            var result = new List<Material>();
            List<string> textures = FindAllDecalTexturePaths(onlyPackName);
            if (textures.Count == 0)
                return result;

            Shader litShader = FindUrpLitShader();
            if (litShader == null)
            {
                Debug.LogError("[DecalTools] Could not find 'Universal Render Pipeline/Lit' shader.");
                return result;
            }

            int created = 0;
            int updated = 0;

            for (int i = 0; i < textures.Count; i++)
            {
                Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(textures[i]);
                if (tex == null)
                    continue;

                string pack = ResolvePackNameForTexture(textures[i]);
                string logical = ExtractLogicalName(textures[i]);
                EnsureAssetFolderExists(GetPlaneMaterialFolderForPack(pack));
                string matPath = GetPlaneMaterialAssetPath(logical, pack);
                Material mat = EnsurePlaneMaterial(matPath, litShader, tex, forceReset: false, out bool c, out bool u);
                if (c) created++;
                else if (u) updated++;
                if (mat != null)
                    result.Add(mat);
            }

            if (created > 0 || updated > 0)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[DecalTools] Quad plane materials synced: {created} created, {updated} updated.");
            }

            return result;
        }

        public static List<DiscoveredDecalPack> DiscoverDecalPacks(bool ensureMissingPlaneMaterials = false)
        {
            if (ensureMissingPlaneMaterials)
                EnsureAllPlaneMaterials();

            var packNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string matRoot = GetMaterialRootFolder();
            string prefabRoot = GetPrefabRootFolder();

            if (AssetDatabase.IsValidFolder(matRoot))
            {
                string[] subFolders = AssetDatabase.GetSubFolders(matRoot);
                for (int i = 0; i < subFolders.Length; i++)
                {
                    string leaf = Path.GetFileName(subFolders[i]);
                    if (string.Equals(leaf, "Textures", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(leaf, "PlaneMaterials", StringComparison.OrdinalIgnoreCase))
                        continue;
                    packNames.Add(leaf);
                }
            }

            if (AssetDatabase.IsValidFolder(prefabRoot))
            {
                string[] subFolders = AssetDatabase.GetSubFolders(prefabRoot);
                for (int i = 0; i < subFolders.Length; i++)
                    packNames.Add(Path.GetFileName(subFolders[i]));
            }

            var sortedNames = new List<string>(packNames);
            sortedNames.Sort(StringComparer.OrdinalIgnoreCase);

            var packs = new List<DiscoveredDecalPack>();

            // Include root pack only if there are actual decal assets directly in the root
            DiscoveredDecalPack rootPack = BuildPack(string.Empty);
            if (rootPack.Items.Count > 0)
                packs.Add(rootPack);

            for (int i = 0; i < sortedNames.Count; i++)
            {
                DiscoveredDecalPack pack = BuildPack(sortedNames[i]);
                if (pack.Items.Count > 0)
                    packs.Add(pack);
            }

            return packs;
        }

        public static List<DiscoveredDecalItem> CollectItemsFromFolder(string assetFolder, bool ensureMissingPlaneMaterials = false)
        {
            var map = new Dictionary<string, DiscoveredDecalItem>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(assetFolder) || !AssetDatabase.IsValidFolder(assetFolder))
                return new List<DiscoveredDecalItem>();

            string normalized = assetFolder.Replace('\\', '/').TrimEnd('/');
            string fallbackPack = Path.GetFileName(normalized);
            if (string.Equals(fallbackPack, "Textures", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fallbackPack, "PlaneMaterials", StringComparison.OrdinalIgnoreCase))
            {
                fallbackPack = Path.GetFileName(Path.GetDirectoryName(normalized) ?? string.Empty);
            }

            Shader litShader = ensureMissingPlaneMaterials ? FindUrpLitShader() : null;
            bool savedAny = false;

            string[] texGuids = AssetDatabase.FindAssets("t:Texture2D", new[] { normalized });
            for (int i = 0; i < texGuids.Length; i++)
            {
                string p = AssetDatabase.GUIDToAssetPath(texGuids[i]);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                if (tex == null) continue;

                string logical = StripKnownAssetPrefix(Path.GetFileNameWithoutExtension(p));
                string pack = TryParsePackFromTexturePath(p, out _, out string parsed) ? parsed : fallbackPack;
                DiscoveredDecalItem item = GetOrAddItem(map, logical, pack);
                if (item.Texture == null) item.Texture = tex;

                if (ensureMissingPlaneMaterials && litShader != null && item.PlaneMaterial == null)
                {
                    string planeFolder = TryParsePackFromTexturePath(p, out _, out string pName)
                        ? GetPlaneMaterialFolderForPack(pName)
                        : $"{normalized}/PlaneMaterials";
                    EnsureAssetFolderExists(planeFolder);
                    string planePath = $"{planeFolder}/{DecalAutomationSettings.DefaultPlaneMaterialPrefix}{logical}.mat";
                    item.PlaneMaterial = EnsurePlaneMaterial(planePath, litShader, tex, false, out bool c, out bool u);
                    savedAny |= c || u;
                }
            }

            string[] matGuids = AssetDatabase.FindAssets("t:Material", new[] { normalized });
            for (int i = 0; i < matGuids.Length; i++)
            {
                string p = AssetDatabase.GUIDToAssetPath(matGuids[i]);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(p);
                if (mat == null) continue;

                string stem = Path.GetFileNameWithoutExtension(p);
                string logical = StripKnownAssetPrefix(stem);
                DiscoveredDecalItem item = GetOrAddItem(map, logical, fallbackPack);

                bool isDecalShader = mat.shader != null && mat.shader.name.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isDecalShader)
                {
                    if (item.DecalMaterial == null) item.DecalMaterial = mat;
                    if (item.Texture == null) item.Texture = ExtractTextureFromMaterial(mat);
                }
                else
                {
                    if (item.PlaneMaterial == null) item.PlaneMaterial = mat;
                    if (item.Texture == null) item.Texture = ExtractTextureFromMaterial(mat);
                }
            }

            string[] pfGuids = AssetDatabase.FindAssets("t:Prefab", new[] { normalized });
            for (int i = 0; i < pfGuids.Length; i++)
            {
                string p = AssetDatabase.GUIDToAssetPath(pfGuids[i]);
                var pf = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (pf == null) continue;

                string logical = StripKnownAssetPrefix(Path.GetFileNameWithoutExtension(p));
                DiscoveredDecalItem item = GetOrAddItem(map, logical, fallbackPack);
                if (item.Prefab == null) item.Prefab = pf;
                if (item.Texture == null)
                {
                    var proj = pf.GetComponent<DecalProjector>();
                    if (proj != null && proj.material != null)
                        item.Texture = ExtractTextureFromMaterial(proj.material);
                }
            }

            // Try to cross-link sibling assets from matching pack folders
            foreach (var item in map.Values)
                TryFillSiblingAssets(item);

            if (savedAny)
                AssetDatabase.SaveAssets();

            var list = new List<DiscoveredDecalItem>(map.Values);
            list.Sort((a, b) => string.Compare(a.LogicalName, b.LogicalName, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public static DiscoveredDecalItem ResolveItemFromAsset(UnityEngine.Object asset, bool ensurePlaneMaterial = true)
        {
            if (asset == null)
                return null;

            string path = AssetDatabase.GetAssetPath(asset).Replace('\\', '/');
            string stem = Path.GetFileNameWithoutExtension(path);
            string logical = StripKnownAssetPrefix(string.IsNullOrEmpty(stem) ? asset.name : stem);
            string pack = InferPackNameFromAnyPath(path);

            var item = new DiscoveredDecalItem
            {
                LogicalName = logical,
                PackName = pack
            };

            if (asset is Material mat)
            {
                bool isDecalShader = mat.shader != null && mat.shader.name.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isDecalShader)
                    item.DecalMaterial = mat;
                else
                    item.PlaneMaterial = mat;
                item.Texture = ExtractTextureFromMaterial(mat);
            }
            else if (asset is GameObject go && PrefabUtility.IsPartOfPrefabAsset(go))
            {
                item.Prefab = go;
                var proj = go.GetComponent<DecalProjector>();
                if (proj != null && proj.material != null)
                {
                    item.DecalMaterial = proj.material;
                    item.Texture = ExtractTextureFromMaterial(proj.material);
                }
            }
            else if (asset is Texture2D tex)
            {
                item.Texture = tex;
            }
            else
            {
                return null;
            }

            TryFillSiblingAssets(item);

            if (ensurePlaneMaterial && item.PlaneMaterial == null && item.Texture != null)
            {
                Shader lit = FindUrpLitShader();
                if (lit != null)
                {
                    string planeFolder = GetPlaneMaterialFolderForPack(item.PackName);
                    EnsureAssetFolderExists(planeFolder);
                    string planePath = GetPlaneMaterialAssetPath(item.LogicalName, item.PackName);
                    item.PlaneMaterial = EnsurePlaneMaterial(planePath, lit, item.Texture, false, out bool c, out bool u);
                    if (c || u)
                        AssetDatabase.SaveAssets();
                }
            }

            return item;
        }

        private static DiscoveredDecalPack BuildPack(string packName)
        {
            var map = new Dictionary<string, DiscoveredDecalItem>(StringComparer.OrdinalIgnoreCase);

            string texFolder = GetTextureFolderForPack(packName);
            if (AssetDatabase.IsValidFolder(texFolder))
            {
                foreach (string p in FindDirectAssets(texFolder, "t:Texture2D"))
                {
                    if (!p.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                        !p.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) &&
                        !p.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                    if (tex == null) continue;
                    string logical = StripKnownAssetPrefix(Path.GetFileNameWithoutExtension(p));
                    GetOrAddItem(map, logical, packName).Texture = tex;
                }
            }

            string planeFolder = GetPlaneMaterialFolderForPack(packName);
            if (AssetDatabase.IsValidFolder(planeFolder))
            {
                foreach (string p in FindDirectAssets(planeFolder, "t:Material"))
                {
                    var mat = AssetDatabase.LoadAssetAtPath<Material>(p);
                    if (mat == null) continue;
                    string logical = StripKnownAssetPrefix(Path.GetFileNameWithoutExtension(p));
                    var item = GetOrAddItem(map, logical, packName);
                    item.PlaneMaterial = mat;
                    if (item.Texture == null) item.Texture = ExtractTextureFromMaterial(mat);
                }
            }

            string matFolder = GetMaterialFolderForPack(packName);
            if (AssetDatabase.IsValidFolder(matFolder))
            {
                foreach (string p in FindDirectAssets(matFolder, "t:Material"))
                {
                    var mat = AssetDatabase.LoadAssetAtPath<Material>(p);
                    if (mat == null) continue;
                    string stem = Path.GetFileNameWithoutExtension(p);
                    bool isDecalShader = mat.shader != null && mat.shader.name.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isDecalShader && !stem.StartsWith(DecalAutomationSettings.MaterialPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string logical = StripKnownAssetPrefix(stem);
                    var item = GetOrAddItem(map, logical, packName);
                    if (isDecalShader) item.DecalMaterial = mat;
                    else if (item.PlaneMaterial == null) item.PlaneMaterial = mat;
                    if (item.Texture == null) item.Texture = ExtractTextureFromMaterial(mat);
                }
            }

            string pfFolder = GetPrefabFolderForPack(packName);
            if (AssetDatabase.IsValidFolder(pfFolder))
            {
                foreach (string p in FindDirectAssets(pfFolder, "t:Prefab"))
                {
                    var pf = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                    if (pf == null) continue;
                    string logical = StripKnownAssetPrefix(Path.GetFileNameWithoutExtension(p));
                    var item = GetOrAddItem(map, logical, packName);
                    item.Prefab = pf;
                    if (item.Texture == null)
                    {
                        var proj = pf.GetComponent<DecalProjector>();
                        if (proj != null && proj.material != null)
                            item.Texture = ExtractTextureFromMaterial(proj.material);
                    }
                }
            }

            var items = new List<DiscoveredDecalItem>(map.Values);
            items.Sort((a, b) => string.Compare(a.LogicalName, b.LogicalName, StringComparison.OrdinalIgnoreCase));
            return new DiscoveredDecalPack { Name = packName, Items = items };
        }

        private static List<string> FindDirectAssets(string folder, string filter)
        {
            var list = new List<string>();
            string normalized = folder.Replace('\\', '/').TrimEnd('/');
            string[] guids = AssetDatabase.FindAssets(filter, new[] { normalized });
            for (int i = 0; i < guids.Length; i++)
            {
                string p = AssetDatabase.GUIDToAssetPath(guids[i]).Replace('\\', '/');
                string dir = Path.GetDirectoryName(p)?.Replace('\\', '/');
                if (string.Equals(dir, normalized, StringComparison.OrdinalIgnoreCase))
                    list.Add(p);
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static DiscoveredDecalItem GetOrAddItem(Dictionary<string, DiscoveredDecalItem> map, string logical, string packName)
        {
            if (!map.TryGetValue(logical, out DiscoveredDecalItem item))
            {
                item = new DiscoveredDecalItem { LogicalName = logical, PackName = packName ?? string.Empty };
                map.Add(logical, item);
            }
            return item;
        }

        private static void TryFillSiblingAssets(DiscoveredDecalItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.LogicalName))
                return;

            string pack = item.PackName ?? string.Empty;
            if (item.PlaneMaterial == null)
                item.PlaneMaterial = AssetDatabase.LoadAssetAtPath<Material>(GetPlaneMaterialAssetPath(item.LogicalName, pack));
            if (item.DecalMaterial == null)
                item.DecalMaterial = AssetDatabase.LoadAssetAtPath<Material>(GetMaterialAssetPath(item.LogicalName, pack));
            if (item.Prefab == null)
                item.Prefab = AssetDatabase.LoadAssetAtPath<GameObject>(GetPrefabAssetPath(item.LogicalName, pack));
            if (item.Texture == null)
            {
                string texPath = $"{GetTextureFolderForPack(pack)}/{DecalAutomationSettings.TexturePrefix}{item.LogicalName}.png";
                item.Texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            }
        }

        private static string InferPackNameFromAnyPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return string.Empty;

            string normalized = assetPath.Replace('\\', '/');
            string[] roots = { GetMaterialRootFolder(), GetPrefabRootFolder(), DecalAutomationSettings.DefaultMaterialFolder, DecalAutomationSettings.DefaultPrefabFolder };
            for (int i = 0; i < roots.Length; i++)
            {
                string prefix = roots[i] + "/";
                if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                string rel = normalized.Substring(prefix.Length);
                string[] parts = rel.Split('/');
                if (parts.Length >= 2 &&
                    !string.Equals(parts[0], "Textures", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(parts[0], "PlaneMaterials", StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0];
                }
                return string.Empty;
            }
            return string.Empty;
        }

        private static Texture2D ExtractTextureFromMaterial(Material mat)
        {
            if (mat == null) return null;
            if (mat.HasProperty(BaseMapPropId) && mat.GetTexture(BaseMapPropId) is Texture2D t1) return t1;
            if (mat.HasProperty(AltBaseMapPropId) && mat.GetTexture(AltBaseMapPropId) is Texture2D t2) return t2;
            return mat.mainTexture as Texture2D;
        }

        public static Material EnsurePlaneMaterial(
            string matPath,
            Shader litShader,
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
                mat = new Material(litShader);
                ConfigureTransparentPlaneMaterial(mat, texture);
                AssetDatabase.CreateAsset(mat, matPath);
                created = true;
                return mat;
            }

            bool dirty = false;
            if (mat.shader == null || (forceReset && mat.shader != litShader))
            {
                mat.shader = litShader;
                dirty = true;
            }

            if (mat.HasProperty(AltBaseMapPropId) && mat.GetTexture(AltBaseMapPropId) != texture)
            {
                mat.SetTexture(AltBaseMapPropId, texture);
                dirty = true;
            }

            if (forceReset)
            {
                ConfigureTransparentPlaneMaterial(mat, texture);
                dirty = true;
            }

            if (dirty)
            {
                EditorUtility.SetDirty(mat);
                updated = true;
            }

            return mat;
        }

        private static void ConfigureTransparentPlaneMaterial(Material mat, Texture2D texture)
        {
            if (mat.HasProperty(AltBaseMapPropId)) mat.SetTexture(AltBaseMapPropId, texture);
            if (mat.HasProperty(BaseColorPropId)) mat.SetColor(BaseColorPropId, Color.white);
            if (mat.HasProperty(SurfacePropId)) mat.SetFloat(SurfacePropId, 1f); // Transparent
            if (mat.HasProperty(BlendPropId)) mat.SetFloat(BlendPropId, 0f); // Alpha
            if (mat.HasProperty(PreserveSpecularPropId)) mat.SetFloat(PreserveSpecularPropId, 0f);
            if (mat.HasProperty(SrcBlendPropId)) mat.SetFloat(SrcBlendPropId, (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (mat.HasProperty(DstBlendPropId)) mat.SetFloat(DstBlendPropId, (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty(SrcBlendAlphaPropId)) mat.SetFloat(SrcBlendAlphaPropId, (float)UnityEngine.Rendering.BlendMode.One);
            if (mat.HasProperty(DstBlendAlphaPropId)) mat.SetFloat(DstBlendAlphaPropId, (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty(ZWritePropId)) mat.SetFloat(ZWritePropId, 0f);
            if (mat.HasProperty(AlphaClipPropId)) mat.SetFloat(AlphaClipPropId, 0f);
            if (mat.HasProperty(CullPropId)) mat.SetFloat(CullPropId, 2f); // Back-face culled
            if (mat.HasProperty(SmoothnessPropId)) mat.SetFloat(SmoothnessPropId, 0.08f); // Matte paper
            if (mat.HasProperty(MetallicPropId)) mat.SetFloat(MetallicPropId, 0f);
            if (mat.HasProperty(ReceiveShadowsPropId)) mat.SetFloat(ReceiveShadowsPropId, 1f);

            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.DisableKeyword("_ALPHAMODULATE_ON");
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetShaderPassEnabled("ShadowCaster", false);
            mat.SetShaderPassEnabled("DepthOnly", false);
            mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            mat.enableInstancing = true;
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

        public static List<string> FindAllDecalTexturePaths(string onlyPackName = null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<string>();

            void AddFolder(string folder)
            {
                if (!AssetDatabase.IsValidFolder(folder))
                    return;
                string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folder });
                for (int i = 0; i < guids.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[i]).Replace('\\', '/');
                    if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && seen.Add(path))
                        results.Add(path);
                }
            }

            if (onlyPackName != null)
            {
                AddFolder(GetTextureFolderForPack(onlyPackName));
            }
            else
            {
                string matRoot = GetMaterialRootFolder();
                AddFolder(GetTextureFolderForPack(string.Empty));
                if (AssetDatabase.IsValidFolder(matRoot))
                {
                    string[] subFolders = AssetDatabase.GetSubFolders(matRoot);
                    for (int i = 0; i < subFolders.Length; i++)
                    {
                        string leaf = Path.GetFileName(subFolders[i]);
                        if (string.Equals(leaf, "Textures", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(leaf, "PlaneMaterials", StringComparison.OrdinalIgnoreCase))
                            continue;
                        AddFolder($"{matRoot}/{leaf}/Textures");
                    }
                }
                AddFolder(DecalAutomationSettings.TextureFolder);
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
                string pack = ResolvePackNameForTexture(textures[i]);
                string logical = ExtractLogicalName(textures[i]);
                string matFull = Path.Combine(projectRoot, GetMaterialAssetPath(logical, pack));
                string planeMatFull = Path.Combine(projectRoot, GetPlaneMaterialAssetPath(logical, pack));
                string prefabFull = Path.Combine(projectRoot, GetPrefabAssetPath(logical, pack));
                if (!File.Exists(matFull) || !File.Exists(planeMatFull) || !File.Exists(prefabFull))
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

            Shader litShader = FindUrpLitShader();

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

                string pack = ResolvePackNameForTexture(texPath);
                EnsureAssetFolderExists(GetMaterialFolderForPack(pack));
                EnsureAssetFolderExists(GetPlaneMaterialFolderForPack(pack));
                EnsureAssetFolderExists(GetPrefabFolderForPack(pack));

                string logicalName = ExtractLogicalName(texPath);
                string matPath = GetMaterialAssetPath(logicalName, pack);
                string prefabPath = GetPrefabAssetPath(logicalName, pack);

                Material mat = EnsureMaterial(matPath, decalShader, texture, forceResetProperties, out bool matCreated, out bool matUpdated);
                if (matCreated) matsCreated++;
                else if (matUpdated) matsUpdated++;

                if (litShader != null)
                {
                    string planeMatPath = GetPlaneMaterialAssetPath(logicalName, pack);
                    EnsurePlaneMaterial(planeMatPath, litShader, texture, forceResetProperties, out bool pmCreated, out bool pmUpdated);
                    if (pmCreated) matsCreated++;
                    else if (pmUpdated) matsUpdated++;
                }

                Vector3 itemSize = defaultSize;
                if (texture.height > 0 && texture.width != texture.height)
                {
                    float aspect = (float)texture.width / texture.height;
                    if (aspect >= 1f) itemSize.y = itemSize.x / aspect;
                    else itemSize.x = itemSize.y * aspect;
                }

                EnsurePrefab(prefabPath, mat, itemSize, defaultPivot, forceResetProperties, out bool pfCreated, out bool pfUpdated);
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
