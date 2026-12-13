using UnityEngine;
using UnityEngine.UIElements;

public class MainMenuScreen : UIScreen
{
    private readonly Label playerLine;
    private readonly Label serverLine;

    public MainMenuScreen(UIRoot ui, VisualElement root) : base(ui, root)
    {
        playerLine = Q<Label>("player-line");
        serverLine = Q<Label>("server-line");
        Q<Label>("version").text = $"v{Application.version}";

        OnClick("host-button", () => Ui.Push(Ui.HostGame));
        OnClick("join-button", () => Ui.Push(Ui.JoinGame));
        OnClick("options-button", () => Ui.Push(Ui.Options));
        OnClick("quit-button", Application.Quit);
    }

    public override void Tick()
    {
        playerLine.text = $"Playing as {GameSession.PlayerName}";
        serverLine.text = GameSession.ConnectionSummary;
    }

    // The bottom of the stack: Escape has nowhere to go.
    public override void OnBack() { }
}
