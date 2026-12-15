# Generates the thesis-draft diagrams as .drawio files (export to PNG with export_diagrams.ps1).
import html, os, sys

OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "diagrams")
os.makedirs(OUT, exist_ok=True)

INK, MUTED, LIGHT = "#222222", "#8A8A8A", "#F4F4F4"
HOST_F, HOST_S = "#DAE8FC", "#1F4E8C"
PEER_F, PEER_S = "#FFFFFF", "#333333"
SRV_F, SRV_S = "#FFF2CC", "#9C7A00"
DIRECT, RELAY, CTRL, BAD = "#2E7D32", "#C55A11", "#666666", "#C62828"
FONT = "fontFamily=Helvetica;"


def esc(s):
    return html.escape(s, quote=True)


def small(s, size=11, color=None):
    c = f"color:{color};" if color else ""
    return f'<span style="font-size:{size}px;{c}">{s}</span>'


class D:
    def __init__(self, name, w, h):
        self.name, self.w, self.h, self.cells, self.n = name, w, h, [], 0
        self.vertex("", "rounded=0;html=1;fillColor=#FFFFFF;strokeColor=none;", 0, 0, w, h)

    def _id(self):
        self.n += 1
        return f"c{self.n}"

    def vertex(self, label, style, x, y, w, h):
        id = self._id()
        self.cells.append(f'<mxCell id="{id}" value="{esc(label)}" style="{style}" vertex="1" parent="1">'
                          f'<mxGeometry x="{x}" y="{y}" width="{w}" height="{h}" as="geometry"/></mxCell>')
        return id

    def box(self, label, x, y, w, h, fill=PEER_F, stroke=PEER_S, size=13, bold=False, dashed=False,
            rounded=True, fc=INK, align="center", valign="middle", extra=""):
        st = (f"rounded={1 if rounded else 0};arcSize=10;whiteSpace=wrap;html=1;{FONT}fontSize={size};"
              f"fontStyle={1 if bold else 0};fillColor={fill};strokeColor={stroke};strokeWidth=1.5;"
              f"dashed={1 if dashed else 0};fontColor={fc};align={align};verticalAlign={valign};"
              f"spacingLeft=4;spacingRight=4;{extra}")
        return self.vertex(label, st, x, y, w, h)

    def circle(self, label, cx, cy, r, fill=PEER_F, stroke=PEER_S, size=13, bold=True, extra=""):
        st = (f"ellipse;whiteSpace=wrap;html=1;{FONT}fontSize={size};fontStyle={1 if bold else 0};"
              f"fillColor={fill};strokeColor={stroke};strokeWidth=1.5;fontColor={INK};{extra}")
        return self.vertex(label, st, cx - r, cy - r, 2 * r, 2 * r)

    def diamond(self, label, x, y, w, h, size=12):
        st = (f"rhombus;whiteSpace=wrap;html=1;{FONT}fontSize={size};fillColor={LIGHT};strokeColor={PEER_S};"
              f"strokeWidth=1.5;fontColor={INK};")
        return self.vertex(label, st, x, y, w, h)

    def text(self, label, x, y, w, h, size=12, color=INK, align="center", valign="middle", bold=False,
             italic=False, bg="#FFFFFF"):
        fs = (1 if bold else 0) + (2 if italic else 0)
        st = (f"text;html=1;whiteSpace=wrap;{FONT}fontSize={size};fontColor={color};align={align};"
              f"verticalAlign={valign};fontStyle={fs};labelBackgroundColor={bg};spacing=1;")
        return self.vertex(label, st, x, y, w, h)

    def line(self, pts, color=INK, width=1.5, dashed=False, end="block", start="none", extra=""):
        (x1, y1), (x2, y2), mid = pts[0], pts[-1], pts[1:-1]
        st = (f"edgeStyle=none;html=1;rounded=0;endArrow={end};endFill=1;startArrow={start};startFill=1;"
              f"endSize=7;startSize=7;strokeColor={color};strokeWidth={width};dashed={1 if dashed else 0};{extra}")
        arr = "" if not mid else '<Array as="points">' + "".join(f'<mxPoint x="{x}" y="{y}"/>' for x, y in mid) + "</Array>"
        self.cells.append(f'<mxCell id="{self._id()}" style="{st}" edge="1" parent="1"><mxGeometry relative="1" as="geometry">'
                          f'<mxPoint x="{x1}" y="{y1}" as="sourcePoint"/><mxPoint x="{x2}" y="{y2}" as="targetPoint"/>{arr}'
                          f'</mxGeometry></mxCell>')

    def link(self, a, b, color=INK, width=1.5, dashed=False, end="none", start="none", extra=""):
        st = (f"edgeStyle=none;html=1;rounded=0;endArrow={end};endFill=1;startArrow={start};startFill=1;"
              f"endSize=7;startSize=7;strokeColor={color};strokeWidth={width};dashed={1 if dashed else 0};{extra}")
        self.cells.append(f'<mxCell id="{self._id()}" style="{st}" edge="1" parent="1" source="{a}" target="{b}">'
                          f'<mxGeometry relative="1" as="geometry"/></mxCell>')

    # Sequence-diagram helpers.
    def lifeline(self, label, x, top, bottom, fill=PEER_F, stroke=PEER_S, w=150):
        self.box(label, x - w / 2, top, w, 38, fill=fill, stroke=stroke, bold=True)
        self.line([(x, top + 38), (x, bottom)], color=MUTED, width=1, dashed=True, end="none")

    def msg(self, x1, x2, y, label, color=INK, dashed=False, y2=None, lw=None, ly=None, size=12, lx=None):
        y2 = y if y2 is None else y2
        self.line([(x1, y), (x2, y2)], color=color, dashed=dashed)
        if label:
            w = lw or abs(x2 - x1) - 10
            cx = (x1 + x2) / 2 if lx is None else lx
            yy = (min(y, y2) - 21) if ly is None else ly
            self.text(label, cx - w / 2, yy, w, 18, size=size, color=color if color != INK else INK)

    def save(self):
        xml = (f'<mxfile host="drawio" type="device"><diagram id="{self.name}" name="{self.name}">'
               f'<mxGraphModel dx="0" dy="0" grid="0" gridSize="10" guides="1" tooltips="1" connect="1" arrows="1" '
               f'fold="1" page="0" pageScale="1" pageWidth="{self.w}" pageHeight="{self.h}" background="#FFFFFF" '
               f'math="0" shadow="0"><root><mxCell id="0"/><mxCell id="1" parent="0"/>'
               + "".join(self.cells) + "</root></mxGraphModel></diagram></mxfile>")
        with open(os.path.join(OUT, self.name + ".drawio"), "w", encoding="utf-8") as f:
            f.write(xml)


