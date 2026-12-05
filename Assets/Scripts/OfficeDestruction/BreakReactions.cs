using System;
using UnityEngine;
using UnityEngine.Audio;

namespace OfficeDestruction
{
    [Serializable]
    public sealed class SpawnVfxReaction : IBreakReaction
    {
        [SerializeField] private GameObject _vfxPrefab;
        [SerializeField] private ReactionAnchorMode _anchor = ReactionAnchorMode.ImpactPoint;
        [SerializeField] private Transform _socket;
        [SerializeField] private bool _attachToAnchor = false;
        [SerializeField] private float _autoDestroySeconds = 5f;

        public ReactionTickMode Execute(in ReactionExecutionContext ctx)
        {
            if (_vfxPrefab == null) return ReactionTickMode.None;

            Vector3 pos = ctx.Host.ResolveWorldPosition(_anchor, _socket, in ctx.Break);
            Quaternion rot = ctx.Host.ResolveWorldRotation(_anchor, _socket);

            Transform parent = null;
            if (_attachToAnchor && ctx.Host.gameObject.activeInHierarchy)
            {
                bool socketAlive = _anchor == ReactionAnchorMode.CustomSocket
                                   && _socket != null
                                   && _socket.gameObject.activeInHierarchy;
                parent = socketAlive ? _socket : ctx.Host.transform;
            }

            GameObject instance = UnityEngine.Object.Instantiate(_vfxPrefab, pos, rot, parent);

            if (_autoDestroySeconds > 0f)
                UnityEngine.Object.Destroy(instance, _autoDestroySeconds);

            return ReactionTickMode.None;
        }
    }

    [Serializable]
    public sealed class PlayAudioReaction : IBreakReaction
    {
        [SerializeField] private AudioClip[] _clips;
        [SerializeField] private AudioMixerGroup _mixerGroup;
        [SerializeField] private ReactionAnchorMode _anchor = ReactionAnchorMode.ImpactPoint;
        [SerializeField] private Transform _socket;
        [SerializeField, Range(0f, 1f)] private float _volume = 0.85f;
        [SerializeField] private Vector2 _pitchRange = new Vector2(0.92f, 1.08f);
        [SerializeField] private float _maxDistance = 20f;

        public ReactionTickMode Execute(in ReactionExecutionContext ctx)
        {
            if (_clips == null || _clips.Length == 0) return ReactionTickMode.None;

            AudioClip clip = _clips[UnityEngine.Random.Range(0, _clips.Length)];
            if (clip == null) return ReactionTickMode.None;

            Vector3 pos = ctx.Host.ResolveWorldPosition(_anchor, _socket, in ctx.Break);
            float pitch = UnityEngine.Random.Range(_pitchRange.x, _pitchRange.y);
            PlayDetachedOneShot(clip, pos, _volume, pitch, _maxDistance, _mixerGroup);

            return ReactionTickMode.None;
        }

        // Clean seam: swap internals for an AudioSource pool later without touching reaction configs
        public static void PlayDetachedOneShot(
            AudioClip clip, Vector3 pos, float volume, float pitch, float maxDist, AudioMixerGroup group)
        {
            var go = new GameObject($"SFX_{clip.name}");
            go.transform.position = pos;

            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.outputAudioMixerGroup = group;
            src.volume = volume;
            src.pitch = pitch;
            src.spatialBlend = 1f;
            src.maxDistance = maxDist;
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            src.Play();

            UnityEngine.Object.Destroy(go, (clip.length / Mathf.Max(0.1f, Mathf.Abs(pitch))) + 0.05f);
        }
    }

    [Serializable]
    public sealed class KillEmissiveReaction : IBreakReaction
    {
        [SerializeField] private Renderer[] _renderers;
        [SerializeField] private Material _brokenMaterialOverride;
        [SerializeField] private Light[] _lightsToDisable;

        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static MaterialPropertyBlock _sharedMpb;

