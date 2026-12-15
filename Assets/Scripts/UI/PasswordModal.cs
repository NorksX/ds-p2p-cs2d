using System;
using UnityEngine.UIElements;

public class PasswordModal : UIScreen
{
    private readonly Label lobbyName;
    private readonly TextField password;
    private readonly Label error;
    private Action<string> submit;

    public override bool IsModal => true;

    public PasswordModal(UIRoot ui, VisualElement root) : base(ui, root)
    {
        lobbyName = Q<Label>("lobby-name");
        password = Q<TextField>("password");
        error = Q<Label>("error");

        OnEnter(password, Submit);
        OnClick("join-button", Submit);
        OnClick("cancel-button", OnBack);
    }

    public void Open(string lobby, string message, Action<string> onSubmit)
    {
        lobbyName.text = lobby;
        password.SetValueWithoutNotify("");
        SetMessage(error, message);
        submit = onSubmit;
        Ui.Push(this);
        password.schedule.Execute(() => password.Focus()).ExecuteLater(50);
    }

    private void Submit()
    {
        if (password.value.Length == 0)
        {
            SetMessage(error, "Enter the password.");
            return;
        }

        Ui.Pop();
        submit(password.value);
    }
}
