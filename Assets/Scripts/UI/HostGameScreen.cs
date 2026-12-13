using UnityEngine.UIElements;

public class HostGameScreen : UIScreen
{
    private readonly TextField playerName;
    private readonly TextField lobbyName;
    private readonly TextField password;
    private readonly TextField port;
    private readonly Label error;

    public HostGameScreen(UIRoot ui, VisualElement root) : base(ui, root)
    {
        playerName = Q<TextField>("player-name");
        lobbyName = Q<TextField>("lobby-name");
        password = Q<TextField>("password");
        port = Q<TextField>("port");
        error = Q<Label>("error");

        playerName.RegisterValueChangedCallback(_ => UpdatePlaceholder());
        OnEnter(Q<VisualElement>("card"), Host);
        OnClick("host-button", Host);
        OnClick("back-button", OnBack);
    }

    public override void OnShow()
    {
        playerName.SetValueWithoutNotify(GameSession.PlayerName);
        playerName.SetEnabled(!GameSession.PlayerNameLocked);
        password.SetValueWithoutNotify("");
        UpdatePlaceholder();
        ShowError(null, null);
    }

    private void UpdatePlaceholder() => lobbyName.textEdition.placeholder = $"{playerName.value.Trim()}'s game";

    private void Host()
    {
        if (string.IsNullOrWhiteSpace(playerName.value))
        {
            ShowError("Enter a player name.", playerName);
            return;
        }

        if (!int.TryParse(port.value.Trim(), out int portNumber) || portNumber < 1 || portNumber > 65535)
        {
            ShowError("The port must be a number from 1 to 65535.", port);
            return;
        }

        GameSettings.SetPlayerName(playerName.value);

        var options = new HostOptions
        {
            playerName = playerName.value.Trim(),
            lobbyName = lobbyName.value.Trim(),
            password = password.value,
            port = portNumber,
        };

        // On success UIRoot sees InGame and closes the menus.
        ShowError(GameSession.Host(options, out string reason) ? null : reason, null);
    }

    private void ShowError(string message, TextField field)
    {
        SetMessage(error, message);
        playerName.EnableInClassList("input--invalid", field == playerName);
        port.EnableInClassList("input--invalid", field == port);
    }
}
