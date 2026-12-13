using UnityEngine.UIElements;

/// <summary>One full-screen layer of UIRoot.uxml. Most live on UIRoot's screen stack.</summary>
public abstract class UIScreen
{
    private const string Hidden = "layer--hidden";
    private const string Enter = "layer--enter";

    public VisualElement Root { get; }
    protected UIRoot Ui { get; }

    /// <summary>A modal keeps the screen below it visible.</summary>
    public virtual bool IsModal => false;
    public bool Visible => !Root.ClassListContains(Hidden);

    protected UIScreen(UIRoot ui, VisualElement root)
    {
        Ui = ui;
        Root = root;
        Root.pickingMode = PickingMode.Ignore;
        Root.AddToClassList("layer");
        Root.AddToClassList(Hidden);
        Root.AddToClassList(Enter);
    }

    public void SetVisible(bool visible)
    {
        if (visible == Visible)
            return;

        Root.EnableInClassList(Hidden, !visible);

        // Enter comes off a frame later: a transition needs one frame at its start value.
        if (visible)
            Root.schedule.Execute(() => Root.EnableInClassList(Enter, !Visible)).ExecuteLater(30);
        else
            Root.AddToClassList(Enter);
    }

    public virtual void OnShow() { }
    public virtual void OnHide() { }
    public virtual void Tick() { }
    public virtual void OnBack() => Ui.Pop();

    protected T Q<T>(string name) where T : VisualElement => Root.Q<T>(name);

    protected void OnClick(string button, System.Action action) => Q<Button>(button).clicked += action;

    /// <summary>An empty message hides the label.</summary>
    protected static void SetMessage(Label label, string message)
    {
        label.text = message ?? "";
        label.EnableInClassList("is-hidden", string.IsNullOrEmpty(message));
    }

    protected static void OnEnter(VisualElement field, System.Action action)
    {
        // TrickleDown: the text input consumes Return before it bubbles.
        field.RegisterCallback<KeyDownEvent>(e =>
        {
            if (e.keyCode == UnityEngine.KeyCode.Return || e.keyCode == UnityEngine.KeyCode.KeypadEnter)
                action();
        }, TrickleDown.TrickleDown);
    }
}
