#!/usr/bin/env bash
# Deploy PaymentsApi to one environment (PL-13). Used by cd.yml on the self-hosted runner and by hand.
# Usage: deploy/deploy.sh <staging|production> <image-tag> <version>
# Deep-end S7: waits until /version reports <version>, so a check never passes against the old container.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENVIRONMENT="${1:?usage: deploy.sh <staging|production> <image-tag> <version>}"
TAG="${2:?image tag required}"
VERSION="${3:?version required}"
TIMEOUT="${DEPLOY_TIMEOUT_SECONDS:-60}"

case "$ENVIRONMENT" in
  staging)    FILE="$ROOT/deploy/compose.staging.yml"; PROJECT=payments-staging; PORT=5101 ;;
  production) FILE="$ROOT/deploy/compose.prod.yml";    PROJECT=payments-prod;    PORT=5201 ;;
  *) echo "environment must be staging or production" >&2; exit 2 ;;
esac

export GH_OWNER="${GH_OWNER:-reagan203}"
export PAYMENTS_TAG="$TAG"
export PAYMENTS_VERSION="$VERSION"
PULL="${DEPLOY_PULL:-always}"   # DEPLOY_PULL=missing for locally built images

docker network inspect sentinel-net >/dev/null 2>&1 || docker network create sentinel-net >/dev/null

start=$SECONDS
echo "Deploying payments-api:$TAG ($VERSION) to $ENVIRONMENT"
docker compose -p "$PROJECT" -f "$FILE" up -d --wait --pull "$PULL"

deadline=$((SECONDS + TIMEOUT))
until [[ "$("$ROOT/deploy/version.sh" "http://localhost:$PORT/version" 2>/dev/null || true)" == "$VERSION" ]]; do
  if (( SECONDS >= deadline )); then
    echo "Timed out after ${TIMEOUT}s: $ENVIRONMENT does not report version $VERSION" >&2
    exit 1
  fi
  sleep 1
done
echo "$ENVIRONMENT is on $VERSION after $((SECONDS - start))s"
