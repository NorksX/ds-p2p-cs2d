using UnityEngine.UIElements;

/// <summary>Escape menu. Only this player's input stops; the game goes on.</summary>
public class PauseScreen : UIScreen
{
    public PauseScreen(UIRoot ui, VisualElement root) : base(ui, root)
    {
        OnClick("continue-button", OnBack);
        OnClick("options-button", () => Ui.Push(Ui.Options));
        OnClick("leave-button", Ui.LeaveGame);
    }
}
