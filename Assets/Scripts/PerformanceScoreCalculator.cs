using System;
using UnityEngine;

public class PerformanceScoreCalculator : MonoBehaviour
{
    public enum DifficultyTier
    {
        Easy = 0,
        Normal = 1,
        Hard = 2
    }

    public event Action<float, DifficultyTier, int> OnDifficultyEvaluated;

    [Header("Score Baseline & Thresholds")]
    [SerializeField] private float baseScore = 100f;
    [SerializeField] private float minScore = 0f;
    [SerializeField] private float maxScore = 200f;
    [Tooltip("Score at or above this raises difficulty by 1 tier.")]
    [SerializeField] private float raiseDifficultyThreshold = 110f;
    [Tooltip("Score at or below this lowers difficulty by 1 tier.")]
    [SerializeField] private float lowerDifficultyThreshold = 65f;

    [Header("Metric Weights")]
    [SerializeField] private float penaltyPerDeath = 20f;
    [SerializeField] private float penaltyPerEasySpotDeath = 8f;
    [SerializeField] private float penaltyPerDamage = 5f;
    [SerializeField] private float bonusPerSecondUnderMin = 2f;
    [SerializeField] private float maxSpeedBonus = 15f;
    [SerializeField] private float penaltyPerSecondOverMax = 2.5f;
    [SerializeField] private float maxSpeedPenalty = 25f;

    [Header("Current State (Read-Only at Runtime)")]
    public DifficultyTier currentDifficulty = DifficultyTier.Normal;
    public float lastScore = 100f;
    public int deathsThisRun = 0;
    public int easySpotDeathsThisRun = 0;
    public float damageThisRun = 0f;

    public void RecordDeath(bool wasEasySpot = false)
    {
        deathsThisRun++;
        if (wasEasySpot) easySpotDeathsThisRun++;
    }

    public void RecordDamage(float amount)
    {
        if (amount > 0f) damageThisRun += amount;
    }

    /// <summary>
    /// Evaluates player performance at a checkpoint or end-of-level and returns the next difficulty tier.
    /// If sectionTime is inside [minTargetTime, maxTargetTime], speed adjustment is 0.
    /// </summary>
    public DifficultyTier EvaluateAndAdjustDifficulty(
        int deaths,
        int easySpotDeaths,
        float sectionTime,
        float minTargetTime,
        float maxTargetTime,
        float damageTaken = -1f)
    {
        deathsThisRun = Mathf.Max(0, deaths);
        easySpotDeathsThisRun = Mathf.Max(0, easySpotDeaths);
        if (damageTaken >= 0f) damageThisRun = damageTaken;

        float score = baseScore;
        score -= deathsThisRun * penaltyPerDeath;
        score -= easySpotDeathsThisRun * penaltyPerEasySpotDeath;
        score -= damageThisRun * penaltyPerDamage;

        if (minTargetTime > 0f && sectionTime < minTargetTime)
        {
            float bonus = Mathf.Min(maxSpeedBonus, (minTargetTime - sectionTime) * bonusPerSecondUnderMin);
            score += bonus;
        }
        else if (maxTargetTime > 0f && sectionTime > maxTargetTime)
        {
            float penalty = Mathf.Min(maxSpeedPenalty, (sectionTime - maxTargetTime) * penaltyPerSecondOverMax);
            score -= penalty;
        }

        lastScore = Mathf.Clamp(score, minScore, maxScore);

        int nextTier = (int)currentDifficulty;
        if (lastScore >= raiseDifficultyThreshold) nextTier++;
        else if (lastScore <= lowerDifficultyThreshold) nextTier--;

        currentDifficulty = (DifficultyTier)Mathf.Clamp(nextTier, (int)DifficultyTier.Easy, (int)DifficultyTier.Hard);

        OnDifficultyEvaluated?.Invoke(lastScore, currentDifficulty, (int)currentDifficulty);
        Debug.Log($"[ScoreCalc] score={lastScore:F1} | deaths={deathsThisRun} (easy={easySpotDeathsThisRun}) | nextDifficulty={currentDifficulty}");
        return currentDifficulty;
    }

    public void ResetRunMetrics()
    {
        deathsThisRun = 0;
        easySpotDeathsThisRun = 0;
        damageThisRun = 0f;
    }
}