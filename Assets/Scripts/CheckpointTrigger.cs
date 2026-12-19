using UnityEngine;

[RequireComponent(typeof(Collider2D))]
public class CheckpointTrigger : MonoBehaviour
{
    [SerializeField] private string checkpointName = "Checkpoint 1";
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

        PerformanceScoreCalculator calculator = other.GetComponent<PerformanceScoreCalculator>();
        if (calculator == null)
        {
            calculator = other.GetComponentInParent<PerformanceScoreCalculator>();
        }

        if (calculator != null)
        {
            hasTriggered = true;
            calculator.EvaluateAtCheckpoint(checkpointName, sectionTargetTime);
        }
    }
}
