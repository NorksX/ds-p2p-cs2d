using UnityEngine;

/// <summary>A small bar above a wounded zombie; hidden at full health. Stays level while the body turns.</summary>
[RequireComponent(typeof(ZombieHealth))]
public class ZombieHealthBar : MonoBehaviour
{
    private static readonly Vector3 Offset = new Vector3(0f, 0.95f, 0f);
    private static readonly Color Frame = new Color32(0x24, 0x1a, 0x14, 0xff);
    private static readonly Color Fill = new Color32(0xd0, 0x45, 0x3a, 0xff);

    // In art pixels, 16 to a unit.
    private const float Width = 14f / 16f, Height = 2f / 16f, Border = 1f / 16f;

    private static Sprite white;

    private ZombieHealth health;
    private Transform bar, fill;

    private void Awake()
    {
        health = GetComponent<ZombieHealth>();

        if (white == null)
            white = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0f, 0.5f), 4f);

        bar = new GameObject("HealthBar").transform;
        bar.SetParent(transform, false);
        AddQuad("Frame", Frame, 10, -Border, Width + 2f * Border, Height + 2f * Border);
        fill = AddQuad("Fill", Fill, 11, 0f, Width, Height);
        bar.gameObject.SetActive(false);
    }

    private Transform AddQuad(string quadName, Color color, int order, float x, float width, float height)
    {
        GameObject quad = new GameObject(quadName);
        quad.transform.SetParent(bar, false);
        quad.transform.localPosition = new Vector3(x - Width * 0.5f, 0f, 0f);
        quad.transform.localScale = new Vector3(width, height, 1f);

        SpriteRenderer quadRenderer = quad.AddComponent<SpriteRenderer>();
        quadRenderer.sprite = white;
        quadRenderer.color = color;
        quadRenderer.sortingOrder = order;
        return quad.transform;
    }

    private void LateUpdate()
    {
        float share = (float)health.currentHealth / health.maxHealth;
        bool wounded = share > 0f && share < 1f;

        if (bar.gameObject.activeSelf != wounded)
            bar.gameObject.SetActive(wounded);
        if (!wounded)
            return;

        bar.SetPositionAndRotation(transform.position + Offset, Quaternion.identity);
        fill.localScale = new Vector3(Width * share, Height, 1f);
    }
}
