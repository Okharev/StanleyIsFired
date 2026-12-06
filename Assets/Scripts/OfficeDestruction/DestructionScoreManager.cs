using System;
using Player;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace OfficeDestruction
{
    [Serializable]
    public struct HrRankTier
    {
        public string Title;
        public string Subtitle;
        [Min(0)] public int MinDamage;
        public Color AccentColor;

        public HrRankTier(string title, string subtitle, int minDamage, Color accentColor)
        {
            Title = title;
            Subtitle = subtitle;
            MinDamage = minDamage;
            AccentColor = accentColor;
        }
    }

    public static class ScoreFormatting
    {
        public static int WriteCurrency(char[] buffer, int value, bool includePlusSign, char symbol = '$')
        {
            if (buffer == null || buffer.Length == 0) return 0;

            int pos = 0;
            long absVal = value;
            if (absVal < 0)
            {
                if (pos < buffer.Length) buffer[pos++] = '-';
                absVal = -absVal;
            }
            else if (includePlusSign && absVal > 0)
            {
                if (pos < buffer.Length) buffer[pos++] = '+';
            }

            if (pos < buffer.Length) buffer[pos++] = symbol;

            if (absVal == 0)
            {
                if (pos < buffer.Length) buffer[pos++] = '0';
                return pos;
            }

            int startDigits = pos;
            int digitGroup = 0;
            while (absVal > 0 && pos < buffer.Length)
            {
                if (digitGroup == 3)
                {
                    buffer[pos++] = ',';
                    digitGroup = 0;
                    if (pos >= buffer.Length) break;
                }

                long next = absVal / 10;
                buffer[pos++] = (char)('0' + (absVal - next * 10));
                absVal = next;
                digitGroup++;
            }

            int left = startDigits;
            int right = pos - 1;
            while (left < right)
            {
                char tmp = buffer[left];
                buffer[left] = buffer[right];
                buffer[right] = tmp;
                left++;
                right--;
            }

            return pos;
        }

        public static int WriteMultiplier(char[] buffer, int offset, float multiplier, bool includeBang)
        {
            if (buffer == null || offset >= buffer.Length) return offset;

            int tenths = Mathf.Max(10, Mathf.RoundToInt(multiplier * 10f));
            int whole = tenths / 10;
            int frac = tenths % 10;

            int pos = offset;
            if (pos < buffer.Length) buffer[pos++] = 'x';
            pos = WriteUnsignedInt(buffer, pos, whole);

            if (frac != 0)
            {
                if (pos < buffer.Length) buffer[pos++] = '.';
                if (pos < buffer.Length) buffer[pos++] = (char)('0' + frac);
            }

            if (includeBang && pos < buffer.Length)
                buffer[pos++] = '!';

            return pos;
        }

        public static int WriteUnsignedInt(char[] buffer, int offset, int value)
        {
            if (buffer == null || offset >= buffer.Length) return offset;

            int pos = offset;
            int v = Mathf.Max(0, value);
            if (v == 0)
            {
                buffer[pos++] = '0';
                return pos;
            }

            int start = pos;
            while (v > 0 && pos < buffer.Length)
            {
                int next = v / 10;
                buffer[pos++] = (char)('0' + (v - next * 10));
                v = next;
            }

            int left = start;
            int right = pos - 1;
            while (left < right)
            {
                char tmp = buffer[left];
                buffer[left] = buffer[right];
                buffer[right] = tmp;
                left++;
                right--;
            }

            return pos;
        }

        public static int WriteLiteral(char[] buffer, int offset, string text)
        {
            if (buffer == null || string.IsNullOrEmpty(text) || offset >= buffer.Length) return offset;

            int pos = offset;
            int count = Mathf.Min(text.Length, buffer.Length - pos);
            for (int i = 0; i < count; i++)
                buffer[pos++] = text[i];

            return pos;
        }
    }

    public sealed class DestructionScoreManager : MonoBehaviour
    {
        public static DestructionScoreManager Active { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Active = null;
        }

        [Header("Inbound")]
        [SerializeField] private PropBrokenEventChannelSO _onPropBrokenChannel;

        [Header("Outbound")]
        [SerializeField] private ScoreChangedEventChannelSo _onScoreChangedChannel;

        [Header("Combo Multiplier")]
        [SerializeField] private bool _enableComboMultiplier = true;
        [SerializeField, Min(0.5f)] private float _comboWindowSeconds = 4.0f;
        [SerializeField, Min(1)] private int _hitsPerMultiplierStep = 2;
        [SerializeField, Range(0.1f, 2.0f)] private float _multiplierStep = 0.5f;
        [SerializeField, Range(1.0f, 10.0f)] private float _maxMultiplier = 5.0f;

        [Header("HR Firing Ranks")]
        [SerializeField] private HrRankTier[] _rankTiers = CreateDefaultRankTiers();

        [Header("Runtime Setup & Diagnostics")]
        [Tooltip("If the scene has no ScoreDisplayView or FloatingScorePopupSpawner wired yet, attach and bind them automatically on Start.")]
        [SerializeField] private bool _autoBootstrapPresentation = true;
        [SerializeField] private bool _debugLogBreaks = false;

        public ScoreChangedEventChannelSo ScoreChangedChannel => _onScoreChangedChannel;

        public int TotalDamageValue { get; private set; }
        public int RawDamageValue { get; private set; }
        public int BrokenPropCount { get; private set; }

        public int ComboCount { get; private set; }
        public int BestComboCount { get; private set; }
        public int CurrentComboDamage { get; private set; }
        public int BestComboDamage { get; private set; }
        public float CurrentMultiplier { get; private set; } = 1f;
        public float ComboTimeRemaining => _comboTimer;
        public float ComboWindowSeconds => Mathf.Max(0.1f, _comboWindowSeconds);
        public float ComboTimeRemaining01 => ComboCount > 0 ? Mathf.Clamp01(_comboTimer / ComboWindowSeconds) : 0f;
        public bool IsComboActive => ComboCount > 0 && _comboTimer > 0f;

        public int CurrentRankIndex { get; private set; }
        public int RankCount => _rankTiers != null ? _rankTiers.Length : 0;
        public HrRankTier CurrentRank => GetRank(CurrentRankIndex);

        public event Action<ScoreChangedEvent> OnScoreChanged;
        public event Action<int, int> OnComboEnded;
        public event Action<int, HrRankTier> OnRankChanged;

        private float _comboTimer;

        private void Awake()
        {
            EnsureRankTiersSorted();
            CurrentRankIndex = EvaluateRankIndex(TotalDamageValue);
            CurrentMultiplier = 1f;
        }

        private void OnEnable()
        {
            Active = this;

            if (_onPropBrokenChannel != null)
                _onPropBrokenChannel.OnRaised += HandlePropBroken;
        }

        private void Start()
        {
            if (_autoBootstrapPresentation)
                BootstrapPresentationIfMissing();
        }

        private void OnDisable()
        {
            if (Active == this)
                Active = null;

            if (_onPropBrokenChannel != null)
                _onPropBrokenChannel.OnRaised -= HandlePropBroken;
        }

        private void Update()
        {
            if (ComboCount <= 0) return;

            _comboTimer -= Time.deltaTime;
            if (_comboTimer <= 0f)
                EndCombo();
        }

        private void OnValidate()
        {
            _comboWindowSeconds = Mathf.Max(0.5f, _comboWindowSeconds);
            _hitsPerMultiplierStep = Mathf.Max(1, _hitsPerMultiplierStep);
            _multiplierStep = Mathf.Clamp(_multiplierStep, 0.1f, 2f);
            _maxMultiplier = Mathf.Clamp(_maxMultiplier, 1f, 10f);

            if (_rankTiers != null)
            {
                for (int i = 0; i < _rankTiers.Length; i++)
                {
                    if (_rankTiers[i].MinDamage < 0)
                        _rankTiers[i].MinDamage = 0;
                }
            }
        }

        public HrRankTier GetRank(int index)
        {
            EnsureRankTiersPresent();
            int clamped = Mathf.Clamp(index, 0, _rankTiers.Length - 1);
            return _rankTiers[clamped];
        }

        public bool TryGetNextRank(out HrRankTier nextRank)
        {
            EnsureRankTiersPresent();
            int nextIndex = CurrentRankIndex + 1;
            if (nextIndex < _rankTiers.Length)
            {
                nextRank = _rankTiers[nextIndex];
                return true;
            }

            nextRank = _rankTiers[_rankTiers.Length - 1];
            return false;
        }

        public float GetRankProgress01()
        {
            EnsureRankTiersPresent();
            if (CurrentRankIndex >= _rankTiers.Length - 1)
                return 1f;

            int floor = _rankTiers[CurrentRankIndex].MinDamage;
            int ceil = _rankTiers[CurrentRankIndex + 1].MinDamage;
            int span = ceil - floor;
            if (span <= 0) return 1f;

            return Mathf.Clamp01((float)(TotalDamageValue - floor) / span);
        }

        public int GetDamageToNextRank()
        {
            EnsureRankTiersPresent();
            if (CurrentRankIndex >= _rankTiers.Length - 1)
                return 0;

            return Mathf.Max(0, _rankTiers[CurrentRankIndex + 1].MinDamage - TotalDamageValue);
        }

        public void ResetScore()
        {
            EnsureRankTiersPresent();

            TotalDamageValue = 0;
            RawDamageValue = 0;
            BrokenPropCount = 0;
            ComboCount = 0;
            BestComboCount = 0;
            CurrentComboDamage = 0;
            BestComboDamage = 0;
            CurrentMultiplier = 1f;
            _comboTimer = 0f;
            CurrentRankIndex = EvaluateRankIndex(0);

            var resetEvt = new ScoreChangedEvent(
                newTotal: 0,
                delta: 0,
                baseDelta: 0,
                sourcePosition: Vector3.zero,
                comboCount: 0,
                multiplier: 1f,
                rankIndex: CurrentRankIndex,
                rankChanged: false,
                isReset: true);

            BroadcastScoreChanged(in resetEvt);
        }

        /// <summary>
        /// Awards damage points outside of a PropBrokenEventChannel (e.g. bonus events or Play-Mode test bursts).
        /// </summary>
        public void RecordBonusDamage(int baseAmount, Vector3 worldPosition)
        {
            if (baseAmount <= 0) return;
            ApplyDamageAward(baseAmount, worldPosition, countAsProp: false);
        }

        private void HandlePropBroken(PropBrokenEvent evt)
        {
            if (evt.MonetaryValue <= 0) return;
            ApplyDamageAward(evt.MonetaryValue, evt.WorldPosition, countAsProp: true);
        }

        private void ApplyDamageAward(int baseAmount, Vector3 worldPosition, bool countAsProp)
        {
            EnsureRankTiersPresent();

            if (countAsProp)
                BrokenPropCount++;

            if (_enableComboMultiplier)
            {
                ComboCount++;
                _comboTimer = ComboWindowSeconds;
                CurrentMultiplier = ComputeMultiplier(ComboCount);
            }
            else
            {
                ComboCount = 1;
                _comboTimer = ComboWindowSeconds;
                CurrentMultiplier = 1f;
            }

            int awarded = _enableComboMultiplier
                ? Mathf.Max(1, Mathf.RoundToInt(baseAmount * CurrentMultiplier))
                : baseAmount;

            RawDamageValue = (int)Math.Min(int.MaxValue, (long)RawDamageValue + baseAmount);
            TotalDamageValue = (int)Math.Min(int.MaxValue, (long)TotalDamageValue + awarded);
            CurrentComboDamage = (int)Math.Min(int.MaxValue, (long)CurrentComboDamage + awarded);

            if (ComboCount > BestComboCount) BestComboCount = ComboCount;
            if (CurrentComboDamage > BestComboDamage) BestComboDamage = CurrentComboDamage;

            int newRankIndex = EvaluateRankIndex(TotalDamageValue);
            bool rankChanged = newRankIndex > CurrentRankIndex;
            if (rankChanged)
            {
                CurrentRankIndex = newRankIndex;
                OnRankChanged?.Invoke(CurrentRankIndex, _rankTiers[CurrentRankIndex]);
            }

            if (_debugLogBreaks)
            {
                Debug.Log(
                    $"[Score] +${awarded} (base ${baseAmount} x{CurrentMultiplier:0.#}, combo {ComboCount}) -> ${TotalDamageValue} [{_rankTiers[CurrentRankIndex].Title}]",
                    this);
            }

            var scoreEvt = new ScoreChangedEvent(
                TotalDamageValue,
                awarded,
                baseAmount,
                worldPosition,
                ComboCount,
                CurrentMultiplier,
                CurrentRankIndex,
                rankChanged,
                isReset: false);

            BroadcastScoreChanged(in scoreEvt);
        }

        private void EndCombo()
        {
            int endedCount = ComboCount;
            int endedDamage = CurrentComboDamage;

            ComboCount = 0;
            CurrentComboDamage = 0;
            CurrentMultiplier = 1f;
            _comboTimer = 0f;

            OnComboEnded?.Invoke(endedCount, endedDamage);
        }

        private float ComputeMultiplier(int comboCount)
        {
            if (comboCount <= 1 || _maxMultiplier <= 1f)
                return 1f;

            int stepSize = Mathf.Max(1, _hitsPerMultiplierStep);
            int steps = stepSize == 1 ? (comboCount - 1) : (comboCount / stepSize);
            return Mathf.Min(_maxMultiplier, 1f + steps * _multiplierStep);
        }

        private int EvaluateRankIndex(int totalDamage)
        {
            EnsureRankTiersPresent();
            int best = 0;
            for (int i = 0; i < _rankTiers.Length; i++)
            {
                if (totalDamage >= _rankTiers[i].MinDamage)
                    best = i;
            }
            return best;
        }

        private void BroadcastScoreChanged(in ScoreChangedEvent evt)
        {
            if (_onScoreChangedChannel != null)
                _onScoreChangedChannel.Raise(in evt);

            OnScoreChanged?.Invoke(evt);
        }

        private void EnsureRankTiersPresent()
        {
            if (_rankTiers == null || _rankTiers.Length == 0)
                _rankTiers = CreateDefaultRankTiers();
        }

        private void EnsureRankTiersSorted()
        {
            EnsureRankTiersPresent();
            Array.Sort(_rankTiers, (a, b) => a.MinDamage.CompareTo(b.MinDamage));
        }

        private void BootstrapPresentationIfMissing()
        {
            FloatingScorePopupSpawner spawner = FindAnyObjectByType<FloatingScorePopupSpawner>(FindObjectsInactive.Include);
            if (spawner == null)
            {
                spawner = gameObject.AddComponent<FloatingScorePopupSpawner>();
                spawner.Bind(this);
            }

            ScoreDisplayView display = FindAnyObjectByType<ScoreDisplayView>(FindObjectsInactive.Include);
            if (display != null) return;

            TMP_Text existingScoreText = FindExistingScoreText();
            if (existingScoreText != null)
            {
                display = existingScoreText.gameObject.AddComponent<ScoreDisplayView>();
                display.Bind(this, existingScoreText);
                return;
            }

            Canvas canvas = FindAnyObjectByType<Canvas>();
            if (canvas == null)
            {
                var canvasGo = new GameObject("ScoreHUD_Runtime");
                canvas = canvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 10;

                var scaler = canvasGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 0.5f;
            }

            var textGo = new GameObject("ScoreValue_Runtime");
            textGo.transform.SetParent(canvas.transform, worldPositionStays: false);

            var rect = textGo.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(28f, -24f);
            rect.sizeDelta = new Vector2(320f, 56f);

            var tmp = textGo.AddComponent<TextMeshProUGUI>();
            tmp.fontSize = 44f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Left;
            tmp.color = Color.white;
            tmp.raycastTarget = false;

            display = textGo.AddComponent<ScoreDisplayView>();
            display.Bind(this, tmp);
        }

        private static TMP_Text FindExistingScoreText()
        {
            TMP_Text[] allTexts = FindObjectsByType<TMP_Text>();
            for (int i = 0; i < allTexts.Length; i++)
            {
                TMP_Text t = allTexts[i];
                if (t != null && string.Equals(t.gameObject.name, "ScoreNb", StringComparison.OrdinalIgnoreCase))
                    return t;
            }
            return null;
        }

        public static HrRankTier[] CreateDefaultRankTiers()
        {
            return new HrRankTier[]
            {
                new HrRankTier("MODEL EMPLOYEE", "Keep it up, Stanley.", 0, new Color(0.86f, 0.90f, 0.94f, 1f)),
                new HrRankTier("VERBAL WARNING", "HR noticed that.", 150, new Color(1.00f, 0.88f, 0.40f, 1f)),
                new HrRankTier("WRITTEN UP", "Sign on the dotted line.", 500, new Color(1.00f, 0.66f, 0.30f, 1f)),
                new HrRankTier("HR MEETING", "Close the door behind you.", 1200, new Color(1.00f, 0.42f, 0.21f, 1f)),
                new HrRankTier("ESCORTED OUT", "Security is on floor 3.", 2500, new Color(1.00f, 0.23f, 0.36f, 1f)),
                new HrRankTier("LAWSUIT PENDING", "Legal has joined the chat.", 5000, new Color(0.90f, 0.29f, 0.50f, 1f)),
                new HrRankTier("STANLEY IS FIRED!", "Clean out your cubicle.", 10000, new Color(1.00f, 0.83f, 0.23f, 1f)),
            };
        }
    }
}