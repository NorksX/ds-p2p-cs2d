using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

/// <summary>
/// The whole front end: one UIDocument, a stack of menu screens, the HUD, the scoreboard,
/// and the Escape/Tab keys. An empty stack means the player is playing.
/// </summary>
[RequireComponent(typeof(UIDocument))]
public class UIRoot : MonoBehaviour
{
    // Below this the text is unreadable, e.g. in the 760x560 demo windows.
    private const float MinPanelScale = 0.6f;

    private static UIRoot instance;

    private readonly List<UIScreen> stack = new List<UIScreen>();
    private UIDocument document;
    private PanelSettings panelSettings;
    private VisualElement menuBackdrop;
    private bool playing;          // the HUD is up
    private bool leaving;          // Leave was pressed; ignore InGame until the player is gone
    private bool wasCapturingKeys;

    public MainMenuScreen MainMenu { get; private set; }
    public HostGameScreen HostGame { get; private set; }
    public JoinGameScreen JoinGame { get; private set; }
    public OptionsScreen Options { get; private set; }
    public PauseScreen Pause { get; private set; }
    public PasswordModal Password { get; private set; }
    public ConnectingOverlay Connecting { get; private set; }
    public HudView Hud { get; private set; }
    public ScoreboardView Scoreboard { get; private set; }
    public Toast Toast { get; private set; }

    private UIScreen Top => stack.Count > 0 ? stack[stack.Count - 1] : null;

    /// <summary>True while a menu is open or a text field has focus.</summary>
    public static bool BlocksGameplayInput =>
        instance != null && (instance.stack.Count > 0 || instance.IsTyping);

    public static bool IsPointerOver(Vector2 screenPosition)
    {
        IPanel panel = instance != null ? instance.document.rootVisualElement?.panel : null;
        if (panel == null)
            return false;

        // Input is bottom-up, panels are top-down.
        screenPosition.y = Screen.height - screenPosition.y;
        return panel.Pick(RuntimePanelUtils.ScreenToPanel(panel, screenPosition)) != null;
    }

    private void Awake()
    {
        instance = this;
        document = GetComponent<UIDocument>();

        // A copy, so the scale change below never writes to the asset.
        panelSettings = Instantiate(document.panelSettings);
        document.panelSettings = panelSettings;
        UpdatePanelScale();
    }

    private void OnEnable()
    {
        VisualElement root = document.rootVisualElement;
        root.pickingMode = PickingMode.Ignore;

        MainMenu = new MainMenuScreen(this, root.Q("layer-main"));
        HostGame = new HostGameScreen(this, root.Q("layer-host"));
        JoinGame = new JoinGameScreen(this, root.Q("layer-join"));
        Options = new OptionsScreen(this, root.Q("layer-options"));
        Pause = new PauseScreen(this, root.Q("layer-pause"));
        Password = new PasswordModal(this, root.Q("layer-password"));
        Connecting = new ConnectingOverlay(this, root.Q("layer-connecting"));
        Hud = new HudView(this, root.Q("layer-hud"));
        Scoreboard = new ScoreboardView(this, root.Q("layer-scoreboard"));
        Toast = new Toast(root.Q("toast"));
        menuBackdrop = root.Q("menu-backdrop");

        GameSession.JoinFailed += HandleJoinFailed;

        playing = false;
        stack.Clear();
        if (!GameSession.InGame)
            Push(MainMenu);
    }

    private void OnDisable()
    {
        GameSession.JoinFailed -= HandleJoinFailed;
    }

    private void OnDestroy()
    {
        if (instance == this)
            instance = null;
        Destroy(panelSettings);
    }

    private void Start()
    {
        GameSettings.Load();
        GameSettings.Apply();
        UnityEngine.Cursor.visible = true;
        UnityEngine.Cursor.lockState = CursorLockMode.None;
    }

    private void Update()
    {
        UpdatePanelScale();
        FollowSession();
        HandleKeys();

        if (Hud.Visible)
            Hud.Tick();
        if (Scoreboard.Visible)
            Scoreboard.Tick();

        // Backwards, because a tick may close its own screen.
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            if (i < stack.Count && stack[i].Visible)
                stack[i].Tick();
        }
    }

