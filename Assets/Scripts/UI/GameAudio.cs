using UnityEngine;

/// <summary>
/// Volume levels, 0-1. Master drives the AudioListener; an AudioSource multiplies its own
/// volume by Music or Sfx.
/// </summary>
public static class GameAudio
{
    public static float Master
    {
        get => AudioListener.volume;
        set => AudioListener.volume = Mathf.Clamp01(value);
    }

    public static float Music { get; set; } = 1f;
    public static float Sfx { get; set; } = 1f;
}
