using System.Collections.Generic;
using TimTest.FractureSystem;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Play-mode physical impact tester:
/// - Left Click: Simulates a physical hammer-like impact (mass * speed = impulse in N*s) at the clicked point.
/// - Scroll Wheel: Adjusts impact speed live so you can test sub-threshold taps vs. heavy slams.
/// - M Key: Switches between Direct Physical Impulse and launching a real physical Rigidbody striker.
/// - Right Click / R: Resets fractured objects (and cleans up launched strikers).
/// </summary>
public class FractureClickTester : MonoBehaviour
{
    public enum ImpactSimulationMode
    {
        DirectPhysicalImpulse,
        LaunchPhysicalStriker
    }

    [Header("Simulation Mode")]
    [Tooltip("DirectPhysicalImpulse applies an instant physical impulse at the clicked point; LaunchPhysicalStriker fires a real Rigidbody+FractureImpactor sphere.")]
    public ImpactSimulationMode simulationMode = ImpactSimulationMode.DirectPhysicalImpulse;

    [Header("Simulated Hammer / Striker Physics")]
    [Min(0.1f)]
    [Tooltip("Simulated striker mass in kg (e.g., 2.5 - 5 kg for a heavy hammer head).")]
    public float simulatedMass = 3f;

    [Min(0.5f)]
    [Tooltip("Simulated impact speed in m/s (adjusted live with the mouse scroll wheel).")]
    public float simulatedSpeed = 8f;

    [Min(0.5f)]
    public float minSimulatedSpeed = 1f;

    [Min(1f)]
    public float maxSimulatedSpeed = 30f;

    [Tooltip("Speed change per scroll wheel notch.")]
    public float scrollSpeedStep = 1.5f;

    [Tooltip("Accounts for reduced mass m1*m2/(m1+m2) when directly striking a dynamic Rigidbody target.")]
    public bool useReducedMassOnDynamicTargets = true;

    [Header("Physical Striker Projectile (Launch Mode)")]
    [Min(0.05f)]
    public float strikerRadius = 0.16f;

    [Min(0.5f)]
    public float strikerLifetime = 5f;

    public Material strikerMaterial;

    [Header("Raycast Settings")]
    [Tooltip("Camera used for screen-to-ray casting. Uses Camera.main if left empty.")]
    public Camera targetCamera;

    public float maxDistance = 200f;
    public LayerMask raycastMask = ~0;

    [Header("Testing Controls")]
    public bool allowReset = true;
    public bool showControlsHint = true;

    private readonly List<Fracture> _fracturedTargets = new List<Fracture>();
    private readonly List<GameObject> _spawnedStrikers = new List<GameObject>();

    private bool _hasLastHit;
    private Vector3 _lastHitPoint;
    private Vector3 _lastHitDir;
    private string _lastHitSummary = string.Empty;

    private void Update()
    {
        HandleScrollForceAdjustment();

        if (WasModeToggleKeyPressed())
        {
            simulationMode = simulationMode == ImpactSimulationMode.DirectPhysicalImpulse
                ? ImpactSimulationMode.LaunchPhysicalStriker
                : ImpactSimulationMode.DirectPhysicalImpulse;
        }

        if (WasLeftClickPressed())
            PerformSimulatedImpact();

        if (allowReset && (WasRightClickPressed() || WasResetKeyPressed()))
            ResetAllFractured();
    }

    private void HandleScrollForceAdjustment()
    {
        float scroll = GetScrollDelta();
        if (Mathf.Abs(scroll) > 0.01f)
        {
            float step = Mathf.Sign(scroll) * scrollSpeedStep;
            simulatedSpeed = Mathf.Clamp(simulatedSpeed + step, minSimulatedSpeed, maxSimulatedSpeed);
        }
    }

    private void PerformSimulatedImpact()
    {
        Camera cam = targetCamera != null ? targetCamera : Camera.main;
        if (cam == null)
        {
            Debug.LogWarning("[FractureClickTester] No Camera assigned and Camera.main is null.", this);
            return;
        }

        Vector2 pointerPos = GetPointerPosition();
        Ray ray = cam.ScreenPointToRay(pointerPos);

        if (simulationMode == ImpactSimulationMode.LaunchPhysicalStriker)
        {
            LaunchStriker(ray);
            return;
        }

        if (!Physics.Raycast(ray, out RaycastHit hit, maxDistance, raycastMask, QueryTriggerInteraction.Ignore))
            return;

        _hasLastHit = true;
        _lastHitPoint = hit.point;
        _lastHitDir = ray.direction;

        Rigidbody hitRb = hit.rigidbody;
        float effectiveMass = simulatedMass;
        if (useReducedMassOnDynamicTargets && hitRb != null && !hitRb.isKinematic)
            effectiveMass = (simulatedMass * hitRb.mass) / (simulatedMass + hitRb.mass);

        float impulse = effectiveMass * simulatedSpeed;

        Fracture fracture = hit.collider.GetComponentInParent<Fracture>();
        if (fracture != null && !fracture.IsFractured)
        {
            FractureWaveController wave = fracture.ApplyPhysicalImpact(
                hit.point,
                ray.direction,
                impulse,
                impactor: null,
                applySubThresholdKnock: true);

            if (wave != null)
            {
                if (!_fracturedTargets.Contains(fracture))
                    _fracturedTargets.Add(fracture);
                _lastHitSummary = $"FRACTURED ({impulse:F1} N*s >= {fracture.breakImpulseThreshold:F1} N*s)";
            }
            else
            {
                _lastHitSummary = $"No break ({impulse:F1} N*s < {fracture.breakImpulseThreshold:F1} N*s threshold)";
            }
        }
        else if (hitRb != null && !hitRb.isKinematic)
        {
            // Also allows knocking around already-broken shards or any normal physics object.
            hitRb.AddForceAtPosition(ray.direction * impulse, hit.point, ForceMode.Impulse);
            _lastHitSummary = $"Physics knock ({impulse:F1} N*s)";
        }
    }

