using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace OfficeDestruction
{
    /// <summary>
    /// Pre-warmed pool of crisp, camera-facing comic "+$" world-space popups.
    /// Listens to either a ScoreChangedEventChannelSo asset or directly to a DestructionScoreManager.
    /// </summary>
    public sealed class FloatingScorePopupSpawner : MonoBehaviour
    {
        private struct PopupSlot
        {
            public GameObject Root;
            public Transform Transform;
            public TextMeshPro Label;
            public bool Active;
            public float Age;
            public float Lifetime;
            public float SpawnTime;
            public Vector3 Position;
            public Vector3 Velocity;
            public float BaseScale;
            public float TiltDegrees;
            public Color BaseColor;
        }

        [Header("Event Sources")]
        [SerializeField] private ScoreChangedEventChannelSo _scoreChangedChannel;
        [SerializeField] private DestructionScoreManager _scoreManager;

        [Header("Typography")]
        [SerializeField] private TMP_FontAsset _fontAsset;
        [SerializeField] private Material _materialOverride;
        [SerializeField] private float _fontSize = 3.2f;
        [SerializeField, Range(0f, 0.5f)] private float _outlineWidth = 0.24f;
        [SerializeField] private Color _outlineColor = new Color(0.05f, 0.05f, 0.08f, 1f);

        [Header("Pooling & Lifetime")]
        [SerializeField, Range(4, 128)] private int _poolSize = 28;
        [SerializeField, Min(0.25f)] private float _lifetime = 0.95f;
        [SerializeField, Range(0.1f, 0.8f)] private float _fadeStartNormalized = 0.62f;

        [Header("Motion & Placement")]
        [SerializeField] private float _verticalSpawnOffset = 0.35f;
        [SerializeField] private float _cameraPullBias = 0.32f;
        [SerializeField] private float _riseSpeed = 1.45f;
        [SerializeField] private float _drag = 2.6f;
        [SerializeField] private float _lateralDrift = 0.45f;
        [SerializeField] private float _maxTiltDegrees = 9f;
        [SerializeField] private float _burstSpreadRadius = 0.38f;
        [SerializeField] private float _minScale = 0.55f;
        [SerializeField] private float _maxScale = 1.85f;
        [SerializeField] private float _referenceDistance = 5.5f;

        [Header("Combo Colors & Callouts")]
        [SerializeField] private Color _baseHitColor = new Color(0.76f, 1.00f, 0.58f, 1f);
        [SerializeField] private Color _warmComboColor = new Color(1.00f, 0.91f, 0.32f, 1f);
        [SerializeField] private Color _hotComboColor = new Color(1.00f, 0.52f, 0.18f, 1f);
        [SerializeField] private Color _superComboColor = new Color(1.00f, 0.22f, 0.46f, 1f);
        [SerializeField] private Color _maxComboColor = new Color(1.00f, 0.86f, 0.20f, 1f);
        [SerializeField] private bool _spawnRankUpCallout = true;

        private const float GoldenAngleRad = 2.39996323f;
        private const string DefaultOutlineMaterialResource = "Fonts & Materials/LiberationSans SDF - Outline";

        private readonly char[] _charBuffer = new char[64];
        private PopupSlot[] _pool;
        private Transform _poolContainer;
        private Material _sharedPopupMaterial;
        private Camera _cachedCamera;
        private bool _poolInitialized;

        private ScoreChangedEventChannelSo _subscribedChannel;
        private DestructionScoreManager _subscribedManager;

        private Vector3 _lastBurstOrigin;
        private float _lastBurstTime = -10f;
        private int _burstIndex;

        public void Bind(DestructionScoreManager manager, ScoreChangedEventChannelSo channel = null)
        {
            _scoreManager = manager;
            if (channel != null)
                _scoreChangedChannel = channel;

            if (isActiveAndEnabled)
                RefreshSubscriptions();
        }

        private void Awake()
        {
            InitializePool();
        }

        private void OnEnable()
        {
            InitializePool();
            RefreshSubscriptions();
        }

        private void Start()
        {
            if (_subscribedChannel == null && _subscribedManager == null)
                RefreshSubscriptions();
        }

        private void OnDisable()
        {
            UnsubscribeAll();
            DeactivateAllPopups();
        }

        private void OnDestroy()
        {
            UnsubscribeAll();

            if (_sharedPopupMaterial != null)
            {
                Destroy(_sharedPopupMaterial);
                _sharedPopupMaterial = null;
            }
        }

        private void LateUpdate()
        {
            if (!_poolInitialized || _pool == null) return;

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            Camera cam = ResolveCamera();
            bool hasCam = cam != null;
            Vector3 camPos = hasCam ? cam.transform.position : Vector3.zero;
            Quaternion camRot = hasCam ? cam.transform.rotation : Quaternion.identity;

            float damping = Mathf.Exp(-_drag * dt);
            float fadeSpan = Mathf.Max(0.05f, 1f - _fadeStartNormalized);

            for (int i = 0; i < _pool.Length; i++)
            {
                if (!_pool[i].Active) continue;

                ref PopupSlot slot = ref _pool[i];
                slot.Age += dt;

                if (slot.Age >= slot.Lifetime)
                {
                    slot.Active = false;
                    slot.Root.SetActive(false);
                    continue;
                }

                float t = slot.Age / slot.Lifetime;

                slot.Position += slot.Velocity * dt;
                slot.Velocity *= damping;
                slot.Transform.position = slot.Position;

                float popScale = EvaluatePopScale(t);
                float distScale = 1f;
                if (hasCam)
                {
                    float dist = Vector3.Distance(camPos, slot.Position);
                    float refDist = Mathf.Max(0.5f, _referenceDistance);
                    distScale = Mathf.Clamp(Mathf.Sqrt(dist / refDist), 0.7f, 1.8f);
                    slot.Transform.rotation = camRot * Quaternion.Euler(0f, 0f, slot.TiltDegrees * (1f - t * 0.35f));
                }

                float finalScale = Mathf.Clamp(slot.BaseScale * popScale * distScale, _minScale * 0.35f, _maxScale * 1.45f);
                slot.Transform.localScale = new Vector3(finalScale, finalScale, finalScale);

                float alpha = t <= _fadeStartNormalized
                    ? 1f
                    : 1f - SmoothStep01((t - _fadeStartNormalized) / fadeSpan);

                Color c = slot.BaseColor;
                c.a = alpha;
                slot.Label.color = c;
            }
        }

        public void SpawnPopup(Vector3 worldPos, int delta, float multiplier, bool isRankUp = false, string rankTitle = null)
        {
            if (delta <= 0) return;
            InitializePool();
            if (_pool == null || _pool.Length == 0) return;

            Camera cam = ResolveCamera();
            Vector3 spawnPos = ComputeSpreadSpawnPosition(worldPos, cam);

            int idx = AcquireSlotIndex();
            ref PopupSlot slot = ref _pool[idx];

            int len = ScoreFormatting.WriteCurrency(_charBuffer, delta, includePlusSign: true);
            if (multiplier > 1.01f)
            {
                len = ScoreFormatting.WriteLiteral(_charBuffer, len, "\n<size=64%>");
                len = ScoreFormatting.WriteMultiplier(_charBuffer, len, multiplier, includeBang: multiplier >= 2f);
                len = ScoreFormatting.WriteLiteral(_charBuffer, len, "</size>");
            }

            slot.Label.SetCharArray(_charBuffer, 0, len);

            Color color = EvaluateComboColor(multiplier);
            float multBonus = Mathf.Lerp(0.95f, 1.38f, Mathf.Clamp01((multiplier - 1f) / 4f));
            float valueBonus = delta >= 250 ? 1.15f : (delta >= 100 ? 1.05f : 0.96f);

            Vector3 lateralDir = cam != null
                ? cam.transform.right * Random.Range(-_lateralDrift, _lateralDrift)
                : new Vector3(Random.Range(-_lateralDrift, _lateralDrift), 0f, 0f);

            ActivateSlot(
                ref slot,
                spawnPos,
                Vector3.up * (_riseSpeed * Random.Range(0.9f, 1.15f)) + lateralDir,
                _lifetime,
                multBonus * valueBonus,
                Random.Range(-_maxTiltDegrees, _maxTiltDegrees),
                color,
                cam);

            if (isRankUp && _spawnRankUpCallout)
                SpawnRankUpPopup(spawnPos + Vector3.up * 0.42f, rankTitle, cam);
        }

        private void SpawnRankUpPopup(Vector3 worldPos, string rankTitle, Camera cam)
        {
            int idx = AcquireSlotIndex();
            ref PopupSlot slot = ref _pool[idx];

            if (!string.IsNullOrEmpty(rankTitle))
            {
                int len = ScoreFormatting.WriteLiteral(_charBuffer, 0, "RANK UP!\n<size=60%>");
                len = ScoreFormatting.WriteLiteral(_charBuffer, len, rankTitle);
                len = ScoreFormatting.WriteLiteral(_charBuffer, len, "</size>");
                slot.Label.SetCharArray(_charBuffer, 0, len);
            }
            else
            {
                int len = ScoreFormatting.WriteLiteral(_charBuffer, 0, "RANK UP!");
                slot.Label.SetCharArray(_charBuffer, 0, len);
            }

            ActivateSlot(
                ref slot,
                worldPos,
                Vector3.up * (_riseSpeed * 1.15f),
                _lifetime * 1.45f,
                1.28f,
                Random.Range(-4f, 4f),
                _maxComboColor,
                cam);
        }

        private void ActivateSlot(
            ref PopupSlot slot,
            Vector3 position,
            Vector3 velocity,
            float lifetime,
            float baseScale,
            float tiltDegrees,
            Color color,
            Camera cam)
        {
            slot.Active = true;
            slot.Age = 0f;
            slot.Lifetime = Mathf.Max(0.2f, lifetime);
            slot.SpawnTime = Time.time;
            slot.Position = position;
            slot.Velocity = velocity;
            slot.BaseScale = baseScale;
            slot.TiltDegrees = tiltDegrees;
            slot.BaseColor = color;

            slot.Transform.position = position;
            if (cam != null)
                slot.Transform.rotation = cam.transform.rotation * Quaternion.Euler(0f, 0f, tiltDegrees);

            slot.Transform.localScale = Vector3.one * (baseScale * 0.25f);
            slot.Label.color = color;
            slot.Root.SetActive(true);
        }

        private void HandleScoreChanged(ScoreChangedEvent evt)
        {
            if (evt.IsReset || evt.Delta <= 0) return;

            string rankTitle = null;
            if (evt.RankChanged)
            {
                DestructionScoreManager mgr = _scoreManager != null ? _scoreManager : DestructionScoreManager.Active;
                if (mgr != null)
                    rankTitle = mgr.GetRank(evt.RankIndex).Title;
            }

            SpawnPopup(evt.SourcePosition, evt.Delta, evt.Multiplier, evt.RankChanged, rankTitle);
        }

        private Vector3 ComputeSpreadSpawnPosition(Vector3 worldPos, Camera cam)
        {
            float now = Time.time;
            if (now - _lastBurstTime <= 0.18f && (worldPos - _lastBurstOrigin).sqrMagnitude <= 2.25f)
            {
                _burstIndex++;
            }
            else
            {
                _burstIndex = 0;
                _lastBurstOrigin = worldPos;
            }
            _lastBurstTime = now;

            Vector3 result = worldPos + Vector3.up * _verticalSpawnOffset;

            if (_burstIndex > 0 && _burstSpreadRadius > 0.001f)
            {
                float angle = _burstIndex * GoldenAngleRad;
                float radius = _burstSpreadRadius * Mathf.Min(2.2f, Mathf.Sqrt(_burstIndex) * 0.72f);
                Vector3 right = cam != null ? cam.transform.right : Vector3.right;
                Vector3 up = cam != null ? cam.transform.up : Vector3.up;
                result += right * (Mathf.Cos(angle) * radius) + up * (Mathf.Abs(Mathf.Sin(angle)) * radius * 0.85f);
            }

            if (cam != null && _cameraPullBias > 0.001f)
            {
                Vector3 toCam = cam.transform.position - result;
                float dist = toCam.magnitude;
                if (dist > 0.5f)
                    result += (toCam / dist) * Mathf.Min(_cameraPullBias, dist * 0.35f);
            }

            return result;
        }

        private int AcquireSlotIndex()
        {
            int oldestIndex = 0;
            float oldestTime = float.MaxValue;

            for (int i = 0; i < _pool.Length; i++)
            {
                if (!_pool[i].Active)
                    return i;

                if (_pool[i].SpawnTime < oldestTime)
                {
                    oldestTime = _pool[i].SpawnTime;
                    oldestIndex = i;
                }
            }

            return oldestIndex;
        }

        private void InitializePool()
        {
            if (_poolInitialized) return;
            _poolInitialized = true;

            TMP_FontAsset resolvedFont = _fontAsset != null ? _fontAsset : TMP_Settings.defaultFontAsset;
            _sharedPopupMaterial = CreateSharedPopupMaterial(resolvedFont);

            var containerGo = new GameObject("ScorePopupPool");
            containerGo.transform.SetParent(transform, worldPositionStays: false);
            _poolContainer = containerGo.transform;

            int count = Mathf.Clamp(_poolSize, 4, 128);
            _pool = new PopupSlot[count];

            for (int i = 0; i < count; i++)
            {
                var go = new GameObject($"ScorePopup_{i}");
                go.transform.SetParent(_poolContainer, worldPositionStays: false);

                var tmp = go.AddComponent<TextMeshPro>();
                if (resolvedFont != null)
                    tmp.font = resolvedFont;
                if (_sharedPopupMaterial != null)
                    tmp.fontSharedMaterial = _sharedPopupMaterial;

                tmp.fontSize = _fontSize;
                tmp.fontStyle = FontStyles.Bold | FontStyles.UpperCase;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.textWrappingMode = TextWrappingModes.NoWrap;
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.lineSpacing = -18f;
                tmp.richText = true;
                tmp.raycastTarget = false;
                tmp.rectTransform.sizeDelta = new Vector2(4f, 2f);

                MeshRenderer mr = tmp.GetComponent<MeshRenderer>();
                if (mr != null)
                {
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    mr.sortingOrder = 50;
                }

                go.SetActive(false);

                _pool[i] = new PopupSlot
                {
                    Root = go,
                    Transform = go.transform,
                    Label = tmp,
                    Active = false
                };
            }
        }

        private Material CreateSharedPopupMaterial(TMP_FontAsset font)
        {
            Material source = _materialOverride;

            if (source == null && (_fontAsset == null || (font != null && font.name == "LiberationSans SDF")))
                source = Resources.Load<Material>(DefaultOutlineMaterialResource);

            if (source == null && font != null)
                source = font.material;

            if (source == null)
                return null;

            var instance = new Material(source)
            {
                name = "ScorePopup_SharedOutline (Runtime)",
                hideFlags = HideFlags.DontSave
            };

            if (_outlineWidth > 0.001f)
            {
                instance.EnableKeyword(ShaderUtilities.Keyword_Outline);
                if (instance.HasProperty(ShaderUtilities.ID_OutlineWidth))
                    instance.SetFloat(ShaderUtilities.ID_OutlineWidth, _outlineWidth);
                if (instance.HasProperty(ShaderUtilities.ID_OutlineColor))
                    instance.SetColor(ShaderUtilities.ID_OutlineColor, _outlineColor);
                if (instance.HasProperty(ShaderUtilities.ID_FaceDilate))
                    instance.SetFloat(ShaderUtilities.ID_FaceDilate, 0.08f);
                ShaderUtilities.UpdateShaderRatios(instance);
            }

            return instance;
        }

        private Color EvaluateComboColor(float multiplier)
        {
            if (multiplier >= 4.5f) return _maxComboColor;
            if (multiplier >= 3.25f) return _superComboColor;
            if (multiplier >= 2.25f) return _hotComboColor;
            if (multiplier >= 1.4f) return _warmComboColor;
            return _baseHitColor;
        }

        private static float EvaluatePopScale(float t)
        {
            if (t < 0.12f)
            {
                float u = t / 0.12f;
                return Mathf.LerpUnclamped(0.28f, 1.28f, 1f - (1f - u) * (1f - u));
            }

            if (t < 0.26f)
            {
                float u = (t - 0.12f) / 0.14f;
                return Mathf.Lerp(1.28f, 1.0f, SmoothStep01(u));
            }

            if (t > 0.68f)
            {
                float u = (t - 0.68f) / 0.32f;
                return Mathf.Lerp(1.0f, 0.86f, SmoothStep01(u));
            }

            return 1.0f;
        }

        private static float SmoothStep01(float x)
        {
            float c = Mathf.Clamp01(x);
            return c * c * (3f - 2f * c);
        }

        private Camera ResolveCamera()
        {
            if (_cachedCamera != null && _cachedCamera.isActiveAndEnabled)
                return _cachedCamera;

            _cachedCamera = Camera.main;
            if (_cachedCamera != null)
                return _cachedCamera;

            _cachedCamera = FindAnyObjectByType<Camera>();
            return _cachedCamera;
        }

        private void RefreshSubscriptions()
        {
            UnsubscribeAll();

            if (_scoreChangedChannel != null)
            {
                _subscribedChannel = _scoreChangedChannel;
                _subscribedChannel.OnRaised += HandleScoreChanged;
                return;
            }

            DestructionScoreManager mgr = _scoreManager != null ? _scoreManager : DestructionScoreManager.Active;
            if (mgr != null)
            {
                if (mgr.ScoreChangedChannel != null)
                {
                    _subscribedChannel = mgr.ScoreChangedChannel;
                    _subscribedChannel.OnRaised += HandleScoreChanged;
                }
                else
                {
                    _subscribedManager = mgr;
                    _subscribedManager.OnScoreChanged += HandleScoreChanged;
                }
            }
        }

        private void UnsubscribeAll()
        {
            if (_subscribedChannel != null)
            {
                _subscribedChannel.OnRaised -= HandleScoreChanged;
                _subscribedChannel = null;
            }

            if (_subscribedManager != null)
            {
                _subscribedManager.OnScoreChanged -= HandleScoreChanged;
                _subscribedManager = null;
            }
        }

        private void DeactivateAllPopups()
        {
            if (_pool == null) return;
            for (int i = 0; i < _pool.Length; i++)
            {
                if (_pool[i].Active)
                {
                    _pool[i].Active = false;
                    if (_pool[i].Root != null)
                        _pool[i].Root.SetActive(false);
                }
            }
        }
    }
}
