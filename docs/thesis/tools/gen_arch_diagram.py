import html, sys
OUT = sys.argv[1]

def esc(s): return html.escape(s, quote=True)
def lbl(title, sub=None):
    v = f"<b>{title}</b>" + (f"<div>{sub}</div>" if sub else "")
    return esc(v)

PTS = "points=[[0,0],[0.25,0],[0.5,0],[0.75,0],[1,0],[1,0.25],[1,0.5],[1,0.75],[1,1],[0.75,1],[0.5,1],[0.25,1],[0,1],[0,0.75],[0,0.5],[0,0.25]];"
GROUP = PTS + "outlineConnect=0;gradientColor=none;html=1;whiteSpace=wrap;fontSize=12;fontStyle=0;container=0;pointerEvents=0;collapsible=0;recursiveResize=0;shape=mxgraph.aws4.group;verticalAlign=top;align=left;spacingLeft=30;"
RES = "shape=mxgraph.aws4.resourceIcon;resIcon=mxgraph.aws4.{icon};labelBackgroundColor=#ffffff;sketch=0;fillColor={color};strokeColor=#ffffff;dashed=0;verticalLabelPosition=bottom;verticalAlign=top;align=center;html=1;fontSize=12;fontStyle=0;aspect=fixed;pointerEvents=1;fontColor=#232F3E;"
SUB = "sketch=0;outlineConnect=0;fontColor=#232F3E;gradientColor=none;fillColor={color};strokeColor=none;dashed=0;verticalLabelPosition=bottom;verticalAlign=top;align=center;html=1;fontSize=12;fontStyle=0;aspect=fixed;pointerEvents=1;labelBackgroundColor=#ffffff;shape=mxgraph.aws4.{shape};"
TEXT = "text;html=1;align={align};verticalAlign={valign};whiteSpace=wrap;strokeColor=none;fillColor=none;fontSize={size};fontStyle={bold};fontColor={color};"
COMPUTE, STORAGE, NET, MGMT, SEC, DARK = "#ED7100", "#7AA116", "#8C4FFF", "#E7157B", "#DD344C", "#232F3D"
P2P, RELAY, CTRL, OPS = "#2E7D32", "#D86613", "#232F3E", "#5A6B86"