def legend(d, x, y, items, w=230):
    for i, (color, dashed, label) in enumerate(items):
        yy = y + i * 22
        d.line([(x, yy + 9), (x + 40, yy + 9)], color=color, dashed=dashed, end="none", width=2)
        d.text(label, x + 48, yy, w, 18, size=11, align="left")


# ---------------------------------------------------------------- 1. topologies
d = D("topologies", 800, 290)
for i, (title, sub) in enumerate([("(a) Client–server", "every client ↔ dedicated server: n links"),
                                  ("(b) Full mesh", "every pair connected: n(n−1)/2 = 6 links"),
                                  ("(c) Star (host-authoritative)", "every peer ↔ host: n − 1 = 3 links")]):
    x0 = 10 + i * 265
    d.box("", x0, 8, 250, 274, fill="none", stroke="#BBBBBB", dashed=True, rounded=False)
    d.text(f"<b>{title}</b><br>{small(sub)}", x0 + 5, 236, 240, 40, size=12)
    cx, cy = x0 + 125, 118
    if i == 0:
        s = d.box("Server", cx - 45, cy - 22, 90, 44, fill=SRV_F, stroke=SRV_S, bold=True)
        for k, (px, py) in enumerate([(-80, -78), (80, -78), (-80, 78), (80, 78)]):
            c = d.circle(f"C{k + 1}", cx + px, cy + py, 22)
            d.link(s, c)
    elif i == 1:
        pts = [(-70, -70), (70, -70), (-70, 70), (70, 70)]
        ids = [d.circle(f"P{k + 1}", cx + px, cy + py, 22) for k, (px, py) in enumerate(pts)]
        for a in range(4):
            for b in range(a + 1, 4):
                d.link(ids[a], ids[b])
    else:
        h = d.circle("H", cx, cy, 28, fill=HOST_F, stroke=HOST_S)
        for k, (px, py) in enumerate([(-85, -70), (85, -70), (0, 92)]):
            c = d.circle(f"P{k + 2}", cx + px, cy + py, 22)
            d.link(h, c, color=HOST_S, width=2)
d.save()

# ---------------------------------------------------------------- 2. unity lifecycle
d = D("unity-lifecycle", 800, 230)
d.box("", 10, 10, 160, 210, fill="#FAFAFA", stroke="#BBBBBB", dashed=True)
d.text("<b>Initialisation</b>", 15, 16, 150, 18, bg="none")
ids = [d.box(n, 30, 48 + k * 58, 120, 36) for k, n in enumerate(["Awake()", "OnEnable()", "Start()"])]
d.link(ids[0], ids[1], end="block"); d.link(ids[1], ids[2], end="block")
d.box("", 210, 10, 400, 210, fill="#FAFAFA", stroke="#BBBBBB", dashed=True)
d.text("<b>Every frame</b>", 215, 16, 390, 18, bg="none")
fu = d.box("FixedUpdate()<br>" + small("physics, fixed Δt", 11, "#555"), 235, 50, 160, 50)
up = d.box("Update()<br>" + small("input · TickManager", 11, "#555"), 425, 50, 160, 50, fill=HOST_F, stroke=HOST_S)
lu = d.box("LateUpdate()<br>" + small("camera follow", 11, "#555"), 425, 145, 160, 50)
rd = d.box("Rendering<br>" + small("sprites, UI", 11, "#555"), 235, 145, 160, 50)
for a, b in [(fu, up), (up, lu), (lu, rd), (rd, fu)]:
    d.link(a, b, end="block")
d.box("", 650, 10, 140, 210, fill="#FAFAFA", stroke="#BBBBBB", dashed=True)
d.text("<b>Teardown</b>", 655, 16, 130, 18, bg="none")
od = d.box("OnDisable()", 660, 75, 120, 36); ox = d.box("OnDestroy()", 660, 140, 120, 36)
d.link(od, ox, end="block")
d.line([(150, 166), (180, 166), (180, 75), (235, 75)], end="block")
d.line([(610, 115), (630, 115), (630, 93), (660, 93)], end="block")
d.save()

