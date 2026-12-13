using System.Collections.Generic;

/// <summary>
/// Kills and deaths per player. The host counts and broadcasts the table; every client keeps
/// the latest copy, so a host elected after a migration simply continues from it.
/// Entries of players who left are kept: a rejoin with the same id gets its score back.
/// </summary>
public class ScoreBoard
{
    private readonly Dictionary<string, ScoreEntry> scores = new Dictionary<string, ScoreEntry>();
    private bool dirty;

    public void CreditKill(string playerId)
    {
        if (string.IsNullOrEmpty(playerId)) return;
        ScoreEntry s = Get(playerId);
        s.kills++;
        scores[playerId] = s;
        dirty = true;
    }

    public void CountDeath(string playerId)
    {
        if (string.IsNullOrEmpty(playerId)) return;
        ScoreEntry s = Get(playerId);
        s.deaths++;
        scores[playerId] = s;
        dirty = true;
    }

    public ScoreEntry Get(string playerId)
    {
        return playerId != null && scores.TryGetValue(playerId, out ScoreEntry s) ? s : new ScoreEntry(playerId, 0, 0);
    }

    /// <summary>Force a broadcast, e.g. so a newcomer or a new host's clients get the table.</summary>
    public void MarkDirty() => dirty = true;

    public bool TakeDirty()
    {
        bool was = dirty;
        dirty = false;
        return was;
    }

    public void Clear()
    {
        scores.Clear();
        dirty = false;
    }

    public ScoreTableMessage ToMessage()
    {
        ScoreTableMessage message = new ScoreTableMessage();
        message.entries.AddRange(scores.Values);
        return message;
    }

    public void Apply(ScoreTableMessage message)
    {
        scores.Clear();
        foreach (ScoreEntry e in message.entries)
            scores[e.playerId] = e;
    }
}
