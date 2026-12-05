# 0007: Webhook ingress through a tunnel, with a 5 s polling fallback

- Status: accepted
- Date: 2026-12-04
- Task: PL-15 (deep-end O6, O7)

## Context

GitHub must reach Sentinel on a laptop behind NAT and venue Wi-Fi. Deliveries can be late, duplicated or lost, and
GitHub gives up after 10 s.

## Decision

Development uses smee.io; the demo uses a cloudflared quick tunnel, and `scripts/set-webhook-url.ps1` repoints the App
without opening GitHub settings. The receiver verifies HMAC on the raw bytes, stores the delivery and its processing
job in one transaction, and answers 202 at once. A polling job asks GitHub every 5 s about open runs Sentinel cares
about, so the pipeline view moves even with no webhooks at all. Webhooks and polling feed the same processor, which
only moves state forward.

## Consequences

- Losing the tunnel costs a few seconds of latency, not the demo.
- Duplicate deliveries are no-ops (unique delivery id).
- Polling spends GitHub API quota (well inside the installation limit for a handful of runs).

## Alternatives rejected

- **Webhooks only**: one tunnel failure breaks the demo.
- **Polling only**: slower and heavier on the API; webhooks give the live feel.
- **A public cloud relay we host**: more infrastructure for 48 hours.
