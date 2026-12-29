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
        public Transform checkpointAnchor;
        public Vector2 spawnOffset;
    }

    [Header("Level & Background Scrolling")]
    [SerializeField] private Transform levelParent;
    [SerializeField] private EndlessBackgroundScroller backgroundScroller;
    [SerializeField] private float scrollSpeed = 5f;
    [SerializeField] private float levelEnd = 0f;

    [Header("Player & Hazards")]
    [SerializeField] private GameObject player;
    [Tooltip("Order: [0] Void/Bottom, [1] Left Wall, [2+] Spikes")]
    [SerializeField] private List<Collider2D> deathWalls = new List<Collider2D>();

    [Header("Hurry-Up Trigger (Local X)")]
    [SerializeField] private bool enableHurryUpCheck = true;
    [SerializeField] private float hurryLocalXThreshold = -4f;
    [SerializeField] private float hurryCooldownSeconds = 12f;

    [Header("Checkpoints (Index 0 = Level Start)")]
    [SerializeField] private List<CheckpointEntry> checkpoints = new List<CheckpointEntry>();
    [SerializeField] private int currentCheckpointIndex = 0;
    [Tooltip("Set to the last checkpoint index to trigger seamless next-level loading. -1 disables.")]
    [SerializeField] private int finalCheckpointIndex = -1;
    [SerializeField] private LevelChainController levelChainController;

    [Header("Death Animation & Visuals")]
    [Tooltip("Turn OFF once your Animator handles death visuals.")]
    [SerializeField] private bool tintSpriteOnDeath = true;
    [SerializeField] private Color deathColor = Color.red;
    [SerializeField] private float freezeDuration = 0.75f;
    [SerializeField] private float jumpUpHeight = 1.6f;
    [SerializeField] private float jumpUpDuration = 0.35f;
    [SerializeField] private float fallGravityScale = 3.5f;
    [SerializeField] private float outOfFrameY = -12f;
    [SerializeField] private float deathFallMaxDuration = 3f;

    [Header("Optional Animator Hooks")]
    [SerializeField] private Animator playerAnimator;
    [SerializeField] private string speedParam = "Speed";
    [SerializeField] private string groundedParam = "IsGrounded";
    [SerializeField] private string deadParam = "IsDead";

    [Header("Death Metrics & Pass Points")]
    [Tooltip("Parent objects whose direct children are named 1..N (mapped to indices 0..N-1). Includes moving platform parents.")]
    [SerializeField] private List<Transform> passPointParents = new List<Transform>();
    [SerializeField] private List<Transform> passPoints = new List<Transform>();
    [Min(1)]
    [SerializeField] private int repeatedDeathThreshold = 5;
    [Min(1)]
    [SerializeField] private int deathWindowSize = 8;
    [SerializeField] private bool resetWindowAfterTrigger = true;
    [SerializeField] private HashSet<int> clearedPassPoints = new HashSet<int>(); // Note: HashSet isn't shown in Inspector; keep for O(1) lookup
    [Tooltip("How many clean passes at a pass point before a death there counts as an 'easy spot' slip.")]
    [SerializeField] private int minClearsForEasySpot = 2;
    [SerializeField] private UnityEvent onRepeatedDeathsAtSameSpot;
    public float lastSectionMinTarget = 0f;
    public float lastSectionMaxTarget = 0f;

    [Header("Language")]
    [SerializeField] private string language = "en";

    [Header("Info (Read-Only at Runtime)")]
    public bool gameStarted = false;
    public bool gameEnded = false;
    public bool isDead = false;
    public int totalDeaths = 0;
    public int lastDeathWallIndex = -1;
    public int lastDeathPassPointIndex = -1;
    public int lastSpotDeathCountInWindow = 0;
    public bool lastDeathWasEasySpot = false;
    public float currentSectionElapsed = 0f;
    public float lastSectionTime = 0f;
    public float lastSectionTargetTime = 0f;

    private readonly List<int> recentDeathPassPoints = new List<int>();
    public int lastDeathPassPointClearCount = 0;
    private readonly Dictionary<int, int> passPointClearCounts = new Dictionary<int, int>();
    private readonly List<float> sectionTimes = new List<float>();
    private readonly Dictionary<DeathWallRelay2D, int> relayToWallIndex = new Dictionary<DeathWallRelay2D, int>();
    private readonly List<DeathWallRelay2D> registeredRelays = new List<DeathWallRelay2D>();

    private int currentPassPointIndex = -1;
    private float nextHurryAllowedTime = 0f;

    private Rigidbody2D playerRb;
    private Collider2D playerCollider;
    private SpriteRenderer playerSprite;
    private Color originalPlayerColor = Color.white;
    private float originalGravityScale = 1f;
    private bool hasWarmedUp = false;
    private int totalEasySpotDeaths = 0;

    private void Awake()
    {
        if (player != null)
        {
            playerRb = player.GetComponent<Rigidbody2D>();
            playerCollider = player.GetComponent<Collider2D>();
            playerSprite = player.GetComponentInChildren<SpriteRenderer>();
            if (playerAnimator == null) playerAnimator = player.GetComponentInChildren<Animator>();

            if (playerSprite != null) originalPlayerColor = playerSprite.color;
            if (playerRb != null) originalGravityScale = playerRb.gravityScale;
        }
        if (levelChainController == null)
        {
            levelChainController = FindFirstObjectByType<LevelChainController>();
        }
        if (narratorClient == null)
        {
            narratorClient = FindFirstObjectByType<GeminiNarratorClient>();
        }

        LoadPassPointsFromParents();
        RegisterDeathWalls();
        EnsureCheckpointZeroExists();
    }

    private void LoadPassPointsFromParents()
    {
        passPoints.Clear();

        if (passPointParents == null || passPointParents.Count == 0)
        {
            Debug.LogWarning("[GameManager] passPointParents is empty; no pass points auto-loaded.");
            return;
        }

        var entries = new List<(int number, Transform transform)>();

        for (int p = 0; p < passPointParents.Count; p++)
        {
            Transform parent = passPointParents[p];
            if (parent == null)
            {
                Debug.LogWarning($"[GameManager] passPointParents[{p}] is null; skipping.");
                continue;
            }

            for (int c = 0; c < parent.childCount; c++)
            {
                Transform child = parent.GetChild(c);
                if (!int.TryParse(child.name.Trim(), out int number) || number < 1)
                {
                    Debug.LogWarning($"[GameManager] PassPoint child '{child.name}' under '{parent.name}' is not a positive integer (1..N); skipping.");
                    continue;
                }

                entries.Add((number, child));
            }
        }

        if (entries.Count == 0)
        {
            Debug.LogWarning("[GameManager] No valid numbered pass points found under passPointParents.");
            return;
        }

        entries.Sort((a, b) => a.number.CompareTo(b.number));

        int maxNumber = entries[entries.Count - 1].number;
        for (int i = 0; i < maxNumber; i++)
        {
            passPoints.Add(null);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            int index = entries[i].number - 1;
            if (passPoints[index] != null)
            {
                Debug.LogWarning($"[GameManager] Duplicate pass point number '{entries[i].number}' ({entries[i].transform.name}); overwriting previous entry.");
            }
            passPoints[index] = entries[i].transform;
        }

        Debug.Log($"[GameManager] Loaded {entries.Count} pass points across {passPointParents.Count} parent(s) (indices 0..{maxNumber - 1}).");
    }

    private void OnDestroy()
    {
        foreach (DeathWallRelay2D relay in registeredRelays)
        {
            if (relay != null) relay.OnPlayerHit -= HandlePlayerHitDeathWall;
        }
    }

    private void Update()
    {
        if (isDead || gameEnded) return;

        if (!gameStarted && Input.anyKeyDown)
        {
            gameStarted = true;
            if (!hasWarmedUp && narratorClient != null)
            {
                hasWarmedUp = true;
                narratorClient.WarmUpProxy();
            }
            SetBackgroundScrolling(true);
        }

        if (levelParent == null || !gameStarted) return;

        currentSectionElapsed += Time.deltaTime;

        float deltaMove = scrollSpeed * Time.deltaTime;
        levelParent.position += Vector3.left * deltaMove;

        CheckHurryUpCondition();

        if (levelParent.position.x <= levelEnd)
        {
            gameEnded = true;
            SetBackgroundScrolling(false);
        }
    }

    private void CheckHurryUpCondition()
    {
        if (!enableHurryUpCheck || player == null || narratorClient == null) return;
        if (Time.unscaledTime < nextHurryAllowedTime) return;

        float localX = player.transform.position.x;
        if (localX <= hurryLocalXThreshold)
        {
            nextHurryAllowedTime = Time.unscaledTime + hurryCooldownSeconds;
            narratorClient.OnPlayerTooSlow(localX, hurryLocalXThreshold, currentSectionElapsed, language);
        }
    }

    public void SetScrollSpeedMultiplier(float multiplier)
    {
        scrollSpeed = Mathf.Clamp(scrollSpeed * multiplier, 1f, 15f);
    }

    public void ReachCheckpoint(int index, float minTargetTime = 0f, float maxTargetTime = 0f)
    {
        if (index < 0 || index >= checkpoints.Count) return;

        // Index 0 is the level start spawn point, not a completed section checkpoint
        if (index == 0)
        {
            currentSectionElapsed = 0f;
            currentCheckpointIndex = 0;
            if (narratorClient != null)
            {
                narratorClient.OnLevelStarted(language);
            }
            return;
        }

        float completedTime = currentSectionElapsed;
        lastSectionTime = completedTime;
        lastSectionMinTarget = minTargetTime;
        lastSectionMaxTarget = maxTargetTime;
        sectionTimes.Add(completedTime);
        currentSectionElapsed = 0f;

        Debug.Log($"[GameManager] ReachCheckpoint index={index}, checkpoints.Count={checkpoints.Count}, final={finalCheckpointIndex}, chain={levelChainController != null}");

        if (finalCheckpointIndex >= 0 && index >= finalCheckpointIndex)
        {
            gameEnded = true;
            SetBackgroundScrolling(false);

            if (levelChainController == null)
            {
                levelChainController = FindFirstObjectByType<LevelChainController>();
            }

            if (levelChainController != null)
            {
                int easySpotDeaths = lastDeathWasEasySpot ? 1 : 0; // Or track a cumulative easySpotDeaths counter on GameManager
                levelChainController.LoadNextLevelFromPerformance(
                    totalDeaths,
                    totalEasySpotDeaths,
                    completedTime,
                    minTargetTime,
                    maxTargetTime,
                    gameObject.scene
                );
            }
            return;
        }
        if (index > currentCheckpointIndex)
        {
            currentCheckpointIndex = index;
        }

        if (narratorClient != null)
        {
            narratorClient.OnCheckpointReached(index, completedTime, minTargetTime, maxTargetTime, language);
        }
    }

    public void RecordPassPoint(Transform passPoint)
    {
        if (passPoint == null) return;
        int idx = passPoints.IndexOf(passPoint);
        if (idx >= 0)
        {
            currentPassPointIndex = idx;
            clearedPassPoints.Add(idx);
            passPointClearCounts[idx] = passPointClearCounts.TryGetValue(idx, out int c) ? c + 1 : 1;
        }
    }

    public void TriggerDeath(int wallIndex = -1)
    {
        if (isDead || player == null) return;
        lastDeathWallIndex = wallIndex;
        StartCoroutine(DeathAndRespawnRoutine(wallIndex));
    }

    private IEnumerator DeathAndRespawnRoutine(int wallIndex)
    {
        isDead = true;
        gameStarted = false;
        SetBackgroundScrolling(false);
        SetAnimatorDead(true);

        RecordDeathMetric(wallIndex);

        if (tintSpriteOnDeath && playerSprite != null) playerSprite.color = deathColor;

        if (playerRb != null)
        {
            playerRb.linearVelocity = Vector2.zero;
            playerRb.angularVelocity = 0f;
            playerRb.simulated = false;
        }

        if (playerCollider != null) playerCollider.enabled = false;

        yield return new WaitForSeconds(freezeDuration);

        Vector3 startPos = player.transform.position;
        Quaternion startRot = player.transform.rotation;
        Quaternion endRot = startRot * Quaternion.Euler(0f, 0f, 180f);

        float elapsed = 0f;
        while (elapsed < jumpUpDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / jumpUpDuration);
            float easeOut = 1f - Mathf.Pow(1f - t, 2f);
            player.transform.position = Vector3.Lerp(startPos, startPos + Vector3.up * jumpUpHeight, easeOut);
            player.transform.rotation = Quaternion.Slerp(startRot, endRot, easeOut);
            yield return null;
        }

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

        CheckpointEntry activeCp = GetActiveCheckpoint();
        if (levelParent != null && activeCp.checkpointAnchor != null)
        {
            float deltaX = -activeCp.checkpointAnchor.position.x;
            levelParent.position += new Vector3(deltaX, 0f, 0f);
        }

        Vector3 respawnPos = activeCp.checkpointAnchor != null
            ? activeCp.checkpointAnchor.position + (Vector3)activeCp.spawnOffset
            : (Vector3)activeCp.spawnOffset;

        player.transform.position = respawnPos;
        player.transform.rotation = Quaternion.identity;

        if (playerSprite != null) playerSprite.color = originalPlayerColor;
        if (playerCollider != null) playerCollider.enabled = true;

        if (playerRb != null)
        {
            playerRb.simulated = true;
            playerRb.gravityScale = originalGravityScale;
            playerRb.linearVelocity = Vector2.zero;
            playerRb.angularVelocity = 0f;
        }

        SetAnimatorDead(false);
        isDead = false;
    }

    private void RecordDeathMetric(int wallIndex)
    {
        totalDeaths++;
        lastDeathPassPointIndex = currentPassPointIndex;

        int clearsAtSpot = 0;
        bool hasClearedBefore = false;

        if (currentPassPointIndex >= 0)
        {
            hasClearedBefore = clearedPassPoints.Contains(currentPassPointIndex);
            passPointClearCounts.TryGetValue(currentPassPointIndex, out clearsAtSpot);
        }

        lastDeathPassPointClearCount = clearsAtSpot;
        lastDeathWasEasySpot = hasClearedBefore && clearsAtSpot >= minClearsForEasySpot;
        if (lastDeathWasEasySpot)
        {
            totalEasySpotDeaths++;
        }

        int effectiveWindowSize = Mathf.Max(deathWindowSize, repeatedDeathThreshold);
        recentDeathPassPoints.Add(currentPassPointIndex);
        while (recentDeathPassPoints.Count > effectiveWindowSize)
        {
            recentDeathPassPoints.RemoveAt(0);
        }

        int count = 0;
        if (currentPassPointIndex >= 0)
        {
            for (int i = 0; i < recentDeathPassPoints.Count; i++)
            {
                if (recentDeathPassPoints[i] == currentPassPointIndex) count++;
            }
        }
        lastSpotDeathCountInWindow = count;

        if (count >= repeatedDeathThreshold)
        {
            onRepeatedDeathsAtSameSpot?.Invoke();
            if (resetWindowAfterTrigger)
            {
                recentDeathPassPoints.RemoveAll(idx => idx == currentPassPointIndex);
                lastSpotDeathCountInWindow = 0;
            }
        }

        Debug.Log(
            $"[GameManager] Death #{totalDeaths} | wall={wallIndex} | spot={currentPassPointIndex} | " +
            $"clearedBefore={hasClearedBefore} | clears={clearsAtSpot}/{minClearsForEasySpot} | easySpot={lastDeathWasEasySpot}"
        );

        if (narratorClient != null)
        {
            narratorClient.OnPlayerDied(
                totalDeaths,
                currentPassPointIndex,
                lastSpotDeathCountInWindow,
                wallIndex,
                lastDeathWasEasySpot,
                currentSectionElapsed,
                language
            );
        }
        else
        {
            Debug.LogWarning("[GameManager] narratorClient is NULL.");
        }
    }

    private void SetAnimatorDead(bool dead)
    {
        if (playerAnimator == null || string.IsNullOrEmpty(deadParam)) return;
        playerAnimator.SetBool(deadParam, dead);
    }

    public void SetAnimatorMovement(float speed, bool isGrounded)
    {
        if (playerAnimator == null) return;
        if (!string.IsNullOrEmpty(speedParam)) playerAnimator.SetFloat(speedParam, speed);
        if (!string.IsNullOrEmpty(groundedParam)) playerAnimator.SetBool(groundedParam, isGrounded);
    }

    private CheckpointEntry GetActiveCheckpoint()
    {
        if (checkpoints.Count == 0)
            return new CheckpointEntry { label = "Checkpoint 0", checkpointAnchor = null, spawnOffset = Vector2.zero };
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
        if (backgroundScroller != null) backgroundScroller.enabled = active;
    }

    private void RegisterDeathWalls()
    {
        relayToWallIndex.Clear();
        registeredRelays.Clear();

        for (int i = 0; i < deathWalls.Count; i++)
        {
            Collider2D wall = deathWalls[i];
            if (wall == null) continue;
            DeathWallRelay2D relay = wall.GetComponent<DeathWallRelay2D>();
            if (relay == null) relay = wall.gameObject.AddComponent<DeathWallRelay2D>();
            relayToWallIndex[relay] = i;
            relay.OnPlayerHit += HandlePlayerHitDeathWall;
            registeredRelays.Add(relay);
        }
    }

    private void HandlePlayerHitDeathWall(DeathWallRelay2D relay, Collider2D other)
    {
        if (player == null || isDead) return;
        if (other.gameObject == player || other.transform.IsChildOf(player.transform))
        {
            int wallIndex = (relay != null && relayToWallIndex.TryGetValue(relay, out int idx)) ? idx : -1;
            TriggerDeath(wallIndex);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawLine(new Vector3(levelEnd, -100f, 0f), new Vector3(levelEnd, 100f, 0f));

        if (enableHurryUpCheck)
        {
            float xPos = hurryLocalXThreshold;
            if (player != null && player.transform.parent != null)
            {
                Vector3 parentPoint = player.transform.parent.TransformPoint(new Vector3(hurryLocalXThreshold, 0f, 0f));
                xPos = parentPoint.x;
            }

            Gizmos.color = new Color(1f, 0.3f, 0.1f, 0.9f);
            Gizmos.DrawLine(new Vector3(xPos, -100f, 0f), new Vector3(xPos, 100f, 0f));
        }
    }
}