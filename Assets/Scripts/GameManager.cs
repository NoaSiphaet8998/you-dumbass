using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

public class GameManager : MonoBehaviour
{
    public GeminiNarratorClient narratorClient;
    [Serializable]
    public struct CheckpointEntry
    {
        public string label;
        public Transform checkpointAnchor; // Used to align world X back to 0 on respawn
        public Vector2 spawnOffset;        // Local offset relative to checkpointAnchor (0,0 for Checkpoint 0)
    }

    [Header("Level & Background Scrolling")]
    [SerializeField] private Transform levelParent;
    [SerializeField] private EndlessBackgroundScroller backgroundScroller;
    [SerializeField] private float scrollSpeed = 5f;
    [SerializeField] private float levelEnd = 0f;

    [Header("Player & Hazards")]
    [SerializeField] private GameObject player;
    [SerializeField] private List<Collider2D> deathWalls = new List<Collider2D>();

    [Header("Checkpoints (Index 0 = Level Start)")]
    [SerializeField] private List<CheckpointEntry> checkpoints = new List<CheckpointEntry>();
    [SerializeField] private int currentCheckpointIndex = 0;

    [Header("Death Animation")]
    [SerializeField] private Color deathColor = Color.red;
    [SerializeField] private float freezeDuration = 0.75f;
    [SerializeField] private float jumpUpHeight = 1.6f;
    [SerializeField] private float jumpUpDuration = 0.35f;
    [SerializeField] private float fallGravityScale = 3.5f;
    [SerializeField] private float outOfFrameY = -12f;
    [SerializeField] private float deathFallMaxDuration = 3f;

    [Header("Death Metrics & Pass Points")]
    [SerializeField] private List<Transform> passPoints = new List<Transform>();
    [Min(1)]
    [SerializeField] private int repeatedDeathThreshold = 5;
    [Min(1)]
    [SerializeField] private int deathWindowSize = 8; // Sliding window: last N deaths to check
    [SerializeField] private bool resetWindowAfterTrigger = true;
    [SerializeField] private UnityEvent onRepeatedDeathsAtSameSpot; // Leave blank in Inspector for now

    [Header("Info (Read-Only at Runtime)")]
    public bool gameStarted = false;
    public bool gameEnded = false;
    public bool isDead = false;
    public int totalDeaths = 0;
    public int lastDeathPassPointIndex = -1;
    public int lastSpotDeathCountInWindow = 0;

    private readonly List<int> recentDeathPassPoints = new List<int>();
    private int currentPassPointIndex = -1;

    private Rigidbody2D playerRb;
    private Collider2D playerCollider;
    private SpriteRenderer playerSprite;
    private Color originalPlayerColor = Color.white;
    private float originalGravityScale = 1f;
    private float cachedBackgroundScrollSpeed;
    private bool hasCachedBackgroundSpeed;

    private readonly List<DeathWallRelay2D> registeredRelays = new List<DeathWallRelay2D>();

    private void Awake()
    {
        if (player != null)
        {
            playerRb = player.GetComponent<Rigidbody2D>();
            playerCollider = player.GetComponent<Collider2D>();
            playerSprite = player.GetComponentInChildren<SpriteRenderer>();

            if (playerSprite != null)
            {
                originalPlayerColor = playerSprite.color;
            }
            if (playerRb != null)
            {
                originalGravityScale = playerRb.gravityScale;
            }
        }

        if (backgroundScroller != null)
        {
            cachedBackgroundScrollSpeed = scrollSpeed;
            hasCachedBackgroundSpeed = true;
        }

        RegisterDeathWalls();
        EnsureCheckpointZeroExists();
    }

    private void OnDestroy()
    {
        foreach (DeathWallRelay2D relay in registeredRelays)
        {
            if (relay != null)
            {
                relay.OnPlayerHit -= HandlePlayerHitDeathWall;
            }
        }
    }

