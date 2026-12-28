using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public class GeminiNarratorClient : MonoBehaviour
{
    [Header("Proxy Settings")]
    [Tooltip("Your deployed Cloudflare Worker URL, e.g. https://my-narrator.my-sub.workers.dev")]
    [SerializeField] private string proxyBaseUrl;
    [Tooltip("Optional shared secret if your Worker checks GAME_TOKEN")]
    [SerializeField] private string proxySharedToken;
    [SerializeField] private bool warmUpOnStart = true;
    [SerializeField] private int requestTimeoutSeconds = 5;

    [Header("Gemini Brain")]
    [SerializeField] private string brainModel = "gemini-3.5-flash-lite";
    [SerializeField] private int maxOutputTokens = 80;

    [Header("Latency & Demo Gating")]
    [Tooltip("Skip live Gemini calls until deathsInWindow reaches this value (0 = always try)")]
    [SerializeField] private int liveCallMinDeathsInWindow = 2;
    [Tooltip("Also allow live Gemini calls every Nth total death (0 = disabled)")]
    [SerializeField] private int liveCallEveryNthDeath = 4;
    [SerializeField] private bool cacheAudioToDisk = true;

    [Header("Cartesia Voice")]
    [SerializeField] private string cartesiaModelId = "sonic-3.6";
    [SerializeField] private string cartesiaVoiceId = "6ccbfb76-1fc6-48f7-b71d-91ac6298247b";
    [SerializeField] private int sampleRate = 24000;

    [Header("Unity Outputs")]
    [SerializeField] private AudioSource voiceSource;
    [SerializeField] private NarratorUI narratorUI;
    [SerializeField] private GameManager gameManager;
    [SerializeField] private float requestCooldownSeconds = 8f;
    [SerializeField] private int maxRetries = 0;

    private int fallbackIndex = 0;
    private bool hasWarmedUp = false;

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
    private float nextAllowedTime;
    private string cacheDir;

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
        if (cacheAudioToDisk && !Directory.Exists(cacheDir))
        {
            Directory.CreateDirectory(cacheDir);
        }

        if (narratorUI == null)
        {
            Debug.LogWarning("[Narrator] narratorUI is not assigned in the Inspector; subtitles will not display.");
        }
    }

    private void Start()
    {
        if (warmUpOnStart)
        {
            WarmUpProxy();
        }
    }

    public void WarmUpProxy()
    {
        if (hasWarmedUp) return;
        if (string.IsNullOrWhiteSpace(proxyBaseUrl))
        {
            Debug.LogWarning("[Narrator] Cannot warm up proxy: proxyBaseUrl is empty.");
            return;
        }

        hasWarmedUp = true;
        Debug.Log("[Narrator] Sending warm-up ping to proxy...");
        StartCoroutine(WarmUpProxyRoutine());
    }

    public void OnPlayerDied(int totalDeaths, int passPointIndex, int deathsInWindow, string language = "en")
    {
        if (Time.unscaledTime < nextAllowedTime)
        {
            Debug.Log($"[Narrator] Cooldown active ({nextAllowedTime - Time.unscaledTime:F1}s left); skipping death narration.");
            return;
        }

        nextAllowedTime = Time.unscaledTime + requestCooldownSeconds;
        Debug.Log($"[Narrator] Starting turn | deaths={totalDeaths}, spot={passPointIndex}, window={deathsInWindow}, lang={language}");
        StartCoroutine(RunNarratorTurnRoutine(totalDeaths, passPointIndex, deathsInWindow, language));
    }

    private IEnumerator WarmUpProxyRoutine()
    {
        string pingUrl = $"{proxyBaseUrl.TrimEnd('/')}/ping";
        using (UnityWebRequest req = UnityWebRequest.Get(pingUrl))
        {
            req.timeout = requestTimeoutSeconds;
            AttachOptionalToken(req);
            yield return req.SendWebRequest();

            if (req.result == UnityWebRequest.Result.Success)
            {
                Debug.Log($"[Narrator] Proxy warm-up OK (HTTP {req.responseCode}).");
            }
            else
            {
                Debug.LogWarning($"[Narrator] Proxy warm-up failed: {req.error} (HTTP {req.responseCode}).");
            }
        }
    }

    private IEnumerator RunNarratorTurnRoutine(int totalDeaths, int passPointIndex, int deathsInWindow, string language)
    {
        bool hasProxy = !string.IsNullOrWhiteSpace(proxyBaseUrl);
        bool meetsWindow = liveCallMinDeathsInWindow <= 0 || deathsInWindow >= liveCallMinDeathsInWindow;
        bool meetsCadence = liveCallEveryNthDeath > 0 && totalDeaths > 0 && totalDeaths % liveCallEveryNthDeath == 0;
        bool shouldCallBrain = hasProxy && (meetsWindow || meetsCadence);

        NarratorDecision decision;

        if (!shouldCallBrain)
        {
            string reason = !hasProxy
                ? "proxyBaseUrl is empty"
                : $"gated by demo rules (window={deathsInWindow}/{liveCallMinDeathsInWindow}, deaths={totalDeaths}, every={liveCallEveryNthDeath})";
            Debug.LogWarning($"[Narrator] Using fallback because {reason}.");
            decision = GetNextFallback(deathsInWindow, language);
        }
        else
        {
            string systemPrompt =
                "Short platformer narrator. JSON only: " +
                "{\"subtitle\":\"...\",\"tone\":\"mocking|encouraging|insult\",\"scrollSpeedMultiplier\":0.95,\"grantAssist\":false}. " +
                "Max 12 words. Match language.";

            string userEvent =
                $"{{\"deaths\":{totalDeaths},\"spot\":{passPointIndex},\"window\":{deathsInWindow},\"lang\":\"{language}\"}}";

            string brainBody = BuildGeminiJson(systemPrompt, userEvent, expectJson: true);
            string brainUrl = BuildGeminiUrl(brainModel);

            string responseText = null;
            float delay = 0.35f;

            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                using (UnityWebRequest req = PostJson(brainUrl, brainBody))
                {
                    req.timeout = requestTimeoutSeconds;
                    AttachOptionalToken(req);
                    Debug.Log($"[Narrator] Calling Gemini ({brainModel}), attempt {attempt + 1}/{maxRetries + 1}...");
                    yield return req.SendWebRequest();

                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        responseText = req.downloadHandler.text;
                        Debug.Log($"[Narrator] Gemini responded (HTTP {req.responseCode}).");
                        break;
                    }

                    long code = req.responseCode;
                    bool isRetryable = code == 503 || code == 500 || code == 502 || code == 504;
                    if (!isRetryable || attempt == maxRetries)
                    {
                        Debug.LogWarning($"[Narrator] Gemini failed ({req.error} | HTTP {code}); no more retries.");
                        break;
                    }

                    Debug.LogWarning($"[Narrator] Transient Gemini error (HTTP {code}); retrying in {delay:F2}s...");
                    yield return new WaitForSecondsRealtime(delay + UnityEngine.Random.Range(0f, 0.15f));
                    delay *= 2f;
                }
            }

            if (!string.IsNullOrEmpty(responseText))
            {
                string rawText = ExtractFirstTextPart(responseText);
                if (string.IsNullOrWhiteSpace(rawText))
                {
                    Debug.LogWarning("[Narrator] Using fallback because Gemini response contained no text part.");
                    decision = GetNextFallback(deathsInWindow, language);
                }
                else if (!TryParseDecision(rawText, out decision))
                {
                    Debug.LogWarning("[Narrator] Using fallback because Gemini JSON could not be parsed.");
                    decision = GetNextFallback(deathsInWindow, language);
                }
            }
            else
            {
                Debug.LogWarning("[Narrator] Using fallback because Gemini returned no response body.");
                decision = GetNextFallback(deathsInWindow, language);
            }
        }

        // Update UI & difficulty immediately without blocking on TTS
        if (narratorUI != null)
        {
            narratorUI.ShowMessage(decision.subtitle);
        }
        else
        {
            Debug.LogWarning("[Narrator] Skipped UI display because narratorUI is null.");
        }

        ApplyDifficultyClamp(decision.scrollSpeedMultiplier);

        if (string.IsNullOrWhiteSpace(decision.subtitle))
        {
            Debug.LogWarning("[Narrator] Skipped TTS because subtitle was empty.");
        }
        else if (!hasProxy)
        {
            Debug.LogWarning("[Narrator] Skipped TTS because proxyBaseUrl is empty.");
        }
        else
        {
            StartCoroutine(SpeakWithCartesiaRoutine(decision.subtitle, language));
        }
    }

    private NarratorDecision GetNextFallback(int deathsInWindow, string language)
    {
        bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string[] pool = isZh ? InstantZhLines : InstantEnLines;
        int slot = fallbackIndex % pool.Length;
        fallbackIndex++;

        return BuildInstantFallback(deathsInWindow, language, slot);
    }

    private static NarratorDecision BuildInstantFallback(int deathsInWindow, string language, int slot)
    {
        bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string[] pool = isZh ? InstantZhLines : InstantEnLines;

        return new NarratorDecision
        {
            subtitle = pool[slot],
            tone = deathsInWindow >= 3 ? "mocking" : "encouraging",
            scrollSpeedMultiplier = deathsInWindow >= 3 ? 0.92f : 1.0f,
            grantAssist = deathsInWindow >= 5
        };
    }

    private IEnumerator SpeakWithCartesiaRoutine(string transcript, string language)
    {
        if (string.IsNullOrWhiteSpace(cartesiaVoiceId))
        {
            Debug.LogWarning("[Narrator] Skipped Cartesia TTS because cartesiaVoiceId is missing.");
            yield break;
        }

        string cartesiaLang = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
        string cacheKey = ComputeCacheKey(cartesiaModelId, cartesiaVoiceId, cartesiaLang, sampleRate, transcript);

        // 1. Memory cache (instant)
        if (memoryAudioCache.TryGetValue(cacheKey, out AudioClip cachedClip) && cachedClip != null)
        {
            Debug.Log("[Narrator] TTS memory cache HIT.");
            PlayClip(cachedClip);
            yield break;
        }

        // 2. Disk cache (survives restarts)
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
                    Debug.Log("[Narrator] TTS disk cache HIT.");
                    PlayClip(diskClip);
                    yield break;
                }
            }
        }

        // 3. Network TTS
        string body =
            "{" +
            "\"model_id\":" + EscapeJson(cartesiaModelId) + "," +
            "\"transcript\":" + EscapeJson(transcript) + "," +
            "\"voice\":{\"mode\":\"id\",\"id\":" + EscapeJson(cartesiaVoiceId) + "}," +
            "\"language\":" + EscapeJson(cartesiaLang) + "," +
            "\"output_format\":{" +
                "\"container\":\"raw\"," +
                "\"encoding\":\"pcm_s16le\"," +
                $"\"sample_rate\":{sampleRate}" +
            "}" +
            "}";

        string ttsUrl = $"{proxyBaseUrl.TrimEnd('/')}/cartesia-tts";

        using (UnityWebRequest req = PostJson(ttsUrl, body))
        {
            req.timeout = requestTimeoutSeconds;
            AttachOptionalToken(req);
            Debug.Log("[Narrator] Requesting Cartesia TTS...");
            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"[Narrator] Cartesia TTS failed ({req.error} | HTTP {req.responseCode}).");
                yield break;
            }

            byte[] pcmBytes = req.downloadHandler.data;
            AudioClip clip = Pcm16MonoToAudioClip(pcmBytes, sampleRate, "CartesiaNarratorLine");
            if (clip != null)
            {
                memoryAudioCache[cacheKey] = clip;
                if (cacheAudioToDisk)
                {
                    try { File.WriteAllBytes(Path.Combine(cacheDir, cacheKey + ".pcm"), pcmBytes); }
                    catch (Exception ex) { Debug.LogWarning($"[Narrator] Disk cache write failed: {ex.Message}"); }
                }
                PlayClip(clip);
            }
        }
    }

    private void PlayClip(AudioClip clip)
    {
        if (voiceSource == null)
        {
            Debug.LogWarning("[Narrator] Cannot play TTS clip: voiceSource is null.");
            return;
        }
        if (clip == null)
        {
            Debug.LogWarning("[Narrator] Cannot play TTS clip: AudioClip is null.");
            return;
        }

        voiceSource.Stop();
        voiceSource.clip = clip;
        voiceSource.Play();
        Debug.Log("[Narrator] Playing TTS AudioClip.");
    }

    private void ApplyDifficultyClamp(float multiplier)
    {
        float clamped = Mathf.Clamp(multiplier, 0.75f, 1.25f);
        Debug.Log($"[Narrator] Clamped scrollSpeedMultiplier -> {clamped:F2}");
        if (gameManager != null)
        {
            gameManager.SetScrollSpeedMultiplier(clamped);
        }
    }

    private string BuildGeminiUrl(string model)
    {
        return $"{proxyBaseUrl.TrimEnd('/')}/gemini?model={UnityWebRequest.EscapeURL(model)}";
    }

    private void AttachOptionalToken(UnityWebRequest req)
    {
        if (!string.IsNullOrWhiteSpace(proxySharedToken))
        {
            req.SetRequestHeader("X-Game-Token", proxySharedToken);
        }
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
        return "{" +
               "\"systemInstruction\":{\"parts\":[{\"text\":" + EscapeJson(systemInstruction) + "}]}," +
               "\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":" + EscapeJson(userText) + "}]}]," +
               "\"generationConfig\":{\"temperature\":0.9,\"maxOutputTokens\":" + maxOutputTokens + mime + "}" +
               "}";
    }

    private static string ComputeCacheKey(string modelId, string voiceId, string lang, int hz, string transcript)
    {
        string raw = $"{modelId}|{voiceId}|{lang}|{hz}|{transcript}";
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }

    private static AudioClip Pcm16MonoToAudioClip(byte[] pcmBytes, int hz, string clipName)
    {
        if (pcmBytes == null || pcmBytes.Length < 2) return null;
        int sampleCount = pcmBytes.Length / 2;

        float[] samples = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            short s = BitConverter.ToInt16(pcmBytes, i * 2);
            samples[i] = s / 32768f;
        }

        AudioClip clip = AudioClip.Create(clipName, sampleCount, 1, hz, false);
        clip.SetData(samples, 0);
        return clip;
    }

    private static string EscapeJson(string s)
    {
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
    }

    private static string ExtractFirstTextPart(string json)
    {
        const string key = "\"text\":";
        int i = json.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return "";
        int start = json.IndexOf('"', i + key.Length) + 1;
        int end = FindClosingQuote(json, start);
        return end > start ? json.Substring(start, end - start).Replace("\\n", "\n").Replace("\\\"", "\"") : "";
    }

    private static int FindClosingQuote(string s, int start)
    {
        for (int i = start; i < s.Length; i++)
        {
            if (s[i] == '"' && s[i - 1] != '\\') return i;
        }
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
        catch
        {
            return false;
        }
    }
}