# ---------------------------------------------------------------- 3. system overview
d = D("system-overview", 800, 430)
d.box("", 250, 6, 300, 110, fill="#F7F9FC", stroke="#147EBA", dashed=True, rounded=False)
d.text("AWS · eu-central-1", 256, 10, 160, 16, size=11, color="#147EBA", align="left", bg="none")
d.box("<b>Rendezvous / relay server</b><br>" + small("UDP 7000 · 7001"), 310, 36, 180, 60, fill=SRV_F, stroke=SRV_S)
d.box("<b>Host (P1)</b><br>" + small("authoritative simulation"), 320, 250, 160, 60, fill=HOST_F, stroke=HOST_S)
d.box("<b>P2</b><br>" + small("home router (cone)"), 40, 170, 140, 52)
d.box("<b>P3</b><br>" + small("CGNAT (cone)"), 40, 330, 140, 52)
d.box("<b>P4</b><br>" + small("symmetric NAT"), 620, 250, 140, 52)
d.line([(180, 205), (320, 268)], color=DIRECT, width=2.5, start="block")
d.line([(180, 350), (320, 295)], color=DIRECT, width=2.5, start="block")
d.text("direct", 215, 216, 60, 16, size=11, color=DIRECT)
d.text("direct", 215, 333, 60, 16, size=11, color=DIRECT)
d.line([(110, 170), (110, 66), (310, 66)], color=CTRL, dashed=True, width=1.2, start="block")
d.line([(365, 250), (365, 96)], color=CTRL, dashed=True, width=1.2, start="block")
d.line([(690, 250), (690, 66), (490, 66)], color=RELAY, width=2.5, start="block")
d.line([(435, 96), (435, 250)], color=RELAY, width=2.5, start="block")
d.text("relayed game traffic", 590, 150, 170, 16, size=11, color=RELAY)
d.text("control: HELLO · HOST · JOIN", 120, 46, 180, 16, size=11, color=CTRL)
d.box("", 520, 335, 270, 85, fill="#FFFFFF", stroke="#CCCCCC", rounded=False)
legend(d, 532, 344, [(DIRECT, False, "direct peer-to-peer UDP"), (RELAY, False, "game traffic through the relay"),
                     (CTRL, True, "control messages (rendezvous)")], w=200)
d.save()

# ---------------------------------------------------------------- 4. client layers
d = D("client-layers", 800, 360)
layers = [
    ("Gameplay", "#FFFFFF", ["Player controller", "Zombie AI<br>(flow field)", "Weapons &amp; waves", "UI: menus, HUD,<br>server browser"]),
    ("Simulation", "#FFFFFF", ["TickManager<br>(30 Hz)", "PlayerTickSimulation<br>(prediction)", "RemoteInterpolator", "NetworkStateHost /<br>StateReceiver"]),
    ("Session", HOST_F, ["NetworkManager<br>(roster, election)", "HostQualityMonitor<br>(RTT matrix)", "LanDiscovery", "OnlineLobby<br>(rendezvous)"]),
    ("Transport", "#FFFFFF", ["MessageSerializer", "LiteNetLib<br>NetManager", "RelayLayer<br>(PacketLayerBase)", "NetPeer per<br>connection"]),
]
for i, (name, fill, comps) in enumerate(layers):
    y = 10 + i * 70
    d.box("", 10, y, 780, 60, fill="#FAFAFA", stroke="#BBBBBB", rounded=False)
    d.text(f"<b>{name}</b>", 16, y, 100, 60, size=13, align="left", bg="none")
    for k, c in enumerate(comps):
        d.box(c, 130 + k * 165, y + 8, 152, 44, fill=fill, stroke=HOST_S if fill == HOST_F else PEER_S, size=12)
d.box("<b>UDP socket :7777</b> — one socket for game traffic, RTT probes, punching, rendezvous and relay",
      10, 300, 780, 46, fill=SRV_F, stroke=SRV_S, size=12)
for i in range(4):
    d.line([(60, 70 + i * 70), (60, 80 + i * 70)], color=MUTED, end="block", start="block", width=1.2)
d.save()

# ---------------------------------------------------------------- 5. peer -> host: prediction / reconciliation
d = D("peer-to-host", 800, 450)
C, H = 230, 620
d.lifeline("Client (peer)", C, 8, 440)
d.lifeline("Host", H, 8, 440, fill=HOST_F, stroke=HOST_S)
d.box("tick n: read input,<br>move locally, store pos[n]", 10, 60, 205, 44, fill=LIGHT, size=11)
d.msg(C, H, 110, "InputCommand(n, move, aim) · Sequenced", y2=160, color=HOST_S, lw=330, ly=106, lx=430)
d.box("apply input n,<br>simulate tick", 630, 160, 160, 40, fill=LIGHT, size=11)
d.box("ticks n+1 … n+k predicted,<br>inputs kept in a buffer", 10, 150, 205, 44, fill=LIGHT, size=11)
d.msg(H, C, 215, "StateUpdate(ackTick = n, position) · Sequenced", y2=265, color=HOST_S, dashed=True, lw=330, ly=212, lx=430)
d.box("compare pos[n] with<br>the authoritative position", 10, 262, 205, 44, fill=LIGHT, size=11)
d.diamond("error ≤<br>tolerance?", 165, 318, 130, 64, size=11)
d.box("forget history ≤ n<br>(prediction was right)", 10, 390, 170, 46, fill="#E8F5E9", stroke=DIRECT, size=11)
d.box("snap to host position,<br>replay inputs n+1 … now", 300, 390, 200, 46, fill="#FDECEA", stroke=BAD, size=11)
d.line([(200, 368), (130, 390)], end="block"); d.text("yes", 140, 370, 30, 14, size=11, bg="none")
d.line([(270, 368), (360, 390)], end="block"); d.text("no", 322, 366, 30, 14, size=11, bg="none")
d.line([(C, 306), (C, 318)], end="block", color=INK)
d.save()

# ---------------------------------------------------------------- 6. host -> peers fan-out
d = D("host-to-peers", 800, 380)
d.box("<b>Host</b><br>" + small("simulates tick t for everyone"), 40, 100, 170, 100, fill=HOST_F, stroke=HOST_S)
for i, name in enumerate(["P2", "P3", "P4"]):
    py = 20 + i * 102
    d.box(f"<b>{name}</b><br>" + small("predicts itself, interpolates others"), 590, py, 190, 56)
    cy = py + 28
    hy = 135 + i * 15
    d.line([(210, hy - 5), (590, cy - 7)], color=HOST_S, width=2.2)
    d.line([(590, cy + 7), (210, hy + 9)], color=CTRL, dashed=True, width=1.3)