class Page:
    def __init__(self, name, pid, w, h):
        self.name, self.pid, self.w, self.h = name, pid, w, h
        self.cells, self.edges, self.front = [], [], []
        self.v("bg", "", "rounded=0;html=1;fillColor=#FFFFFF;strokeColor=none;", 0, 0, w, h)
    def v(self, id, value, style, x, y, w, h, front=False):
        (self.front if front else self.cells).append(f'<mxCell id="{self.pid}-{id}" value="{value}" style="{style}" vertex="1" parent="1"><mxGeometry x="{x}" y="{y}" width="{w}" height="{h}" as="geometry"/></mxCell>')
    def text(self, id, value, x, y, w, h, size=12, bold=0, color="#232F3E", align="left", valign="top"):
        self.v(id, esc(value), TEXT.format(align=align, valign=valign, size=size, bold=bold, color=color), x, y, w, h)
    def box(self, id, value, x, y, w, h, fill, stroke, fontcolor=None, dashed=0, size=13, bold=1, extra=""):
        self.v(id, esc(value), f"rounded=1;arcSize=4;whiteSpace=wrap;html=1;fillColor={fill};strokeColor={stroke};strokeWidth=1.5;dashed={dashed};verticalAlign=top;align=left;spacingLeft=12;spacingTop=6;fontSize={size};fontStyle={bold};fontColor={fontcolor or stroke};pointerEvents=0;{extra}", x, y, w, h)
    def group(self, id, value, gr, stroke, fill, fontcolor, x, y, w, h, dashed=0, extra=""):
        self.v(id, value, GROUP + f"grIcon=mxgraph.aws4.{gr};strokeColor={stroke};fillColor={fill};fontColor={fontcolor};dashed={dashed};{extra}", x, y, w, h)
    def zone(self, id, value, x, y, w, h):  # availability zone: dashed blue, no icon
        self.v(id, value, "fillColor=none;strokeColor=#147EBA;dashed=1;verticalAlign=top;fontStyle=0;fontColor=#147EBA;whiteSpace=wrap;html=1;align=center;spacingTop=4;", x, y, w, h)
    def res(self, id, icon, color, title, sub, x, y, extra=""):
        self.v(id, lbl(title, sub), RES.format(icon=icon, color=color) + extra, x, y, 78, 78, front=True)
    def sub(self, id, shape, color, title, sub_, x, y, size=78, extra=""):
        self.v(id, lbl(title, sub_), SUB.format(shape=shape, color=color) + extra, x, y, size, size, front=True)
    def edge(self, id, src, dst, exit, entry, label=None, color=CTRL, width=2, dashed=False, both=False, extra="", label_pos=0, points=None):
        st = f"edgeStyle=orthogonalEdgeStyle;rounded=0;orthogonalLoop=1;jettySize=auto;html=1;strokeWidth={width};strokeColor={color};fontColor={color};endArrow=classic;endFill=1;"
        if both: st += "startArrow=classic;startFill=1;"
        if dashed: st += "dashed=1;dashPattern=6 4;"
        st += f"exitX={exit[0]};exitY={exit[1]};exitDx=0;exitDy=0;exitPerimeter=0;entryX={entry[0]};entryY={entry[1]};entryDx=0;entryDy=0;entryPerimeter=0;"
        v = ""
        if label:
            st += "labelBackgroundColor=#FFFFFF;fontSize=11;fontStyle=1;"
            v = f' value="{esc(label)}"'
        st += extra
        self.edges.append(f'<mxCell id="{self.pid}-{id}"{v} style="{st}" edge="1" source="{self.pid}-{src}" target="{self.pid}-{dst}" parent="1"><mxGeometry x="{label_pos}" relative="1" as="geometry">' + ("" if not points else '<Array as="points">' + "".join(f'<mxPoint x="{px}" y="{py}"/>' for px, py in points) + '</Array>') + '</mxGeometry></mxCell>')
    def xml(self):
        return (f'  <diagram name="{esc(self.name)}" id="{self.pid}">\n'
                f'    <mxGraphModel dx="1422" dy="762" grid="0" gridSize="10" guides="1" tooltips="1" connect="1" arrows="1" fold="1" page="0" pageScale="1" pageWidth="{self.w}" pageHeight="{self.h}" math="0" shadow="0">\n'
                '      <root>\n        <mxCell id="0"/>\n        <mxCell id="1" parent="0"/>\n        ' + "\n        ".join(self.cells + self.edges + self.front) +
                '\n      </root>\n    </mxGraphModel>\n  </diagram>\n')

def aws_cloud(p, x, y, w, h):
    p.group("aws", "AWS Cloud", "group_aws_cloud_alt", "#232F3E", "none", "#232F3E", x, y, w, h)
def region(p, x, y, w, h):
    p.group("region", "eu-central-1 (Frankfurt)", "group_region", "#147EBA", "none", "#147EBA", x, y, w, h, dashed=1)

def subnet(p, id, label, public, x, y, w, h):
    if public: p.group(id, label, "group_security_group", "#7AA116", "#F2F6E8", "#248814", x, y, w, h, extra="grStroke=0;")
    else:      p.group(id, label, "group_security_group", "#00A4A6", "#E6F6F7", "#147EBA", x, y, w, h, extra="grStroke=0;")

def legend(p, x, y, items, title="Legend", width=340):
    h = 38 + 24 * len(items)
    p.v("legend", "", "rounded=1;whiteSpace=wrap;html=1;fillColor=#F7F7F7;strokeColor=#CCCCCC;arcSize=6;", x, y, width, h)
    p.text("legend-t", f"<b>{title}</b>", x + 12, y + 6, 200, 22, size=13)
    for i, (color, dash, txt) in enumerate(items):
        yy = y + 38 + 24 * i
        st = f"endArrow=classic;html=1;strokeWidth=2;strokeColor={color};" + ("dashed=1;dashPattern=6 4;" if dash else "")
        p.cells.append(f'<mxCell id="{p.pid}-lg{i}" style="{st}" edge="1" parent="1"><mxGeometry relative="1" as="geometry"><mxPoint x="{x+14}" y="{yy+10}" as="sourcePoint"/><mxPoint x="{x+64}" y="{yy+10}" as="targetPoint"/></mxGeometry></mxCell>')
        p.text(f"lgt{i}", txt, x + 74, yy, width - 80, 22, size=11, valign="middle")

