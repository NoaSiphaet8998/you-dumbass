using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

public class LevelChainController : MonoBehaviour
{
    private struct RendererAlphaEntry
    {
        public SpriteRenderer renderer;
        public float baseAlpha;
    }

    private struct TilemapAlphaEntry
    {
        public Tilemap tilemap;
        public float baseAlpha;
    }

    [Header("Scene Names by Next Difficulty")]
    [SerializeField] private string easyLevelScene = "Level_Easy";
    [SerializeField] private string normalLevelScene = "Level_Normal";
    [SerializeField] private string hardLevelScene = "Level_Hard";

    [Header("Overlay Crossfade")]
    [SerializeField] private float crossfadeDuration = 0.8f;
    [Tooltip("Keep incoming roots at the same world position as the outgoing scene so they overlay directly.")]
    [SerializeField] private Vector3 incomingRootOffset = Vector3.zero;
    [Tooltip("Optional: disable colliders on the outgoing scene during the crossfade so the player doesn't snag on old geometry.")]
    [SerializeField] private bool disableOutgoingCollidersDuringFade = true;

    [Header("Player Handoff")]
    [SerializeField] private bool handoffPlayerOnLoad = true;
    [SerializeField] private bool copyPlayerVelocity = true;

    [Header("References")]
    [SerializeField] private PerformanceScoreCalculator scoreCalculator;

    private Scene activeLevelScene;
    private bool isTransitioning;

    private void Awake()
    {
        if (scoreCalculator == null)
            scoreCalculator = GetComponent<PerformanceScoreCalculator>();
    }

