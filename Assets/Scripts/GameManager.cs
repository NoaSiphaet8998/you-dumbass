using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.InputSystem.Controls;

public class GameManager : MonoBehaviour
{
    [Header("Background Parents (Identical & Side-by-Side)")]
    [SerializeField] private Transform parent;

    [Header("Scroll Settings")]
    [SerializeField] private float scrollSpeed = 5f;
    [SerializeField] private float levelEnd = 0f;

    [Header("Info")]
    public bool gameStarted = false;
    public bool gameEnded = false;

    private void Update()
    {
        if (Input.anyKeyDown)
        {
            gameStarted = true;
        }
        if (parent == null || gameStarted == false || gameEnded == true)
        {
            return;
        }

        float deltaMove = scrollSpeed * Time.deltaTime;
        parent.position += Vector3.left * deltaMove;

        // End g
        if (parent.position.x <= levelEnd)
        {
            gameEnded = true;
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawLine(new Vector3(levelEnd, -100f, 0f), new Vector3(levelEnd, 100f, 0f));
    }
}