        public ReactionTickMode Execute(in ReactionExecutionContext ctx)
        {
            if (_renderers != null)
            {
                _sharedMpb ??= new MaterialPropertyBlock();

                for (int i = 0; i < _renderers.Length; i++)
                {
                    Renderer r = _renderers[i];
                    if (r == null) continue;

                    if (_brokenMaterialOverride != null)
                    {
                        r.sharedMaterial = _brokenMaterialOverride;
                    }
                    else
                    {
                        _sharedMpb.Clear();
                        r.GetPropertyBlock(_sharedMpb);
                        _sharedMpb.SetColor(EmissionColorId, Color.black);
                        r.SetPropertyBlock(_sharedMpb);
                    }
                }
            }

            if (_lightsToDisable != null)
            {
                for (int i = 0; i < _lightsToDisable.Length; i++)
                {
                    if (_lightsToDisable[i] != null)
                        _lightsToDisable[i].enabled = false;
                }
            }

            return ReactionTickMode.None;
        }
    }

    [Serializable]
    public sealed class IntermittentSparksReaction : IBreakReaction
    {
        [SerializeField] private GameObject _sparkBurstPrefab;
        [SerializeField] private AudioClip[] _zapClips;
        [SerializeField] private AudioMixerGroup _mixerGroup;
        [SerializeField] private Transform _socket;
        [SerializeField] private float _totalDuration = 6f;
        [SerializeField] private Vector2 _intervalRange = new Vector2(0.35f, 1.4f);

        private Transform _anchorParent;
        private Vector3 _localPosOffset;
        private Quaternion _localRotOffset;
        private float _elapsed;
        private float _nextBurstTime;

        public ReactionTickMode Execute(in ReactionExecutionContext ctx)
        {
            Vector3 worldPos = _socket != null ? _socket.position : ctx.Break.WorldPosition;
            Quaternion worldRot = _socket != null ? _socket.rotation : ctx.Host.transform.rotation;

            bool socketAlive = _socket != null && _socket.gameObject.activeInHierarchy;
            _anchorParent = socketAlive ? _socket : ctx.Host.transform;

            if (_anchorParent == null || !_anchorParent.gameObject.activeInHierarchy)
                return ReactionTickMode.None;

            // Preserve exact break/socket location on the live root even if the broken part was disabled
            _localPosOffset = _anchorParent.InverseTransformPoint(worldPos);
            _localRotOffset = Quaternion.Inverse(_anchorParent.rotation) * worldRot;

            _elapsed = 0f;
            _nextBurstTime = UnityEngine.Random.Range(0.15f, 0.4f);
            return ReactionTickMode.Update;
        }

        public bool Tick(float dt)
        {
            if (_anchorParent == null || !_anchorParent.gameObject.activeInHierarchy)
                return false;

            _elapsed += dt;
            if (_elapsed >= _totalDuration)
                return false;

            if (_elapsed >= _nextBurstTime)
            {
                _nextBurstTime = _elapsed + UnityEngine.Random.Range(_intervalRange.x, _intervalRange.y);
                Vector3 pos = _anchorParent.TransformPoint(_localPosOffset);
                Quaternion rot = _anchorParent.rotation * _localRotOffset;

                if (_sparkBurstPrefab != null)
                {
                    GameObject fx = UnityEngine.Object.Instantiate(_sparkBurstPrefab, pos, rot);
                    UnityEngine.Object.Destroy(fx, 2f);
                }

                if (_zapClips != null && _zapClips.Length > 0)
                {
                    AudioClip clip = _zapClips[UnityEngine.Random.Range(0, _zapClips.Length)];
                    if (clip != null)
                    {
                        PlayAudioReaction.PlayDetachedOneShot(
                            clip, pos, 0.7f, UnityEngine.Random.Range(0.85f, 1.25f), 16f, _mixerGroup);
                    }
                }
            }

            return true;
        }
    }

    [Serializable]
    public sealed class PressurizedJetReaction : IBreakReaction
    {
        [SerializeField] private Transform _nozzleSocket;
        [SerializeField] private GameObject _jetVfxPrefab;
        [SerializeField] private AudioClip _hissLoopClip;
        [SerializeField] private AudioMixerGroup _mixerGroup;

        [Header("Thrust Physics")]
        [SerializeField] private float _duration = 4.5f;
        [SerializeField] private float _peakThrustForce = 38f;
        [SerializeField] private float _spinTorque = 6f;
        [SerializeField] private AnimationCurve _pressureCurve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);

