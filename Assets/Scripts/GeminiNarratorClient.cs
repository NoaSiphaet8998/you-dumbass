using System;
using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using TMPro;

public class GeminiNarratorClient : MonoBehaviour
{
    [Header("Proxy Settings")]
    [Tooltip("Your deployed Cloudflare Worker URL, e.g. https://my-narrator.my-sub.workers.dev")]
    [SerializeField] private string proxyBaseUrl;
    [Tooltip("Optional shared secret if your Worker checks X-Game-Token")]
    [SerializeField] private string proxySharedToken;

    [Header("Gemini Brain")]
    [SerializeField] private string brainModel = "gemini-3.5-flash-lite";

    [Header("Cartesia Voice")]
    [SerializeField] private string cartesiaModelId = "sonic-3.6";
    [SerializeField] private string cartesiaVoiceId = "6ccbfb76-1fc6-48f7-b71d-91ac6298247b";
    [SerializeField] private int sampleRate = 24000;

    [Header("Unity Outputs")]
    [SerializeField] private AudioSource voiceSource;
    [SerializeField] private TMP_Text subtitleText;
    [SerializeField] private float requestCooldownSeconds = 8f;
    [SerializeField] private int maxRetries = 1;

    private float nextAllowedTime;

    [Serializable]
    public struct NarratorDecision
    {
        public string subtitle;
        public string tone;
        public float scrollSpeedMultiplier;
        public bool grantAssist;
    }

    public void OnPlayerDied(int totalDeaths, int passPointIndex, int deathsInWindow, string language = "en")
    {
        if (Time.unscaledTime < nextAllowedTime) return;
        nextAllowedTime = Time.unscaledTime + requestCooldownSeconds;

        StartCoroutine(RunNarratorTurnRoutine(totalDeaths, passPointIndex, deathsInWindow, language));
    }

    private IEnumerator RunNarratorTurnRoutine(int totalDeaths, int passPointIndex, int deathsInWindow, string language)
    {
        if (string.IsNullOrWhiteSpace(proxyBaseUrl))
        {
            Debug.LogWarning("GeminiNarratorClient: proxyBaseUrl is empty!");
            yield break;
        }

        string systemPrompt =
            "You are a sharp, funny platformer AI narrator. Respond ONLY with valid JSON: " +
            "{\"subtitle\":\"...\",\"tone\":\"mocking|encouraging|insult\",\"scrollSpeedMultiplier\":0.95,\"grantAssist\":false}. " +
            "Keep subtitle under 18 words. Match requested language.";

        string userEvent =
            $"{{\"event\":\"death\",\"totalDeaths\":{totalDeaths},\"passPointIndex\":{passPointIndex}," +
            $"\"deathsInWindow\":{deathsInWindow},\"language\":\"{language}\"}}";

        string brainBody = BuildGeminiJson(systemPrompt, userEvent, expectJson: true);
        string brainUrl = BuildGeminiUrl(brainModel);

        float delay = 0.5f;
        string responseText = null;

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            using (UnityWebRequest req = PostJson(brainUrl, brainBody))
            {
                AttachOptionalToken(req);
                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    responseText = req.downloadHandler.text;
                    break;
                }

                long code = req.responseCode;
                bool isRetryable = code == 503 || code == 500 || code == 502 || code == 504;

                if (!isRetryable || attempt == maxRetries)
                {
                    Debug.LogWarning($"Narrator brain failed: {req.error} | HTTP {code} | {req.downloadHandler.text}");
                    break;
                }

                yield return new WaitForSecondsRealtime(delay + UnityEngine.Random.Range(0f, 0.25f));
                delay *= 2f;
            }
        }

        NarratorDecision decision;
        if (!string.IsNullOrEmpty(responseText))
        {
            string rawText = ExtractFirstTextPart(responseText);
            decision = ParseDecision(rawText);
        }
        else
        {
            decision = new NarratorDecision
            {
                subtitle = deathsInWindow >= 3 ? "Same spot again? Bold strategy." : "Oof. Try not to kiss the wall.",
                tone = "mocking",
                scrollSpeedMultiplier = 0.95f,
                grantAssist = false
            };
        }

        if (subtitleText != null) subtitleText.text = decision.subtitle;
        ApplyDifficultyClamp(decision.scrollSpeedMultiplier);

        if (!string.IsNullOrWhiteSpace(decision.subtitle))
        {
            yield return SpeakWithCartesiaRoutine(decision.subtitle, language);
        }
    }

    private IEnumerator SpeakWithCartesiaRoutine(string transcript, string language)
    {
        if (string.IsNullOrWhiteSpace(cartesiaVoiceId))
        {
            Debug.LogWarning("Cartesia Voice ID is missing.");
            yield break;
        }

        string cartesiaLang = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";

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
            AttachOptionalToken(req);
            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"Cartesia TTS failed: {req.error} | HTTP {req.responseCode} | {req.downloadHandler.text}");
                yield break;
            }

            byte[] pcmBytes = req.downloadHandler.data;
            AudioClip clip = Pcm16MonoToAudioClip(pcmBytes, sampleRate, "CartesiaNarratorLine");

            if (voiceSource != null && clip != null)
            {
                voiceSource.Stop();
                voiceSource.clip = clip;
                voiceSource.Play();
            }
        }
    }

    private void ApplyDifficultyClamp(float multiplier)
    {
        float clamped = Mathf.Clamp(multiplier, 0.75f, 1.25f);
        Debug.Log($"Narrator clamped scrollSpeedMultiplier -> {clamped:F2}");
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

    private static string BuildGeminiJson(string systemInstruction, string userText, bool expectJson)
    {
        string mime = expectJson ? ",\"responseMimeType\":\"application/json\"" : "";
        return "{" +
               "\"systemInstruction\":{\"parts\":[{\"text\":" + EscapeJson(systemInstruction) + "}]}," +
               "\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":" + EscapeJson(userText) + "}]}]," +
               "\"generationConfig\":{\"temperature\":0.9" + mime + "}" +
               "}";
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

    private static NarratorDecision ParseDecision(string jsonText)
    {
        NarratorDecision fallback = new NarratorDecision
        {
            subtitle = "Same spot again? Bold strategy.",
            tone = "mocking",
            scrollSpeedMultiplier = 0.95f,
            grantAssist = false
        };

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
            NarratorDecision parsed = JsonUtility.FromJson<NarratorDecision>(cleaned);
            return string.IsNullOrWhiteSpace(parsed.subtitle) ? fallback : parsed;
        }
        catch
        {
            return fallback;
        }
    }
}