# =====================================================================================
# PAGE 1 - Runtime: how players find and reach each other
# =====================================================================================
p = Page("1 · Runtime path", "rt", 1820, 1260)
p.text("title", "<b>Runtime: how players find and reach each other</b>", 40, 12, 1340, 34, size=22)
p.text("subtitle", "Players connect peer-to-peer whenever their NATs allow it. AWS is the meeting point (rendezvous) and, only for pairs that cannot hole-punch, a transparent relay.", 40, 46, 1340, 22, size=13, color="#545B64")
p.text("date", "Last updated: 2026-11-27", 1620, 18, 180, 18, size=9, color="#999999", align="right")

# Internet band with players
p.box("internet", "Internet (players' home and mobile networks)", 40, 80, 1340, 220, "#F7F9FC", "#8DA2C0", fontcolor="#4A5F80")
USER = "sketch=0;outlineConnect=0;fontColor=#232F3E;gradientColor=none;fillColor=#232F3D;strokeColor=none;dashed=0;verticalLabelPosition=bottom;verticalAlign=top;align=center;html=1;fontSize=12;fontStyle=0;aspect=fixed;pointerEvents=1;labelBackgroundColor=#F7F9FC;shape=mxgraph.aws4.{s};"
p.v("pa", lbl("Player A", "home broadband behind CGNAT<br>cone NAT · punchable"), USER.format(s="user"), 200, 120, 78, 78, front=True)
p.v("pc", lbl("Player C", "home router<br>cone NAT · punchable"), USER.format(s="user"), 681, 120, 78, 78, front=True)
p.v("pb", lbl("Player B", "phone hotspot (mobile CGNAT)<br>symmetric NAT · not punchable"), USER.format(s="mobile_client"), 1160, 120, 78, 78, front=True)

aws_cloud(p, 40, 330, 1340, 900)
region(p, 60, 370, 1300, 845)
p.group("vpc", "VPC 10.40.0.0/24", "group_vpc2", "#8C4FFF", "none", "#8C4FFF", 90, 445, 1240, 755)
p.sub("igw", "internet_gateway", NET, "Internet gateway", None, 681, 362, extra="labelPosition=right;verticalLabelPosition=top;align=left;verticalAlign=bottom;labelBackgroundColor=none;")

p.zone("az-a", "Availability Zone a", 115, 500, 575, 680)
p.zone("az-b", "Availability Zone b", 750, 500, 575, 680)
subnet(p, "pub-a", "Public subnet 10.40.0.0/26 · NLB node + instance", True, 135, 535, 535, 625)
subnet(p, "pub-b", "Public subnet 10.40.0.64/26 · NLB node + instance", True, 770, 535, 535, 625)

p.sub("nlb", "network_load_balancer", NET, "Network Load Balancer", "UDP 7000 · 7001 · cross-zone<br>client ip:port preserved<br>health check → :8081/healthz", 681, 590)

p.v("asg", esc("<b>Auto Scaling group</b> · 1 active instance · ELB health checks · launch before terminate"),
    "sketch=0;outlineConnect=0;gradientColor=none;html=1;whiteSpace=wrap;fontSize=12;fontStyle=0;container=0;pointerEvents=0;collapsible=0;recursiveResize=0;shape=mxgraph.aws4.groupCenter;grIcon=mxgraph.aws4.group_auto_scaling_group;grStroke=1;strokeColor=#D86613;fillColor=none;verticalAlign=top;align=center;fontColor=#D86613;dashed=1;spacingTop=25;",
    160, 815, 1120, 330)
p.sub("ec2", "instance2", COMPUTE, "Rendezvous server (active)", "t4g.small Graviton · AL2023<br>lobby · introductions · relay<br>sandboxed systemd · /healthz :8081", 376, 905)
p.sub("ec2-next", "instance2", COMPUTE, "Next instance (deploy / failure)", "receives traffic only after<br>passing the health check", 1000, 905, extra="opacity=45;fontColor=#8A8A8A;")

