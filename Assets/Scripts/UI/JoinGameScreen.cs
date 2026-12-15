using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>The lobby browser.</summary>
public class JoinGameScreen : UIScreen
{
    private const float RefreshSeconds = 1.5f;     // ask the network for lobbies
    private const float ReadSeconds = 0.5f;        // show what has arrived
    private const float NarrowWidth = 1000f;       // below this the Time column is dropped
    private const string WrongPassword = "Wrong password"; // the reason GameSession reports

    private readonly MultiColumnListView list;
    private readonly List<LobbyListing> lobbies = new List<LobbyListing>();
    private readonly VisualElement emptyState;
    private readonly VisualElement emptySpinner;
    private readonly Label emptyHint;
    private readonly Label subtitle;
    private readonly Label error;
    private readonly TextField directAddress;
    private readonly Button joinButton;
    private readonly VisualElement refreshIcon;

    private string selectedKey;
    private float nextRefresh;
    private float nextRead;
    private int refreshTurns;

    // The join in flight, kept to ask for the password again after a wrong one.
    private string joinName;
    private Action<string> join;

    public JoinGameScreen(UIRoot ui, VisualElement root) : base(ui, root)
    {
        list = Q<MultiColumnListView>("lobby-list");
        emptyState = Q<VisualElement>("empty-state");
        emptySpinner = Q<VisualElement>("empty-spinner");
        emptyHint = Q<Label>("empty-hint");
        subtitle = Q<Label>("subtitle");
        error = Q<Label>("error");
        directAddress = Q<TextField>("direct-address");
        joinButton = Q<Button>("join-button");
        refreshIcon = Q<VisualElement>("refresh-icon");

        SetUpColumns();
        list.itemsSource = lobbies;
        list.columnSortingChanged += Render;
        list.selectionChanged += _ => Select(list.selectedIndex);
        list.itemsChosen += _ => JoinSelected();   // double-click or Return
        list.RegisterCallback<GeometryChangedEvent>(e => list.columns["time"].visible = e.newRect.width >= NarrowWidth);

        OnClick("refresh-button", RefreshClicked);
        OnClick("back-button", OnBack);
        OnClick("direct-button", JoinDirect);
        OnEnter(directAddress, JoinDirect);
        joinButton.clicked += JoinSelected;
    }

    public override void OnShow()
    {
        SetMessage(error, null);
        selectedKey = null;
        nextRefresh = 0f;
        nextRead = 0f;
    }

    public override void Tick()
    {
        emptySpinner.style.rotate = new Rotate(Time.unscaledTime * 270f % 360f);

        if (Time.unscaledTime >= nextRefresh)
        {
            nextRefresh = Time.unscaledTime + RefreshSeconds;
            GameSession.RefreshLobbies();
        }

        if (Time.unscaledTime >= nextRead)
        {
            nextRead = Time.unscaledTime + ReadSeconds;
            GameSession.GetLobbies(lobbies);
            Render();
        }
    }

    public void OnJoinFailed(string reason)
    {
        if (reason == WrongPassword && join != null)
            Ui.Password.Open(joinName, reason, password => Connect(joinName, password, join));
        else
            SetMessage(error, reason);
    }

//list

    private void SetUpColumns()
    {
        Column lockColumn = list.columns["lock"];
        lockColumn.makeCell = () =>
        {
            var icon = new VisualElement();
            icon.AddToClassList("icon");
            icon.AddToClassList("icon--lock");
            icon.AddToClassList("cell-lock");
            return icon;
        };
        lockColumn.bindCell = (cell, i) =>
        {
            cell.EnableInClassList("cell-lock--off", !lobbies[i].hasPassword);
            cell.EnableInClassList("is-full", lobbies[i].IsFull);
        };

        Column lobbyColumn = list.columns["lobby"];
        lobbyColumn.makeCell = () =>
        {
            var cell = new VisualElement();
            cell.AddToClassList("cell-lobby");
            Label name = MakeText();
            name.AddToClassList("cell-text--strong");
            var tag = new Label();
            tag.AddToClassList("tag");
            cell.Add(name);
            cell.Add(tag);
            return cell;
        };
        lobbyColumn.bindCell = (cell, i) =>
        {
            LobbyListing lobby = lobbies[i];
            ((Label)cell[0]).text = lobby.lobbyName;
            var tag = (Label)cell[1];
            tag.text = lobby.isOnline ? "ONLINE" : "LAN";
            tag.EnableInClassList("tag--online", lobby.isOnline);
            cell.EnableInClassList("is-full", lobby.IsFull);
        };

        BindText("host", (label, lobby) => label.text = UIFormat.OrUnknown(lobby.hostName));
        BindText("players", (label, lobby) => label.text = $"{lobby.players}/{lobby.maxPlayers}");
        BindText("ping", (label, lobby) => UIFormat.SetPing(label, lobby.pingMs, lobby.pingIsEstimate));
        BindText("time", (label, lobby) => label.text = UIFormat.Minutes(lobby.minutesRunning));
    }

