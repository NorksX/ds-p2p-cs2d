using UnityEngine;

/// <summary>Swaps the zombie's frames while it moves; works the same on the host and on clients.</summary>
[RequireComponent(typeof(SpriteRenderer))]
public class ZombieShamble : MonoBehaviour
{
    [SerializeField] private Sprite[] frames;
    [SerializeField] private float framesPerSecond = 5f;

    private SpriteRenderer body;
    private Vector3 lastPosition;
    private float clock;

    private void Awake()
    {
        body = GetComponent<SpriteRenderer>();
        lastPosition = transform.position;
        clock = Random.value * 2f; // a horde should not step in unison
    }

    private void Update()
    {
        if ((transform.position - lastPosition).sqrMagnitude > 1e-6f)
            clock += Time.deltaTime;
        lastPosition = transform.position;

        if (frames.Length > 0)
            body.sprite = frames[(int)(clock * framesPerSecond) % frames.Length];
    }
}
