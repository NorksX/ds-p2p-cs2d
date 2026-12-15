// Shared between the Unity client, the rendezvous server and the headless test peer.
// Must stay free of UnityEngine so the server and the testbed can compile it as-is.

/// <summary>
/// Wire vocabulary of the rendezvous/lobby service.
///
/// Control messages are ordinary LiteNetLib *unconnected* messages (packet property byte
/// <see cref="UnconnectedProperty"/> followed by a NetDataWriter body whose first field is
/// one of the string tags below). Using LiteNetLib's own unconnected framing means the
/// client sends them from the game socket with SendUnconnectedMessage - which is the whole
/// point: the server observes the same NAT mapping the game traffic uses.
///
/// Relay frames are NOT LiteNetLib packets. They start with <see cref="RelayMagic"/> and are
/// produced/consumed only by <c>RelayLayer</c> and the server.
/// </summary>
public static class OnlineProtocol
{
    /// LiteNetLib PacketProperty.UnconnectedMessage. The server writes this byte in front of
    /// every reply so the client's NetManager raises OnNetworkReceiveUnconnected for it.
    public const byte UnconnectedProperty = 8;

    /// First byte of a relay frame. Its low 5 bits (0x1E = 30) are not a valid LiteNetLib
    /// PacketProperty, so a stray frame can never be mistaken for a game packet.
    public const byte RelayMagic = 0xFE;

    /// The same in every copy of the game and in the server; whoever does not know it is ignored.
    /// A safety net against people who scan for open ports, not a secret: it can be read out of the
    /// game. Change it to lock out old builds (server and game must then be updated together).
    public const string GameKey = "ca602652289157dd";

    /// Magic + IPv4 address (4) + port (2, big-endian).
    public const int RelayHeaderSize = 7;

    public const int DefaultServerPort = 7000;

    /// Second port on the same server, used only to classify the client's NAT mapping
    /// (RFC 5780 style): if the public port seen on ServerPort and ServerPort+1 differ,
    /// the NAT allocates per destination ("symmetric") and direct punching cannot work.
    public const int ProbePortOffset = 1;

    // client -> server. After the tag every message carries the GameKey and the sender's cookie
    // (long, 0 = none yet).
    // UDP senders can be forged, so the server acts only on the cookie it issued for that exact
    // address; anything else is answered with COOKIE and otherwise ignored.
    public const string Hello = "HELLO";       // playerId, natType, stamp   (keepalive + registration; stamp is echoed for RTT)
    public const string Probe = "PROBE";       // (sent to the probe port)
    public const string Host = "HOST";         // lobbyId, name, players, maxPlayers, natType, hostName, hasPassword, secondsRunning, hostRttMs
    public const string Unhost = "UNHOST";     // lobbyId
    public const string List = "LIST";         //
    public const string Join = "JOIN";         // lobbyId
    public const string Report = "REPORT";     // free text, logged by the server for the evaluation
    public const string Health = "HEALTH";     // (server self-probe from its own health endpoint; no registration)

    // server -> client
    public const string Cookie = "COOKIE";     // cookie to put in every later message
    public const string Welcome = "WELCOME";   // yourIp, yourPort, stamp (from the HELLO, 0 if it had none)
    public const string Probed = "PROBED";     // yourPort (as seen on the probe port)
    public const string Lobbies = "LOBBIES";   // count, then {lobbyId, name, ip, port, players, max, natType, hostName, hasPassword, secondsRunning, hostRttMs} * count
    public const string Joining = "JOINING";   // lobbyId, hostIp, hostPort, hostNatType
    public const string NoLobby = "NOLOBBY";   // lobbyId
    public const string Punch = "PUNCH";       // peerIp, peerPort   (host: start sending to this joiner)
    public const string NoRelay = "NORELAY";   // peerIp, peerPort   (relay refused: that peer is not registered)
    public const string Healthy = "HEALTHY";   // reply to HEALTH

    // peer -> peer (unconnected, only to open NAT filters; receivers ignore it)
    public const string PunchPacket = "CS2D_PUNCH";

    // NAT mapping classification, reported by every client.
    public const byte NatUnknown = 0;
    public const byte NatEndpointIndependent = 1; // "easy" / cone: punchable
    public const byte NatSymmetric = 2;           // "hard": always relay

    /// Lobby and player names are cut to this many characters, on the client and again on the
    /// server, so a LOBBIES reply stays small (it is the one reply larger than its request).
    public const int MaxNameLength = 24;

    public static string ClipName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return "";
        name = name.Trim();
        return name.Length <= MaxNameLength ? name : name.Substring(0, MaxNameLength);
    }
}
