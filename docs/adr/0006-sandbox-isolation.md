# 0006: Sandbox on an internal network with a throwaway database; Docker socket only in the worker

- Status: accepted
- Date: 2026-12-04
- Task: PL-17 (deep-end S1, S2, S3, S4; NFR-S4)

## Context

Sentinel runs a generated patch and the PaymentsApi tests before any human sees it. The code is untrusted. The tests
need a Postgres, and `dotnet test` must not reach the internet (NuGet included).

## Decision

Per run: an internal Docker network (no egress), a throwaway Postgres on it, and the test container from a fixed
image whose packages were restored at build time (offline restore). The container runs as user 10001 with a
read-only root filesystem, 1 GB, 2 CPUs, 180 s, a tmpfs for scratch, and no Docker socket. Image name and flags are in
code, not configuration. Only the worker has the socket; the API never does. Everything carries a `sentinel.run`
label and a janitor removes leftovers at startup.

## Consequences

- The image must be rebuilt when PaymentsApi packages change (`scripts/build-sandbox-image.ps1`, tagged by hash).
- A test needing the internet fails in the sandbox, which is the point (PL-T32 proves no egress).
- The worker container is privileged in effect (socket access); it is never exposed to the network.

## Alternatives rejected

- **`--network none` only**: tests then have no database.
- **Docker-in-Docker / sysbox**: more setup on WSL, no gain for one host.
- **Running tests in the worker process**: no isolation at all.
