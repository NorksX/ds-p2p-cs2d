using UnityEngine;

/// <summary>
/// Plays every sound. Effects are 2D and only get quieter with distance from the camera.
/// Volumes come from <see cref="GameAudio"/>.
/// </summary>
public class GameSounds : MonoBehaviour
{
    [SerializeField] private AudioClip shot;
    [SerializeField] private AudioClip[] steps;
    [SerializeField] private AudioClip menuMusic;
    [SerializeField] private AudioClip gameMusic;

    [Range(0f, 1f)] [SerializeField] private float shotVolume = 0.35f;
    [Range(0f, 1f)] [SerializeField] private float stepVolume = 0.25f;
    [Range(0f, 1f)] [SerializeField] private float menuMusicVolume = 0.14f;
    [Range(0f, 1f)] [SerializeField] private float gameMusicVolume = 0.25f;

    private const float HearingRange = 22f; // just past the edge of the screen
    private const float FadeSpeed = 1f;     // full volume per second

    private static GameSounds instance;

    private AudioSource effects;
    private AudioSource music;
    private float fade;

    private void Awake()
    {
        instance = this;
        effects = gameObject.AddComponent<AudioSource>();
        music = gameObject.AddComponent<AudioSource>();
        music.loop = true;
        music.priority = 0; // never dropped in favour of a gunshot
    }

    private void Update()
    {
        NetworkManager net = NetworkManager.Instance; // TODO part 3: GameSession.InGame
        bool inGame = net != null && PlayerSpawner.Instance != null && PlayerSpawner.Instance.GetPlayer(net.LocalPlayerId) != null;
        AudioClip wanted = inGame ? gameMusic : menuMusic;

        // Fade out, swap, fade in.
        fade = Mathf.MoveTowards(fade, music.clip == wanted ? 1f : 0f, FadeSpeed * Time.unscaledDeltaTime);
        if (music.clip != wanted && fade <= 0f)
        {
            music.clip = wanted;
            music.Play();
        }

        music.volume = fade * GameAudio.Music * (music.clip == gameMusic ? gameMusicVolume : menuMusicVolume);
    }

    public static void Shot(Vector2 at)
    {
        if (instance != null)
            instance.Play(instance.shot, at, instance.shotVolume);
    }

    public static void Step(Vector2 at)
    {
        if (instance != null && instance.steps.Length > 0)
            instance.Play(instance.steps[Random.Range(0, instance.steps.Length)], at, instance.stepVolume);
    }

    private void Play(AudioClip clip, Vector2 at, float volume)
    {
        Camera cam = Camera.main;
        float distance = cam != null ? Vector2.Distance(cam.transform.position, at) : 0f;
        volume *= GameAudio.Sfx * Mathf.Clamp01(1f - distance / HearingRange);

        if (clip != null && volume > 0.001f)
            effects.PlayOneShot(clip, volume);
    }
}
