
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
        narratorText.text = message;

        if (useTypewriter)
        {
            StartCoroutine(TypeMessage());
        }
        else
        {
            narratorText.maxVisibleCharacters = int.MaxValue;
        }
    }

    private IEnumerator TypeMessage()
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

    public void HideMessage()
    {
        StopAllCoroutines();
        narratorBox.SetActive(false);
    }
}
