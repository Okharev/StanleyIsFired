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

        [Header("Formatting")]
        [SerializeField] private string _format = "${0:N0}"; // Note: N0 allocates; use "${0}" for strict 0-GC

        private void Awake()
        {
            // Initial state; channels are stateless unless you cache the last value
            _scoreText.SetText("${0}", 0);
        }

        private void OnEnable()
        {
            if (_scoreChangedChannel != null)
            {
                _scoreChangedChannel.OnRaised += HandleScoreChanged;
            }
        }

        private void OnDisable()
        {
            if (_scoreChangedChannel != null)
            {
                _scoreChangedChannel.OnRaised -= HandleScoreChanged;
            }
        }

        private void HandleScoreChanged(ScoreChangedEvent evt)
        {
            // Zero-allocation overload (supports up to 8 float/int args with {0}..{7})
            _scoreText.SetText("${0}", evt.NewTotal);
        }
    }
}