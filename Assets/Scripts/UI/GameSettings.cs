using UnityEngine;

/// <summary>
/// Player options, kept in PlayerPrefs. Resolution and display mode are not here: Unity
/// remembers those itself.
/// </summary>
public static class GameSettings
{
    public static int MasterVolume = 100;
    public static int MusicVolume = 100;
    public static int SfxVolume = 100;
    public static bool DebugOverlay;

    // Null = never chosen by the player, so the generated name and NetworkConfig's server apply.
    private static string playerName;
    private static string serverAddress;

    public static void Load()
    {
        MasterVolume = PlayerPrefs.GetInt("audio.master", 100);
        MusicVolume = PlayerPrefs.GetInt("audio.music", 100);
        SfxVolume = PlayerPrefs.GetInt("audio.sfx", 100);
        DebugOverlay = PlayerPrefs.GetInt("debug.overlay", 0) != 0;
        playerName = PlayerPrefs.HasKey("player.name") ? PlayerPrefs.GetString("player.name") : null;
        serverAddress = PlayerPrefs.HasKey("net.server") ? PlayerPrefs.GetString("net.server") : null;
    }

    public static void Apply()
    {
        GameAudio.Master = MasterVolume / 100f;
        GameAudio.Music = MusicVolume / 100f;
        GameAudio.Sfx = SfxVolume / 100f;
        DebugConsole.OverlayEnabled = DebugOverlay;

        if (!string.IsNullOrEmpty(playerName) && !GameSession.PlayerNameLocked)
            GameSession.PlayerName = playerName;
        if (serverAddress != null && !GameSession.ServerAddressLocked)
            GameSession.ServerAddress = serverAddress;
    }

    public static void Save()
    {
        PlayerPrefs.SetInt("audio.master", MasterVolume);
        PlayerPrefs.SetInt("audio.music", MusicVolume);
        PlayerPrefs.SetInt("audio.sfx", SfxVolume);
        PlayerPrefs.SetInt("debug.overlay", DebugOverlay ? 1 : 0);
        if (playerName != null)
            PlayerPrefs.SetString("player.name", playerName);
        if (serverAddress != null)
            PlayerPrefs.SetString("net.server", serverAddress);
        PlayerPrefs.Save();
    }

    // A command-line value is locked: neither replaced nor saved (instances on one PC share PlayerPrefs).
    public static void SetPlayerName(string name)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0 || GameSession.PlayerNameLocked || name == GameSession.PlayerName)
            return;
        playerName = name;
        GameSession.PlayerName = name;
        Save();
    }

    public static void SetServerAddress(string address)
    {
        address = address?.Trim() ?? "";
        if (GameSession.ServerAddressLocked || address == GameSession.ServerAddress)
            return;
        serverAddress = address;
        GameSession.ServerAddress = address;
        Save();
    }
}