d.text("StateUpdate · ZombieState · ShootEvent · SessionRoster", 250, 112, 300, 16, size=11, color=HOST_S)
d.text("InputCommand", 330, 170, 110, 16, size=11, color=CTRL)
d.box("", 40, 300, 740, 70, fill="#FFFFFF", stroke="#CCCCCC", rounded=False)
legend(d, 52, 308, [(HOST_S, False, "host → peers, every tick (33 ms): positions + ackTick, ≤ 40 zombies (Sequenced); shots, roster (ReliableOrdered)"),
                    (CTRL, True, "peer → host, every tick: the local player's input (Sequenced) — the only gameplay data a peer sends")], w=680)
d.save()

# ---------------------------------------------------------------- 7. interpolation timeline
d = D("interpolation", 800, 220)
d.line([(30, 120), (780, 120)], end="block", width=1.5)
d.text("time", 740, 126, 40, 16, size=11, color=MUTED)
xs = [60, 192, 324, 456, 588]
d.box("", 192, 92, 132, 56, fill="#E3EEF9", stroke="none", rounded=False)
for k, x in enumerate(xs):
    d.circle("", x, 120, 6, fill=HOST_S, stroke=HOST_S)
    d.text(f"s<sub>{k + 1}</sub>", x - 20, 128, 40, 16, size=12, bg="none")
d.line([(700, 50), (700, 150)], color=BAD, end="none", width=2)
d.text("now (Time.time)", 640, 30, 120, 16, size=11, color=BAD)
d.line([(300, 50), (300, 150)], color=HOST_S, end="none", width=2, dashed=True)
d.text("render time", 250, 30, 100, 16, size=11, color=HOST_S)
d.line([(300, 175), (700, 175)], color=INK, start="block", end="block", width=1)
d.text("RenderDelay = 100 ms", 420, 180, 160, 16, size=11)
d.text("Lerp(s<sub>2</sub>, s<sub>3</sub>, t),  t = 0.82", 105, 68, 185, 16, size=11, color=HOST_S, align="right")
d.text("snapshots arrive every tick ≈ 33 ms", 30, 196, 230, 16, size=11, color=MUTED, align="left")
d.save()

# ---------------------------------------------------------------- 8. join sequence
d = D("join-sequence", 800, 470)
J, H, P = 120, 420, 700
d.lifeline("Joiner", J, 8, 460)
d.lifeline("Host", H, 8, 460, fill=HOST_F, stroke=HOST_S)
d.lifeline("Existing peer", P, 8, 460)
d.msg(J, H, 80, "ConnectRequest (LiteNetLib)")
d.msg(H, J, 115, "accept (host accepts everyone)", dashed=True)
d.msg(J, H, 155, "JoinLobbyRequest(playerId, name, listenPort)")
d.box("AllocateSpawnSlot()<br>RegisterPeer()", 430, 163, 150, 40, fill=LIGHT, size=11)
d.msg(H, J, 225, "JoinLobbyResponse(accepted, slot, hostId)", dashed=True)
d.msg(H, J, 268, "SessionRoster(players, ip:port)", color=HOST_S)
d.msg(H, P, 268, "SessionRoster", color=HOST_S)
d.box("SyncToRoster(): spawn missing players,<br>remove absent ones (idempotent)", 20, 290, 250, 40, fill=LIGHT, size=11)
d.box("SyncToRoster(): spawns the joiner", 560, 290, 230, 40, fill=LIGHT, size=11)
d.msg(H, J, 370, "StateUpdate · ZombieState (every tick)", color=HOST_S)
d.msg(H, P, 370, "StateUpdate · ZombieState", color=HOST_S)
d.msg(J, H, 415, "InputCommand (every tick)", color=CTRL, dashed=True)
d.msg(P, H, 415, "InputCommand", color=CTRL, dashed=True)
d.save()

# ---------------------------------------------------------------- 9. migration topology
d = D("migration-topology", 800, 290)
titles = [("(a) Host fails", "peers lose the host"), ("(b) Temporary mesh", "survivors connect and vote"),
          ("(c) New star", "P3 hosts; mesh links dropped")]
for i, (t, s) in enumerate(titles):
    x0 = 10 + i * 265
    d.box("", x0, 8, 250, 274, fill="none", stroke="#BBBBBB", dashed=True, rounded=False)
    d.text(f"<b>{t}</b><br>{small(s)}", x0 + 5, 236, 240, 40, size=12)
    cx, cy = x0 + 125, 118
    pos = {"P2": (cx - 85, cy - 75), "P3": (cx + 85, cy - 75), "P4": (cx, cy + 90)}
    if i == 0:
        h = d.circle("H", cx, cy, 28, fill="#EEEEEE", stroke=MUTED, extra="dashed=1;fontColor=#999999;")
        for n, (px, py) in pos.items():
            c = d.circle(n, px, py, 22)
            d.link(h, c, color=MUTED, dashed=True)
        d.text("✕", cx - 20, cy - 25, 40, 50, size=40, color=BAD, bg="none")
    elif i == 1:
        ids = {n: d.circle(n, px, py, 22, fill=HOST_F if n == "P3" else PEER_F, stroke=HOST_S if n == "P3" else PEER_S)
               for n, (px, py) in pos.items()}
        d.link(ids["P2"], ids["P3"], color=INK, start="block", end="block")
        d.link(ids["P3"], ids["P4"], color=INK, start="block", end="block")
        d.link(ids["P2"], ids["P4"], color=INK, start="block", end="block")
        d.text("vote", cx - 18, cy - 92, 36, 14, size=11, color=HOST_S)
        d.text("vote", cx + 52, cy + 8, 36, 14, size=11, color=HOST_S)
    else:
        ids = {n: d.circle(n, px, py, 28 if n == "P3" else 22, fill=HOST_F if n == "P3" else PEER_F,
                           stroke=HOST_S if n == "P3" else PEER_S) for n, (px, py) in pos.items()}
        d.link(ids["P3"], ids["P2"], color=HOST_S, width=2)
        d.link(ids["P3"], ids["P4"], color=HOST_S, width=2)
        d.text("new host", cx + 50, cy - 40, 70, 14, size=11, color=HOST_S)
