using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>Opened from the main menu and from pause. Every change applies at once.</summary>
public class OptionsScreen : UIScreen
{
    private readonly List<Vector2Int> resolutions = new List<Vector2Int>();
    private readonly DropdownField resolution;
    private readonly DropdownField displayMode;
    private readonly TextField playerName;
    private readonly TextField serverAddress;
    private readonly Toggle debugOverlay;
    private readonly Button sendLogs;
    private readonly Action showVolumes;

    public OptionsScreen(UIRoot ui, VisualElement root) : base(ui, root)
    {
        showVolumes += BindVolume("master-volume", () => GameSettings.MasterVolume, v => GameSettings.MasterVolume = v);
        showVolumes += BindVolume("music-volume", () => GameSettings.MusicVolume, v => GameSettings.MusicVolume = v);
        showVolumes += BindVolume("sfx-volume", () => GameSettings.SfxVolume, v => GameSettings.SfxVolume = v);

        resolution = Q<DropdownField>("resolution");
        displayMode = Q<DropdownField>("display-mode");
        displayMode.choices = new List<string> { "Fullscreen window", "Windowed" };
        resolution.RegisterValueChangedCallback(_ => ApplyDisplay());
        displayMode.RegisterValueChangedCallback(_ => ApplyDisplay());

        playerName = Q<TextField>("player-name");
        serverAddress = Q<TextField>("server-address");
        playerName.RegisterCallback<FocusOutEvent>(_ => GameSettings.SetPlayerName(playerName.value));
        serverAddress.RegisterCallback<FocusOutEvent>(_ => GameSettings.SetServerAddress(serverAddress.value));

        debugOverlay = Q<Toggle>("debug-overlay");
        debugOverlay.RegisterValueChangedCallback(e =>
        {
            GameSettings.DebugOverlay = e.newValue;
            GameSettings.Apply();
        });

        sendLogs = Q<Button>("send-logs-button");
        sendLogs.clicked += () => GameSession.SendLogs((text, sending) =>
        {
            Q<Label>("send-logs-hint").text = text;
            sendLogs.SetEnabled(!sending);
        });

        OnClick("back-button", OnBack);
    }

    public override void OnShow()
    {
        showVolumes();
        ShowDisplay();
        debugOverlay.SetValueWithoutNotify(GameSettings.DebugOverlay);

        if (sendLogs.enabledSelf)
            Q<Label>("send-logs-hint").text = "Player names, ping and join times, for the thesis.";

        bool inGame = GameSession.InGame;
        playerName.SetValueWithoutNotify(GameSession.PlayerName);
        playerName.SetEnabled(!GameSession.PlayerNameLocked);
        SetMessage(Q<Label>("player-name-hint"),
            GameSession.PlayerNameLocked ? "Set by -username on the command line."
            : inGame ? "Applies from the next game." : null);

        serverAddress.SetValueWithoutNotify(GameSession.ServerAddress);
        serverAddress.SetEnabled(!GameSession.ServerAddressLocked);
        SetMessage(Q<Label>("server-address-hint"),
            GameSession.ServerAddressLocked ? "Set by -rendezvous on the command line."
            : "Server for online lobbies. Leave empty to play on this network only."
                + (inGame ? " Applies after you leave the game." : ""));
    }

    public override void OnHide()
    {
        GameSettings.SetPlayerName(playerName.value);
        GameSettings.SetServerAddress(serverAddress.value);
        GameSettings.Save();
    }

    // Returns the action that shows the saved value again.
    private Action BindVolume(string name, Func<int> get, Action<int> set)
    {
        var slider = Q<Slider>(name);
        var value = Q<Label>(name + "-value");

        slider.RegisterValueChangedCallback(e =>
        {
            set(Mathf.RoundToInt(e.newValue));
            value.text = get().ToString();
            GameSettings.Apply();
        });

        return () =>
        {
            slider.SetValueWithoutNotify(get());
            value.text = get().ToString();
        };
    }

    private void ShowDisplay()
    {
        var current = new Vector2Int(Screen.width, Screen.height);

        // Screen.resolutions lists every refresh rate separately.
        resolutions.Clear();
        resolutions.AddRange(Screen.resolutions
            .Select(r => new Vector2Int(r.width, r.height))
            .Append(current)
            .Distinct()
            .OrderByDescending(r => r.x * r.y));

        resolution.choices = resolutions.Select(r => $"{r.x} x {r.y}").ToList();
        resolution.SetValueWithoutNotify(resolution.choices[resolutions.IndexOf(current)]);
        displayMode.SetValueWithoutNotify(displayMode.choices[Screen.fullScreenMode == FullScreenMode.Windowed ? 1 : 0]);
    }

    private void ApplyDisplay()
    {
        Vector2Int size = resolutions[resolution.index];
        Screen.SetResolution(size.x, size.y,
            displayMode.index == 1 ? FullScreenMode.Windowed : FullScreenMode.FullScreenWindow);
    }
}
