using UnityEngine.UIElements;

/// <summary>Text and colours shared by the lobby list and the scoreboard.</summary>
public static class UIFormat
{
    public const string Unknown = "—";

    public static string Ping(int ms, bool estimate = false)
    {
        if (ms < 0)
            return Unknown;
        return estimate ? $"~{ms} ms" : $"{ms} ms";
    }

    public static string Minutes(int minutes)
    {
        if (minutes < 0)
            return Unknown;
        if (minutes < 1)
            return "< 1 min";
        return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60} min";
    }

    public static string OrUnknown(string text) => string.IsNullOrEmpty(text) ? Unknown : text;

    public static void SetPing(Label label, int ms, bool estimate = false)
    {
        label.text = Ping(ms, estimate);
        label.EnableInClassList("ping--unknown", ms < 0);
        label.EnableInClassList("ping--good", ms >= 0 && ms < 80);
        label.EnableInClassList("ping--ok", ms >= 80 && ms < 160);
        label.EnableInClassList("ping--bad", ms >= 160);
    }
}
