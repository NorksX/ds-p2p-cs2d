using UnityEngine;

/// <summary>Gives each spawn slot its own look, and fades a player who is down.</summary>
[RequireComponent(typeof(SpriteRenderer))]
public class PlayerSkin : MonoBehaviour
{
    [SerializeField] private Sprite[] skins;

    private static readonly Color Down = new Color(0.55f, 0.45f, 0.45f, 0.5f);

    private SpriteRenderer body;
    private PlayerHealth health;

    // Start, not Awake: the spawner sets the slot right after Instantiate.
    private void Start()
    {
        body = GetComponent<SpriteRenderer>();
        health = GetComponent<PlayerHealth>();

        NetworkedPlayer player = GetComponent<NetworkedPlayer>();
        int slot = player != null ? Mathf.Max(0, player.playerPosition) : 0;

        if (skins.Length > 0)
            body.sprite = skins[slot % skins.Length];
    }

    private void Update()
    {
        body.color = health != null && health.IsDead ? Down : Color.white;
    }
}
