using UnityEngine;
using UnityEngine.AI;

public class NavMeshWanderNPC : MonoBehaviour
{
    public float runSpeed = 5f;
    public float wanderRadius = 15f;
    public float minWait = 0.5f;
    public float maxWait = 1f;
  

    private NavMeshAgent agent;
    private Vector3 startPosition;
    private float waitTimer;
    private bool isWaiting;

    void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        agent.speed = runSpeed;
    }

    void Start()
    {
        startPosition = transform.position;
        GoToRandomPoint();
    }

    void Update()
    {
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

    void GoToRandomPoint()
    {
        // Try a few times to find a valid point on the NavMesh
        for (int i = 0; i < 10; i++)
        {
            Vector3 randomPoint = startPosition + Random.insideUnitSphere * wanderRadius;
            if (NavMesh.SamplePosition(randomPoint, out NavMeshHit hit, 2f, NavMesh.AllAreas))
            {
                agent.SetDestination(hit.position);
                return;
            }
        }
    }
}