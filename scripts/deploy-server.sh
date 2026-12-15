#!/usr/bin/env bash
# Build the rendezvous server for Graviton, publish it as an immutable release and roll it out.
#
#   scripts/deploy-server.sh            # deploys HEAD (refuses uncommitted server changes)
#   scripts/deploy-server.sh <sha>      # re-points to an already uploaded release (rollback)
#
# Targets come from `terraform -chdir=infra output`, or, when RELEASES_BUCKET is set (CI), from
#   AWS_REGION, RELEASES_BUCKET, RELEASE_PARAMETER, AUTOSCALING_GROUP
# Needs: AWS credentials, and docker or a local .NET 8 SDK.
set -euo pipefail

# Git Bash on Windows rewrites values that start with "/" as Windows paths, for Windows programs
# like aws.exe. A temporary secret key starts with "/" now and then: the signature is then wrong.
export MSYS2_ENV_CONV_EXCL="AWS_SECRET_ACCESS_KEY;AWS_SESSION_TOKEN"
cd "$(dirname "$0")/.."

if [ -n "${RELEASES_BUCKET:-}" ]; then # CI: everything from the environment
  REGION=$AWS_REGION BUCKET=$RELEASES_BUCKET PARAM=$RELEASE_PARAMETER ASG=$AUTOSCALING_GROUP
else # local: everything from the applied stack (ignore a region exported by aws-vault & co.)
  tf() { terraform -chdir=infra output -raw "$1"; }
  REGION=$(tf region) BUCKET=$(tf releases_bucket) PARAM=$(tf release_parameter) ASG=$(tf autoscaling_group)
fi
export AWS_REGION=$REGION AWS_DEFAULT_REGION=$REGION

if [ $# -ge 1 ]; then
  RELEASE=$1
  aws s3api head-object --bucket "$BUCKET" --key "releases/$RELEASE.tar.gz" >/dev/null
else
  if [ -n "$(git status --porcelain -- Server Assets/Scripts/Networking/Online Assets/Plugins/LiteNetLib)" ]; then
    echo "Uncommitted server changes - commit first so the release id identifies the code." >&2
    exit 1
  fi
  RELEASE=$(git rev-parse --short=12 HEAD)
  OUT=$(mktemp -d)
  trap 'rm -rf "$OUT"' EXIT
  echo "Building $RELEASE for linux-arm64..."
  PUBLISH="dotnet publish Server/Rendezvous -c Release -r linux-arm64 --self-contained -p:PublishSingleFile=true -p:DebugType=none -nologo -v q"
  if command -v dotnet >/dev/null; then
    $PUBLISH -o "$OUT/publish"
  else
    MSYS_NO_PATHCONV=1 docker run --rm -v "$PWD":/src -v "$OUT":/out -w /src mcr.microsoft.com/dotnet/sdk:8.0 $PUBLISH -o /out/publish
  fi
  tar -czf "$OUT/$RELEASE.tar.gz" -C "$OUT/publish" .
  aws s3 cp --only-show-errors "$OUT/$RELEASE.tar.gz" "s3://$BUCKET/releases/$RELEASE.tar.gz"
fi

# Git Bash on Windows would turn the leading "/" into a Windows path.
point() { MSYS_NO_PATHCONV=1 aws ssm put-parameter --name "$PARAM" --value "$1" --overwrite >/dev/null; }
PREVIOUS=$(MSYS_NO_PATHCONV=1 aws ssm get-parameter --name "$PARAM" --query Parameter.Value --output text)
point "$RELEASE"

DESIRED=$(aws autoscaling describe-auto-scaling-groups --auto-scaling-group-names "$ASG" \
  --query 'AutoScalingGroups[0].DesiredCapacity' --output text)
if [ "$DESIRED" = "0" ]; then
  # First deploy: the group is created empty so nothing runs before there is a release.
  aws autoscaling set-desired-capacity --auto-scaling-group-name "$ASG" --desired-capacity 1
  echo "Release $RELEASE: first instance launching; it serves once the NLB health check passes."
  exit 0
fi

REFRESH=$(aws autoscaling start-instance-refresh --auto-scaling-group-name "$ASG" \
  --query InstanceRefreshId --output text)
echo "Release $RELEASE: instance refresh $REFRESH started (launch before terminate, gated by NLB health)."
DEADLINE=$((SECONDS + 900))
while :; do
  STATUS=$(aws autoscaling describe-instance-refreshes --auto-scaling-group-name "$ASG" \
    --instance-refresh-ids "$REFRESH" --query 'InstanceRefreshes[0].Status' --output text)
  echo "  $STATUS"
  case $STATUS in
    Successful) exit 0 ;;
    Pending | InProgress | Baking) [ $SECONDS -lt $DEADLINE ] || break ;;
    *) break ;;
  esac
  sleep 20
done

# Never healthy. The old instance still serves, but the next replacement would boot this release:
# stop the refresh and point back at the previous one.
aws autoscaling cancel-instance-refresh --auto-scaling-group-name "$ASG" >/dev/null 2>&1 || true
point "$PREVIOUS"
echo "Release $RELEASE failed ($STATUS); the release pointer is back on $PREVIOUS." >&2
exit 1