    private void Update()
    {
        if (isDead || gameEnded)
        {
            return;
        }

        // Same start/resume rule as before: wait for input to start/resume scrolling
        if (!gameStarted && Input.anyKeyDown)
        {
            gameStarted = true;
            if (narratorClient != null) narratorClient.WarmUpProxy();
            SetBackgroundScrolling(true);
        }

        if (levelParent == null || !gameStarted)
        {
            return;
        }

        float deltaMove = scrollSpeed * Time.deltaTime;
        levelParent.position += Vector3.left * deltaMove;

        if (levelParent.position.x <= levelEnd)
        {
            gameEnded = true;
            SetBackgroundScrolling(false);
        }
    }

    public void SetScrollSpeedMultiplier(float multiplier)
    {
        scrollSpeed = Mathf.Clamp(scrollSpeed * multiplier, 1f, 15f);
    }

    public void ReachCheckpoint(int index)
    {
        if (index < 0 || index >= checkpoints.Count) return;
        if (index > currentCheckpointIndex)
        {
            currentCheckpointIndex = index;
        }
    }

    public void RecordPassPoint(Transform passPoint)
    {
        if (passPoint == null) return;
        int idx = passPoints.IndexOf(passPoint);
        if (idx >= 0)
        {
            currentPassPointIndex = idx;
        }
    }

    public void TriggerDeath()
    {
        if (isDead || player == null) return;
        StartCoroutine(DeathAndRespawnRoutine());
    }

    private IEnumerator DeathAndRespawnRoutine()
    {
        isDead = true;
        gameStarted = false;
        SetBackgroundScrolling(false);

        RecordDeathMetric();

        // 1. Turn red & freeze physics
        if (playerSprite != null)
        {
            playerSprite.color = deathColor;
        }

        if (playerRb != null)
        {
            playerRb.linearVelocity = Vector2.zero;
            playerRb.angularVelocity = 0f;
            playerRb.simulated = false;
        }

        if (playerCollider != null)
        {
            playerCollider.enabled = false;
        }

        yield return new WaitForSeconds(freezeDuration);

        // 2. Jump up & rotate 180 degrees
        Vector3 startPos = player.transform.position;
        Quaternion startRot = player.transform.rotation;
        Quaternion endRot = startRot * Quaternion.Euler(0f, 0f, 180f);

        float elapsed = 0f;
        while (elapsed < jumpUpDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / jumpUpDuration);
            float easeOut = 1f - Mathf.Pow(1f - t, 2f);

            player.transform.position = Vector3.Lerp(
                startPos,
                startPos + Vector3.up * jumpUpHeight,
                easeOut
            );
            player.transform.rotation = Quaternion.Slerp(startRot, endRot, easeOut);
            yield return null;
        }

        // 3. Fall past any objects until out of frame
        float fallSpeed = 0f;
        float fallElapsed = 0f;
        float gravity = Physics2D.gravity.y * fallGravityScale;

        while (player.transform.position.y > outOfFrameY && fallElapsed < deathFallMaxDuration)
        {
            fallElapsed += Time.deltaTime;
            fallSpeed += gravity * Time.deltaTime;
            player.transform.position += Vector3.up * (fallSpeed * Time.deltaTime);
            yield return null;
        }

        // 4. Teleport level so active checkpoint's world X returns to 0
        CheckpointEntry activeCp = GetActiveCheckpoint();
        if (levelParent != null && activeCp.checkpointAnchor != null)
        {
            float deltaX = -activeCp.checkpointAnchor.position.x;
            levelParent.position += new Vector3(deltaX, 0f, 0f);
        }

        // 5. Respawn player at checkpoint spawn vector & restore state
        Vector3 respawnPos = activeCp.checkpointAnchor != null
            ? activeCp.checkpointAnchor.position + (Vector3)activeCp.spawnOffset
            : (Vector3)activeCp.spawnOffset;

        player.transform.position = respawnPos;
        player.transform.rotation = Quaternion.identity;

        if (playerSprite != null)
        {
            playerSprite.color = originalPlayerColor;
        }

        if (playerCollider != null)
        {
            playerCollider.enabled = true;
        }

