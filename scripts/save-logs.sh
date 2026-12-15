#!/usr/bin/env bash
# Save the server log (REPORT lines and the players' "Send logs") before `terraform destroy`,
# which deletes the log group with the rest of the stack. The file holds players' IP addresses,
# so it stays out of git.
#
#   scripts/save-logs.sh [file]     # default server-logs/<UTC time>.log
set -euo pipefail
export MSYS2_ENV_CONV_EXCL="AWS_SECRET_ACCESS_KEY;AWS_SESSION_TOKEN" # see deploy-server.sh
cd "$(dirname "$0")/.."

REGION=$(terraform -chdir=infra output -raw region)
GROUP=$(terraform -chdir=infra output -raw log_group)
OUT=${1:-server-logs/$(date -u +%Y-%m-%dT%H%M).log}
mkdir -p "$(dirname "$OUT")"

# The CLI follows every page by itself.
MSYS_NO_PATHCONV=1 aws logs filter-log-events --region "$REGION" --log-group-name "$GROUP" \
  --query 'events[].[message]' --output text > "$OUT"
echo "$(wc -l < "$OUT") lines saved to $OUT"
