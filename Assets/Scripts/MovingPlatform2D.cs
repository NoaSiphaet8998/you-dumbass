using System.Collections;
using UnityEngine;

public class MovingPlatform2D : MonoBehaviour
{
    [Header("Local Endpoints (Relative to Parent)")]
    [SerializeField] private Vector3 pointA;
    [SerializeField] private Vector3 pointB;

    [Header("Motion Settings")]
    [SerializeField] private float moveSpeed = 3f;
    [SerializeField] private float pauseAtEndpoints = 0.5f;
    [SerializeField] private bool startAtA = true;
    [SerializeField] private bool useFixedUpdate = true;

    private Vector3 currentTarget;
    private Coroutine pauseRoutine;
    private bool isPaused;

    private void OnEnable()
    {
        transform.localPosition = startAtA ? pointA : pointB;
        currentTarget = startAtA ? pointB : pointA;
        isPaused = false;
    }

    private void OnDisable()
    {
        if (pauseRoutine != null)
        {
            StopCoroutine(pauseRoutine);
            pauseRoutine = null;
        }
        isPaused = false;
    }

    private void Update()
    {
        if (!useFixedUpdate)
        {
            StepPlatform(Time.deltaTime);
        }
    }

    private void FixedUpdate()
    {
        if (useFixedUpdate)
        {
            StepPlatform(Time.fixedDeltaTime);
        }
    }

    private void StepPlatform(float deltaTime)
    {
        if (isPaused || moveSpeed <= 0f) return;

        transform.localPosition = Vector3.MoveTowards(
            transform.localPosition,
            currentTarget,
            moveSpeed * deltaTime
        );

        if (Vector3.Distance(transform.localPosition, currentTarget) <= 0.001f)
        {
            transform.localPosition = currentTarget;
            currentTarget = (currentTarget == pointA) ? pointB : pointA;

            if (pauseAtEndpoints > 0f)
            {
                if (pauseRoutine != null) StopCoroutine(pauseRoutine);
                pauseRoutine = StartCoroutine(PauseRoutine());
            }
        }
    }

    private IEnumerator PauseRoutine()
    {
        isPaused = true;
        yield return new WaitForSeconds(pauseAtEndpoints);
        isPaused = false;
        pauseRoutine = null;
    }

    private void OnDrawGizmosSelected()
    {
        Matrix4x4 space = transform.parent != null
            ? transform.parent.localToWorldMatrix
            : Matrix4x4.identity;

        Vector3 worldA = space.MultiplyPoint3x4(pointA);
        Vector3 worldB = space.MultiplyPoint3x4(pointB);

        Gizmos.color = Color.cyan;
        Gizmos.DrawSphere(worldA, 0.15f);
        Gizmos.DrawSphere(worldB, 0.15f);
        Gizmos.DrawLine(worldA, worldB);
    }
}