        if (playerRb != null)
        {
            playerRb.simulated = true;
            playerRb.gravityScale = originalGravityScale;
            playerRb.linearVelocity = Vector2.zero;
            playerRb.angularVelocity = 0f;
        }

        isDead = false;
        // Scrolling remains paused until Input.anyKeyDown in Update()
    }

    private void RecordDeathMetric()
    {
        totalDeaths++;
        lastDeathPassPointIndex = currentPassPointIndex;

        // Enforce window size >= threshold so the trigger is always reachable
        int effectiveWindowSize = Mathf.Max(deathWindowSize, repeatedDeathThreshold);

        recentDeathPassPoints.Add(currentPassPointIndex);
        while (recentDeathPassPoints.Count > effectiveWindowSize)
        {
            recentDeathPassPoints.RemoveAt(0);
        }

        if (currentPassPointIndex < 0)
        {
            lastSpotDeathCountInWindow = 0;
            return;
        }

        // Count how many times the current pass point appears in the recent window
        int count = 0;
        for (int i = 0; i < recentDeathPassPoints.Count; i++)
        {
            if (recentDeathPassPoints[i] == currentPassPointIndex)
            {
                count++;
            }
        }

        lastSpotDeathCountInWindow = count;

        if (count >= repeatedDeathThreshold)
        {
            onRepeatedDeathsAtSameSpot?.Invoke();

            if (resetWindowAfterTrigger)
            {
                // Remove only this spot's entries so other spots keep their history
                recentDeathPassPoints.RemoveAll(idx => idx == currentPassPointIndex);
                lastSpotDeathCountInWindow = 0;
            }
        }
        Debug.Log($"[GameManager] Calling Narrator. Deaths={totalDeaths}, PassPoint={currentPassPointIndex}, Window={lastSpotDeathCountInWindow}");
        if (narratorClient != null)
        {
            narratorClient.OnPlayerDied(totalDeaths, currentPassPointIndex, lastSpotDeathCountInWindow, "en");
        }
        else
        {
            Debug.LogWarning("[GameManager] narratorClient is NULL ¡X drag the Narrator object into the Inspector!");
        }
    }

    private CheckpointEntry GetActiveCheckpoint()
    {
        if (checkpoints.Count == 0)
        {
            return new CheckpointEntry { label = "Checkpoint 0", checkpointAnchor = null, spawnOffset = Vector2.zero };
        }

        int clamped = Mathf.Clamp(currentCheckpointIndex, 0, checkpoints.Count - 1);
        return checkpoints[clamped];
    }

    private void EnsureCheckpointZeroExists()
    {
        if (checkpoints.Count == 0)
        {
            checkpoints.Add(new CheckpointEntry
            {
                label = "Checkpoint 0 (Start)",
                checkpointAnchor = levelParent,
                spawnOffset = Vector2.zero
            });
        }
    }

    private void SetBackgroundScrolling(bool active)
    {
        if (backgroundScroller == null) return;
        if (!hasCachedBackgroundSpeed)
        {
            cachedBackgroundScrollSpeed = scrollSpeed;
            hasCachedBackgroundSpeed = true;
        }

        backgroundScroller.enabled = active;
    }

    private void RegisterDeathWalls()
    {
        foreach (Collider2D wall in deathWalls)
        {
            if (wall == null) continue;
            DeathWallRelay2D relay = wall.GetComponent<DeathWallRelay2D>();
            if (relay == null)
            {
                relay = wall.gameObject.AddComponent<DeathWallRelay2D>();
            }
            relay.OnPlayerHit += HandlePlayerHitDeathWall;
            registeredRelays.Add(relay);
        }
    }

    private void HandlePlayerHitDeathWall(Collider2D other)
    {
        if (player == null || isDead) return;
        if (other.gameObject == player || other.transform.IsChildOf(player.transform))
        {
            TriggerDeath();
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawLine(new Vector3(levelEnd, -100f, 0f), new Vector3(levelEnd, 100f, 0f));
    }
}