    private void BindText(string column, Action<Label, LobbyListing> bind)
    {
        list.columns[column].makeCell = MakeText;
        list.columns[column].bindCell = (cell, i) =>
        {
            bind((Label)cell, lobbies[i]);
            cell.EnableInClassList("is-full", lobbies[i].IsFull);
        };
    }

    private static Label MakeText()
    {
        var label = new Label();
        label.AddToClassList("cell-text");
        return label;
    }

    // Keeps the selected lobby selected by key: rows move when lobbies come, go or re-sort.
    private void Render()
    {
        lobbies.Sort(Compare);
        list.RefreshItems();

        int index = lobbies.FindIndex(lobby => lobby.key == selectedKey);
        if (index >= 0)
            list.SetSelectionWithoutNotify(new[] { index });
        else
            list.SetSelectionWithoutNotify(Array.Empty<int>());
        Select(index);

        emptyState.EnableInClassList("is-hidden", lobbies.Count > 0);
        emptyHint.text = string.IsNullOrEmpty(GameSession.ServerAddress)
            ? "Showing games on this network only. Set a server address in Options to see online lobbies."
            : "Nobody is hosting right now. New lobbies show up here by themselves.";
        subtitle.text = GameSession.ConnectionSummary;
    }

    private void Select(int index)
    {
        bool valid = index >= 0 && index < lobbies.Count;
        selectedKey = valid ? lobbies[index].key : null;
        joinButton.SetEnabled(valid && !lobbies[index].IsFull);
    }

    private int Compare(LobbyListing a, LobbyListing b)
    {
        int order = 0;
        foreach (SortColumnDescription sort in list.sortedColumns)
        {
            order = CompareBy(sort.columnName, a, b);
            if (sort.direction == SortDirection.Descending)
                order = -order;
            break;
        }

        // Default and tie-break: joinable first, then the nearest, then by name.
        if (order == 0)
            order = a.IsFull.CompareTo(b.IsFull);
        if (order == 0)
            order = PingRank(a).CompareTo(PingRank(b));
        if (order == 0)
            order = string.Compare(a.lobbyName, b.lobbyName, StringComparison.CurrentCultureIgnoreCase);
        return order != 0 ? order : string.CompareOrdinal(a.key, b.key);
    }

    private static int CompareBy(string column, LobbyListing a, LobbyListing b)
    {
        switch (column)
        {
            case "lobby": return string.Compare(a.lobbyName, b.lobbyName, StringComparison.CurrentCultureIgnoreCase);
            case "host": return string.Compare(a.hostName, b.hostName, StringComparison.CurrentCultureIgnoreCase);
            case "players": return a.players.CompareTo(b.players);
            case "ping": return PingRank(a).CompareTo(PingRank(b));
            case "time": return a.minutesRunning.CompareTo(b.minutesRunning);
            default: return 0;
        }
    }

    private static int PingRank(LobbyListing lobby) => lobby.pingMs < 0 ? int.MaxValue : lobby.pingMs;

    private void RefreshClicked()
    {
        nextRefresh = 0f;
        refreshIcon.style.rotate = new Rotate(360f * ++refreshTurns);
    }

//joining

    private void JoinSelected()
    {
        int index = lobbies.FindIndex(lobby => lobby.key == selectedKey);
        if (index < 0 || lobbies[index].IsFull)
            return;

        LobbyListing selected = lobbies[index];
        Action<string> joinLobby = password => GameSession.Join(selected.key, password);

        if (selected.hasPassword)
            Ui.Password.Open(selected.lobbyName, null, password => Connect(selected.lobbyName, password, joinLobby));
        else
            Connect(selected.lobbyName, "", joinLobby);
    }

    private void JoinDirect()
    {
        string address = directAddress.value.Trim();
        int colon = address.LastIndexOf(':');
        bool hasPort = colon >= 0;
        bool portOk = hasPort && int.TryParse(address.Substring(colon + 1), out int port) && port >= 1 && port <= 65535;

        if (address.Length == 0 || colon == 0 || (hasPort && !portOk))
        {
            SetMessage(error, "Enter an address such as 192.168.1.20 or 192.168.1.20:7777.");
            directAddress.Focus();
            return;
        }

        // Port 0: GameSession reads it from the address, or uses the default.
        Connect(address, "", password => GameSession.JoinDirect(address, 0, password));
    }

    private void Connect(string lobbyName, string password, Action<string> joinLobby)
    {
        SetMessage(error, null);
        joinName = lobbyName;
        join = joinLobby;
        Ui.Connect(lobbyName, () => joinLobby(password));
    }
}
