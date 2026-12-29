using UnityEngine;

[DisallowMultipleComponent]
public class PersistentRunRig : MonoBehaviour
{
    public static PersistentRunRig Instance { get; private set; }

    [SerializeField] private string rigTag = "PersistentRunRig";

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        if (!string.IsNullOrEmpty(rigTag))
        {
            gameObject.tag = rigTag;
        }

        DontDestroyOnLoad(gameObject);
    }
}