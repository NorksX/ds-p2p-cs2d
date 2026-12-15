using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>Player list, shown while Tab is held. The game stays playable under it.</summary>
public class ScoreboardView : UIScreen
{
    private const float RefreshSeconds = 0.25f;

    private readonly Label title;
    private readonly Label count;
    private readonly Label summary;
    private readonly VisualElement rows;
    private readonly List<PlayerRow> players = new List<PlayerRow>();
    private float nextRefresh;

    public ScoreboardView(UIRoot ui, VisualElement root) : base(ui, root)
    {
        title = Q<Label>("title");
        count = Q<Label>("count");
        summary = Q<Label>("summary");
        rows = Q<VisualElement>("rows");
        Root.Query().ForEach(element => element.pickingMode = PickingMode.Ignore);
    }

    public override void Tick()
    {
        if (Time.unscaledTime < nextRefresh)
            return;
        nextRefresh = Time.unscaledTime + RefreshSeconds;

        GameSession.GetPlayers(players);
        title.text = GameSession.CurrentLobbyName;
        count.text = players.Count == 1 ? "1 player" : $"{players.Count} players";
        summary.text = GameSession.ConnectionSummary;

        // At most four rows, so rebuilding is simpler than reusing them.
        rows.Clear();
        foreach (PlayerRow player in players)
            rows.Add(MakeRow(player));
    }

    private static VisualElement MakeRow(PlayerRow player)
    {
        VisualElement row = Make<VisualElement>("row", "sb-row");
        row.EnableInClassList("sb-row--local", player.isLocal);

        VisualElement crown = Make<VisualElement>("sb-cell--icon");
        if (player.isHost)
            crown.Add(Make<VisualElement>("icon", "icon--crown", "sb-crown"));
        row.Add(crown);

        VisualElement name = Make<VisualElement>("sb-cell--name");
        name.Add(MakeLabel(player.name, "sb-name"));
        if (player.isLocal)
            name.Add(MakeLabel("YOU", "sb-you"));
        row.Add(name);

        row.Add(MakeLabel(player.kills.ToString(), "sb-cell--num", "sb-num"));
        row.Add(MakeLabel(player.deaths.ToString(), "sb-cell--num", "sb-num"));

        Label ping = MakeLabel("", "sb-cell--num", "sb-num");
        UIFormat.SetPing(ping, player.pingMs);
        row.Add(ping);

        VisualElement path = Make<VisualElement>("sb-cell--path");
        if (string.IsNullOrEmpty(player.path))
            path.Add(MakeLabel(UIFormat.Unknown, "sb-num", "ping--unknown"));
        else
            path.Add(MakeLabel(player.path, "pill", "pill--" + player.path.ToLowerInvariant()));
        row.Add(path);
        return row;
    }

    private static Label MakeLabel(string text, params string[] classes)
    {
        Label label = Make<Label>(classes);
        label.text = text;
        return label;
    }

    private static T Make<T>(params string[] classes) where T : VisualElement, new()
    {
        var element = new T { pickingMode = PickingMode.Ignore };
        foreach (string name in classes)
            element.AddToClassList(name);
        return element;
    }
}
