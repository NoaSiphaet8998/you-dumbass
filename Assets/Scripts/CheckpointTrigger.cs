using UnityEngine;

[RequireComponent(typeof(Collider2D))]
public class CheckpointTrigger : MonoBehaviour
{
    [SerializeField] private int checkpointIndex = 1;
    [SerializeField] private float sectionTargetTime = 25f;
    [SerializeField] private bool triggerOnce = true;

    private bool hasTriggered;

    private void Reset()
    {
        GetComponent<Collider2D>().isTrigger = true;
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        if (triggerOnce && hasTriggered) return;
        if (!other.CompareTag("Player")) return;

        GameManager gameManager = other.GetComponent<GameManager>();
        if (gameManager == null)
        {
            gameManager = other.GetComponentInParent<GameManager>();
        }

        if (gameManager != null)
        {
            hasTriggered = true;
            gameManager.ReachCheckpoint(checkpointIndex);
        }

    }
}