    private void LaunchStriker(Ray ray)
    {
        GameObject striker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        striker.name = "SimulatedHammerStriker";
        striker.transform.position = ray.origin + ray.direction * (strikerRadius + 0.35f);
        striker.transform.localScale = Vector3.one * (strikerRadius * 2f);

        if (strikerMaterial != null)
        {
            MeshRenderer mr = striker.GetComponent<MeshRenderer>();
            if (mr != null) mr.sharedMaterial = strikerMaterial;
        }

        Rigidbody rb = striker.AddComponent<Rigidbody>();
        rb.mass = simulatedMass;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
#if UNITY_6000_0_OR_NEWER
        rb.linearVelocity = ray.direction * simulatedSpeed;
#else
        rb.velocity = ray.direction * simulatedSpeed;
#endif

        FractureImpactor impactor = striker.AddComponent<FractureImpactor>();
        impactor.useRigidbodyMass = true;
        impactor.effectiveMass = simulatedMass;
        impactor.allowFollowThrough = true;

        // Track any Fracture component this striker hits so R / Right Click can reset it cleanly.
        StrikerTracker tracker = striker.AddComponent<StrikerTracker>();
        tracker.owner = this;

        _spawnedStrikers.Add(striker);
        Destroy(striker, strikerLifetime);
        _lastHitSummary = $"Launched {simulatedMass:F1} kg striker @ {simulatedSpeed:F1} m/s ({simulatedMass * simulatedSpeed:F1} N*s)";
    }

    internal void RegisterFracturedTarget(Fracture fracture, float impulse)
    {
        if (fracture != null && !_fracturedTargets.Contains(fracture))
            _fracturedTargets.Add(fracture);
        _lastHitSummary = $"Striker FRACTURED ({impulse:F1} N*s)";
    }

    public void ResetAllFractured()
    {
        for (int i = _fracturedTargets.Count - 1; i >= 0; i--)
        {
            if (_fracturedTargets[i] != null)
                _fracturedTargets[i].ResetFracture();
        }
        _fracturedTargets.Clear();

        for (int i = _spawnedStrikers.Count - 1; i >= 0; i--)
        {
            if (_spawnedStrikers[i] != null)
                Destroy(_spawnedStrikers[i]);
        }
        _spawnedStrikers.Clear();

        _hasLastHit = false;
        _lastHitSummary = string.Empty;
    }

    private static bool WasLeftClickPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(0);
#endif
    }

    private static bool WasRightClickPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(1);
#endif
    }

    private static bool WasResetKeyPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.R);
#endif
    }

    private static bool WasModeToggleKeyPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.mKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.M);
#endif
    }

    private static float GetScrollDelta()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
#else
        return Input.mouseScrollDelta.y;
#endif
    }

    private static Vector2 GetPointerPosition()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
        return Input.mousePosition;
#endif
    }

    private void OnGUI()
    {
        if (!showControlsHint) return;

        float nominalImpulse = simulatedMass * simulatedSpeed;
        string modeText = simulationMode == ImpactSimulationMode.DirectPhysicalImpulse
            ? "Direct Physical Impulse"
            : "Launch Physical Striker";

        string line1 = $"Mode [M]: {modeText}   |   Force: {nominalImpulse:F1} N*s ({simulatedMass:F1} kg @ {simulatedSpeed:F1} m/s)";
        string line2 = allowReset
            ? "LMB: Strike   |   Scroll: Adjust Speed   |   RMB / R: Reset"
            : "LMB: Strike   |   Scroll: Adjust Speed";

        string text = string.IsNullOrEmpty(_lastHitSummary)
            ? $"{line1}\n{line2}"
            : $"{line1}\n{line2}\nLast: {_lastHitSummary}";

        GUIStyle style = new GUIStyle(GUI.skin.box)
        {
            alignment = TextAnchor.MiddleLeft,
            fontSize = 13,
            padding = new RectOffset(10, 10, 6, 6),
            normal = { textColor = Color.white }
        };

        float height = string.IsNullOrEmpty(_lastHitSummary) ? 46f : 64f;
        GUI.Box(new Rect(14f, 14f, 560f, height), text, style);
    }

    private void OnDrawGizmos()
    {
        if (!_hasLastHit) return;

        Gizmos.color = new Color(1f, 0.25f, 0.1f, 0.9f);
        Gizmos.DrawSphere(_lastHitPoint, 0.06f);
        Gizmos.DrawRay(_lastHitPoint, _lastHitDir * 0.6f);
    }

    private sealed class StrikerTracker : MonoBehaviour
    {
        public FractureClickTester owner;

        private void OnCollisionEnter(Collision collision)
        {
            if (owner == null || collision.collider == null) return;
            Fracture f = collision.collider.GetComponentInParent<Fracture>();
            if (f != null)
            {
                // Deferred slightly? Actually Fracture.OnCollisionEnter may run in either order,
                // so register the target regardless so R / Right-Click can always reset it.
                owner.RegisterFracturedTarget(f, Mathf.Max(f.LastImpactImpulse, collision.impulse.magnitude));
            }
        }
    }
}
