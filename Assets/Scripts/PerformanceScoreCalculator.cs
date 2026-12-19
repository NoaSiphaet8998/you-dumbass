using System;
using UnityEngine;

public class PerformanceScoreCalculator : MonoBehaviour
{
    public event Action<float, string> OnScoreEvaluated;

    [Header("基準與權重設定")]
    [SerializeField] private float baseScore = 1000f;
    [SerializeField] private float minScore = 0f;
    [SerializeField] private float maxScore = 1500f;

    [Header("扣分與時間懲罰參數")]
    [SerializeField] private float penaltyPerDeath = 150f;
    [SerializeField] private float penaltyPerDamage = 35f;
    [SerializeField] private float targetSectionTime = 30f; // 該段落/關卡的理想時間（秒）
    [SerializeField] private float penaltyPerExtraSecond = 5f; // 超過理想時間每秒扣幾分

    public int Deaths { get; private set; }
    public float DamageTaken { get; private set; }
    public float CurrentScore { get; private set; }
    public float SectionElapsedTime => Time.time - sectionStartTime;

    private float sectionStartTime;

    private void Awake()
    {
        CurrentScore = baseScore;
        sectionStartTime = Time.time;
    }

    public void RecordDeath()
    {
        Deaths++;
    }

    public void RecordDamage(float amount)
    {
        if (amount <= 0f) return;
        DamageTaken += amount;
    }

    // 在 Checkpoint 或 Section Trigger 呼叫此方法來結算並更新分數
    public float EvaluateAtCheckpoint(string checkpointLabel, float customTargetTime = -1f)
    {
        float elapsed = Time.time - sectionStartTime;
        float targetTime = (customTargetTime > 0f) ? customTargetTime : targetSectionTime;
        float overtime = Mathf.Max(0f, elapsed - targetTime);

        float rawScore = baseScore
            - (Deaths * penaltyPerDeath)
            - (DamageTaken * penaltyPerDamage)
            - (overtime * penaltyPerExtraSecond);

        CurrentScore = Mathf.Clamp(rawScore, minScore, maxScore);

        // 重置段落計時起點，準備計算下一段
        sectionStartTime = Time.time;

        OnScoreEvaluated?.Invoke(CurrentScore, checkpointLabel);
        Debug.Log($"[{checkpointLabel}] 分數更新: {CurrentScore:F1} | 耗時: {elapsed:F1}s | 死亡: {Deaths} | 受傷: {DamageTaken:F1}");
        return CurrentScore;
    }

    public void ResetAllMetrics()
    {
        Deaths = 0;
        DamageTaken = 0f;
        CurrentScore = baseScore;
        sectionStartTime = Time.time;
    }
}
