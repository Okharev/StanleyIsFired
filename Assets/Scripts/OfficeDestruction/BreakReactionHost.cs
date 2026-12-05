using System;
using System.Collections.Generic;
using UnityEngine;

namespace OfficeDestruction
{
    [Flags]
    public enum BreakReasonMask
    {
        None           = 0,
        Fractured      = 1 << BreakReason.Fractured,
        Ruptured       = 1 << BreakReason.Ruptured,
        DamagedInPlace = 1 << BreakReason.DamagedInPlace,
        Environmental  = 1 << BreakReason.Environmental,
        Everything     = ~0
    }

    public enum ReactionAnchorMode : byte
    {
        ImpactPoint,
        HostTransform,
        CustomSocket
    }

    [Flags]
    public enum ReactionTickMode : byte
    {
        None        = 0,
        Update      = 1 << 0,
        FixedUpdate = 1 << 1,
        Both        = Update | FixedUpdate
    }

    public readonly struct ReactionExecutionContext
    {
        public readonly BreakContext Break;
        public readonly BreakReactionHost Host;
        public readonly Rigidbody Body;

        public ReactionExecutionContext(in BreakContext breakCtx, BreakReactionHost host, Rigidbody body)
        {
            Break = breakCtx;
            Host = host;
            Body = body;
        }
    }

    public interface IBreakReaction
    {
        ReactionTickMode Execute(in ReactionExecutionContext ctx);
        bool Tick(float dt) => true;
        bool FixedTick(float fixedDt) => true;
        void Stop() { }
    }

    public sealed class BreakReactionHost : MonoBehaviour
    {
        [Header("Trigger Target")]
        [Tooltip("Leave empty to trigger on whole-prop IBreakable.OnBroken. Assign a part's BoxCollider to trigger only when that specific part breaks.")]
        [SerializeField] private BoxCollider _watchPartCollider;

        [Header("Trigger Filter")]
        [SerializeField] private BreakReasonMask _reasonFilter = BreakReasonMask.Everything;
        [SerializeField] private bool _triggerOnce = true;
        [SerializeField] private bool _debugLog = false;

        [Header("Reactions (Polymorphic Modules)")]
        [SerializeReference, SubclassSelector]
        private List<IBreakReaction> _reactions = new List<IBreakReaction>();

        private IBreakable _breakable;
        private CompoundPropAssembly _compound;
        private Rigidbody _rb;
        private bool _hasTriggered;

        private readonly List<IBreakReaction> _updateReactions = new List<IBreakReaction>(4);
        private readonly List<IBreakReaction> _fixedReactions = new List<IBreakReaction>(4);

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>() ?? GetComponentInParent<Rigidbody>();

            if (_watchPartCollider != null)
            {
                _compound = GetComponent<CompoundPropAssembly>() ?? GetComponentInParent<CompoundPropAssembly>();
                if (_compound == null)
                    Debug.LogWarning($"[BreakReactionHost] WatchPartCollider set on '{name}', but no CompoundPropAssembly found.", this);
                else
                    _compound.OnPartBroken += HandlePartBroken;
            }
            else
            {
                _breakable = GetComponent<IBreakable>() ?? GetComponentInParent<IBreakable>();
                if (_breakable == null)
                    Debug.LogWarning($"[BreakReactionHost] No IBreakable found on '{name}' or its parents.", this);
                else
                    _breakable.OnBroken += HandleBroken;
            }

            enabled = false;
        }

        private void OnDestroy()
        {
            if (_compound != null)
                _compound.OnPartBroken -= HandlePartBroken;

            if (_breakable != null)
                _breakable.OnBroken -= HandleBroken;

            StopAllActive();
        }

        private void HandlePartBroken(PartBrokenContext partCtx)
        {
            if (partCtx.Collider != _watchPartCollider) return;

            var breakCtx = new BreakContext(partCtx.WorldPosition, BreakReason.Fractured, _compound.Surface, null);
            HandleBroken(breakCtx);
        }

        private void HandleBroken(BreakContext ctx)
        {
            if (_triggerOnce && _hasTriggered) return;

            int bit = 1 << (int)ctx.Reason;
            if (((int)_reasonFilter & bit) == 0)
            {
                if (_debugLog)
                    Debug.Log($"[BreakReactionHost] Ignored {ctx.Reason} on '{name}' (filtered by {_reasonFilter}).", this);
                return;
            }

            _hasTriggered = true;

            if (_debugLog)
                Debug.Log($"[BreakReactionHost] Triggered on '{name}' | Reason={ctx.Reason} | ActiveInHierarchy={gameObject.activeInHierarchy} | Reactions={_reactions.Count}", this);

            var execCtx = new ReactionExecutionContext(in ctx, this, _rb);
            for (int i = 0; i < _reactions.Count; i++)
            {
                IBreakReaction reaction = _reactions[i];
                if (reaction == null) continue;

                ReactionTickMode mode = reaction.Execute(in execCtx);
                if ((mode & ReactionTickMode.Update) != 0 && !_updateReactions.Contains(reaction))
                    _updateReactions.Add(reaction);
                if ((mode & ReactionTickMode.FixedUpdate) != 0 && !_fixedReactions.Contains(reaction))
                    _fixedReactions.Add(reaction);
            }

            if ((_updateReactions.Count > 0 || _fixedReactions.Count > 0) && gameObject.activeInHierarchy)
                enabled = true;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            for (int i = _updateReactions.Count - 1; i >= 0; i--)
            {
                IBreakReaction r = _updateReactions[i];
                if (!r.Tick(dt))
                    FinishReaction(r);
            }
        }

        private void FixedUpdate()
        {
            float fdt = Time.fixedDeltaTime;
            for (int i = _fixedReactions.Count - 1; i >= 0; i--)
            {
                IBreakReaction r = _fixedReactions[i];
                if (!r.FixedTick(fdt))
                    FinishReaction(r);
            }
        }

        private void FinishReaction(IBreakReaction reaction)
        {
            _updateReactions.Remove(reaction);
            _fixedReactions.Remove(reaction);
            reaction.Stop();

            if (_updateReactions.Count == 0 && _fixedReactions.Count == 0)
                enabled = false;
        }

        private void StopAllActive()
        {
            for (int i = 0; i < _updateReactions.Count; i++)
            {
                IBreakReaction r = _updateReactions[i];
                _fixedReactions.Remove(r);
                r.Stop();
            }
            _updateReactions.Clear();

            for (int i = 0; i < _fixedReactions.Count; i++)
                _fixedReactions[i].Stop();
            _fixedReactions.Clear();

            enabled = false;
        }

        public Vector3 ResolveWorldPosition(ReactionAnchorMode mode, Transform socket, in BreakContext ctx)
        {
            return mode switch
            {
                ReactionAnchorMode.CustomSocket when socket != null => socket.position,
                ReactionAnchorMode.HostTransform => transform.position,
                _ => ctx.WorldPosition
            };
        }

        public Quaternion ResolveWorldRotation(ReactionAnchorMode mode, Transform socket)
        {
            return mode == ReactionAnchorMode.CustomSocket && socket != null
                ? socket.rotation
                : transform.rotation;
        }
    }
}