#!/usr/bin/env bash
# Boots the REAL user data (rendered by Terraform's templatefile) inside an Amazon Linux 2023
# container under real systemd, with only the AWS-facing commands stubbed:
#   aws ssm get-parameter  -> prints a fake release id
#   aws s3 cp              -> copies a locally built release tarball
#   dnf install amazon-cloudwatch-agent / agent-ctl -> no-ops that record their arguments
# Then checks that the sandboxed service runs, /healthz answers 200, and the UDP protocol works.
#
# Usage: infra/tests/boot-test.sh        (needs Docker and Terraform)
set -euo pipefail
cd "$(dirname "$0")/../.."
ROOT=$PWD
WORK=$(mktemp -d)
NAME=rendezvous-boot-test
trap 'docker rm -f $NAME >/dev/null 2>&1 || true; rm -rf "$WORK"' EXIT

case "$(docker info --format '{{.Architecture}}')" in
  aarch64|arm64) RID=linux-arm64 ;;
  *)             RID=linux-x64 ;;
esac

echo "== 1. build the server release ($RID)"
docker run --rm -v "$ROOT":/src -v "$WORK":/out -w /src mcr.microsoft.com/dotnet/sdk:8.0 \
  dotnet publish Server/Rendezvous -c Release -r "$RID" --self-contained \
  -p:PublishSingleFile=true -p:DebugType=none -o /out/publish -nologo -v q >/dev/null
tar -czf "$WORK/test-release.tar.gz" -C "$WORK/publish" .

echo "== 2. render the real user data"
mkdir -p "$WORK/render"
cat > "$WORK/render/main.tf" <<TF
output "user_data" {
  value = templatefile("$ROOT/infra/templates/user-data.sh.tftpl", {
    region            = "eu-central-1"
    releases_bucket  = "test-bucket"
    release_parameter = "/rendezvous/release"
    cw_agent_param    = "AmazonCloudWatch-rendezvous"
    systemd_unit = templatefile("$ROOT/infra/templates/rendezvous.service.tftpl", {
      game_port   = 7000
      health_port = 8081
    })
  })
}
TF
terraform -chdir="$WORK/render" init -input=false >/dev/null
terraform -chdir="$WORK/render" apply -auto-approve -input=false >/dev/null
terraform -chdir="$WORK/render" output -raw user_data > "$WORK/user-data.sh"
bash -n "$WORK/user-data.sh"

echo "== 3. stubs for the AWS-facing commands"
mkdir -p "$WORK/stubs"
cat > "$WORK/stubs/aws" <<'STUB'
#!/bin/bash
echo "aws $*" >> /var/log/stub-calls.log
case "$1 $2" in
  "ssm get-parameter") echo "test-release" ;;
  "s3 cp")             cp /fixtures/test-release.tar.gz "${@: -1}" ;;
  *)                   echo "unexpected aws call: $*" >&2; exit 1 ;;
esac
STUB
cat > "$WORK/stubs/dnf" <<'STUB'
#!/bin/bash
echo "dnf $*" >> /var/log/stub-calls.log
if [[ "$*" == *amazon-cloudwatch-agent* ]]; then
  mkdir -p /opt/aws/amazon-cloudwatch-agent/bin
  printf '#!/bin/bash\necho "agent-ctl $*" >> /var/log/stub-calls.log\n' > /opt/aws/amazon-cloudwatch-agent/bin/amazon-cloudwatch-agent-ctl
  chmod +x /opt/aws/amazon-cloudwatch-agent/bin/amazon-cloudwatch-agent-ctl
  exit 0
fi
exec /usr/bin/dnf "$@"
STUB
chmod +x "$WORK/stubs/"*

echo "== 4. start Amazon Linux 2023 with systemd"
docker rm -f $NAME >/dev/null 2>&1 || true
docker run -d --name $NAME --privileged --cgroupns=host -v /sys/fs/cgroup:/sys/fs/cgroup:rw \
  -v "$WORK":/fixtures:ro amazonlinux:2023 \
  sh -c "dnf install -y -q systemd util-linux tar gzip python3 >/dev/null 2>&1 && exec /usr/lib/systemd/systemd" >/dev/null
for _ in $(seq 1 60); do
  docker exec $NAME systemctl is-system-running 2>/dev/null | grep -qE "running|degraded" && break
  sleep 2
done
docker exec $NAME sh -c "install -m 0755 /fixtures/stubs/aws /fixtures/stubs/dnf /usr/local/bin/"

echo "== 5. run the user data"
if ! docker exec $NAME bash /fixtures/user-data.sh; then
  echo "user data FAILED - bootstrap log:"; docker exec $NAME cat /var/log/rendezvous-bootstrap.log || true
  exit 1
fi

echo "== 6. checks"
fail=0
check() { if eval "$2"; then echo "  ok   $1"; else echo "  FAIL $1"; fail=1; fi; }
sleep 3
check "service is active"                 "docker exec $NAME systemctl is-active --quiet rendezvous"
check "runs as a dynamic (non-root) user" "[ \"\$(docker exec $NAME systemctl show rendezvous -p User --value)\" = rendezvous ]"
check "pinned release installed"          "[ \"\$(docker exec $NAME cat /opt/rendezvous/RELEASE)\" = test-release ]"
check "read the release pointer"          "docker exec $NAME grep -q 'ssm get-parameter --region eu-central-1 --name /rendezvous/release' /var/log/stub-calls.log"
check "fetched releases/<sha>.tar.gz"     "docker exec $NAME grep -q 's3://test-bucket/releases/test-release.tar.gz' /var/log/stub-calls.log"
check "CloudWatch agent configured"       "docker exec $NAME grep -q 'agent-ctl -a fetch-config -m ec2 -s -c ssm:AmazonCloudWatch-rendezvous' /var/log/stub-calls.log"
check "/healthz answers 200"              "[ \"\$(docker exec $NAME curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:8081/healthz)\" = 200 ]"
# A first HELLO carries no cookie yet; the server answers with the one to use.
GAME_KEY=$(sed -n 's/.*GameKey = "\(.*\)".*/\1/p' Assets/Scripts/Networking/Online/OnlineProtocol.cs)
check "HELLO is answered with COOKIE"     "docker exec $NAME python3 -c \"
import socket,struct
s=lambda x:struct.pack('<H',len(x)+1)+x.encode()
u=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);u.settimeout(2)
u.sendto(bytes([8])+s('HELLO')+s('$GAME_KEY')+bytes(8)+s('boot-test')+bytes([1]),('127.0.0.1',7000))
assert b'COOKIE' in u.recvfrom(512)[0]\""
check "server log written"                "docker exec $NAME grep -q 'UDP 7000' /var/log/rendezvous/server.log"

if [ $fail -ne 0 ]; then
  echo "--- bootstrap log"; docker exec $NAME cat /var/log/rendezvous-bootstrap.log || true
  echo "--- service status"; docker exec $NAME systemctl status rendezvous --no-pager || true
  exit 1
fi
echo "Boot test passed."
