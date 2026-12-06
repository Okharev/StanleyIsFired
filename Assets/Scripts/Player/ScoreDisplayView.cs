using OfficeDestruction;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Player
{
    public sealed class ScoreDisplayView : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private TMP_Text _scoreText;

        [Header("Listening Channels")]
        [SerializeField] private ScoreChangedEventChannelSo _scoreChangedChannel;
        [SerializeField] private DestructionScoreManager _scoreManager;

        [Header("Optional Combo HUD (Auto-Built If Empty)")]
        [SerializeField] private CanvasGroup _comboGroup;
        [SerializeField] private TMP_Text _comboMultiplierText;
        [SerializeField] private TMP_Text _comboStreakText;
        [SerializeField] private Image _comboFillBar;
        [SerializeField] private Image _comboAccentBar;

        [Header("Optional HR Rank HUD (Auto-Built If Empty)")]
        [SerializeField] private TMP_Text _rankTitleText;
        [SerializeField] private TMP_Text _rankNextText;
        [SerializeField] private Image _rankProgressBar;
        [SerializeField] private Image _rankAccentBar;

        [Header("Optional Rank-Up Banner (Auto-Built If Empty)")]
        [SerializeField] private CanvasGroup _bannerGroup;
        [SerializeField] private RectTransform _bannerRect;
        [SerializeField] private TMP_Text _bannerTitleText;
        [SerializeField] private TMP_Text _bannerSubtitleText;
        [SerializeField] private Image _bannerTopStripe;
        [SerializeField] private Image _bannerBottomStripe;

        [Header("Formatting & Layout")]
        [SerializeField] private string _format = "${0:N0}";
        [SerializeField] private bool _useThousandSeparators = true;
        [SerializeField] private bool _autoBuildMissingWidgets = true;
        [SerializeField] private Vector2 _autoPanelTopLeftOffset = new Vector2(20f, -128f);

        [Header("Animation")]
        [SerializeField, Min(1f)] private float _rollSpeed = 12f;
        [SerializeField] private float _scorePunchScale = 0.24f;
        [SerializeField] private float _comboPunchScale = 0.32f;
        [SerializeField] private float _punchRecoverySpeed = 14f;
        [SerializeField] private float _bannerHoldSeconds = 2.2f;
        [SerializeField] private Color _hitFlashColor = new Color(1.00f, 0.94f, 0.48f, 1f);
        [SerializeField] private Color _lowTimerColor = new Color(1.00f, 0.24f, 0.28f, 1f);

        private readonly char[] _scoreBuffer = new char[32];
        private readonly char[] _comboBuffer = new char[24];
        private readonly char[] _streakBuffer = new char[40];
        private readonly char[] _nextRankBuffer = new char[32];
        private readonly char[] _scratchBuffer = new char[24];

        private GameObject _autoRankCardGo;
        private GameObject _autoComboCardGo;
        private GameObject _autoBannerGo;

        private ScoreChangedEventChannelSo _subscribedChannel;
        private DestructionScoreManager _subscribedManager;
        private DestructionScoreManager _comboEventManager;

        private Vector3 _scoreBaseScale = Vector3.one;
        private Color _scoreBaseColor = Color.white;
        private bool _capturedScoreDefaults;
        private bool _widgetsBuilt;

        private float _displayedTotal;
        private int _lastRenderedTotal = -1;
        private int _targetTotal;
        private float _scorePunch;
        private float _scoreFlash;

        private float _comboPunch;
        private float _comboFade;
        private float _displayedRankProgress;
        private float _targetRankProgress;
        private int _lastRenderedRankIndex = -1;
        private int _lastRenderedDamageToNext = -1;

        private float _bannerTimer;
        private float _bannerDuration;
        private bool _bannerActive;
        private Color _currentComboColor = new Color(1.00f, 0.88f, 0.40f, 1f);

        public void Bind(DestructionScoreManager manager, TMP_Text scoreText = null, ScoreChangedEventChannelSo channel = null)
        {
            _scoreManager = manager;
            if (scoreText != null)
            {
                _scoreText = scoreText;
                _capturedScoreDefaults = false;
                CaptureScoreTextDefaults();
            }

            if (channel != null)
                _scoreChangedChannel = channel;

            if (_autoBuildMissingWidgets)
                BuildMissingWidgetsIfPossible();

            if (isActiveAndEnabled)
                RefreshSubscriptions();

            SyncFromManagerImmediate();
        }

        private void Awake()
        {
            if (_scoreText == null)
                _scoreText = GetComponent<TMP_Text>();

            CaptureScoreTextDefaults();

            if (_autoBuildMissingWidgets)
                BuildMissingWidgetsIfPossible();

            RenderScoreNumber(0);
            ApplyBarFill(_comboFillBar, 0f);
            if (_comboGroup != null) _comboGroup.alpha = 0f;
            if (_bannerGroup != null) _bannerGroup.alpha = 0f;
        }

        private void OnEnable()
        {
            RefreshSubscriptions();
            SyncFromManagerImmediate();
        }

        private void Start()
        {
            if (_subscribedChannel == null && _subscribedManager == null)
                RefreshSubscriptions();

            if (_autoBuildMissingWidgets)
                BuildMissingWidgetsIfPossible();

            SyncFromManagerImmediate();
        }

        private void OnDisable()
        {
            UnsubscribeAll();
        }

        private void OnDestroy()
        {
            UnsubscribeAll();
            if (_autoRankCardGo != null) Destroy(_autoRankCardGo);
            if (_autoComboCardGo != null) Destroy(_autoComboCardGo);
            if (_autoBannerGo != null) Destroy(_autoBannerGo);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            UpdateRollingScore(dt);
            UpdateScorePunchAndFlash(dt);
            UpdateComboHud(dt);
            UpdateRankProgressBar(dt);
            UpdateRankBanner(dt);
        }

        private void HandleScoreChanged(ScoreChangedEvent evt)
        {
            if (evt.IsReset)
            {
                _targetTotal = 0;
                _displayedTotal = 0f;
                _scorePunch = 0f;
                _scoreFlash = 0f;
                _comboPunch = 0f;
                _comboFade = 0f;
                _bannerActive = false;
                if (_bannerGroup != null) _bannerGroup.alpha = 0f;
                if (_comboGroup != null) _comboGroup.alpha = 0f;
                RenderScoreNumber(0);
                RefreshRankReadout(force: true, evt.RankIndex);
                return;
            }

            _targetTotal = evt.NewTotal;

            float multNorm = Mathf.Clamp01((evt.Multiplier - 1f) / 4f);
            _scorePunch = Mathf.Clamp01(_scorePunch + Mathf.Lerp(0.55f, 1.0f, multNorm));
            _scoreFlash = 1f;

            _currentComboColor = EvaluateComboColor(evt.Multiplier);

            if (evt.ComboCount > 0)
            {
                _comboFade = 1f;
                _comboPunch = Mathf.Clamp01(_comboPunch + Mathf.Lerp(0.6f, 1.0f, multNorm));
                RenderComboTexts(evt.ComboCount, evt.Multiplier);
            }

            RefreshRankReadout(force: evt.RankChanged, evt.RankIndex);

            if (evt.RankChanged)
                TriggerRankUpBanner(evt.RankIndex);
        }

        private void HandleComboEnded(int endedCount, int endedDamage)
        {
            // Combo smoothly fades out via UpdateComboHud once manager.IsComboActive becomes false.
            _comboPunch = 0f;
        }

        private void UpdateRollingScore(float dt)
        {
            if (_scoreText == null) return;

            if (Mathf.Abs(_targetTotal - _displayedTotal) <= 0.5f)
            {
                _displayedTotal = _targetTotal;
            }
            else
            {
                float t = 1f - Mathf.Exp(-_rollSpeed * dt);
                _displayedTotal = Mathf.Lerp(_displayedTotal, _targetTotal, t);
            }

            int rounded = Mathf.RoundToInt(_displayedTotal);
            if (rounded != _lastRenderedTotal)
                RenderScoreNumber(rounded);
        }

        private void UpdateScorePunchAndFlash(float dt)
        {
            if (_scoreText == null) return;

            if (_scorePunch > 0.001f)
            {
                _scorePunch = Mathf.MoveTowards(_scorePunch, 0f, dt * (_punchRecoverySpeed * 0.28f));
                float scaleFactor = 1f + (_scorePunch * _scorePunch * _scorePunchScale);
                _scoreText.rectTransform.localScale = _scoreBaseScale * scaleFactor;
            }
            else if (_scoreText.rectTransform.localScale != _scoreBaseScale)
            {
                _scoreText.rectTransform.localScale = _scoreBaseScale;
            }

            if (_scoreFlash > 0.001f)
            {
                _scoreFlash = Mathf.MoveTowards(_scoreFlash, 0f, dt * 4.5f);
                Color tint = Color.Lerp(_scoreBaseColor, _hitFlashColor, _scoreFlash);
                _scoreText.color = tint;
            }
            else if (_scoreText.color != _scoreBaseColor)
            {
                _scoreText.color = _scoreBaseColor;
            }
        }

        private void UpdateComboHud(float dt)
        {
            DestructionScoreManager mgr = ResolveManager();
            bool active = mgr != null && mgr.IsComboActive;
            float remaining01 = active ? mgr.ComboTimeRemaining01 : 0f;

            float targetAlpha = active ? 1f : 0f;
            float fadeSpeed = active ? 14f : 4.5f;
            _comboFade = Mathf.MoveTowards(_comboFade, targetAlpha, dt * fadeSpeed);

            if (_comboGroup != null)
                _comboGroup.alpha = _comboFade;

            if (_comboFade <= 0.001f)
                return;

            ApplyBarFill(_comboFillBar, remaining01);

            Color barColor = _currentComboColor;
            if (active && remaining01 < 0.28f)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 24f);
                barColor = Color.Lerp(_lowTimerColor, _currentComboColor, pulse * 0.45f);
            }

            if (_comboFillBar != null) _comboFillBar.color = barColor;
            if (_comboAccentBar != null) _comboAccentBar.color = barColor;

            if (_comboMultiplierText != null)
            {
                _comboMultiplierText.color = _currentComboColor;
                if (_comboPunch > 0.001f)
                {
                    _comboPunch = Mathf.MoveTowards(_comboPunch, 0f, dt * (_punchRecoverySpeed * 0.34f));
                    float s = 1f + (_comboPunch * _comboPunch * _comboPunchScale);
                    _comboMultiplierText.rectTransform.localScale = new Vector3(s, s, 1f);
                }
                else
                {
                    _comboMultiplierText.rectTransform.localScale = Vector3.one;
                }
            }
        }

        private void UpdateRankProgressBar(float dt)
        {
            if (_rankProgressBar == null) return;

            float t = 1f - Mathf.Exp(-10f * dt);
            _displayedRankProgress = Mathf.Lerp(_displayedRankProgress, _targetRankProgress, t);
            if (Mathf.Abs(_targetRankProgress - _displayedRankProgress) < 0.002f)
                _displayedRankProgress = _targetRankProgress;

            ApplyBarFill(_rankProgressBar, _displayedRankProgress);
        }

        private void UpdateRankBanner(float dt)
        {
            if (!_bannerActive || _bannerGroup == null) return;

            _bannerTimer += dt;
            if (_bannerTimer >= _bannerDuration)
            {
                _bannerActive = false;
                _bannerGroup.alpha = 0f;
                return;
            }

            const float inDur = 0.20f;
            const float outDur = 0.42f;
            float fadeOutStart = _bannerDuration - outDur;

            float alpha;
            float scale = 1f;
            float tilt = -1.6f;

            if (_bannerTimer < inDur)
            {
                float u = _bannerTimer / inDur;
                alpha = Mathf.Clamp01(u * 2.2f);
                float eased = 1f - (1f - u) * (1f - u);
                scale = Mathf.LerpUnclamped(1.42f, 0.96f, eased);
                tilt = Mathf.Lerp(-6f, -1.6f, eased);
            }
            else if (_bannerTimer < inDur + 0.12f)
            {
                float u = (_bannerTimer - inDur) / 0.12f;
                alpha = 1f;
                scale = Mathf.Lerp(0.96f, 1.0f, u);
            }
            else if (_bannerTimer > fadeOutStart)
            {
                float u = (_bannerTimer - fadeOutStart) / outDur;
                alpha = 1f - (u * u);
                scale = Mathf.Lerp(1.0f, 0.94f, u);
            }
            else
            {
                alpha = 1f;
            }

            _bannerGroup.alpha = alpha;
            if (_bannerRect != null)
            {
                _bannerRect.localScale = new Vector3(scale, scale, 1f);
                _bannerRect.localRotation = Quaternion.Euler(0f, 0f, tilt);
            }
        }

        private char ResolveCurrencySymbol()
        {
            if (!string.IsNullOrEmpty(_format) && _format[0] != '{')
                return _format[0];
            return '$';
        }

        private void RenderScoreNumber(int value)
        {
            _lastRenderedTotal = value;
            if (_scoreText == null) return;

            char symbol = ResolveCurrencySymbol();
            if (_useThousandSeparators)
            {
                int len = ScoreFormatting.WriteCurrency(_scoreBuffer, value, includePlusSign: false, symbol: symbol);
                _scoreText.SetCharArray(_scoreBuffer, 0, len);
            }
            else
            {
                int pos = 0;
                _scoreBuffer[pos++] = symbol;
                pos = ScoreFormatting.WriteUnsignedInt(_scoreBuffer, pos, Mathf.Max(0, value));
                _scoreText.SetCharArray(_scoreBuffer, 0, pos);
            }
        }

        private void RenderComboTexts(int comboCount, float multiplier)
        {
            if (_comboMultiplierText != null)
            {
                int len = ScoreFormatting.WriteMultiplier(_comboBuffer, 0, multiplier, includeBang: multiplier >= 2f);
                _comboMultiplierText.SetCharArray(_comboBuffer, 0, len);
            }

            if (_comboStreakText != null)
            {
                int pos = ScoreFormatting.WriteUnsignedInt(_streakBuffer, 0, comboCount);
                pos = ScoreFormatting.WriteLiteral(_streakBuffer, pos, comboCount == 1 ? " HIT" : " HITS");

                DestructionScoreManager mgr = ResolveManager();
                if (mgr != null && mgr.CurrentComboDamage > 0)
                {
                    pos = ScoreFormatting.WriteLiteral(_streakBuffer, pos, "  |  +");
                    int dmgLen = ScoreFormatting.WriteCurrency(_scratchBuffer, mgr.CurrentComboDamage, includePlusSign: false, symbol: ResolveCurrencySymbol());
                    for (int i = 0; i < dmgLen && pos < _streakBuffer.Length; i++)
                        _streakBuffer[pos++] = _scratchBuffer[i];
                }

                _comboStreakText.SetCharArray(_streakBuffer, 0, pos);
            }
        }

        private void RefreshRankReadout(bool force, int rankIndexOverride = -1)
        {
            DestructionScoreManager mgr = ResolveManager();
            if (mgr == null) return;

            int rankIndex = rankIndexOverride >= 0 ? rankIndexOverride : mgr.CurrentRankIndex;
            HrRankTier tier = mgr.GetRank(rankIndex);
            _targetRankProgress = mgr.GetRankProgress01();

            if (force || rankIndex != _lastRenderedRankIndex)
            {
                _lastRenderedRankIndex = rankIndex;

                if (_rankTitleText != null)
                {
                    _rankTitleText.text = tier.Title;
                    _rankTitleText.color = tier.AccentColor;
                }

                if (_rankAccentBar != null) _rankAccentBar.color = tier.AccentColor;
                if (_rankProgressBar != null) _rankProgressBar.color = tier.AccentColor;
            }

            if (_rankNextText != null)
            {
                int remaining = mgr.GetDamageToNextRank();
                if (force || remaining != _lastRenderedDamageToNext)
                {
                    _lastRenderedDamageToNext = remaining;
                    if (remaining <= 0)
                    {
                        int len = ScoreFormatting.WriteLiteral(_nextRankBuffer, 0, "MAX TIER");
                        _rankNextText.SetCharArray(_nextRankBuffer, 0, len);
                    }
                    else
                    {
                        int pos = ScoreFormatting.WriteLiteral(_nextRankBuffer, 0, "NEXT ");
                        int curLen = ScoreFormatting.WriteCurrency(_scratchBuffer, remaining, includePlusSign: false, symbol: ResolveCurrencySymbol());
                        for (int i = 0; i < curLen && pos < _nextRankBuffer.Length; i++)
                            _nextRankBuffer[pos++] = _scratchBuffer[i];
                        _rankNextText.SetCharArray(_nextRankBuffer, 0, pos);
                    }
                }
            }
        }

        private void TriggerRankUpBanner(int rankIndex)
        {
            if (_bannerGroup == null) return;

            DestructionScoreManager mgr = ResolveManager();
            if (mgr == null) return;

            HrRankTier tier = mgr.GetRank(rankIndex);

            if (_bannerTitleText != null)
            {
                _bannerTitleText.text = tier.Title;
                _bannerTitleText.color = tier.AccentColor;
            }

            if (_bannerSubtitleText != null)
                _bannerSubtitleText.text = tier.Subtitle;

            if (_bannerTopStripe != null) _bannerTopStripe.color = tier.AccentColor;
            if (_bannerBottomStripe != null) _bannerBottomStripe.color = tier.AccentColor;

            _bannerTimer = 0f;
            _bannerDuration = 0.20f + 0.12f + Mathf.Max(0.8f, _bannerHoldSeconds) + 0.42f;
            _bannerActive = true;
            _bannerGroup.alpha = 0f;
        }

        private void SyncFromManagerImmediate()
        {
            DestructionScoreManager mgr = ResolveManager();
            if (mgr == null)
            {
                RenderScoreNumber(_targetTotal);
                return;
            }

            _targetTotal = mgr.TotalDamageValue;
            _displayedTotal = _targetTotal;
            RenderScoreNumber(_targetTotal);

            _targetRankProgress = mgr.GetRankProgress01();
            _displayedRankProgress = _targetRankProgress;
            ApplyBarFill(_rankProgressBar, _displayedRankProgress);
            RefreshRankReadout(force: true, mgr.CurrentRankIndex);

            if (mgr.IsComboActive)
            {
                _comboFade = 1f;
                _currentComboColor = EvaluateComboColor(mgr.CurrentMultiplier);
                RenderComboTexts(mgr.ComboCount, mgr.CurrentMultiplier);
                ApplyBarFill(_comboFillBar, mgr.ComboTimeRemaining01);
                if (_comboGroup != null) _comboGroup.alpha = 1f;
            }
            else
            {
                _comboFade = 0f;
                if (_comboGroup != null) _comboGroup.alpha = 0f;
            }
        }

        private void CaptureScoreTextDefaults()
        {
            if (_capturedScoreDefaults || _scoreText == null) return;
            _capturedScoreDefaults = true;
            _scoreBaseScale = _scoreText.rectTransform.localScale;
            _scoreBaseColor = _scoreText.color;
            _scoreText.textWrappingMode = TextWrappingModes.NoWrap;
            _scoreText.overflowMode = TextOverflowModes.Overflow;
        }

        private void BuildMissingWidgetsIfPossible()
        {
            if (_widgetsBuilt) return;

            bool needsRankCard = _rankTitleText == null && _rankProgressBar == null;
            bool needsComboCard = _comboGroup == null && _comboMultiplierText == null;
            bool needsBanner = _bannerGroup == null && _bannerTitleText == null;

            if (!needsRankCard && !needsComboCard && !needsBanner)
            {
                _widgetsBuilt = true;
                return;
            }

            Canvas rootCanvas = GetComponentInParent<Canvas>();
            if (rootCanvas != null)
                rootCanvas = rootCanvas.rootCanvas;
            if (rootCanvas == null)
                rootCanvas = FindAnyObjectByType<Canvas>();
            if (rootCanvas == null)
                return;

            _widgetsBuilt = true;
            TMP_FontAsset font = _scoreText != null && _scoreText.font != null
                ? _scoreText.font
                : TMP_Settings.defaultFontAsset;

            if (needsRankCard)
                BuildRankCard(rootCanvas.transform, font);

            if (needsComboCard)
                BuildComboCard(rootCanvas.transform, font, needsRankCard ? -68f : 0f);

            if (needsBanner)
                BuildRankUpBanner(rootCanvas.transform, font);
        }

        private void BuildRankCard(Transform canvasRoot, TMP_FontAsset font)
        {
            RectTransform card = CreatePanel(
                "HRRankCard_Runtime",
                canvasRoot,
                new Vector2(0f, 1f),
                new Vector2(0f, 1f),
                new Vector2(0f, 1f),
                _autoPanelTopLeftOffset,
                new Vector2(296f, 60f),
                new Color(0.06f, 0.08f, 0.11f, 0.84f));
            _autoRankCardGo = card.gameObject;

            _rankAccentBar = CreateSolidImage(
                "AccentStripe",
                card,
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(0f, 0.5f),
                Vector2.zero,
                new Vector2(6f, 0f),
                new Color(0.86f, 0.90f, 0.94f, 1f));

            CreateLabel(
                "HeaderLabel",
                card,
                font,
                "HR STATUS",
                11f,
                FontStyles.Bold,
                TextAlignmentOptions.Left,
                new Color(0.72f, 0.77f, 0.84f, 0.92f),
                new Vector2(0f, 1f),
                new Vector2(0.55f, 1f),
                new Vector2(16f, -22f),
                new Vector2(0f, -5f));

            _rankNextText = CreateLabel(
                "NextRankLabel",
                card,
                font,
                "NEXT $150",
                11f,
                FontStyles.Bold,
                TextAlignmentOptions.Right,
                new Color(0.78f, 0.82f, 0.88f, 0.88f),
                new Vector2(0.45f, 1f),
                new Vector2(1f, 1f),
                new Vector2(0f, -22f),
                new Vector2(-12f, -5f));

            _rankTitleText = CreateLabel(
                "RankTitle",
                card,
                font,
                "MODEL EMPLOYEE",
                18f,
                FontStyles.Bold | FontStyles.UpperCase,
                TextAlignmentOptions.Left,
                new Color(0.86f, 0.90f, 0.94f, 1f),
                new Vector2(0f, 0f),
                new Vector2(1f, 1f),
                new Vector2(16f, 10f),
                new Vector2(-10f, -18f));

            Image track = CreateSolidImage(
                "ProgressTrack",
                card,
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(0f, 0f),
                Vector2.zero,
                new Vector2(0f, 6f),
                new Color(1f, 1f, 1f, 0.14f));
            track.rectTransform.offsetMin = new Vector2(6f, 0f);
            track.rectTransform.offsetMax = new Vector2(0f, 6f);

            _rankProgressBar = CreateBarFill("ProgressFill", track.rectTransform, new Color(0.86f, 0.90f, 0.94f, 1f));
        }

        private void BuildComboCard(Transform canvasRoot, TMP_FontAsset font, float extraYOffset)
        {
            Vector2 pos = _autoPanelTopLeftOffset + new Vector2(0f, extraYOffset);
            RectTransform card = CreatePanel(
                "ComboCard_Runtime",
                canvasRoot,
                new Vector2(0f, 1f),
                new Vector2(0f, 1f),
                new Vector2(0f, 1f),
                pos,
                new Vector2(296f, 52f),
                new Color(0.10f, 0.06f, 0.11f, 0.88f));
            _autoComboCardGo = card.gameObject;

            _comboGroup = card.gameObject.AddComponent<CanvasGroup>();
            _comboGroup.alpha = 0f;
            _comboGroup.interactable = false;
            _comboGroup.blocksRaycasts = false;

            _comboAccentBar = CreateSolidImage(
                "AccentStripe",
                card,
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(0f, 0.5f),
                Vector2.zero,
                new Vector2(6f, 0f),
                _currentComboColor);

            _comboMultiplierText = CreateLabel(
                "MultiplierBadge",
                card,
                font,
                "x1",
                28f,
                FontStyles.Bold | FontStyles.Italic,
                TextAlignmentOptions.Left,
                _currentComboColor,
                new Vector2(0f, 0f),
                new Vector2(0.42f, 1f),
                new Vector2(16f, 6f),
                new Vector2(0f, -4f));
            RectTransform multRt = _comboMultiplierText.rectTransform;
            multRt.pivot = new Vector2(0.25f, 0.5f);
            multRt.offsetMin = new Vector2(16f, 6f);
            multRt.offsetMax = new Vector2(0f, -4f);

            _comboStreakText = CreateLabel(
                "StreakText",
                card,
                font,
                "1 HIT",
                13f,
                FontStyles.Bold | FontStyles.UpperCase,
                TextAlignmentOptions.Right,
                new Color(0.96f, 0.96f, 0.98f, 0.94f),
                new Vector2(0.36f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 7f),
                new Vector2(-12f, -4f));

            Image track = CreateSolidImage(
                "DecayTrack",
                card,
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(0f, 0f),
                Vector2.zero,
                new Vector2(0f, 6f),
                new Color(1f, 1f, 1f, 0.16f));
            track.rectTransform.offsetMin = new Vector2(6f, 0f);
            track.rectTransform.offsetMax = new Vector2(0f, 6f);

            _comboFillBar = CreateBarFill("DecayFill", track.rectTransform, _currentComboColor);
        }

        private void BuildRankUpBanner(Transform canvasRoot, TMP_FontAsset font)
        {
            _bannerRect = CreatePanel(
                "HRRankBanner_Runtime",
                canvasRoot,
                new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f),
                new Vector2(0.5f, 0.5f),
                new Vector2(0f, -72f),
                new Vector2(460f, 88f),
                new Color(0.06f, 0.07f, 0.10f, 0.92f));
            _autoBannerGo = _bannerRect.gameObject;

            _bannerGroup = _bannerRect.gameObject.AddComponent<CanvasGroup>();
            _bannerGroup.alpha = 0f;
            _bannerGroup.interactable = false;
            _bannerGroup.blocksRaycasts = false;

            _bannerTopStripe = CreateSolidImage(
                "TopStripe",
                _bannerRect,
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
                new Vector2(0.5f, 1f),
                Vector2.zero,
                new Vector2(0f, 5f),
                _currentComboColor);

            _bannerBottomStripe = CreateSolidImage(
                "BottomStripe",
                _bannerRect,
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(0.5f, 0f),
                Vector2.zero,
                new Vector2(0f, 5f),
                _currentComboColor);

            CreateLabel(
                "BannerEyebrow",
                _bannerRect,
                font,
                "HR STATUS ESCALATED",
                12f,
                FontStyles.Bold | FontStyles.UpperCase,
                TextAlignmentOptions.Center,
                new Color(0.84f, 0.87f, 0.92f, 0.9f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
                new Vector2(14f, -24f),
                new Vector2(-14f, -8f));

            _bannerTitleText = CreateLabel(
                "BannerTitle",
                _bannerRect,
                font,
                "VERBAL WARNING",
                30f,
                FontStyles.Bold | FontStyles.UpperCase,
                TextAlignmentOptions.Center,
                _currentComboColor,
                new Vector2(0f, 0f),
                new Vector2(1f, 1f),
                new Vector2(14f, 22f),
                new Vector2(-14f, -20f));

            _bannerSubtitleText = CreateLabel(
                "BannerSubtitle",
                _bannerRect,
                font,
                "HR noticed that.",
                13f,
                FontStyles.Italic,
                TextAlignmentOptions.Center,
                new Color(0.90f, 0.92f, 0.95f, 0.88f),
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(14f, 7f),
                new Vector2(-14f, 26f));
        }

        private static RectTransform CreatePanel(
            string name,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            Color bgColor)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, worldPositionStays: false);

            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = pivot;
            rect.anchoredPosition = anchoredPos;
            rect.sizeDelta = sizeDelta;

            var img = go.AddComponent<Image>();
            img.color = bgColor;
            img.raycastTarget = false;
            return rect;
        }

        private static Image CreateSolidImage(
            string name,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, worldPositionStays: false);

            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = pivot;
            rect.anchoredPosition = anchoredPos;
            rect.sizeDelta = sizeDelta;

            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static Image CreateBarFill(string name, Transform trackParent, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(trackParent, worldPositionStays: false);

            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = new Vector2(0f, 1f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static TMP_Text CreateLabel(
            string name,
            Transform parent,
            TMP_FontAsset font,
            string initialText,
            float fontSize,
            FontStyles style,
            TextAlignmentOptions alignment,
            Color color,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, worldPositionStays: false);

            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;

            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.text = initialText;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.alignment = alignment;
            tmp.color = color;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static void ApplyBarFill(Image bar, float fill01)
        {
            if (bar == null) return;
            float clamped = Mathf.Clamp01(fill01);

            if (bar.type == Image.Type.Filled && bar.sprite != null)
            {
                bar.fillAmount = clamped;
                return;
            }

            RectTransform rt = bar.rectTransform;
            Vector2 max = rt.anchorMax;
            if (!Mathf.Approximately(max.x, clamped))
            {
                rt.anchorMax = new Vector2(clamped, max.y);
                rt.offsetMax = new Vector2(0f, rt.offsetMax.y);
            }
        }

        private static Color EvaluateComboColor(float multiplier)
        {
            if (multiplier >= 4.5f) return new Color(1.00f, 0.86f, 0.20f, 1f);
            if (multiplier >= 3.25f) return new Color(1.00f, 0.22f, 0.46f, 1f);
            if (multiplier >= 2.25f) return new Color(1.00f, 0.52f, 0.18f, 1f);
            if (multiplier >= 1.4f) return new Color(1.00f, 0.91f, 0.32f, 1f);
            return new Color(0.76f, 1.00f, 0.58f, 1f);
        }

        private DestructionScoreManager ResolveManager()
        {
            return _scoreManager != null ? _scoreManager : DestructionScoreManager.Active;
        }

        private void RefreshSubscriptions()
        {
            UnsubscribeAll();

            DestructionScoreManager mgr = ResolveManager();

            if (_scoreChangedChannel != null)
            {
                _subscribedChannel = _scoreChangedChannel;
                _subscribedChannel.OnRaised += HandleScoreChanged;
            }
            else if (mgr != null)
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

            if (mgr != null)
            {
                _comboEventManager = mgr;
                _comboEventManager.OnComboEnded += HandleComboEnded;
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

            if (_comboEventManager != null)
            {
                _comboEventManager.OnComboEnded -= HandleComboEnded;
                _comboEventManager = null;
            }
        }
    }
}