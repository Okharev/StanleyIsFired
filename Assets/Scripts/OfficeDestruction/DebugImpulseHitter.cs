using UnityEngine;

namespace OfficeDestruction
{
    /// <summary>
    /// Drop on Main Camera to test immediately:
    /// Left-Click = directional bat hit (Impulse Partitioning)
    /// Right-Click = launch heavy steel cube (ContactModifyEvent punch-through)
    /// </summary>
    public sealed class DebugImpulseHitter : MonoBehaviour
    {
        [SerializeField] private float _batImpulse = 22f;
        [SerializeField] private float _throwSpeed = 16f;
        [SerializeField] private float _throwMass = 12f;

        private Camera _cam;

        private void Awake() => _cam = GetComponent<Camera>();

        private void OnEnable() => DestructionEvents.OnPartBroken += LogPayout;
        private void OnDisable() => DestructionEvents.OnPartBroken -= LogPayout;

        private void Update()
        {
            if (Input.GetMouseButtonDown(0))
            {
                Ray ray = _cam.ScreenPointToRay(Input.mousePosition);
                if (Physics.Raycast(ray, out RaycastHit hit, 50f))
                {
                    if (hit.collider.TryGetComponent(out BreakablePartProxy proxy))
                    {
                        proxy.Assembly.ApplyDirectHit(proxy.PartIndex, hit.point, ray.direction * _batImpulse);
                    }
                }
            }
            else if (Input.GetMouseButtonDown(1))
            {
                Ray ray = _cam.ScreenPointToRay(Input.mousePosition);
                GameObject proj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                proj.transform.position = ray.origin + ray.direction * 1.2f;
                proj.transform.localScale = Vector3.one * 0.35f;

                Rigidbody rb = proj.AddComponent<Rigidbody>();
                rb.mass = _throwMass;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                rb.SetLinearVelocity(ray.direction * _throwSpeed);
                Destroy(proj, 5f);
            }
        }

        private static void LogPayout(PartBrokenSignal s)
        {
            // Debug.Log($"[+$ {s.PayoutValue}] Broken via {s.Source}");
        }
    }
}