
using System.Collections;
using UnityEngine;
using TMPro;

public class NarratorUI : MonoBehaviour
{
    [Header("UI References")]
    [SerializeField] private GameObject narratorBox;
    [SerializeField] private TMP_Text narratorText;

    [Header("Text Settings")]
    [SerializeField] private bool useTypewriter = true;
    [SerializeField] private float typingSpeed = 0.03f;

    [Header("Auto Fade Settings")]
    [SerializeField] private bool autoFade = true;
    [SerializeField] private float displayDuration = 4f;
    [SerializeField] private float fadeDuration = 0.5f;

    [Header("Testing")]
    [SerializeField] private bool showTestMessage = true;

    void Start()
    {
        if (showTestMessage)
        {
            ShowMessage("Welcome, human. Let's see what you are capable of.");
        }
        else
        {
            HideMessage();
        }
    }

    public void ShowMessage(string message)
    {
        StopAllCoroutines();

        narratorBox.SetActive(true);
        narratorText.alpha = 1f;
        narratorText.text = message;

        StartCoroutine(DisplayMessage());
    }

    private IEnumerator DisplayMessage()
    {
        // Typewriter animation
        if (useTypewriter)
        {
            narratorText.maxVisibleCharacters = 0;
            narratorText.ForceMeshUpdate();

            int totalCharacters = narratorText.textInfo.characterCount;

            for (int i = 1; i <= totalCharacters; i++)
            {
                narratorText.maxVisibleCharacters = i;

                yield return new WaitForSecondsRealtime(typingSpeed);
            }
        }
        else
        {
            narratorText.maxVisibleCharacters = int.MaxValue;
        }

        // Automatic fade out
        if (autoFade)
        {
            yield return new WaitForSecondsRealtime(displayDuration);

            float elapsedTime = 0f;

            while (elapsedTime < fadeDuration)
            {
                elapsedTime += Time.unscaledDeltaTime;

                narratorText.alpha = Mathf.Lerp(
                    1f, 0f, elapsedTime / fadeDuration
                );

                yield return null;
            }

            narratorText.alpha = 0f;
        }
    }

    public void HideMessage()
    {
        StopAllCoroutines();
        narratorText.alpha = 0f;
    }
}