        private Rigidbody _rb;
        private Transform _anchorParent;
        private Vector3 _localPosOffset;
        private Quaternion _localRotOffset;
        private ParticleSystem[] _vfxSystems;
        private GameObject _vfxInstance;
        private AudioSource _loopSource;
        private float _elapsed;
        private Vector3 _spinAxisLocal;

        public ReactionTickMode Execute(in ReactionExecutionContext ctx)
        {
            _rb = ctx.Body;
            if (_rb == null || _rb.isKinematic || !_rb.gameObject.activeInHierarchy)
                return ReactionTickMode.None;

            Vector3 worldPos = _nozzleSocket != null ? _nozzleSocket.position : ctx.Host.transform.position;
            Quaternion worldRot = _nozzleSocket != null ? _nozzleSocket.rotation : ctx.Host.transform.rotation;

            bool socketAlive = _nozzleSocket != null && _nozzleSocket.gameObject.activeInHierarchy;
            _anchorParent = socketAlive ? _nozzleSocket : ctx.Host.transform;

            _localPosOffset = _anchorParent.InverseTransformPoint(worldPos);
            _localRotOffset = Quaternion.Inverse(_anchorParent.rotation) * worldRot;

            _elapsed = 0f;
            _spinAxisLocal = UnityEngine.Random.onUnitSphere;

            if (_jetVfxPrefab != null)
            {
                _vfxInstance = UnityEngine.Object.Instantiate(_jetVfxPrefab, worldPos, worldRot, _anchorParent);
                _vfxSystems = _vfxInstance.GetComponentsInChildren<ParticleSystem>();
            }

            if (_hissLoopClip != null)
            {
                _loopSource = _anchorParent.gameObject.AddComponent<AudioSource>();
                _loopSource.clip = _hissLoopClip;
                _loopSource.outputAudioMixerGroup = _mixerGroup;
                _loopSource.loop = true;
                _loopSource.spatialBlend = 1f;
                _loopSource.Play();
            }

            return ReactionTickMode.Both;
        }

        public bool Tick(float dt)
        {
            if (_rb == null || _anchorParent == null || !_rb.gameObject.activeInHierarchy)
                return false;

            float safeDuration = Mathf.Max(0.01f, _duration);
            if (_loopSource != null)
            {
                float pressure = _pressureCurve.Evaluate(Mathf.Clamp01(_elapsed / safeDuration));
                _loopSource.volume = pressure * 0.9f;
                _loopSource.pitch = Mathf.Lerp(0.7f, 1.15f, pressure);
            }

            return _elapsed < safeDuration;
        }

        public bool FixedTick(float fixedDt)
        {
            if (_rb == null || _anchorParent == null || !_rb.gameObject.activeInHierarchy)
                return false;

            float safeDuration = Mathf.Max(0.01f, _duration);
            _elapsed += fixedDt;
            if (_elapsed >= safeDuration)
                return false;

            float pressure = _pressureCurve.Evaluate(_elapsed / safeDuration);
            Vector3 worldNozzlePos = _anchorParent.TransformPoint(_localPosOffset);
            Vector3 worldNozzleForward = (_anchorParent.rotation * _localRotOffset) * Vector3.forward;

            // Exhaust shoots along nozzle forward -> canister accelerates opposite (-forward)
            Vector3 thrust = -worldNozzleForward * (_peakThrustForce * pressure);
            _rb.AddForceAtPosition(thrust, worldNozzlePos, ForceMode.Force);
            _rb.AddRelativeTorque(_spinAxisLocal * (_spinTorque * pressure), ForceMode.Force);

            return true;
        }

        public void Stop()
        {
            if (_vfxSystems != null)
            {
                for (int i = 0; i < _vfxSystems.Length; i++)
                {
                    if (_vfxSystems[i] != null)
                        _vfxSystems[i].Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
            }

            if (_vfxInstance != null)
            {
                _vfxInstance.transform.SetParent(null, worldPositionStays: true);
                UnityEngine.Object.Destroy(_vfxInstance, 3f);
                _vfxInstance = null;
            }

            if (_loopSource != null)
            {
                _loopSource.Stop();
                UnityEngine.Object.Destroy(_loopSource);
                _loopSource = null;
            }
        }
    }
}