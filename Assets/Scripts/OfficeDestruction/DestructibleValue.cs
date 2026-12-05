using UnityEngine;

namespace OfficeDestruction
{
    /// <summary>
    /// Composes onto any prefab containing an IBreakable mechanic.
    /// Translates a local break transition into a global economic event exactly once.
    /// </summary>
    public sealed class DestructibleValue : MonoBehaviour
    {
        [Header("Economy")]
        [SerializeField, Min(0)] private int _monetaryValue = 100;

        [Header("Broadcast Channel")]
        [SerializeField] private PropBrokenEventChannelSO _onPropBrokenChannel;

        private IBreakable _breakable;
        private bool _awarded;

        private void Awake()
        {
            _breakable = GetComponent<IBreakable>();
            if (_breakable != null)
                _breakable.OnBroken += HandleBroken;
        }

        private void OnDestroy()
        {
            if (_breakable != null)
                _breakable.OnBroken -= HandleBroken;
        }

        /// <summary>
        /// Optional escape hatch for non-IBreakable triggers (e.g., scripted or zone-based breaks).
        /// </summary>
        public void ForceClaim(in BreakContext ctx) => HandleBroken(ctx);

        private void HandleBroken(BreakContext ctx)
        {
            if (_awarded) return;
            _awarded = true;

            if (_onPropBrokenChannel == null || _monetaryValue <= 0) return;

            var evt = new PropBrokenEvent(
                _monetaryValue,
                ctx.WorldPosition,
                gameObject.GetEntityId(),
                ctx.Reason,
                ctx.Surface,
                ctx.Instigator);

            _onPropBrokenChannel.Raise(in evt);
        }
    }
}