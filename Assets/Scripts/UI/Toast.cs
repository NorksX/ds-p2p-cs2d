using UnityEngine.UIElements;

/// <summary>Short notice at the top of the screen; hides itself.</summary>
public class Toast
{
    private const int ShowMs = 4000;

    private readonly VisualElement root;
    private readonly Label text;
    private readonly IVisualElementScheduledItem hide;

    public Toast(VisualElement root)
    {
        this.root = root;
        text = root.Q<Label>("toast-text");
        hide = root.schedule.Execute(() => root.AddToClassList("toast--hidden"));
        hide.Pause();
    }

    public void Show(string message)
    {
        text.text = message;
        root.RemoveFromClassList("toast--hidden");
        hide.ExecuteLater(ShowMs);
    }
}