# flows
p.edge("e-ac", "pa", "pc", (1, 0.5), (0, 0.5), "④ direct P2P (hole punched): game traffic never touches AWS", color=P2P, width=3, dashed=True, both=True)
p.edge("e-a", "pa", "igw", (0.5, 1), (0, 0.5), "①②③ control", both=True)
p.edge("e-c", "pc", "igw", (0.5, 1), (0.5, 0), "①②③", both=True)
p.edge("e-b", "pb", "igw", (0.5, 1), (1, 0.5), "①②③ + ⑤ relayed game traffic", color=RELAY, width=3, both=True)
p.edge("e-igw-nlb", "igw", "nlb", (0.5, 1), (0.5, 0), None, width=3, both=True)
p.edge("e-nlb-ec2", "nlb", "ec2", (0, 0.5), (0.5, 0), "UDP 7000 / 7001 + health check", width=3, both=True)
p.edge("e-nlb-next", "nlb", "ec2-next", (1, 0.5), (0.5, 0), None, color=OPS, width=1.5, dashed=True, extra="opacity=60;")

# explanation panel
X = 1410
p.box("how", "How a join works", X, 80, 380, 560, "#FFFFFF", "#232F3E", size=15)
steps = [
    ("①", "<b>Register.</b> Every 5 s each player sends HELLO from its game socket. The server sees the player's public ip:port (its NAT mapping). A PROBE to port 7001 tells cone from symmetric NAT."),
    ("②", "<b>Find a game.</b> The host advertises its lobby (HOST); a joiner lists lobbies and asks to JOIN."),
    ("③", "<b>Introduce.</b> The server tells the host to PUNCH towards the joiner and gives the joiner the host's public endpoint. Both start sending to each other."),
    ("④", "<b>Direct.</b> Each side's packets open its own NAT for the other: the game runs peer-to-peer, AWS is out of the path."),
    ("⑤", "<b>Relay fallback.</b> No reply within 2 s, or a symmetric NAT: the game's RelayLayer wraps packets to the server, which forwards them. The game code never notices."),
]
y = 118
for i, (n, t) in enumerate(steps):
    p.text(f"sn{i}", n, X + 14, y, 30, 30, size=18, bold=1, color=RELAY if n == "⑤" else (P2P if n == "④" else "#232F3E"))
    p.text(f"st{i}", t, X + 48, y + 3, 320, 96, size=12)
    y += 102

p.box("sec", "Security posture", X, 660, 380, 230, "#FFF5F5", SEC, size=15)
p.text("sec-t", "• Only UDP 7000–7001 reach the load balancer.<br>• The instance has a public IP for outbound calls only; its security group accepts nothing but traffic forwarded by the NLB (+ health checks).<br>• No SSH: administration via SSM Session Manager.<br>• Relay forwards only between registered players, rate-limited per sender; control messages rate-limited per IP.", X + 14, 694, 356, 190, size=12)

legend(p, X, 910, [(P2P, True, "direct peer-to-peer (no AWS)"), (RELAY, False, "relayed game traffic"), (CTRL, False, "control / service traffic"), (OPS, True, "traffic only once healthy")])

# =====================================================================================
# PAGE 2 - Delivery & operations
# =====================================================================================
q = Page("2 · Delivery & operations", "ops", 1820, 900)
q.text("title", "<b>Delivery & operations: how code gets there, how it is watched, who can touch it</b>", 40, 12, 1500, 34, size=22)
q.text("subtitle", "Immutable releases behind a pointer, health-gated rollouts, no stored AWS keys, no SSH. Everything is Terraform (terraform-aws-modules).", 40, 46, 1500, 22, size=13, color="#545B64")
q.text("date", "Last updated: 2026-11-27", 1620, 18, 180, 18, size=9, color="#999999", align="right")

q.v("gh", lbl("GitHub Actions", "push to main<br>(environment: production)"),
    "dashed=0;outlineConnect=0;html=1;align=center;labelPosition=center;verticalLabelPosition=bottom;verticalAlign=top;shape=mxgraph.weblogos.github;labelBackgroundColor=#ffffff;", 70, 230, 60, 60, front=True)
