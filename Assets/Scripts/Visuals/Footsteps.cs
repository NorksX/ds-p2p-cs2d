using UnityEngine;

/// <summary>A step sound per stride walked; works the same for local and remote players.</summary>
public class Footsteps : MonoBehaviour
{
    [SerializeField] private float stride = 1.6f;

    private const float TeleportDistance = 1f; // a longer jump in one frame is a respawn, not walking

    private Vector2 lastPosition;
    private float walked;

    private void Start()
    {
        lastPosition = transform.position;
    }

    private void Update()
    {
        Vector2 position = transform.position;
        float moved = Vector2.Distance(position, lastPosition);
        lastPosition = position;

        if (moved < TeleportDistance)
            walked += moved;

        if (walked >= stride)
        {
            walked = 0f;
            GameSounds.Step(position);
        }
    }
}
