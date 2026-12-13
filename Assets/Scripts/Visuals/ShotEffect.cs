using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One shot: muzzle flash, a short streak flying to the target, a puff where it lands.
/// Purely visual - the hit itself is resolved instantly by SimulateShoot. Pooled.
/// </summary>
public class ShotEffect : MonoBehaviour
{
    [SerializeField] private SpriteRenderer streak;
    [SerializeField] private SpriteRenderer flash;
    [SerializeField] private SpriteRenderer impact;
    [SerializeField] private Sprite[] impactFrames;

    [SerializeField] private float speed = 90f;        // units per second
    [SerializeField] private float streakLength = 1.5f;
    [SerializeField] private float muzzleOffset = 0.75f;

    private const float FlashTime = 0.05f;
    private const float ImpactFrameTime = 0.06f;
    private static readonly Color Blood = new Color(0.75f, 0.15f, 0.12f);

    private static readonly Stack<ShotEffect> pool = new Stack<ShotEffect>();

    private float distance;
    private float age;
    private bool showImpact;

    /// <param name="hit">False when the shot ran out of range in the open: no puff.</param>
    public static void Play(ShotEffect prefab, Vector2 from, Vector2 to, bool hit, bool flesh)
    {
        ShotEffect effect = null;
        while (effect == null && pool.Count > 0)
            effect = pool.Pop(); // null if it was destroyed with its scene
        if (effect == null)
            effect = Instantiate(prefab);

        effect.Begin(from, to, hit, flesh);
        GameSounds.Shot(from);
    }

    private void Begin(Vector2 from, Vector2 to, bool hit, bool flesh)
    {
        Vector2 direction = (to - from).normalized;
        transform.SetPositionAndRotation(
            from + direction * muzzleOffset,
            Quaternion.Euler(0f, 0f, Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg));

        distance = Mathf.Max(0f, Vector2.Distance(from, to) - muzzleOffset);
        age = 0f;
        showImpact = hit;

        impact.color = flesh ? Blood : Color.white;
        impact.transform.localPosition = new Vector3(distance, 0f, 0f);

        gameObject.SetActive(true);
        Show();
    }

    private void Update()
    {
        age += Time.deltaTime;
        Show();
    }

    private void Show()
    {
        float travelTime = distance / speed;
        float head = Mathf.Min(age * speed, distance);
        float tail = Mathf.Max(0f, head - streakLength);

        flash.enabled = age < FlashTime;

        streak.enabled = age < travelTime && head > tail;
        if (streak.enabled)
        {
            streak.transform.localPosition = new Vector3((head + tail) * 0.5f, 0f, 0f);
            streak.transform.localScale = new Vector3(head - tail, 1f, 1f); // the sprite is 1 unit long
        }

        int frame = Mathf.FloorToInt((age - travelTime) / ImpactFrameTime);
        impact.enabled = showImpact && frame >= 0 && frame < impactFrames.Length;
        if (impact.enabled)
            impact.sprite = impactFrames[frame];

        if (age >= FlashTime && (showImpact ? frame >= impactFrames.Length : age >= travelTime))
        {
            gameObject.SetActive(false);
            pool.Push(this);
        }
    }
}