//navigation

    public void Push(UIScreen screen)
    {
        if (stack.Contains(screen))
            return;

        stack.Add(screen);
        screen.OnShow();
        RefreshVisibility();
    }

    public void Pop()
    {
        if (stack.Count == 0)
            return;

        UIScreen screen = Top;
        stack.RemoveAt(stack.Count - 1);
        screen.OnHide();
        RefreshVisibility();
    }

    /// <summary>Close everything above a screen; null closes the whole stack.</summary>
    public void PopTo(UIScreen screen)
    {
        while (stack.Count > 0 && Top != screen)
            Pop();
    }

    public void LeaveGame()
    {
        leaving = true;
        GameSession.Leave();
        ShowMainMenu();
    }

    /// <summary>Shows "Connecting..." until the game starts, the join fails or the player cancels.</summary>
    public void Connect(string lobbyName, Action join)
    {
        Connecting.Target = lobbyName;
        Push(Connecting);
        join();
    }

    public void HandleJoinFailed(string reason)
    {
        if (!stack.Contains(Connecting))
        {
            Toast.Show(reason);
            return;
        }

        PopTo(JoinGame);
        JoinGame.OnJoinFailed(reason);
    }

    private void RefreshVisibility()
    {
        int first = stack.Count - 1;
        while (first > 0 && stack[first].IsModal)
            first--;

        foreach (UIScreen screen in new UIScreen[] { MainMenu, HostGame, JoinGame, Options, Pause, Password, Connecting })
            screen.SetVisible(stack.IndexOf(screen) >= Mathf.Max(first, 0));

        menuBackdrop.EnableInClassList("is-hidden", playing);
        if (stack.Count == 0)
            FocusedElement?.Blur();
    }

//session

    private void FollowSession()
    {
        bool inGame = GameSession.InGame;

        if (leaving)
        {
            leaving = inGame;
            return;
        }

        if (inGame && !playing)
        {
            playing = true;
            PopTo(null);
            RefreshVisibility(); // the stack may already be empty
            Hud.SetVisible(true);
        }
        // During a migration the state is never Disconnected, so the HUD stays up.
        else if (!inGame && playing && GameSession.State == ConnectionState.Disconnected)
        {
            ShowMainMenu();
            Toast.Show("Disconnected from the game");
        }
    }

    private void ShowMainMenu()
    {
        playing = false;
        Hud.SetVisible(false);
        PopTo(null);
        Push(MainMenu);
    }

//keys

    private Focusable FocusedElement => document.rootVisualElement?.focusController?.focusedElement;

    private bool IsTyping
    {
        get
        {
            var element = FocusedElement as VisualElement;
            return element != null && (element is TextField || element.GetFirstAncestorOfType<TextField>() != null);
        }
    }

    private bool IsDropdownOpen => document.rootVisualElement?.panel?.visualTree.Q(className: "unity-base-dropdown") != null;

    private void HandleKeys()
    {
        Keyboard keyboard = Keyboard.current;

        // The field or dropdown may have handled Escape earlier this frame, so last frame counts too.
        bool typing = IsTyping;
        bool capturing = (typing && !(Top is PasswordModal)) || IsDropdownOpen;
        bool blocked = capturing || wasCapturingKeys;
        wasCapturingKeys = capturing;

        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame && !blocked)
        {
            if (Top != null)
                Top.OnBack();
            else if (playing)
                Push(Pause);
        }

        Scoreboard.SetVisible(playing && stack.Count == 0 && !typing && keyboard != null && keyboard.tabKey.isPressed);
    }

    private void UpdatePanelScale()
    {
        // The same formula ScaleWithScreenSize uses, to know when its result gets too small.
        Vector2Int reference = panelSettings.referenceResolution;
        float natural = Mathf.Pow(2f, Mathf.Lerp(
            Mathf.Log((float)Screen.width / reference.x, 2f),
            Mathf.Log((float)Screen.height / reference.y, 2f),
            panelSettings.match));

        float scale = Mathf.Max(1f, MinPanelScale / natural);
        if (!Mathf.Approximately(panelSettings.scale, scale))
            panelSettings.scale = scale;
    }
}