for i in range(2):
    d.line([(262 + i * 265, 140), (273 + i * 265, 140)], end="block", width=2)
d.save()

# ---------------------------------------------------------------- 10. migration timeline
d = D("migration-timeline", 800, 520)
X = {"H": 90, "P2": 300, "P3": 510, "P4": 720}
d.lifeline("Old host", X["H"], 8, 125, fill=HOST_F, stroke=HOST_S, w=130)
for n in ("P2", "P3", "P4"):
    d.lifeline(n, X[n], 8, 510, w=130)
d.msg(X["H"], X["P2"], 72, "Heartbeat (every 200 ms)", color=MUTED)
d.line([(X["H"], 72), (X["P4"], 72)], color=MUTED, width=1)
d.text("✕", X["H"] - 18, 108, 36, 36, size=28, color=BAD, bg="none")
d.text("crash", X["H"] + 18, 116, 50, 16, size=11, color=BAD, align="left")
d.box("", X["P2"] - 6, 90, 12, 120, fill=LIGHT, stroke=MUTED, rounded=False)
d.text("no heartbeat from the host<br>for 5 s (HOST_TIMEOUT)", X["P2"] + 12, 125, 180, 34, size=11, align="left")
d.box("every survivor: BeginHostMigration() → DialSurvivors() — connect to all roster peers", 200, 222, 590, 30,
      fill=LIGHT, size=11)
d.line([(X["P2"], 282), (X["P3"], 282)], start="block"); d.text("connect", 365, 263, 80, 16, size=11)
d.line([(X["P3"], 282), (X["P4"], 282)], start="block"); d.text("connect", 575, 263, 80, 16, size=11)
d.line([(X["P2"], 302), (X["P4"], 302)], start="block", color=MUTED)
d.box("wait for survivors, then ChooseCandidate(): round 1 lowest average RTT → P3 (later rounds: lowest id)", 200, 320, 590, 30, fill=LIGHT, size=11)
d.msg(X["P3"], X["P2"], 385, "HostElectionRequest(round 1)", color=HOST_S)
d.msg(X["P3"], X["P4"], 385, "HostElectionRequest", color=HOST_S)
d.msg(X["P2"], X["P3"], 425, "HostElectionResponse(yes)", dashed=True)
d.msg(X["P4"], X["P3"], 425, "HostElectionResponse(yes)", dashed=True)
d.box("V = 3 &gt; ⌊3/2⌋ = 1 → ClaimHostRole()", X["P3"] - 95, 437, 190, 26, fill=HOST_F, stroke=HOST_S, size=11)
d.msg(X["P3"], X["P2"], 492, "HostClaim + SessionRoster", color=HOST_S)
d.msg(X["P3"], X["P4"], 492, "HostClaim + SessionRoster", color=HOST_S)
d.save()

# ---------------------------------------------------------------- 11. RTT probes + matrix
d = D("rtt-matrix", 800, 300)
A, B = 70, 290
d.lifeline("Peer A", A, 8, 240, w=110)
d.lifeline("Peer B", B, 8, 240, w=110)
d.msg(A, B, 75, "CS2D_PING(seq, t₀)", y2=120, ly=72)
d.msg(B, A, 140, "CS2D_PONG(seq, t₀)", y2=185, dashed=True, ly=137)
d.box("S = t₁ − t₀<br>RttStats.AddSample(S)", 10, 195, 140, 40, fill=LIGHT, size=11)
d.text("every 3 s, unconnected messages on the game socket, between all pairs", 10, 255, 330, 34, size=11,
       color=MUTED, align="left")
names = ["H", "A", "B", "C"]
cost = {("H", "A"): 400, ("H", "B"): 500, ("H", "C"): 600, ("A", "B"): 100, ("A", "C"): 200, ("B", "C"): 300}
gx, gy, cw, ch = 440, 40, 80, 34
d.text("from \\ to", gx - cw + 4, gy, cw - 8, ch, size=11, color=MUTED, bg="none")
for j, n in enumerate(names):
    d.box(f"<b>{n}</b>", gx + j * cw, gy, cw, ch, fill=HOST_F if n == "H" else LIGHT, stroke="#999999", rounded=False, size=12)
    d.box(f"<b>{n}</b>", gx - cw, gy + (j + 1) * ch, cw, ch, fill=HOST_F if n == "H" else LIGHT, stroke="#999999", rounded=False, size=12)
for i, r in enumerate(names):
    for j, c in enumerate(names):
        v = "—" if r == c else str(cost.get((r, c), cost.get((c, r))))
        d.box(v, gx + j * cw, gy + (i + 1) * ch, cw, ch, fill="#FFFFFF", stroke="#999999", rounded=False, size=12)
for j, (n, m) in enumerate(zip(names, ["500", "233", "300", "367"])):
    hl = n == "A"
    d.box(f"<b>{m}</b>", gx + j * cw, gy + 5 * ch + 6, cw, ch, fill="#E8F5E9" if hl else "#FFF2CC",
          stroke=DIRECT if hl else SRV_S, rounded=False, size=12)