    private void Start()
    {
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (!s.IsValid() || !s.isLoaded) continue;

            bool isRigOnlyScene = true;
            foreach (GameObject root in s.GetRootGameObjects())
            {
                if (root.GetComponent<PersistentRunRig>() == null)
                {
                    isRigOnlyScene = false;
                    break;
                }
            }

            if (!isRigOnlyScene)
            {
                activeLevelScene = s;
                break;
            }
        }
    }

    public void LoadNextLevelFromPerformance(
        int deaths,
        int easySpotDeaths,
        float sectionTime,
        float minTargetTime,
        float maxTargetTime,
        Scene sourceLevelScene = default)
    {
        if (isTransitioning) return;

        if (sourceLevelScene.IsValid())
            activeLevelScene = sourceLevelScene;

        PerformanceScoreCalculator.DifficultyTier nextTier = scoreCalculator != null
            ? scoreCalculator.EvaluateAndAdjustDifficulty(deaths, easySpotDeaths, sectionTime, minTargetTime, maxTargetTime)
            : PerformanceScoreCalculator.DifficultyTier.Normal;

        string targetScene = nextTier switch
        {
            PerformanceScoreCalculator.DifficultyTier.Easy => easyLevelScene,
            PerformanceScoreCalculator.DifficultyTier.Hard => hardLevelScene,
            _ => normalLevelScene
        };

        StartCoroutine(LoadAdditiveOverlayCrossfadeRoutine(targetScene));
    }

    private IEnumerator LoadAdditiveOverlayCrossfadeRoutine(string targetSceneName)
    {
        isTransitioning = true;

        Scene previousScene = activeLevelScene;
        var existingHandles = new HashSet<int>();
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s.IsValid()) existingHandles.Add(s.handle);
        }

        List<RendererAlphaEntry> outgoingRenderers = CollectSceneRenderers(previousScene);
        List<TilemapAlphaEntry> outgoingTilemaps = CollectSceneTilemaps(previousScene);
        List<Collider2D> outgoingColliders = disableOutgoingCollidersDuringFade
            ? CollectSceneColliders(previousScene)
            : null;

        PlayerPlatformerController outgoingPlayer = FindScenePlayer(previousScene);

        if (outgoingColliders != null)
        {
            foreach (Collider2D col in outgoingColliders)
            {
                if (col != null) col.enabled = false;
            }
        }

        AsyncOperation loadOp = SceneManager.LoadSceneAsync(targetSceneName, LoadSceneMode.Additive);
        if (loadOp == null)
        {
            RestoreColliders(outgoingColliders);
            isTransitioning = false;
            yield break;
        }

        while (!loadOp.isDone) yield return null;

        Scene newlyLoadedScene = default;
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s.IsValid() && s.isLoaded && s.name == targetSceneName && !existingHandles.Contains(s.handle))
            {
                newlyLoadedScene = s;
                break;
            }
        }

        List<RendererAlphaEntry> incomingRenderers = new List<RendererAlphaEntry>();
        List<TilemapAlphaEntry> incomingTilemaps = new List<TilemapAlphaEntry>();

        if (newlyLoadedScene.IsValid())
        {
            foreach (GameObject root in newlyLoadedScene.GetRootGameObjects())
            {
                if (IsPersistentRig(root))
                    continue;

                root.transform.position += incomingRootOffset;
            }

            if (handoffPlayerOnLoad)
            {
                PlayerPlatformerController incomingPlayer = FindScenePlayer(newlyLoadedScene);
                HandoffPlayer(outgoingPlayer, incomingPlayer);
            }

            incomingRenderers = CollectSceneRenderers(newlyLoadedScene);
            incomingTilemaps = CollectSceneTilemaps(newlyLoadedScene);

            SetRendererAlpha(incomingRenderers, 0f);
            SetTilemapAlpha(incomingTilemaps, 0f);
            activeLevelScene = newlyLoadedScene;
        }

        float duration = Mathf.Max(0.01f, crossfadeDuration);
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);

            ApplyCrossfadeStep(outgoingRenderers, 1f - t);
            ApplyTilemapFadeStep(outgoingTilemaps, 1f - t);

            ApplyCrossfadeStep(incomingRenderers, t);
            ApplyTilemapFadeStep(incomingTilemaps, t);

            yield return null;
        }

        ApplyCrossfadeStep(outgoingRenderers, 0f);
        ApplyTilemapFadeStep(outgoingTilemaps, 0f);

        ApplyCrossfadeStep(incomingRenderers, 1f);
        ApplyTilemapFadeStep(incomingTilemaps, 1f);

        if (previousScene.IsValid() && previousScene.isLoaded &&
            previousScene.handle != activeLevelScene.handle && SceneManager.sceneCount > 1)
        {
            yield return SceneManager.UnloadSceneAsync(previousScene);
        }

        isTransitioning = false;
    }

    private static bool IsPersistentRig(GameObject obj)
    {
        return obj.GetComponent<PersistentRunRig>() != null || obj.CompareTag("PersistentRunRig");
    }

    private static PlayerPlatformerController FindScenePlayer(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded) return null;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (IsPersistentRig(root)) continue;

            PlayerPlatformerController player = root.GetComponentInChildren<PlayerPlatformerController>(true);
            if (player != null) return player;
        }
        return null;
    }

    private void HandoffPlayer(PlayerPlatformerController oldPlayer, PlayerPlatformerController newPlayer)
    {
        if (oldPlayer == null || newPlayer == null) return;

        Transform oldTf = oldPlayer.transform;
        Transform newTf = newPlayer.transform;

        Rigidbody2D oldRb = oldPlayer.GetComponent<Rigidbody2D>();
        Rigidbody2D newRb = newPlayer.GetComponent<Rigidbody2D>();

        newTf.position = oldTf.position;
        newTf.rotation = oldTf.rotation;
        newTf.localScale = oldTf.localScale;

        if (!newPlayer.gameObject.activeSelf)
            newPlayer.gameObject.SetActive(true);

        if (copyPlayerVelocity && oldRb != null && newRb != null)
        {
            newRb.linearVelocity = oldRb.linearVelocity;
            newRb.angularVelocity = oldRb.angularVelocity;
        }

        if (oldRb != null)
        {
            oldRb.linearVelocity = Vector2.zero;
            oldRb.angularVelocity = 0f;
            oldRb.simulated = false;
        }

        oldPlayer.gameObject.SetActive(false);
    }

    private static List<RendererAlphaEntry> CollectSceneRenderers(Scene scene)
    {
        var list = new List<RendererAlphaEntry>();
        if (!scene.IsValid() || !scene.isLoaded) return list;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (IsPersistentRig(root))
                continue;

            SpriteRenderer[] renderers = root.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                SpriteRenderer sr = renderers[i];
                if (sr == null) continue;
                list.Add(new RendererAlphaEntry
                {
                    renderer = sr,
                    baseAlpha = sr.color.a
                });
            }
        }
        return list;
    }

    private static List<TilemapAlphaEntry> CollectSceneTilemaps(Scene scene)
    {
        var list = new List<TilemapAlphaEntry>();
        if (!scene.IsValid() || !scene.isLoaded) return list;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (IsPersistentRig(root))
                continue;

            Tilemap[] tilemaps = root.GetComponentsInChildren<Tilemap>(true);
            for (int i = 0; i < tilemaps.Length; i++)
            {
                Tilemap tm = tilemaps[i];
                if (tm == null) continue;
                list.Add(new TilemapAlphaEntry
                {
                    tilemap = tm,
                    baseAlpha = tm.color.a
                });
            }
        }
        return list;
    }

    private static List<Collider2D> CollectSceneColliders(Scene scene)
    {
        var list = new List<Collider2D>();
        if (!scene.IsValid() || !scene.isLoaded) return list;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (IsPersistentRig(root))
                continue;

            list.AddRange(root.GetComponentsInChildren<Collider2D>(true));
        }
        return list;
    }

    private static void RestoreColliders(List<Collider2D> colliders)
    {
        if (colliders == null) return;
        foreach (Collider2D col in colliders)
        {
            if (col != null) col.enabled = true;
        }
    }

    private static void SetRendererAlpha(List<RendererAlphaEntry> entries, float factor)
    {
        ApplyCrossfadeStep(entries, factor);
    }

    private static void ApplyCrossfadeStep(List<RendererAlphaEntry> entries, float factor)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            SpriteRenderer sr = entries[i].renderer;
            if (sr == null) continue;
            Color c = sr.color;
            c.a = entries[i].baseAlpha * factor;
            sr.color = c;
        }
    }

    private static void SetTilemapAlpha(List<TilemapAlphaEntry> entries, float factor)
    {
        ApplyTilemapFadeStep(entries, factor);
    }

    private static void ApplyTilemapFadeStep(List<TilemapAlphaEntry> entries, float factor)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            Tilemap tm = entries[i].tilemap;
            if (tm == null) continue;
            Color c = tm.color;
            c.a = entries[i].baseAlpha * factor;
            tm.color = c;
        }
    }
}