q.v("op", lbl("Operator", "terraform · deploy script<br>shell via SSM · logs"), USER.format(s="user").replace("labelBackgroundColor=#F7F9FC", "labelBackgroundColor=#ffffff"), 1700, 520, 78, 78, front=True)

aws_cloud(q, 230, 90, 1440, 780)
region(q, 250, 130, 1400, 720)
q.box("b-del", "Delivery", 290, 180, 1320, 230, "#F2F6E8", STORAGE)
q.box("b-run", "Runtime (public subnets; inbound only through the NLB)", 290, 440, 1320, 230, "#E6F6F7", "#00A4A6", fontcolor="#147EBA")
q.box("b-obs", "Observability", 290, 700, 1320, 130, "#FFF0F8", MGMT)

# delivery row
q.sub("role", "role", SEC, "Deploy role", "GitHub OIDC trust:<br>this repo + production env", 340, 262)
q.res("s3", "s3", STORAGE, "S3 releases", "releases/&lt;git-sha&gt;.tar.gz<br>private · TLS-only", 600, 262)
q.sub("param", "parameter_store", MGMT, "SSM Parameter Store", "release pointer ·<br>CloudWatch agent config", 860, 262)
q.res("asg", "auto_scaling2", COMPUTE, "Auto Scaling group", "0 → 1 on first deploy · refresh:<br>launch before terminate · auto rollback", 1120, 262)

# runtime row
q.sub("igw", "internet_gateway", NET, "Internet gateway", "instance → AWS APIs<br>over HTTPS", 600, 500)
q.sub("ec2", "instance2", COMPUTE, "Rendezvous instance", "boot: agent → pointer → release<br>→ sandboxed service · IMDSv2", 1120, 500)
q.sub("ssmsm", "systems_manager_session_manager", MGMT, "Session Manager", "shell without SSH keys<br>port-forward :8080 status", 1380, 500)

# observability row
q.sub("logs", "logs", MGMT, "CloudWatch Logs", "server + bootstrap log per instance · 90 days<br>Logs Insights over client REPORT lines", 860, 718, size=60)

# edges
q.edge("e-gh-role", "gh", "role", (1, 0.5), (0, 0.5), "OIDC, no stored keys")
q.edge("e-role-s3", "role", "s3", (1, 0.5), (0, 0.5), "① upload")
q.edge("e-role-param", "role", "param", (0.7, 0), (0.5, 0), "② point to release", points=[(395, 240), (899, 240)])
q.edge("e-role-asg", "role", "asg", (0.3, 0), (0.5, 0), "③ scale / refresh", points=[(363, 214), (1159, 214)])
q.edge("e-asg-ec2", "asg", "ec2", (0.5, 1), (0.5, 0), "launches", color=OPS, dashed=True)
q.edge("e-ec2-igw", "ec2", "igw", (0, 0.5), (1, 0.5), "HTTPS only")
q.edge("e-igw-s3", "igw", "s3", (0.5, 0), (0.5, 1), "fetch release")
q.edge("e-igw-param", "igw", "param", (1, 0.25), (0.5, 1), "read pointer")
q.edge("e-igw-logs", "igw", "logs", (0.5, 1), (0, 0.5), "agent ships logs")
q.edge("e-op-ssm", "op", "ssmsm", (0, 0.5), (1, 0.5), None)
q.edge("e-ssm-ec2", "ssmsm", "ec2", (0, 0.5), (1, 0.5), "session", color=OPS, dashed=True)
q.edge("e-op-logs", "op", "logs", (0.5, 1), (1, 0.5), "query", color=OPS, dashed=True)

legend(q, 30, 700, [(CTRL, False, "deploy / data flow"), (OPS, True, "control plane, async")], title="Legend", width=190)
q.text("upgrades", "<b>Optional hardening</b> (not built)<br>• private subnets + VPC endpoints<br>• customer-managed KMS key<br>• VPC flow logs<br>• alarms → SNS, dashboard<br>• Elastic IPs on the NLB<br>• remote state (S3)", 30, 440, 190, 230, size=11)

with open(OUT, "w") as f:
    f.write('<mxfile host="65bd71144e" scale="1" border="0" pages="2">\n' + p.xml() + q.xml() + '</mxfile>\n')
print("page1 cells:", len(p.cells), "page2 cells:", len(q.cells))
