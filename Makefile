# Developer shortcuts for WSL/Linux/macOS users (PL-02 slice A). Each target calls scripts/dev.sh, the twin of
# scripts/dev.ps1 on Windows, so both give the same results. Run `make help` for the list.
DEV := ./scripts/dev.sh

.PHONY: help up down reset logs ps wait migrate seed api worker test build observability

help:
	@echo "make up | down | reset | logs | ps | wait | migrate | seed | api | worker | test | build | observability"

up: ; $(DEV) up
down: ; $(DEV) down
reset: ; $(DEV) reset
logs: ; $(DEV) logs
ps: ; $(DEV) ps
wait: ; $(DEV) wait
migrate: ; $(DEV) migrate
seed: ; $(DEV) seed
api: ; $(DEV) api
worker: ; $(DEV) worker
test: ; $(DEV) test

build:
	dotnet build Sentinel.sln -warnaserror

# Grafana with the provisioned Sentinel dashboards on http://localhost:3000 (PL-02 slice D).
observability:
	docker compose -f docker-compose.dev.yml --env-file .env --profile observability up -d grafana