d.text("C(x)", gx - cw, gy + 5 * ch + 6, cw - 6, ch, size=12, bold=True, bg="none")
d.text("link cost c(p, x) = EstimatedRTT + 4·DevRTT [ms]; C(x) = mean of column x", gx - cw, gy + 6 * ch + 16, 400, 18,
       size=11, color=MUTED)
d.save()

# ---------------------------------------------------------------- 12. proactive migration flow
d = D("proactive-flow", 800, 240)
st = d.box("Periodic check<br>" + small("every 30 s"), 15, 50, 130, 56, fill=LIGHT)
q1 = d.diamond("≥ 3 players, full<br>coverage, cooldown<br>over?", 185, 34, 160, 88, size=11)
q2 = d.diamond("C(host) &gt; f · C(best)<br>and gap ≥ 100 ms?", 385, 34, 170, 88, size=11)
q3 = d.diamond("held for 2<br>checks in a row?", 600, 34, 160, 88, size=11)
a1 = d.box("challenger dials the mesh,<br>HostElectionRequest(proactive)", 570, 175, 220, 54, fill=HOST_F, stroke=HOST_S, size=11)
a2 = d.box("voters re-check with their<br>own matrix and vote", 320, 175, 200, 54, size=11)
a3 = d.box("majority → HostClaim;<br>old host steps down", 70, 175, 200, 54, fill="#E8F5E9", stroke=DIRECT, size=11)
d.link(st, q1, end="block"); d.link(q1, q2, end="block"); d.link(q2, q3, end="block")
d.link(q3, a1, end="block"); d.link(a1, a2, end="block"); d.link(a2, a3, end="block")
for x in (265, 470, 680):
    d.line([(x, 34), (x, 14), (80, 14), (80, 50)], color=MUTED, width=1.2)
    d.text("no", x + 4, 16, 24, 14, size=11, color=MUTED, align="left", bg="none")
d.text("yes", 347, 60, 30, 14, size=11, bg="none"); d.text("yes", 557, 60, 30, 14, size=11, bg="none")
d.text("yes", 684, 132, 30, 14, size=11, align="left", bg="none")
d.save()

# ---------------------------------------------------------------- 13. NAT punch join
d = D("nat-punch", 800, 560)
J, S, H = 110, 400, 690
d.lifeline("Joiner", J, 8, 550)
d.lifeline("Rendezvous server", S, 8, 550, fill=SRV_F, stroke=SRV_S, w=170)
d.lifeline("Host", H, 8, 550, fill=HOST_F, stroke=HOST_S)
d.msg(J, S, 78, "HELLO(name)", color=CTRL); d.msg(H, S, 78, "HELLO(name)", color=CTRL)
d.msg(S, J, 108, "WELCOME(public ip:port)", color=CTRL, dashed=True); d.msg(S, H, 108, "WELCOME", color=CTRL, dashed=True)
d.msg(J, S, 150, "PROBE → port 7001", color=CTRL); d.msg(H, S, 150, "PROBE → port 7001", color=CTRL)
d.msg(S, J, 180, "PROBED(port)", color=CTRL, dashed=True); d.msg(S, H, 180, "PROBED(port)", color=CTRL, dashed=True)
d.box("same port in WELCOME and PROBED → cone, else symmetric", 150, 190, 500, 26, fill=LIGHT, size=11)
d.msg(H, S, 250, "HOST(lobby, NAT type) every 2 s", color=CTRL)
d.msg(J, S, 280, "LIST", color=CTRL); d.msg(S, J, 310, "LOBBIES(…)", color=CTRL, dashed=True)
d.msg(J, S, 350, "JOIN(lobbyId)", color=CTRL)
d.msg(S, H, 385, "PUNCH(joiner ip:port)", color=SRV_S); d.msg(S, J, 385, "JOINING(host ip:port, NAT)", color=SRV_S)
d.msg(H, J, 430, "CS2D_PUNCH × 6 (opens the host's NAT mapping)", color=DIRECT, dashed=True)
d.msg(J, H, 470, "LiteNetLib ConnectRequest, every 0.5 s", color=DIRECT)
d.msg(H, J, 508, "accept → JoinLobbyRequest … (then as on a LAN)", color=DIRECT, dashed=True)
d.save()

# ---------------------------------------------------------------- 14. NAT types
d = D("nat-types", 800, 290)
for i, (title, p2, verdict, col) in enumerate([
        ("(a) Endpoint-independent mapping (“cone”)", "40001", "same public port → punchable", DIRECT),
        ("(b) Endpoint-dependent mapping (“symmetric”)", "52877", "ports differ → use the relay", RELAY)]):
    x0 = 10 + i * 395
    d.box("", x0, 8, 385, 274, fill="none", stroke="#BBBBBB", dashed=True, rounded=False)
    d.text(f"<b>{title}</b>", x0 + 5, 14, 375, 18, size=12)
    c = d.box("Player<br>" + small("192.168.1.10:7777"), x0 + 12, 115, 100, 50)
    n = d.box("<b>NAT</b><br>" + small("203.0.113.7"), x0 + 150, 105, 70, 70, fill=LIGHT, rounded=False)
    s1 = d.box("server<br>:7000", x0 + 290, 55, 80, 44, fill=SRV_F, stroke=SRV_S)
    s2 = d.box("server<br>:7001", x0 + 290, 180, 80, 44, fill=SRV_F, stroke=SRV_S)
    d.link(c, n, end="block")
    d.line([(x0 + 220, 125), (x0 + 290, 77)], end="block")
    d.line([(x0 + 220, 155), (x0 + 290, 202)], end="block", color=col)
    d.text(":40001", x0 + 222, 82, 56, 16, size=11)
    d.text(":" + p2, x0 + 222, 184, 56, 16, size=11, color=col, bold=True)
    d.text(verdict, x0 + 20, 240, 345, 20, size=12, color=col, bold=True)
d.save()

