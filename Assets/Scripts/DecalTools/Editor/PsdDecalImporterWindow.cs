using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace DecalTools.Editor
{
    public sealed class PsdDecalImporterWindow : EditorWindow
    {
        private string _psdPath;
        private PsdDocument _document;
        private string _inspectError;

        private readonly List<PsdLayerInfo> _pixelLayers = new List<PsdLayerInfo>();
        private string[] _baseLayerLabels = Array.Empty<string>();
        private int _selectedBasePopupIndex;
        private readonly Dictionary<int, bool> _layerSelection = new Dictionary<int, bool>();

        private bool _includeBaseOnly;
        private bool _trimTransparent;
        private int _trimPadding = 8;
        private bool _showOutputSettings;
        private Vector2 _scrollPos;
        private string _lastStatus;

        [MenuItem("Tools/Decals/PSD Decal Importer", priority = 1)]
        public static void OpenWindow()
        {
            var window = GetWindow<PsdDecalImporterWindow>("PSD Decal Importer");
            window.minSize = new Vector2(440f, 520f);
            window.Show();
        }

        private void OnEnable()
        {
            _psdPath = DecalAutomationSettings.PsdPath;
            if (!string.IsNullOrEmpty(_psdPath) && File.Exists(_psdPath))
                InspectPsd();
        }

        private void OnGUI()
        {
            DrawHeader();
            DrawRendererFeatureStatus();

            EditorGUILayout.Space(6f);
            DrawPsdPicker();

            if (!string.IsNullOrEmpty(_inspectError))
                EditorGUILayout.HelpBox(_inspectError, MessageType.Error);

            EditorGUILayout.Space(6f);
            DrawLayerSection();

            EditorGUILayout.Space(6f);
            DrawExportOptions();
            DrawOutputSettings();

            EditorGUILayout.Space(8f);
            DrawActions();

            if (!string.IsNullOrEmpty(_lastStatus))
            {
                EditorGUILayout.Space(4f);
                EditorGUILayout.HelpBox(_lastStatus, MessageType.Info);
            }
        }

        private static void DrawHeader()
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("PSD → URP Decal Importer", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(
                "Composites a base layer with each layer above it into transparent PNGs, then creates URP Decal materials and prefabs.",
                EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(4f);
        }

        private void DrawRendererFeatureStatus()
        {
            List<UniversalRendererData> missing = DecalAssetBuilder.GetRenderersMissingDecalFeature();
            if (missing.Count == 0)
                return;

            var names = new List<string>(missing.Count);
            for (int i = 0; i < missing.Count; i++)
                names.Add(missing[i].name);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    $"URP Decal Renderer Feature missing or disabled on: {string.Join(", ", names)}. Decals will not render until enabled.",
                    EditorStyles.wordWrappedMiniLabel);

                if (GUILayout.Button("Enable", GUILayout.Width(68f), GUILayout.Height(26f)))
                {
                    DecalAssetBuilder.EnsureDecalRendererFeatures(out int added, out int activated);
                    AssetDatabase.SaveAssets();
                    _lastStatus = $"Enabled URP Decal Renderer Feature ({added} added, {activated} activated).";
                }
            }
        }

        private void DrawPsdPicker()
        {
            EditorGUILayout.LabelField("Source PSD / PSB", EditorStyles.boldLabel);

            Rect dropRect;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _psdPath = EditorGUILayout.TextField(_psdPath);
                dropRect = GUILayoutUtility.GetLastRect();
                if (EditorGUI.EndChangeCheck())
                    DecalAutomationSettings.PsdPath = _psdPath;

                if (GUILayout.Button("Browse...", GUILayout.Width(76f)))
                {
                    string startDir = !string.IsNullOrEmpty(_psdPath) && Directory.Exists(Path.GetDirectoryName(_psdPath))
                        ? Path.GetDirectoryName(_psdPath)
                        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

                    string chosen = EditorUtility.OpenFilePanel("Select PSD / PSB Document", startDir, "psd,psb");
                    if (!string.IsNullOrEmpty(chosen))
                    {
                        _psdPath = chosen;
                        DecalAutomationSettings.PsdPath = _psdPath;
                        InspectPsd();
                    }
                }

                if (GUILayout.Button("Inspect", GUILayout.Width(64f)))
                    InspectPsd();
            }

            HandleDragAndDrop(dropRect);
        }

        private void HandleDragAndDrop(Rect dropRect)
        {
            Event evt = Event.current;
            if ((evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) ||
                !dropRect.Contains(evt.mousePosition))
                return;

            string[] paths = DragAndDrop.paths;
            if (paths == null || paths.Length == 0)
                return;

            string candidate = paths[0];
            if (!candidate.EndsWith(".psd", StringComparison.OrdinalIgnoreCase) &&
                !candidate.EndsWith(".psb", StringComparison.OrdinalIgnoreCase))
                return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                _psdPath = Path.GetFullPath(candidate);
                DecalAutomationSettings.PsdPath = _psdPath;
                InspectPsd();
            }
            evt.Use();
        }

        private void DrawLayerSection()
        {
            if (_document == null)
            {
                EditorGUILayout.HelpBox("Select a .psd or .psb file (or drag it into the field above) and click Inspect.", MessageType.None);
                return;
            }

            EditorGUILayout.LabelField(
                $"Layers ({_document.Width}×{_document.Height}, {_pixelLayers.Count} pixel layer(s))",
                EditorStyles.boldLabel);

            if (_pixelLayers.Count == 0)
            {
                EditorGUILayout.HelpBox("No pixel layers found in this document.", MessageType.Warning);
                return;
            }

            _selectedBasePopupIndex = Mathf.Clamp(_selectedBasePopupIndex, 0, _pixelLayers.Count - 1);
            EditorGUI.BeginChangeCheck();
            _selectedBasePopupIndex = EditorGUILayout.Popup("Base Layer", _selectedBasePopupIndex, _baseLayerLabels);
            if (EditorGUI.EndChangeCheck())
                ResetUpperLayerSelections();

            PsdLayerInfo baseLayer = _pixelLayers[_selectedBasePopupIndex];
            List<PsdLayerInfo> upperLayers = GetUpperPixelLayers(baseLayer.Index);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"Overlay layers above base ({CountSelected(upperLayers)}/{upperLayers.Count})", EditorStyles.miniBoldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("All", EditorStyles.miniButtonLeft, GUILayout.Width(42f)))
                    SetAllUpperSelected(upperLayers, true);
                if (GUILayout.Button("None", EditorStyles.miniButtonRight, GUILayout.Width(46f)))
                    SetAllUpperSelected(upperLayers, false);
            }

            var previewNames = BuildUniqueNames(baseLayer, upperLayers, includeUnselected: true);
            string texPrefix = DecalAutomationSettings.TexturePrefix;

            using (var scroll = new EditorGUILayout.ScrollViewScope(_scrollPos, EditorStyles.helpBox, GUILayout.MinHeight(140f), GUILayout.MaxHeight(260f)))
            {
                _scrollPos = scroll.scrollPosition;
                for (int i = 0; i < upperLayers.Count; i++)
                {
                    PsdLayerInfo layer = upperLayers[i];
                    bool selected = _layerSelection.TryGetValue(layer.Index, out bool val) ? val : true;

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        bool next = EditorGUILayout.ToggleLeft($"[{layer.Index}] {layer.Name}", selected, GUILayout.Width(210f));
                        if (next != selected)
                            _layerSelection[layer.Index] = next;

                        GUI.enabled = false;
                        EditorGUILayout.LabelField($"→ {texPrefix}{previewNames[layer.Index]}.png", EditorStyles.miniLabel);
                        GUI.enabled = true;
                    }
                }

                if (upperLayers.Count == 0)
                    EditorGUILayout.LabelField("No pixel layers above the selected base layer.", EditorStyles.centeredGreyMiniLabel);
            }
        }

        private void DrawExportOptions()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string currentPack = DecalAutomationSettings.PackName;
                string nextPack = EditorGUILayout.TextField(
                    new GUIContent("Pack Subfolder (optional)", "e.g. Poster, PostIt. Exports into Assets/Materials/Decal/<Pack>/ and Assets/Prefab/Decals/<Pack>/."),
                    currentPack);
                if (nextPack != currentPack)
                    DecalAutomationSettings.PackName = nextPack;

                if (GUILayout.Button("Clear", EditorStyles.miniButton, GUILayout.Width(46f)))
                    DecalAutomationSettings.PackName = string.Empty;
            }

            string resolvedPack = DecalAssetBuilder.SanitizePackSegment(DecalAutomationSettings.PackName);
            string resolvedTex = DecalAssetBuilder.GetTextureFolderForPack(resolvedPack);
            string resolvedPf = DecalAssetBuilder.GetPrefabFolderForPack(resolvedPack);
            EditorGUILayout.LabelField($"→ {resolvedTex}  |  {resolvedPf}", EditorStyles.miniLabel);
            EditorGUILayout.Space(2f);

            _includeBaseOnly = EditorGUILayout.ToggleLeft("Also export base layer alone (no overlay)", _includeBaseOnly);

            using (new EditorGUILayout.HorizontalScope())
            {
                _trimTransparent = EditorGUILayout.ToggleLeft("Trim shared transparent border", _trimTransparent, GUILayout.Width(220f));
                if (_trimTransparent)
                {
                    EditorGUILayout.LabelField("Pad (px)", GUILayout.Width(54f));
                    _trimPadding = Mathf.Max(0, EditorGUILayout.IntField(_trimPadding, GUILayout.Width(50f)));
                }
            }

            bool autoImport = EditorGUILayout.ToggleLeft(
                "Auto-import PNGs added to Textures folder (e.g. from Python CLI)",
                DecalAutomationSettings.AutoImportEnabled);
            if (autoImport != DecalAutomationSettings.AutoImportEnabled)
                DecalAutomationSettings.AutoImportEnabled = autoImport;

            bool ensureRf = EditorGUILayout.ToggleLeft(
                "Automatically ensure URP Decal Renderer Feature is enabled",
                DecalAutomationSettings.EnsureRendererFeature);
            if (ensureRf != DecalAutomationSettings.EnsureRendererFeature)
                DecalAutomationSettings.EnsureRendererFeature = ensureRf;
        }

        private void DrawOutputSettings()
        {
            _showOutputSettings = EditorGUILayout.Foldout(_showOutputSettings, "Output Folders, Prefixes & Projector Defaults", true);
            if (!_showOutputSettings)
                return;

            using (new EditorGUI.IndentLevelScope())
            {
                DecalAutomationSettings.TextureFolder = EditorGUILayout.TextField("Texture Folder", DecalAutomationSettings.TextureFolder);
                DecalAutomationSettings.MaterialFolder = EditorGUILayout.TextField("Material Folder", DecalAutomationSettings.MaterialFolder);
                DecalAutomationSettings.PrefabFolder = EditorGUILayout.TextField("Prefab Folder", DecalAutomationSettings.PrefabFolder);

                EditorGUILayout.Space(2f);
                DecalAutomationSettings.TexturePrefix = EditorGUILayout.TextField("Texture Prefix", DecalAutomationSettings.TexturePrefix);
                DecalAutomationSettings.MaterialPrefix = EditorGUILayout.TextField("Material Prefix", DecalAutomationSettings.MaterialPrefix);
                DecalAutomationSettings.PrefabPrefix = EditorGUILayout.TextField("Prefab Prefix", DecalAutomationSettings.PrefabPrefix);

                EditorGUILayout.Space(2f);
                DecalAutomationSettings.DefaultSize = EditorGUILayout.Vector3Field("Default Size (W, H, Depth m)", DecalAutomationSettings.DefaultSize);
                DecalAutomationSettings.CenterPivot = EditorGUILayout.Toggle("Center Depth Pivot", DecalAutomationSettings.CenterPivot);

                if (GUILayout.Button("Reset Defaults", EditorStyles.miniButton, GUILayout.Width(110f)))
                {
                    DecalAutomationSettings.ResetToDefaults();
                    _psdPath = DecalAutomationSettings.PsdPath;
                }
            }
        }

        private void DrawActions()
        {
            bool canExport = _document != null && _pixelLayers.Count > 0;
            using (new EditorGUI.DisabledScope(!canExport))
            {
                if (GUILayout.Button("Export PSD & Build Decals", GUILayout.Height(34f)))
                    ExportAndBuildDecals();
            }

            EditorGUILayout.Space(2f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Sync Existing PNGs", GUILayout.Height(24f)))
                {
                    var summary = DecalAssetBuilder.SyncAllDecals(false, DecalAutomationSettings.EnsureRendererFeature);
                    DecalAssetBuilder.LogSummary("Synced decals", summary);
                    _lastStatus = FormatSummary(summary, 0);
                }

                if (GUILayout.Button("Rebuild All (Reset Defaults)", GUILayout.Height(24f)))
                {
                    var summary = DecalAssetBuilder.SyncAllDecals(true, DecalAutomationSettings.EnsureRendererFeature);
                    DecalAssetBuilder.LogSummary("Rebuilt decals", summary);
                    _lastStatus = FormatSummary(summary, 0);
                }
            }
        }

        private void InspectPsd()
        {
            _inspectError = null;
            _document = null;
            _pixelLayers.Clear();
            _layerSelection.Clear();
            _baseLayerLabels = Array.Empty<string>();

            try
            {
                _document = PsdReader.ReadMetadata(_psdPath);
                int defaultBaseLayerIdx = PsdReader.FindDefaultBaseLayerIndex(_document);
                _selectedBasePopupIndex = 0;

                var labels = new List<string>();
                foreach (var layer in _document.Layers)
                {
                    if (!layer.IsPixelLayer)
                        continue;

                    if (layer.Index == defaultBaseLayerIdx)
                        _selectedBasePopupIndex = _pixelLayers.Count;

                    string tag = PsdReader.IsHiddenBackground(_document, layer)
                        ? " [hidden bg]"
                        : (layer.Visible ? " [visible]" : " [hidden]");

                    _pixelLayers.Add(layer);
                    labels.Add($"[{layer.Index}] {layer.Name}{tag}");
                }

                _baseLayerLabels = labels.ToArray();
                ResetUpperLayerSelections();
                _lastStatus = $"Loaded '{Path.GetFileName(_psdPath)}' ({_document.Width}×{_document.Height}, {_pixelLayers.Count} pixel layers).";
            }
            catch (Exception ex)
            {
                _inspectError = ex.Message;
            }
        }

        private void ExportAndBuildDecals()
        {
            if (_document == null || _pixelLayers.Count == 0)
                return;

            PsdLayerInfo baseLayer = _pixelLayers[_selectedBasePopupIndex];
            List<PsdLayerInfo> upperLayers = GetUpperPixelLayers(baseLayer.Index);
            var selectedOverlays = new List<PsdLayerInfo>();
            for (int i = 0; i < upperLayers.Count; i++)
            {
                if (!_layerSelection.TryGetValue(upperLayers[i].Index, out bool on) || on)
                    selectedOverlays.Add(upperLayers[i]);
            }

            if (selectedOverlays.Count == 0 && !_includeBaseOnly)
            {
                _lastStatus = "No layers selected to export.";
                return;
            }

            string packName = DecalAssetBuilder.SanitizePackSegment(DecalAutomationSettings.PackName);
            string texFolder = string.IsNullOrEmpty(packName)
                ? DecalAutomationSettings.TextureFolder
                : DecalAssetBuilder.GetTextureFolderForPack(packName);
            string texPrefix = DecalAutomationSettings.TexturePrefix;
            DecalAssetBuilder.EnsureAssetFolderExists(texFolder);
            string texAbsFolder = DecalAssetBuilder.ToAbsolutePath(texFolder);
            Directory.CreateDirectory(texAbsFolder);

            var uniqueNames = BuildUniqueNames(baseLayer, selectedOverlays, includeUnselected: false);
            var fileNames = new List<string>();
            var buffers = new List<byte[]>();

            try
            {
                EditorUtility.DisplayProgressBar("PSD Decal Importer", $"Decoding base layer '{baseLayer.Name}'...", 0.05f);
                byte[] baseRgba = PsdReader.DecodeLayerRgbaTopDown(_document, baseLayer);

                if (_includeBaseOnly)
                {
                    fileNames.Add($"{texPrefix}{uniqueNames[baseLayer.Index]}.png");
                    buffers.Add(baseRgba);
                }

                for (int i = 0; i < selectedOverlays.Count; i++)
                {
                    PsdLayerInfo ov = selectedOverlays[i];
                    float progress = 0.1f + 0.5f * ((i + 1f) / Math.Max(1, selectedOverlays.Count));
                    EditorUtility.DisplayProgressBar("PSD Decal Importer", $"Compositing '{ov.Name}'...", progress);

                    if (ov.BlendMode != "norm")
                        Debug.LogWarning($"[DecalTools] Layer [{ov.Index}] '{ov.Name}' uses blend mode '{ov.BlendMode}'; compositing as normal.");

                    byte[] ovRgba = PsdReader.DecodeLayerRgbaTopDown(_document, ov);
                    byte[] composited = PsdReader.CompositeStraightAlpha(baseRgba, ovRgba, clipToBase: ov.Clipping != 0);
                    fileNames.Add($"{texPrefix}{uniqueNames[ov.Index]}.png");
                    buffers.Add(composited);
                }

                int outW = _document.Width;
                int outH = _document.Height;
                PixelRect crop = new PixelRect(0, 0, outW, outH);
                if (_trimTransparent && buffers.Count > 0)
                {
                    EditorUtility.DisplayProgressBar("PSD Decal Importer", "Computing shared trim bounds...", 0.65f);
                    crop = PsdReader.ComputeSharedTrimBox(buffers, _document.Width, _document.Height, _trimPadding);
                    outW = crop.Width;
                    outH = crop.Height;
                }

                var writtenAssetPaths = new List<string>(fileNames.Count);
                for (int i = 0; i < fileNames.Count; i++)
                {
                    float progress = 0.68f + 0.22f * ((i + 1f) / Math.Max(1, fileNames.Count));
                    EditorUtility.DisplayProgressBar("PSD Decal Importer", $"Writing {fileNames[i]}...", progress);

                    byte[] data = (_trimTransparent && (outW != _document.Width || outH != _document.Height))
                        ? PsdReader.CropTopDownRgba(buffers[i], _document.Width, crop)
                        : buffers[i];

                    byte[] png = PsdReader.EncodeTopDownRgbaToPng(data, outW, outH);
                    string absPath = Path.Combine(texAbsFolder, fileNames[i]);
                    File.WriteAllBytes(absPath, png);
                    writtenAssetPaths.Add($"{texFolder}/{fileNames[i]}");
                }

                EditorUtility.DisplayProgressBar("PSD Decal Importer", "Importing textures & building URP decals...", 0.94f);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                var summary = DecalAssetBuilder.SyncTextures(
                    writtenAssetPaths,
                    forceResetProperties: false,
                    ensureRendererFeature: DecalAutomationSettings.EnsureRendererFeature);

                DecalAssetBuilder.LogSummary($"Exported {writtenAssetPaths.Count} PNG(s) & synced decals", summary);
                _lastStatus = FormatSummary(summary, writtenAssetPaths.Count);
            }
            catch (Exception ex)
            {
                _inspectError = $"Export failed: {ex.Message}";
                Debug.LogException(ex);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private List<PsdLayerInfo> GetUpperPixelLayers(int baseLayerIndex)
        {
            var list = new List<PsdLayerInfo>();
            for (int i = 0; i < _pixelLayers.Count; i++)
            {
                if (_pixelLayers[i].Index > baseLayerIndex)
                    list.Add(_pixelLayers[i]);
            }
            return list;
        }

        private void ResetUpperLayerSelections()
        {
            _layerSelection.Clear();
            if (_pixelLayers.Count == 0)
                return;

            int baseIdx = _pixelLayers[_selectedBasePopupIndex].Index;
            for (int i = 0; i < _pixelLayers.Count; i++)
            {
                if (_pixelLayers[i].Index > baseIdx)
                    _layerSelection[_pixelLayers[i].Index] = true;
            }
        }

        private int CountSelected(List<PsdLayerInfo> upperLayers)
        {
            int count = 0;
            for (int i = 0; i < upperLayers.Count; i++)
            {
                if (!_layerSelection.TryGetValue(upperLayers[i].Index, out bool on) || on)
                    count++;
            }
            return count;
        }

        private void SetAllUpperSelected(List<PsdLayerInfo> upperLayers, bool value)
        {
            for (int i = 0; i < upperLayers.Count; i++)
                _layerSelection[upperLayers[i].Index] = value;
        }

        private Dictionary<int, string> BuildUniqueNames(PsdLayerInfo baseLayer, List<PsdLayerInfo> overlays, bool includeUnselected)
        {
            var map = new Dictionary<int, string>();
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            string Allocate(PsdLayerInfo layer)
            {
                string stem = PsdReader.SanitizeFileName(layer.Name, $"Layer_{layer.Index:D2}");
                counts.TryGetValue(stem, out int used);
                used++;
                counts[stem] = used;
                return used == 1 ? stem : $"{stem}_{used}";
            }

            if (_includeBaseOnly)
                map[baseLayer.Index] = Allocate(baseLayer);

            for (int i = 0; i < overlays.Count; i++)
            {
                PsdLayerInfo layer = overlays[i];
                if (!includeUnselected && _layerSelection.TryGetValue(layer.Index, out bool on) && !on)
                    continue;
                map[layer.Index] = Allocate(layer);
            }

            return map;
        }

        private static string FormatSummary(DecalSyncSummary s, int exportedPngs)
        {
            string head = exportedPngs > 0 ? $"Exported {exportedPngs} PNG(s). " : string.Empty;
            string rf = s.RendererFeaturesAdded > 0 || s.RendererFeaturesActivated > 0
                ? $" URP Decal Feature: +{s.RendererFeaturesAdded} added, {s.RendererFeaturesActivated} activated."
                : string.Empty;
            return $"{head}Materials: {s.MaterialsCreated} created, {s.MaterialsUpdated} updated. " +
                   $"Prefabs: {s.PrefabsCreated} created, {s.PrefabsUpdated} updated.{rf}";
        }
    }
}
