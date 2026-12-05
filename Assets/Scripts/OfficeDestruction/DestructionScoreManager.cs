using UnityEngine;

namespace OfficeDestruction
{
    public sealed class DestructionScoreManager : MonoBehaviour
    {
        [Header("Inbound")]
        [SerializeField] private PropBrokenEventChannelSO _onPropBrokenChannel;

        [Header("Outbound")]
        [SerializeField] private ScoreChangedEventChannelSO _onScoreChangedChannel;

        public int TotalDamageValue { get; private set; }
        public int BrokenPropCount { get; private set; }

        private void OnEnable()
        {
            if (_onPropBrokenChannel != null)
                _onPropBrokenChannel.OnRaised += HandlePropBroken;
        }

        private void OnDisable()
        {
            if (_onPropBrokenChannel != null)
                _onPropBrokenChannel.OnRaised -= HandlePropBroken;
        }

        public void ResetScore()
        {
            TotalDamageValue = 0;
            BrokenPropCount = 0;

            if (_onScoreChangedChannel != null)
                _onScoreChangedChannel.Raise(new ScoreChangedEvent(0, 0, Vector3.zero));
        }

        private void HandlePropBroken(PropBrokenEvent evt)
        {
            TotalDamageValue += evt.MonetaryValue;
            BrokenPropCount++;

                        
            Debug.Log("Prop broken: " + evt.MonetaryValue);
            
            if (_onScoreChangedChannel != null)
            {
                var scoreEvt = new ScoreChangedEvent(TotalDamageValue, evt.MonetaryValue, evt.WorldPosition);
                _onScoreChangedChannel.Raise(in scoreEvt);
            }

        }
    }
}