using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace OfficeDestruction
{
    public sealed class BreakableContactManager : MonoBehaviour
    {
        private static BreakableContactManager _instance;
        private readonly Dictionary<EntityId, float> _shearByColliderId = new Dictionary<EntityId, float>(512);

        public static bool TryGetInstance(out BreakableContactManager instance)
        {
            instance = _instance;
            return instance != null;
        }

        public static BreakableContactManager EnsureExists()
        {
            if (_instance != null) return _instance;
            var go = new GameObject("[BreakableContactManager]");
            _instance = go.AddComponent<BreakableContactManager>();
            DontDestroyOnLoad(go);
            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
        }

        private void OnEnable()
        {
            Physics.ContactModifyEvent += OnContactModify;
        }

        private void OnDisable()
        {
            Physics.ContactModifyEvent -= OnContactModify;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        public void Register(Collider col, float shearThreshold)
        {
            if (col == null) return;
            col.hasModifiableContacts = true;
            _shearByColliderId[col.GetEntityId()] = Mathf.Max(0.1f, shearThreshold);
        }

        public void Unregister(Collider col)
        {
            if (col == null) return;
            col.hasModifiableContacts = false;
            _shearByColliderId.Remove(col.GetEntityId());
        }

        private void OnContactModify(PhysicsScene scene, NativeArray<ModifiableContactPair> pairs)
        {
            for (int i = 0; i < pairs.Length; i++)
            {
                ModifiableContactPair pair = pairs[i];

                // Never clamp static floor/wall contacts (EntityId.None) — prevents floor penetration explosions
                if (pair.bodyEntityId == EntityId.None || pair.otherBodyEntityId == EntityId.None)
                    continue;

                bool hasA = _shearByColliderId.TryGetValue(pair.colliderEntityId, out float limitA);
                bool hasB = _shearByColliderId.TryGetValue(pair.otherColliderEntityId, out float limitB);
                if (!hasA && !hasB) continue;

                float shearLimit = (hasA && hasB) ? Mathf.Min(limitA, limitB) : (hasA ? limitA : limitB);
                int count = pair.contactCount;
                if (count <= 0) continue;

                float perContactLimit = shearLimit / count;
                for (int c = 0; c < count; c++)
                {
                    pair.SetMaxImpulse(c, perContactLimit);
                }
            }
        }
    }
}