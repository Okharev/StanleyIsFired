using NPC;
using OfficeDestruction;
using UnityEngine;
using UnityEngine.AI;

public class NavMeshWanderNPC : MonoBehaviour, IImpactReceiver
{
    [Header("Movement")]
    public float walkSpeed = 2f;
    public float runSpeed = 8.5f;
    public float wanderRadius = 15f;
    public float minWait = 0.5f;
    public float maxWait = 1f;

    [Header("Flee")]
    public float fleeDistance = 12f;
    public float fleeDuration = 5f;
    public float fleeRepathInterval = 0.5f;

    [Header("Animation")]
    public Animator animator;
    public string speedParameter = "Speed";
    public float speedDampTime = 0.1f;

    private static readonly float[] FleeSearchAngles = { 0f, 30f, -30f, 60f, -60f, 90f, -90f, 135f, -135f };

    private NavMeshAgent agent;
    private NPCRagdoll ragdoll;
    private int speedHash;
    private Vector3 startPosition;
    private float waitTimer;
    private bool isWaiting;

    private bool isFleeing;
    private float fleeTimer;
    private float fleeRepathTimer;
    private Transform threatTransform;
    private Vector3 lastThreatPosition;
    public bool isGrabbed = false;

    void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        agent.speed = walkSpeed;

        if (!TryGetComponent(out ragdoll))
        {
            ragdoll = gameObject.AddComponent<NPCRagdoll>();
        }

        if (animator == null)
        {
            animator = GetComponentInChildren<Animator>();
        }

        speedHash = Animator.StringToHash(speedParameter);
    }

    void Start()
    {
        startPosition = transform.position;
        if (agent != null && agent.enabled && agent.isOnNavMesh)
        {
            GoToRandomPoint();
        }
    }

    void Update()
    {
        if (isGrabbed || agent == null || !agent.enabled || !agent.isOnNavMesh)
            return;

        UpdateAnimator();

        if (isFleeing)
        {
            UpdateFlee();
            return;
        }

        if (isWaiting)
        {
            waitTimer -= Time.deltaTime;
            if (waitTimer <= 0f)
            {
                isWaiting = false;
                GoToRandomPoint();
            }
            return;
        }

        // Arrived (or path failed)?
        if (!agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.1f)
        {
            isWaiting = true;
            waitTimer = Random.Range(minWait, maxWait);
        }
    }

    public ImpactResult ReceiveImpact(in ImpactPayload payload)
    {
        if (ragdoll != null && ragdoll.IsRagdollActive)
        {
            ragdoll.ApplyRagdollImpulse(payload.Point, payload.Impulse);
            return new ImpactResult(cleavedThrough: false, shattered: false, ImpactSurfaceType.GenericSolid);
        }

        Vector3 threatPos = payload.Instigator != null
            ? payload.Instigator.transform.position
            : payload.Point - payload.Impulse.normalized;

        TriggerFlee(threatPos, payload.Instigator != null ? payload.Instigator.transform : null);

        return new ImpactResult(cleavedThrough: false, shattered: false, ImpactSurfaceType.GenericSolid);
    }

    public void TriggerFlee(Vector3 threatPosition, Transform threat = null)
    {
        if (isGrabbed || agent == null || !agent.enabled || !agent.isOnNavMesh)
            return;

        threatTransform = threat;
        lastThreatPosition = threatPosition;
        isFleeing = true;
        isWaiting = false;
        fleeTimer = fleeDuration;
        fleeRepathTimer = fleeRepathInterval;

        agent.speed = runSpeed;
        PickFleeDestination();
    }

    void UpdateFlee()
    {
        fleeTimer -= Time.deltaTime;
        fleeRepathTimer -= Time.deltaTime;

        if (fleeTimer <= 0f)
        {
            StopFleeing();
            return;
        }

        bool reachedPoint = !agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.5f;
        if (fleeRepathTimer <= 0f || reachedPoint)
        {
            fleeRepathTimer = fleeRepathInterval;
            PickFleeDestination();
        }

    }

    void StopFleeing()
    {
        isFleeing = false;
        threatTransform = null;
        agent.speed = walkSpeed;
        startPosition = transform.position;
        isWaiting = true;
        waitTimer = Random.Range(minWait, maxWait);
    }

    void PickFleeDestination()
    {
        Vector3 threatPos = threatTransform != null ? threatTransform.position : lastThreatPosition;
        Vector3 awayDir = transform.position - threatPos;
        awayDir.y = 0f;

        if (awayDir.sqrMagnitude < 0.001f)
        {
            awayDir = transform.forward;
            awayDir.y = 0f;
            if (awayDir.sqrMagnitude < 0.001f)
                awayDir = Vector3.forward;
        }
        awayDir.Normalize();

        Vector3 bestPoint = transform.position;
        float bestDistSqr = -1f;

        for (int i = 0; i < FleeSearchAngles.Length; i++)
        {
            Vector3 dir = Quaternion.Euler(0f, FleeSearchAngles[i], 0f) * awayDir;
            Vector3 candidate = transform.position + dir * fleeDistance;

            if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 3f, NavMesh.AllAreas))
            {
                float moveSqr = (hit.position - transform.position).sqrMagnitude;
                if (moveSqr < 4f)
                    continue;

                float distFromThreatSqr = (hit.position - threatPos).sqrMagnitude;
                if (i == 0 && distFromThreatSqr > (transform.position - threatPos).sqrMagnitude)
                {
                    agent.SetDestination(hit.position);
                    return;
                }

                if (distFromThreatSqr > bestDistSqr)
                {
                    bestDistSqr = distFromThreatSqr;
                    bestPoint = hit.position;
                }
            }
        }

        if (bestDistSqr > 0f)
        {
            agent.SetDestination(bestPoint);
        }
        else
        {
            GoToRandomPoint();
        }
    }

    void UpdateAnimator()
    {
        if (animator == null)
            return;

        float speed = agent.velocity.magnitude;

        if (speedDampTime > 0f)
        {
            animator.SetFloat(speedHash, speed, speedDampTime, Time.deltaTime);
        }
        else
        {
            animator.SetFloat(speedHash, speed);
        }
    }

    void GoToRandomPoint()
    {
        agent.speed = isFleeing ? runSpeed : walkSpeed;

        // Try a few times to find a valid point on the NavMesh
        for (int i = 0; i < 10; i++)
        {
            Vector2 randomOffset = Random.insideUnitCircle * wanderRadius;
            Vector3 randomPoint = startPosition + new Vector3(randomOffset.x, 0f, randomOffset.y);
            if (NavMesh.SamplePosition(randomPoint, out NavMeshHit hit, 2f, NavMesh.AllAreas))
            {
                agent.SetDestination(hit.position);
                return;
            }
        }
    }
}