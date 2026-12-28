using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public class GeminiNarratorClient : MonoBehaviour
{
    [Header("Proxy Settings")]
    [SerializeField] private string proxyBaseUrl;
    [SerializeField] private string proxySharedToken;
    [SerializeField] private bool warmUpOnStart = true;
    [SerializeField] private int requestTimeoutSeconds = 5;

    [Header("Gemini Brain")]
    [SerializeField] private string brainModel = "gemini-3.5-flash-lite";
    [SerializeField] private int maxOutputTokens = 90;
    [Tooltip("Allows blunt profanity/cursing in generated narrator lines.")]
    [SerializeField] private bool allowProfanity = true;

    [Header("Event Tones (See Team Tone List)")]
    [SerializeField] private string deathTone = "mocking";
    [SerializeField] private string easySpotDeathTone = "condescending";
    [SerializeField] private string checkpointFastTone = "snarky";
    [SerializeField] private string checkpointSlowTone = "disappointed";
    [SerializeField] private string checkpointNormalTone = "encouraging";
    [SerializeField] private string levelStartTone = "dramatic";
    [SerializeField] private string startFallbackZH = "關卡開始，別太快死掉。";
    [SerializeField] private string startFallbackEN = "Level started. Try not to embarrass yourself.";

    [Header("Latency & Demo Gating")]
    [SerializeField] private int liveCallMinDeathsInWindow = 2;
    [SerializeField] private int liveCallEveryNthDeath = 4;
    [SerializeField] private bool cacheAudioToDisk = true;

    [Header("Cartesia Voice")]
    [SerializeField] private string cartesiaModelId = "sonic-3.6";
    [SerializeField] private string fallbackVoiceId = "6ccbfb76-1fc6-48f7-b71d-91ac6298247b";
    [SerializeField] private string englishVoiceId;
    [SerializeField] private string chineseVoiceId;
    [SerializeField] private int sampleRate = 24000;

    [Header("Hurry-Up Presets (No AI / Pre-Generated Audio)")]
    [SerializeField] private string[] hurryEnLines = { "Hurry up, the wall is hungry!", "Move your damn feet!" };
    [SerializeField] private AudioClip[] hurryEnClips;
    [SerializeField] private string[] hurryZhLines = { "快一點，牆壁要追上來了！", "別發呆，快跑！" };
    [SerializeField] private AudioClip[] hurryZhClips;

    [Header("Unity Outputs")]
    [SerializeField] private AudioSource voiceSource;
    [SerializeField] private NarratorUI narratorUI;
    [SerializeField] private GameManager gameManager;
    [SerializeField] private float requestCooldownSeconds = 8f;
    [SerializeField] private int maxRetries = 0;

    private int fallbackIndex = 0;
    private int hurryIndex = 0;
    private bool hasWarmedUp = false;
    private float nextAllowedTime;
    private string cacheDir;

    private static readonly string[] InstantEnLines =
    {
        "Oof. Try not to kiss the wall.",
        "Gravity wins again.",
        "Same spot again? Bold strategy.",
        "That ledge has personal beef with you."
    };

    private static readonly string[] InstantZhLines =
    {
        "哎呀，別一直親牆壁。",
        "地心引力又贏了。",
        "同一個地方又來？大膽戰術。",
        "這段跳躍跟你有仇吧。"
    };

    private readonly Dictionary<string, AudioClip> memoryAudioCache = new Dictionary<string, AudioClip>();

    [Serializable]
    public struct NarratorDecision
    {
        public string subtitle;
        public string tone;
        public float scrollSpeedMultiplier;
        public bool grantAssist;
    }

    private void Awake()
    {
        cacheDir = Path.Combine(Application.persistentDataPath, "NarratorAudioCache");
        if (cacheAudioToDisk && !Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);
        if (narratorUI == null) Debug.LogWarning("[Narrator] narratorUI is not assigned.");
    }

    private void Start()
    {
        if (warmUpOnStart) WarmUpProxy();
    }

    public void WarmUpProxy()
    {
        if (hasWarmedUp || string.IsNullOrWhiteSpace(proxyBaseUrl)) return;
        hasWarmedUp = true;
        StartCoroutine(WarmUpProxyRoutine());
    }

    private IEnumerator WarmUpProxyRoutine()
    {
        using (UnityWebRequest req = UnityWebRequest.Get($"{proxyBaseUrl.TrimEnd('/')}/ping"))
        {
            req.timeout = requestTimeoutSeconds;
            AttachOptionalToken(req);
            yield return req.SendWebRequest();
        }
    }

    public void OnLevelStarted(string language = "en")
    {
        bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string fallback = isZh ? startFallbackZH : startFallbackEN ;
        string userEvent = $"{{\"event\":\"level_starting\",\"lang\":\"{language}\"}}";

        StartCoroutine(RunEventRoutine(userEvent, levelStartTone, language, fallback, allowBrain: true));
    }

    public void OnPlayerTooSlow(float localX, float threshold, float sectionElapsed, string language = "en")
    {
        bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string[] lines = isZh ? hurryZhLines : hurryEnLines;
        AudioClip[] clips = isZh ? hurryEnClips : hurryEnClips;

        string line = (lines != null && lines.Length > 0)
            ? lines[hurryIndex % lines.Length]
            : (isZh ? "快一點！" : "Hurry up!");

        AudioClip clip = (clips != null && clips.Length > 0)
            ? clips[hurryIndex % clips.Length]
            : null;

        hurryIndex++;

        if (narratorUI != null) narratorUI.ShowMessage(line);
        if (clip != null)
        {
            PlayClip(clip);
        }
        else
        {
            Debug.LogWarning("[Narrator] Hurry-up clip missing in Inspector; falling back to Cartesia.");
            StartCoroutine(SpeakWithCartesiaRoutine(line, language));
        }
    }

    public void OnCheckpointReached(int checkpointIndex, float sectionTime, float minTargetTime, float maxTargetTime, string language = "en")
    {
        bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        bool hasRange = minTargetTime > 0f || maxTargetTime > 0f;

        if (hasRange)
        {
            bool tooFast = minTargetTime > 0f && sectionTime < minTargetTime;
            bool tooSlow = maxTargetTime > 0f && sectionTime > maxTargetTime;

            if (!tooFast && !tooSlow)
            {
                // Within target speed range: skip speed-reaction narration
                return;
            }

            string pace = tooFast ? "too_fast" : "too_slow";
            string tone = tooFast ? checkpointFastTone : checkpointSlowTone;
            string spokenTime = FormatSecondsForSpeech(sectionTime, isZh);

            string userEvent = $"{{\"event\":\"checkpoint_pace\",\"checkpoint\":{checkpointIndex},\"pace\":\"{pace}\"," +
                               $"\"spokenTime\":\"{spokenTime}\",\"lang\":\"{language}\"}}";
            string fallback = isZh
                ? $"檢查點 {checkpointIndex} 花了 {spokenTime}，{(tooFast ? "太快了" : "太慢了")}。"
                : $"Checkpoint {checkpointIndex} in {spokenTime}. {(tooFast ? "Too fast." : "Too slow.")}";

            StartCoroutine(RunEventRoutine(userEvent, tone, language, fallback, allowBrain: true));
            return;
        }

        string normalFallback = isZh ? $"通過檢查點 {checkpointIndex}。" : $"Checkpoint {checkpointIndex} cleared.";
        string normalEvent = $"{{\"event\":\"checkpoint_clear\",\"checkpoint\":{checkpointIndex},\"lang\":\"{language}\"}}";
        StartCoroutine(RunEventRoutine(normalEvent, checkpointNormalTone, language, normalFallback, allowBrain: true));
    }

    public void OnPlayerDied(
        int totalDeaths,
        int passPointIndex,
        int deathsInWindow,
        int wallIndex,
        bool isEasySpot,
        float sectionElapsed,
        string language = "en")
    {
        if (Time.unscaledTime < nextAllowedTime)
        {
            Debug.Log($"[Narrator] Cooldown active ({nextAllowedTime - Time.unscaledTime:F1}s left).");
            return;
        }
        nextAllowedTime = Time.unscaledTime + requestCooldownSeconds;

        bool isRepeatedWindow = liveCallMinDeathsInWindow > 0 && deathsInWindow >= liveCallMinDeathsInWindow;
        bool hasProxy = !string.IsNullOrWhiteSpace(proxyBaseUrl);
        bool meetsCadence = liveCallEveryNthDeath > 0 && totalDeaths > 0 && totalDeaths % liveCallEveryNthDeath == 0;
        bool allowBrain = hasProxy && (isRepeatedWindow || meetsCadence);

        string eventKind;
        string tone;
        string deathType = wallIndex == 0 ? "void_fall" : (wallIndex == 1 ? "left_wall_slow" : "spikes");

        if (isRepeatedWindow)
        {
            eventKind = "repeated_death_at_spot";
            tone = deathTone;
        }
        else if (isEasySpot)
        {
            eventKind = "easy_spot_slip";
            tone = easySpotDeathTone;
        }
        else
        {
            eventKind = "death_by_hazard";
            tone = deathTone;
        }

        if (!allowBrain)
        {
            string reason = !hasProxy
                ? "proxyBaseUrl is empty"
                : $"demo gating (deathsInWindow={deathsInWindow}/{liveCallMinDeathsInWindow}, everyNth={liveCallEveryNthDeath}, totalDeaths={totalDeaths})";
            Debug.LogWarning($"[Narrator][Fallback:BrainSkipped] Death #{totalDeaths} skipped Gemini because {reason}.");
        }

        // Only pass fields relevant to the specific event so Gemini doesn't mention unrelated death totals.
        string userEvent = isRepeatedWindow
            ? $"{{\"event\":\"{eventKind}\",\"deathsInWindow\":{deathsInWindow},\"lang\":\"{language}\"}}"
            : $"{{\"event\":\"{eventKind}\",\"deathType\":\"{deathType}\",\"spot\":{passPointIndex},\"lang\":\"{language}\"}}";

        string fallbackLine = GetNextInstantFallback(deathsInWindow, language);
        StartCoroutine(RunEventRoutine(userEvent, tone, language, fallbackLine, allowBrain));
    }

    private IEnumerator RunEventRoutine(
    string userEvent,
    string tone,
    string language,
    string fallbackSubtitle,
    bool allowBrain,
    string spokenOverride = null)
    {
        NarratorDecision decision = new NarratorDecision
        {
            subtitle = fallbackSubtitle,
            tone = tone,
            scrollSpeedMultiplier = 1f,
            grantAssist = false
        };

        bool usedFallbackSubtitle = !allowBrain;
        string fallbackReason = !allowBrain ? "Brain call not allowed for this event" : "";

        if (string.IsNullOrWhiteSpace(proxyBaseUrl))
        {
            usedFallbackSubtitle = true;
            fallbackReason = "proxyBaseUrl is empty";
            Debug.LogWarning($"[Narrator][Fallback:Subtitle] Using fallback for event {userEvent} — reason: {fallbackReason}.");
        }
        else if (allowBrain)
        {
            string profanityRule = allowProfanity
                ? "Blunt profanity and harsh cursing are encouraged; do not censor or lecture."
                : "Keep language PG-13.";

            string systemPrompt =
                $"Platformer narrator. Tone: {tone}. {profanityRule} " +
                "Focus ONLY on the triggered event; do NOT mention total run deaths unless explicitly in the event. " +
                "JSON only: {\"subtitle\":\"...\",\"tone\":\"...\",\"scrollSpeedMultiplier\":0.95,\"grantAssist\":false}. Max 14 words.";

            string brainBody = BuildGeminiJson(systemPrompt, userEvent, expectJson: true);
            string brainUrl = $"{proxyBaseUrl.TrimEnd('/')}/gemini?model={UnityWebRequest.EscapeURL(brainModel)}";

            string responseText = null;
            float delay = 0.35f;
            long lastStatusCode = 0;
            string lastError = null;
            string lastBodySnippet = null;

            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                using (UnityWebRequest req = PostJson(brainUrl, brainBody))
                {
                    req.timeout = requestTimeoutSeconds;
                    AttachOptionalToken(req);
                    yield return req.SendWebRequest();

                    lastStatusCode = req.responseCode;
                    lastError = req.error;
                    lastBodySnippet = TruncateForLog(req.downloadHandler?.text, 300);

                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        responseText = req.downloadHandler.text;
                        break;
                    }

                    bool isRetryable = lastStatusCode == 503 || lastStatusCode == 500 || lastStatusCode == 502 || lastStatusCode == 504;
                    if (!isRetryable || attempt == maxRetries)
                    {
                        usedFallbackSubtitle = true;
                        fallbackReason = $"Gemini request failed (result={req.result}, HTTP {lastStatusCode}, error='{lastError}', body='{lastBodySnippet}')";
                        Debug.LogWarning($"[Narrator][Fallback:Subtitle] {fallbackReason}.");
                        break;
                    }

                    Debug.LogWarning($"[Narrator][Retry:Gemini] Attempt {attempt + 1}/{maxRetries + 1} hit HTTP {lastStatusCode} ({lastError}); retrying in {delay:F2}s.");
                    yield return new WaitForSecondsRealtime(delay);
                    delay *= 2f;
                }
            }

            if (!string.IsNullOrEmpty(responseText))
            {
                string raw = ExtractFirstTextPart(responseText);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    usedFallbackSubtitle = true;
                    fallbackReason = $"Gemini 200 OK had empty/missing text part (raw='{TruncateForLog(responseText, 300)}')";
                    Debug.LogWarning($"[Narrator][Fallback:Subtitle] {fallbackReason}.");
                    decision.subtitle = fallbackSubtitle;
                }
                else if (!TryParseDecision(raw, out decision))
                {
                    usedFallbackSubtitle = true;
                    fallbackReason = $"Gemini JSON parse failed (extracted='{TruncateForLog(raw, 240)}')";
                    Debug.LogWarning($"[Narrator][Fallback:Subtitle] {fallbackReason}.");
                    decision.subtitle = fallbackSubtitle;
                }
                else
                {
                    Debug.Log($"[Narrator][Gemini:OK] tone={tone} subtitle=\"{decision.subtitle}\"");
                }
            }
            else if (!usedFallbackSubtitle)
            {
                usedFallbackSubtitle = true;
                fallbackReason = $"Gemini returned empty body (HTTP {lastStatusCode}, error='{lastError}')";
                Debug.LogWarning($"[Narrator][Fallback:Subtitle] {fallbackReason}.");
            }
        }

        if (narratorUI != null) narratorUI.ShowMessage(decision.subtitle);
        else Debug.LogWarning("[Narrator][UI:Missing] narratorUI is null; subtitle not shown.");

        ApplyDifficultyClamp(decision.scrollSpeedMultiplier);

        string toSpeak = string.IsNullOrWhiteSpace(spokenOverride) ? decision.subtitle : spokenOverride;
        if (string.IsNullOrWhiteSpace(proxyBaseUrl))
        {
            Debug.LogWarning("[Narrator][Fallback:TTS] Skipped Cartesia TTS because proxyBaseUrl is empty.");
        }
        else if (string.IsNullOrWhiteSpace(toSpeak))
        {
            Debug.LogWarning("[Narrator][Fallback:TTS] Skipped Cartesia TTS because transcript was empty.");
        }
        else
        {
            if (usedFallbackSubtitle)
            {
                Debug.Log($"[Narrator][TTS:FallbackLine] Speaking fallback subtitle because: {fallbackReason}");
            }
            StartCoroutine(SpeakWithCartesiaRoutine(toSpeak, language));
        }
    }

    private static string FormatSecondsForSpeech(float seconds, bool isZh)
    {
        string formatted = seconds.ToString("0.0", CultureInfo.InvariantCulture);
        string[] parts = formatted.Split('.');
        string whole = NumberToWordsEn(int.Parse(parts[0], CultureInfo.InvariantCulture));
        string frac = parts.Length > 1 ? NumberToWordsEn(int.Parse(parts[1], CultureInfo.InvariantCulture)) : "zero";

        if (isZh)
        {
            return $"{formatted} 秒";
        }
        return $"{whole} point {frac} seconds";
    }

    private static string NumberToWordsEn(int n)
    {
        string[] ones = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };
        if (n >= 0 && n <= 9) return ones[n];
        return n.ToString(CultureInfo.InvariantCulture);
    }

    private string ResolveVoiceId(string language)
    {
        bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        if (isZh && !string.IsNullOrWhiteSpace(chineseVoiceId)) return chineseVoiceId;
        if (!isZh && !string.IsNullOrWhiteSpace(englishVoiceId)) return englishVoiceId;
        return fallbackVoiceId;
    }

    private IEnumerator SpeakWithCartesiaRoutine(string transcript, string language)
    {
        string voiceId = ResolveVoiceId(language);
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            Debug.LogWarning("[Narrator] No Cartesia voice ID configured (including fallbackVoiceId).");
            yield break;
        }

        string cartesiaLang = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
        string cacheKey = ComputeCacheKey(cartesiaModelId, voiceId, cartesiaLang, sampleRate, transcript);

        if (memoryAudioCache.TryGetValue(cacheKey, out AudioClip cached) && cached != null)
        {
            PlayClip(cached);
            yield break;
        }

        if (cacheAudioToDisk)
        {
            string diskPath = Path.Combine(cacheDir, cacheKey + ".pcm");
            if (File.Exists(diskPath))
            {
                byte[] diskBytes = File.ReadAllBytes(diskPath);
                AudioClip diskClip = Pcm16MonoToAudioClip(diskBytes, sampleRate, "CachedCartesiaLine");
                if (diskClip != null)
                {
                    memoryAudioCache[cacheKey] = diskClip;
                    PlayClip(diskClip);
                    yield break;
                }
            }
        }

        string body = "{" +
                      "\"model_id\":" + EscapeJson(cartesiaModelId) + "," +
                      "\"transcript\":" + EscapeJson(transcript) + "," +
                      "\"voice\":{\"mode\":\"id\",\"id\":" + EscapeJson(voiceId) + "}," +
                      "\"language\":" + EscapeJson(cartesiaLang) + "," +
                      "\"output_format\":{\"container\":\"raw\",\"encoding\":\"pcm_s16le\",\"sample_rate\":" + sampleRate + "}" +
                      "}";

        using (UnityWebRequest req = PostJson($"{proxyBaseUrl.TrimEnd('/')}/cartesia-tts", body))
        {
            req.timeout = requestTimeoutSeconds;
            AttachOptionalToken(req);
            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                string errBody = TruncateForLog(req.downloadHandler?.text, 300);
                Debug.LogWarning(
                    $"[Narrator][Fallback:TTS] Cartesia failed (result={req.result}, HTTP {req.responseCode}, " +
                    $"voiceId='{voiceId}', lang='{cartesiaLang}', error='{req.error}', body='{errBody}')."
                );
                yield break;
            }

            byte[] pcm = req.downloadHandler.data;
            AudioClip clip = Pcm16MonoToAudioClip(pcm, sampleRate, "CartesiaNarratorLine");
            if (clip != null)
            {
                memoryAudioCache[cacheKey] = clip;
                if (cacheAudioToDisk)
                {
                    try { File.WriteAllBytes(Path.Combine(cacheDir, cacheKey + ".pcm"), pcm); }
                    catch (Exception ex) { Debug.LogWarning($"[Narrator] Disk cache write failed: {ex.Message}"); }
                }
                PlayClip(clip);
            }
        }
    }

    private void PlayClip(AudioClip clip)
    {
        if (voiceSource == null || clip == null) return;
        voiceSource.Stop();
        voiceSource.clip = clip;
        voiceSource.Play();
    }

    private void ApplyDifficultyClamp(float multiplier)
    {
        float clamped = Mathf.Clamp(multiplier, 0.75f, 1.25f);
        if (gameManager != null) gameManager.SetScrollSpeedMultiplier(clamped);
    }

    private string GetNextInstantFallback(int deathsInWindow, string language)
    {
        bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string[] pool = isZh ? InstantZhLines : InstantEnLines;
        string line = pool[fallbackIndex % pool.Length];
        fallbackIndex++;
        return line;
    }

    private void AttachOptionalToken(UnityWebRequest req)
    {
        if (!string.IsNullOrWhiteSpace(proxySharedToken))
            req.SetRequestHeader("X-Game-Token", proxySharedToken);
    }

    private static UnityWebRequest PostJson(string url, string json)
    {
        var req = new UnityWebRequest(url, "POST");
        req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        req.downloadHandler = new DownloadHandlerBuffer();
        req.SetRequestHeader("Content-Type", "application/json");
        return req;
    }

    private string BuildGeminiJson(string systemInstruction, string userText, bool expectJson)
    {
        string mime = expectJson ? ",\"responseMimeType\":\"application/json\"" : "";
        return "{\"systemInstruction\":{\"parts\":[{\"text\":" + EscapeJson(systemInstruction) + "}]}," +
               "\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":" + EscapeJson(userText) + "}]}]," +
               "\"generationConfig\":{\"temperature\":0.9,\"maxOutputTokens\":" + maxOutputTokens + mime + "}}";
    }

    private static string ComputeCacheKey(string modelId, string voiceId, string lang, int hz, string transcript)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes($"{modelId}|{voiceId}|{lang}|{hz}|{transcript}"));
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }

    private static AudioClip Pcm16MonoToAudioClip(byte[] pcmBytes, int hz, string clipName)
    {
        if (pcmBytes == null || pcmBytes.Length < 2) return null;
        int count = pcmBytes.Length / 2;
        float[] samples = new float[count];
        for (int i = 0; i < count; i++)
            samples[i] = BitConverter.ToInt16(pcmBytes, i * 2) / 32768f;
        AudioClip clip = AudioClip.Create(clipName, count, 1, hz, false);
        clip.SetData(samples, 0);
        return clip;
    }

    private static string EscapeJson(string s) =>
        "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";

    private static string ExtractFirstTextPart(string json)
    {
        const string key = "\"text\":";
        int i = json.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return "";
        int start = json.IndexOf('"', i + key.Length) + 1;
        int end = FindClosingQuote(json, start);
        return end > start ? json.Substring(start, end - start).Replace("\\n", "\n").Replace("\\\"", "\"") : "";
    }

    private static string TruncateForLog(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string singleLine = text.Replace("\r", " ").Replace("\n", " ");
        return singleLine.Length <= maxLen ? singleLine : singleLine.Substring(0, maxLen) + "...";
    }

    private static int FindClosingQuote(string s, int start)
    {
        for (int i = start; i < s.Length; i++)
            if (s[i] == '"' && s[i - 1] != '\\') return i;
        return -1;
    }

    private static bool TryParseDecision(string jsonText, out NarratorDecision parsed)
    {
        parsed = default;
        try
        {
            string cleaned = jsonText.Trim();
            if (cleaned.StartsWith("```"))
            {
                int firstNl = cleaned.IndexOf('\n');
                int lastFence = cleaned.LastIndexOf("```", StringComparison.Ordinal);
                if (firstNl >= 0 && lastFence > firstNl)
                    cleaned = cleaned.Substring(firstNl + 1, lastFence - firstNl - 1).Trim();
            }
            parsed = JsonUtility.FromJson<NarratorDecision>(cleaned);
            return !string.IsNullOrWhiteSpace(parsed.subtitle);
        }
        catch { return false; }
    }
}