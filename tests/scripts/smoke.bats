#!/usr/bin/env bats
# PL-T24: staging and production are healthy, on the version they claim, each with its own database.
# Needs both stacks deployed (scripts/up-all.ps1, or deploy/deploy.sh). Run from the repo root in WSL:
#   bats tests/scripts/smoke.bats

setup() {
  ROOT="$(cd "$BATS_TEST_DIRNAME/../.." && pwd)"
}

@test "PL-T24 staging smoke" {
  run "$ROOT/deploy/smoke.sh" staging
  [ "$status" -eq 0 ]
  [[ "$output" == "OK staging:"* ]]
}

@test "PL-T24 production smoke" {
  run "$ROOT/deploy/smoke.sh" production
  [ "$status" -eq 0 ]
  [[ "$output" == "OK production:"* ]]
}

@test "PL-T24 staging and production use different database volumes" {
  staging="$(docker inspect --format '{{range .Mounts}}{{.Name}}{{end}}' "$(docker ps -q --filter label=com.docker.compose.project=payments-staging --filter label=com.docker.compose.service=payments-db)")"
  prod="$(docker inspect --format '{{range .Mounts}}{{.Name}}{{end}}' "$(docker ps -q --filter label=com.docker.compose.project=payments-prod --filter label=com.docker.compose.service=payments-db)")"
  [ "$staging" = "payments-staging-data" ]
  [ "$prod" = "payments-prod-data" ]
}

@test "PL-T24 databases are not published to the host" {
  run docker ps --filter label=com.docker.compose.service=payments-db --format '{{.Ports}}'
  [ "$status" -eq 0 ]
  [[ "$output" != *"->"* ]]
}
