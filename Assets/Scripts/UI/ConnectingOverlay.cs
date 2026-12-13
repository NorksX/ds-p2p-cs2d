using UnityEngine;
using UnityEngine.UIElements;

/// <summary>Covers the browser while a join is in flight. UIRoot closes it once we are in the game.</summary>
public class ConnectingOverlay : UIScreen
{
    private const float IdleSeconds = 2f;

    private readonly VisualElement spinner;
    private readonly Label target;
    private float lastActivity;

    public string Target { set => target.text = value; }
    public override bool IsModal => true;

    public ConnectingOverlay(UIRoot ui, VisualElement root) : base(ui, root)
    {
        spinner = Q<VisualElement>("spinner");
        target = Q<Label>("target");
        OnClick("cancel-button", OnBack);
    }

    public override void OnShow() => lastActivity = Time.unscaledTime;

    public override void Tick()
    {
        spinner.style.rotate = new Rotate(Time.unscaledTime * 270f % 360f);

        // Normally JoinFailed ends this; a join that stops without a word must not hang the menu.
        if (GameSession.IsJoining || GameSession.State != ConnectionState.Disconnected)
            lastActivity = Time.unscaledTime;
        else if (Time.unscaledTime - lastActivity > IdleSeconds)
            Ui.HandleJoinFailed("Could not join the game");
    }

    public override void OnBack()
    {
        Ui.Pop();
        GameSession.Leave();
    }
}
