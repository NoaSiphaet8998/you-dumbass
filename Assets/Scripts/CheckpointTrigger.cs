using UnityEngine;

[RequireComponent(typeof(Collider2D))]
public class CheckpointTrigger : MonoBehaviour
{
    [SerializeField] private int checkpointIndex = 1;
    [Tooltip("Expected section completion time range in seconds. Inside = no speed-commentary trigger.")]
    [SerializeField] private float minTargetTime = 12f;
    [SerializeField] private float maxTargetTime = 25f;
    [SerializeField] private bool triggerOnce = true;

    private bool hasTriggered;

    private void Reset() => GetComponent<Collider2D>().isTrigger = true;

    private void OnTriggerEnter2D(Collider2D other)
    {
        if (triggerOnce && hasTriggered) return;
        if (!other.CompareTag("Player")) return;

        GameManager gameManager = FindFirstObjectByType<GameManager>();
        if (gameManager != null)
        {
            hasTriggered = true;
            gameManager.ReachCheckpoint(checkpointIndex, minTargetTime, maxTargetTime);
        }
    }
}