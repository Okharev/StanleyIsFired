using OfficeDestruction;
using TMPro;
using UnityEngine;

namespace Player
{
    public sealed class ScoreDisplayView : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private TMP_Text _scoreText;

        [Header("Listening Channels")]
        [SerializeField] private ScoreChangedEventChannelSo _scoreChangedChannel;
        [SerializeField] private DestructionScoreManager _scoreManager;

        [Header("Formatting")]
        [SerializeField] private string _format = "${0:N0}";
        [SerializeField] private bool _useThousandSeparators = true;

        [Header("Animation")]
        [SerializeField, Min(1f)] private float _rollSpeed = 12f;
        [SerializeField] private float _scorePunchScale = 0.24f;
        [SerializeField] private float _punchRecoverySpeed = 14f;
        [SerializeField] private Color _hitFlashColor = new Color(1.00f, 0.94f, 0.48f, 1f);

        private readonly char[] _scoreBuffer = new char[32];

        private ScoreChangedEventChannelSo _subscribedChannel;
        private DestructionScoreManager _subscribedManager;

        private Vector3 _scoreBaseScale = Vector3.one;
        private Color _scoreBaseColor = Color.white;
        private bool _capturedScoreDefaults;

        private float _displayedTotal;
        private int _lastRenderedTotal = -1;
        private int _targetTotal;
        private float _scorePunch;
        private float _scoreFlash;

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

            if (isActiveAndEnabled)
                RefreshSubscriptions();

            SyncFromManagerImmediate();
        }

        private void Awake()
        {
            if (_scoreText == null)
                _scoreText = GetComponent<TMP_Text>();

            CaptureScoreTextDefaults();
            RenderScoreNumber(0);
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

            SyncFromManagerImmediate();
        }

        private void OnDisable()
        {
            UnsubscribeAll();
        }

        private void OnDestroy()
        {
            UnsubscribeAll();
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            UpdateRollingScore(dt);
            UpdateScorePunchAndFlash(dt);
        }

        private void HandleScoreChanged(ScoreChangedEvent evt)
        {
            if (evt.IsReset)
            {
                _targetTotal = 0;
                _displayedTotal = 0f;
                _scorePunch = 0f;
                _scoreFlash = 0f;
                RenderScoreNumber(0);
                return;
            }

            _targetTotal = evt.NewTotal;

            float multNorm = Mathf.Clamp01((evt.Multiplier - 1f) / 4f);
            _scorePunch = Mathf.Clamp01(_scorePunch + Mathf.Lerp(0.55f, 1.0f, multNorm));
            _scoreFlash = 1f;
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
                _scoreText.color = Color.Lerp(_scoreBaseColor, _hitFlashColor, _scoreFlash);
            }
            else if (_scoreText.color != _scoreBaseColor)
            {
                _scoreText.color = _scoreBaseColor;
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

        private void SyncFromManagerImmediate()
        {
            DestructionScoreManager mgr = _scoreManager != null ? _scoreManager : DestructionScoreManager.Active;
            if (mgr == null)
            {
                RenderScoreNumber(_targetTotal);
                return;
            }

            _targetTotal = mgr.TotalDamageValue;
            _displayedTotal = _targetTotal;
            RenderScoreNumber(_targetTotal);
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

        private void RefreshSubscriptions()
        {
            UnsubscribeAll();

            DestructionScoreManager mgr = _scoreManager != null ? _scoreManager : DestructionScoreManager.Active;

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
    }
}