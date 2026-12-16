# Realtime: incident events and the SignalR hub (PL-09)

Owner: Dev 1. For Dev 3 (UI) and Dev 2 (orchestrator). Code: `src/Sentinel.Api/Hubs/IncidentHub.cs`,
`src/Sentinel.Infrastructure/Realtime/`. Contract: `IEventPublisher`, `contracts/events.schema.json`.

## How an event travels

```text
orchestrator / API ──PublishAsync──> one Postgres transaction:
                                      UPDATE "Incidents" SET "LastSequence" = "LastSequence" + 1 ... RETURNING
                                      INSERT INTO "IncidentEvents" (sequence from above)
                                      pg_notify('sentinel_incident_events', '<incidentId>:<sequence>')
                                    COMMIT  (NOTIFY is delivered only now)
API IncidentEventListener <──LISTEN── loads the stored row ──> SignalR groups
```

- The database is the source of truth; SignalR is only a doorbell (deep-end O8). A crash between commit and
  broadcast loses nothing: the client's reconnect path reads the timeline.
- Sequences are per incident, start at 1 and have no gaps (deep-end O3): the row lock on the incident serialises
  writers of that incident only, and a rolled-back publish rolls back its sequence too. Never a Postgres `SEQUENCE`.
- Because the doorbell goes through Postgres, events published by the worker reach browsers connected to the API.
- Payloads are ids and short summaries, at most 16 KB (deep-end R2); larger payloads throw `ArgumentException`.
  Fetch details over REST.
- With `Sentinel:Events:ValidateSchema = true` (Development and tests) every envelope is validated against
  `contracts/events.schema.json` before it is stored; a mismatch throws and nothing is written.

## Hub

URL: `/hubs/incidents` (JSON protocol). Signed-in users only: the hub reads the JWT from the `Authorization` header or,
for WebSockets, from the `access_token` query string. Proxies must not log that query string.

| Client calls | Effect |
| --- | --- |
| `JoinIncident(incidentId: Guid)` / `LeaveIncident(incidentId)` | group `incident:{id}`: every event of that incident |
| `JoinOverview()` / `LeaveOverview()` | group `overview`: IncidentDetected, IncidentStateChanged, IncidentEscalated, IncidentResolved of all incidents |

Server sends each event twice, both with the envelope as the only argument:

- method named after the event type, e.g. `FindingCreated`, `IncidentStateChanged` (the 18 names in
  `IncidentEventTypes` / SRS 10.2), so you can subscribe to just what a component needs;
- the generic method `IncidentEvent`, so a reducer can subscribe once.

Pick one style per component, otherwise you handle each event twice.

### Envelope (SRS 10.3)

```json
{
  "incidentId": "7b1e3c0a-4d2f-4a8e-9b61-2f0c8d1e1042",
  "incidentKey": "INC-1042",
  "sequence": 17,
  "type": "FindingCreated",
  "occurredAt": "2026-11-28T14:33:41.2Z",
  "payload": { "findingId": "...", "kind": "RootCause", "summary": "...", "confidence": 0.91 }
}
```

### Reconnect recipe (deep-end R1)

```ts
const connection = new HubConnectionBuilder()
  .withUrl("/hubs/incidents", { accessTokenFactory: () => token })   // token from PL-06
  .withAutomaticReconnect()
  .build();

let lastSeen = 0;
connection.on("IncidentEvent", (e) => {
  if (e.sequence <= lastSeen) return;               // dedup
  if (e.sequence > lastSeen + 1) refetchTimeline(); // gap: you missed something
  apply(e); lastSeen = e.sequence;
});
connection.onreconnected(async () => {
  await connection.invoke("JoinIncident", incidentId);   // groups do not survive a reconnect
  const missed = await fetch(`/api/v1/incidents/${incidentId}/timeline?afterSequence=${lastSeen}`);
  // apply missed events in order, dedup by sequence
});
```

Join first, then fetch the timeline, then apply live events (dedup by sequence): that order cannot miss an event.

## Dev replay (Development only)

```powershell
$env:Sentinel__Adapters__Events = "Real"
dotnet run --project src/Sentinel.Api --environment Development
curl.exe -s -X POST "http://localhost:8080/api/v1/dev/replay/INC-1042?speed=10"
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c 'select "Sequence","Type" from "IncidentEvents" order by "Sequence"'
```

Creates INC-1042 if missing and publishes the 64 events of `fixtures/inc-1042/events.json` through the real
publisher with the recorded timings divided by `speed`. Returns 202 at once; events follow. 404 outside Development.

## Note for Dev 2: publishing changes the incident's RowVersion

`LastSequence` lives on the `Incidents` row, so every publish changes that row's `xmin`, which is the store's
concurrency token (PL-04). Order your step as: load, decide, `SaveAsync`, then `PublishAsync`; if you need to save
the same incident again after publishing, reload it first (`GetAsync`). Saving a pre-publish instance throws
`ConcurrencyException` by design.

## Tests

| Id | Test |
| --- | --- |
| CT-10 | `EfEventPublisherContractTests`: interleaved incidents, 50 parallel publishes give 1..50, 16 KB limit |
| PL-T10 | `Hub_TwoClientsInDifferentIncidentGroups_EachReceivesOnlyItsOwnEventsInOrder` |
| PL-T11 | `Hub_EventReceived_IsAlreadyPersisted`: the handler finds the row in IncidentEvents |
| - | `DevReplay_Inc1042Fixture_Stores64EventsGapFreeAndSchemaValid`, `DevReplay_OutsideDevelopment_Returns404` |

```powershell
dotnet test --filter "Id=CT-10|Id=PL-T10|Id=PL-T11"
```
