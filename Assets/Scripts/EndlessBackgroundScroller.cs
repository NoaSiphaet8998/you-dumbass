using UnityEngine;

public class EndlessBackgroundScroller : MonoBehaviour
{
    [Header("Background Parents (Identical & Side-by-Side)")]
    [SerializeField] private Transform leftBackground;
    [SerializeField] private Transform rightBackground;

    [Header("Scroll Settings")]
    [SerializeField] private float scrollSpeed = 5f;
    [SerializeField] private float segmentWidth = 20f;
    [SerializeField] private float centerX = 0f;

    public float CenterX => centerX;

    public void ShiftCenterX(float deltaX)
    {
        centerX += deltaX;
    }
    private void Update()
    {
        if (leftBackground == null || rightBackground == null)
        {
            return;
        }

        float deltaMove = scrollSpeed * Time.deltaTime;
        leftBackground.position += Vector3.left * deltaMove;
        rightBackground.position += Vector3.left * deltaMove;

        // Keep references aligned so leftBackground is always on the left
        if (leftBackground.position.x > rightBackground.position.x)
        {
            (leftBackground, rightBackground) = (rightBackground, leftBackground);
        }

        // When the right background reaches the target center X, wrap the left one to the right
        if (rightBackground.position.x <= centerX)
        {
            Vector3 newPos = rightBackground.position;
            newPos.x += segmentWidth;
            leftBackground.position = newPos;

            (leftBackground, rightBackground) = (rightBackground, leftBackground);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawLine(new Vector3(centerX, -100f, 0f), new Vector3(centerX, 100f, 0f));
    }
}