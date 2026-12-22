using UnityEngine;

[RequireComponent(typeof(Collider2D))]
public class PassPointTrigger2D : MonoBehaviour
{
    [SerializeField] private GameManager gameManager;

    private void Reset() => GetComponent<Collider2D>().isTrigger = true;

    private void OnTriggerEnter2D(Collider2D other)
    {
        if (!other.CompareTag("Player") || gameManager == null) return;
        gameManager.RecordPassPoint(transform);
    }
}