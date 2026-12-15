using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

/// <summary>
/// Thesis measurements, one line per event, in metrics.log (persistentDataPath). No IPs; sent only by Send logs.
/// Events: nat, join (ms or reason), rtt (every 10 s per player, with path), migration (silence, ms to
/// new host), handover (live host replaced), host-back (host stalled and returned).
/// </summary>
public class Metrics : MonoBehaviour
{
    private const float SampleInterval = 10f;

    private static float joinStartedAt = -1f;
    private static float migrationStartedAt = -1f;
    private static float hostSilence;

    private readonly List<PlayerRow> players = new List<PlayerRow>();
    private float nextSample;

    private static float Now => Time.realtimeSinceStartup;
    private static string FilePath => Path.Combine(Application.persistentDataPath, "metrics.log");

    private void OnEnable()
    {
        joinStartedAt = migrationStartedAt = -1f;
        GameSession.JoinFailed += JoinFailed;
    }

    private void OnDisable()
    {
        GameSession.JoinFailed -= JoinFailed;
    }

    private void Update()
    {
        if (Now < nextSample)
            return;
        nextSample = Now + SampleInterval;

        if (GameSession.State != ConnectionState.InLobby)
            return;

        GameSession.GetPlayers(players);
        foreach (PlayerRow p in players)
        {
            if (!p.isLocal && p.pingMs >= 0)
                Write($"rtt peer={Quote(p.name)} host={(p.isHost ? 1 : 0)} path={p.path} ms={p.pingMs}");
        }
    }

    public static void JoinStarted() => joinStartedAt = Now;

    public static void Joined()
    {
        if (joinStartedAt >= 0f)
            Write($"join ok=1 ms={Ms(Now - joinStartedAt)}");
        joinStartedAt = -1f;
    }

    private static void JoinFailed(string reason)
    {
        if (joinStartedAt >= 0f)
            Write($"join ok=0 ms={Ms(Now - joinStartedAt)} reason={Quote(reason)}");
        joinStartedAt = -1f;
    }

    /// <param name="silentFor">Seconds since the host was last heard.</param>
    public static void HostLost(float silentFor)
    {
        migrationStartedAt = Now;
        hostSilence = silentFor;
    }

    public static void HostReplaced(bool becameHost)
    {
        string role = becameHost ? "new-host" : "client";
        if (migrationStartedAt >= 0f)
            Write($"migration role={role} silent={Ms(hostSilence)} ms={Ms(Now - migrationStartedAt)}");
        else
            Write($"handover role={role}");
        migrationStartedAt = -1f;
    }

    public static void HostBack()
    {
        if (migrationStartedAt >= 0f)
            Write($"host-back silent={Ms(hostSilence)} ms={Ms(Now - migrationStartedAt)}");
        migrationStartedAt = -1f;
    }

    public static void Write(string text)
    {
        string line = $"{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)} me={Quote(GameSession.PlayerName)} {text}";
        Debug.Log($"[Metrics] {line}");

        try
        {
            File.AppendAllText(FilePath, line + "\n");
        }
        catch (IOException)
        {
            // Another copy is writing; the line is still in the player log.
        }
    }

    /// <summary>Everything recorded on this PC so far.</summary>
    public static string[] ReadAll()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllLines(FilePath) : Array.Empty<string>();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
    }

    private static int Ms(float seconds) => Mathf.RoundToInt(seconds * 1000f);
    private static string Quote(string s) => "\"" + (s ?? "").Replace('"', '\'') + "\"";
}