# ---------------------------------------------------------------- 15. relay states
d = D("relay-states", 800, 300)
d.circle("", 40, 140, 9, fill=INK, stroke=INK)
pend = d.box("<b>Pending</b><br>" + small("send directly, count sends"), 150, 110, 180, 60, fill=LIGHT)
dire = d.box("<b>Direct</b><br>" + small("normal UDP to the peer"), 570, 20, 180, 60, fill="#E8F5E9", stroke=DIRECT)
rel = d.box("<b>Relayed</b><br>" + small("wrap and send to the server"), 570, 200, 180, 60, fill="#FBE9E7", stroke=RELAY)
d.line([(49, 140), (150, 140)], end="block")
d.line([(330, 125), (570, 50)], end="block", color=DIRECT)
d.text("a packet arrives directly from the peer", 350, 52, 200, 34, size=11, color=DIRECT)
d.line([(330, 155), (570, 230)], end="block", color=RELAY)
d.text("&gt; 4 sends and ≥ 2 s without a reply,<br>or a packet arrives via the relay", 340, 200, 220, 34, size=11, color=RELAY)
d.line([(40, 149), (40, 284), (660, 284), (660, 260)], end="block", color=RELAY, dashed=True)
d.text("ForceRelay: own or the peer's NAT is symmetric", 160, 276, 300, 16, size=11, color=RELAY)
d.line([(200, 110), (200, 80), (280, 80), (280, 110)], end="block", color=MUTED, width=1.2)
d.text("idle &gt; 5 s: reset the counter", 170, 60, 150, 16, size=11, color=MUTED)
d.line([(570, 250), (260, 250), (260, 170)], end="block", color=MUTED, width=1.2, dashed=True)
d.text("NORELAY: peer not registered → direct only", 270, 252, 240, 16, size=11, color=MUTED, align="left")
d.save()

# ---------------------------------------------------------------- 16. relay frame
d = D("relay-frame", 800, 230)
fields = [("0xFE", 70, "1 B"), ("IPv4 address", 140, "4 B"), ("port (BE)", 110, "2 B"), ("LiteNetLib packet — unchanged", 360, "n B")]
for row, (title, who, y) in enumerate([("A → server", "B", 40), ("server → B", "A", 150)]):
    d.text(f"<b>{title}</b>", 0, y, 105, 40, size=12, bg="none")
    x = 110
    for k, (name, w, size) in enumerate(fields):
        label = name if k in (0, 3) else f"{name} of <b>{who}</b>"
        fill = "#FBE9E7" if k < 3 else LIGHT
        d.box(label, x, y, w, 40, fill=fill, stroke=RELAY if k < 3 else "#999999", rounded=False, size=12)
        if row == 0:
            d.text(size, x, y - 20, w, 16, size=11, color=MUTED, bg="none")
        x += w
d.line([(180, 90), (180, 140)], end="block", color=RELAY)
d.text("server: sender registered? token bucket OK? → rewrite the header to name the <b>sender</b>", 190, 104, 560, 18,
       size=11, color=RELAY, align="left")
d.text("7-byte header; 0xFE is never a valid first byte of a LiteNetLib packet", 110, 200, 680, 18, size=11, color=MUTED, align="left")
d.save()

# ---------------------------------------------------------------- 17. AWS infrastructure
RES = ("shape=mxgraph.aws4.resourceIcon;resIcon=mxgraph.aws4.{icon};sketch=0;fillColor={color};strokeColor=#ffffff;"
       "dashed=0;verticalLabelPosition=bottom;verticalAlign=top;align=center;html=1;" + FONT + "fontSize=11;"
       "aspect=fixed;pointerEvents=1;fontColor=#232F3E;labelBackgroundColor=#ffffff;")
GRP = ("points=[];outlineConnect=0;gradientColor=none;html=1;whiteSpace=wrap;" + FONT + "fontSize=12;fontStyle=0;"
       "container=0;pointerEvents=0;collapsible=0;recursiveResize=0;shape=mxgraph.aws4.group;verticalAlign=top;"
       "align=left;spacingLeft=30;")
d = D("aws-infra", 800, 500)
def grp(label, icon, stroke, fill, fc, x, y, w, h, dashed=0, extra=""):
    d.vertex(label, GRP + f"grIcon=mxgraph.aws4.{icon};strokeColor={stroke};fillColor={fill};fontColor={fc};dashed={dashed};{extra}", x, y, w, h)
def res(label, icon, color, x, y, s=48):
    return d.vertex(label, RES.format(icon=icon, color=color), x, y, s, s)
d.vertex("<b>Players</b><br>game clients", "sketch=0;outlineConnect=0;fontColor=#232F3E;fillColor=#232F3D;strokeColor=none;"
         "verticalLabelPosition=bottom;verticalAlign=top;align=center;html=1;" + FONT + "fontSize=11;aspect=fixed;"
         "shape=mxgraph.aws4.users;", 20, 200, 48, 48)
grp("AWS Cloud", "group_aws_cloud_alt", "#232F3E", "none", "#232F3E", 110, 8, 680, 484)
grp("eu-central-1", "group_region", "#147EBA", "none", "#147EBA", 125, 40, 650, 440, dashed=1)
grp("VPC 10.40.0.0/24", "group_vpc2", "#8C4FFF", "none", "#8C4FFF", 140, 72, 430, 395)
for k, az in enumerate(["AZ a · public subnet", "AZ b · public subnet"]):
    grp(az, "group_security_group", "#7AA116", "#F2F6E8", "#248814", 160 + k * 205, 110, 190, 340, extra="grStroke=0;")
