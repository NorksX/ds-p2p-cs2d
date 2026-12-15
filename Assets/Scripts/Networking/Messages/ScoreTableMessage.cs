using System.IO;
using System.Collections.Generic;

public struct ScoreEntry
{
    public string playerId;
    public int kills;
    public int deaths;

    public ScoreEntry(string playerId, int kills, int deaths)
    {
        this.playerId = playerId;
        this.kills = kills;
        this.deaths = deaths;
    }
}

/// <summary>The whole kill/death table, sent by the host whenever it changes.</summary>
public class ScoreTableMessage : INetworkMessage
{
    public List<ScoreEntry> entries = new List<ScoreEntry>();

    public MessageType GetMessageType() => MessageType.ScoreTable;

    public void Serialize(BinaryWriter writer)
    {
        writer.Write(entries.Count);
        foreach (var e in entries)
        {
            writer.Write(e.playerId ?? "");
            writer.Write(e.kills);
            writer.Write(e.deaths);
        }
    }

    public void Deserialize(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        entries.Clear();

        for (int i = 0; i < count; i++)
            entries.Add(new ScoreEntry(reader.ReadString(), reader.ReadInt32(), reader.ReadInt32()));
    }
}