nlb = d.vertex("<b>Network Load Balancer</b><br>UDP 7000 · 7001<br>client ip:port preserved", RES.format(icon="elastic_load_balancing", color="#8C4FFF") + "labelPosition=right;verticalLabelPosition=middle;align=left;verticalAlign=middle;spacingLeft=4;", 331, 150, 48, 48)
grp("Auto Scaling group · one instance, in AZ a or b", "group_auto_scaling_group", "#D86613", "none", "#D86613", 180, 290, 370, 150, dashed=1)
ec2 = d.vertex("<b>EC2 t4g.small</b><br>rendezvous + relay<br>systemd, /healthz :8081", RES.format(icon="ec2", color="#ED7100") + "labelPosition=left;verticalLabelPosition=middle;align=right;verticalAlign=middle;spacingRight=4;", 331, 340, 48, 48)
s3 = res("<b>S3</b><br>releases/&lt;sha&gt;.tar.gz", "s3", "#7AA116", 650, 90)
ssm = res("<b>SSM Parameter Store</b><br>/rendezvous/release", "systems_manager", "#E7157B", 650, 190)
cw = res("<b>CloudWatch Logs</b><br>/rendezvous/server", "cloudwatch_2", "#E7157B", 650, 290)
iam = res("<b>IAM role</b><br>instance profile", "identity_and_access_management", "#DD344C", 650, 385)
d.line([(68, 224), (331, 174)], end="block", color=INK, width=2)
d.text("UDP 7000 / 7001", 120, 178, 110, 16, size=11)
d.line([(355, 198), (355, 340)], end="block", color=INK, width=2)
d.line([(372, 340), (372, 198)], end="block", color=MUTED, width=1.2, dashed=True)
d.text("health check<br>HTTP :8081", 378, 250, 80, 30, size=10, color=MUTED, align="left")
d.line([(379, 352), (520, 352), (520, 114), (650, 114)], end="block", color=CTRL, width=1.2)
d.line([(520, 214), (650, 214)], end="block", color=CTRL, width=1.2)
d.line([(379, 372), (600, 372), (600, 314), (650, 314)], end="block", color=CTRL, width=1.2)
d.text("on boot: read pointer,<br>download release", 524, 128, 120, 30, size=10, color=CTRL, align="left")
d.text("logs", 600, 296, 40, 14, size=10, color=CTRL)
d.save()

# ---------------------------------------------------------------- 18. delivery pipeline
d = D("delivery", 800, 270)
row1 = [("git push / pull request", LIGHT, PEER_S),
        ("<b>GitHub Actions</b><br>" + small("xUnit · NAT testbed · terraform fmt / validate / test · tflint"), "#FFFFFF", PEER_S),
        ("<b>deploy-server.sh</b><br>" + small("dotnet publish linux-arm64"), "#FFFFFF", PEER_S),
        ("<b>S3</b><br>" + small("releases/&lt;sha&gt;.tar.gz"), "#F2F6E8", "#7AA116"),
        ("<b>SSM</b><br>" + small("/rendezvous/release = &lt;sha&gt;"), "#FCE4F1", "#E7157B")]
xs, w = [10, 170, 340, 490, 640], [140, 150, 130, 130, 150]
ids = [d.box(t, x, 30, ww, 70, fill=f, stroke=s, size=12) for (t, f, s), x, ww in zip(row1, xs, w)]
for a, b in zip(ids, ids[1:]):
    d.link(a, b, end="block")
r2 = [d.box("<b>ASG instance refresh</b><br>" + small("launch before terminate"), 600, 160, 190, 64, fill="#FFF3E0", stroke="#D86613", size=12),
      d.box("<b>new instance boots</b><br>" + small("user data: read pointer, download, start systemd unit"), 330, 160, 230, 64, size=12),
      d.box("<b>NLB health check passes</b><br>" + small("traffic moves; old instance terminated"), 60, 160, 230, 64, fill="#E8F5E9", stroke=DIRECT, size=12)]
d.line([(715, 100), (715, 160)], end="block")
d.link(r2[0], r2[1], end="block"); d.link(r2[1], r2[2], end="block")
d.text("rollback: deploy-server.sh &lt;older sha&gt; moves the pointer back and refreshes again", 60, 236, 600, 18,
       size=11, color=MUTED, align="left")
d.save()

# ---------------------------------------------------------------- 19. NAT testbed
d = D("nat-testbed", 800, 350)
d.box("<b>rendezvous server</b><br>" + small(".10"), 330, 10, 140, 50, fill=SRV_F, stroke=SRV_S)
d.box("Docker network “internet” — 198.51.100.0/24 (TEST-NET-2, never routed)", 20, 90, 760, 30, fill="#E3EEF9",
      stroke=HOST_S, rounded=False, size=12)
d.line([(400, 60), (400, 90)], end="none", width=2)
for i, (r, ip, lan, who) in enumerate([("router-a", ".2", "10.0.1.0/24", "Alice (host)"),
                                       ("router-b", ".3", "10.0.2.0/24", "Bob"), ("router-c", ".4", "10.0.3.0/24", "Carol")]):
    x = 40 + i * 255
    d.box(f"<b>{r}</b> {ip}<br>" + small("iptables MASQUERADE<br>cone, or --random-fully = symmetric"), x, 150, 210, 66,
          fill=LIGHT, rounded=False, size=12)
    d.line([(x + 105, 120), (x + 105, 150)], end="none", width=2)
    d.text(lan, x + 112, 230, 100, 16, size=11, color=MUTED, align="left")
    d.line([(x + 105, 216), (x + 105, 260)], end="none", width=2)
    d.box(f"<b>{who}</b><br>" + small("headless peer: same LiteNetLib + RelayLayer"), x, 260, 210, 56, size=12)
d.text("each scenario sets every router to cone or symmetric; pairs pass only if pings, a connection and 30 Hz traffic all work",
       20, 324, 760, 18, size=11, color=MUTED)
d.save()

print("ok", len(os.listdir(OUT)))
