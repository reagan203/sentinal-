/**
 * CT-16: INC-1042 validates against the OpenAPI response schemas and the event schema.
 *
 * fixtures/inc-1042/events.json holds replay inputs ({ offsetMs, type, payload }), not envelopes;
 * they are wrapped exactly as replay.ts does (sequence = index + 1, occurredAt = start + offsetMs)
 * before validation. The REST side calls the MSW handlers the app uses in mock mode, so every
 * INC-1042 response the UI can receive is checked against the operation's 200 schema.
 */
import eventsFixture from '../../../../fixtures/inc-1042/events.json'
import failureFixture from '../../../../fixtures/inc-1042/events-failure-paths.json'
import { safeParseIncidentEvent } from './events.schema'
import { REPLAY_STARTED_AT, rawReplayEvents, synthesizeReplay } from './replay'
import { deployments, IDS, INCIDENT_KEY, REMEDIATION_ID } from '@/mocks/fixtures'
import {
  describeErrors,
  eventsSchemaValidator,
  openApiResponseValidator,
  readOpenApi,
} from '@/test/contract-validators'

const BASE = 'http://localhost:8080/api/v1'
const eventsValidate = eventsSchemaValidator()
const responseValidator = openApiResponseValidator(readOpenApi())

const happy = synthesizeReplay(rawReplayEvents('happy')).map((r) => r.envelope)
const failure = synthesizeReplay(rawReplayEvents('failure')).map((r) => r.envelope)

describe('CT-16: INC-1042 against the contracts', () => {
  describe('event stream (events.json wrapped as replay.ts does)', () => {
    it('has the declared count and identity', () => {
      expect(eventsFixture.events).toHaveLength(eventsFixture.count)
      expect(happy).toHaveLength(64)
      expect(eventsFixture.incidentKey).toBe(INCIDENT_KEY)
      expect(eventsFixture.incidentId).toBe(IDS.incident)
    })

    it.each([
      ['happy path', happy],
      ['failure paths', failure],
    ] as const)('%s: sequence is gap-free from 1 and offsets never go backwards', (_name, envelopes) => {
      expect(envelopes.map((e) => e.sequence)).toEqual(envelopes.map((_e, i) => i + 1))
      const offsets = envelopes.map((e) => Date.parse(e.occurredAt))
      expect(offsets).toEqual([...offsets].sort((a, b) => a - b))
      expect(Date.parse(envelopes[0].occurredAt)).toBeGreaterThanOrEqual(Date.parse(REPLAY_STARTED_AT))
    })

    it('every raw replay input has only offsetMs, type and payload', () => {
      for (const raw of [...eventsFixture.events, ...failureFixture]) {
        expect(Object.keys(raw).sort()).toEqual(['offsetMs', 'payload', 'type'])
      }
    })

    it.each([...happy, ...failure].map((e) => [`${e.sequence} ${e.type}`, e] as const))(
      '%s validates against events.schema.json, OpenAPI IncidentEvent and Zod',
      (_name, envelope) => {
        expect(eventsValidate(envelope), describeErrors(eventsValidate)).toBe(true)
        const item = responseValidator('/incidents/{id}/timeline')
        expect(item([envelope]), describeErrors(item)).toBe(true)
        expect(safeParseIncidentEvent(envelope).success).toBe(true)
      },
    )
  })

  describe('REST responses for INC-1042 (MSW handlers) against openapi.yaml', () => {
    const svc = IDS.service
    const inc = IDS.incident
    const cases: [template: string, url: string][] = [
      ['/incidents', '/incidents?page=1&pageSize=20'],
      ['/incidents/{id}', `/incidents/${inc}`],
      ['/incidents/{id}', `/incidents/${INCIDENT_KEY}`],
      ['/incidents/{id}/timeline', `/incidents/${inc}/timeline`],
      ['/incidents/{id}/timeline', `/incidents/${inc}/timeline?afterSequence=60`],
      ['/incidents/{id}/evidence', `/incidents/${inc}/evidence`],
      ['/incidents/{id}/findings', `/incidents/${inc}/findings`],
      ['/incidents/{id}/agents', `/incidents/${inc}/agents`],
      ['/incidents/{id}/remediations', `/incidents/${inc}/remediations`],
      ['/remediations/{id}', `/remediations/${REMEDIATION_ID}`],
      ['/remediations/{id}/validation', `/remediations/${REMEDIATION_ID}/validation`],
      ['/remediations/{id}/pipeline', `/remediations/${REMEDIATION_ID}/pipeline`],
      ['/services/{id}', `/services/${svc}`],
      ['/services/{id}/health', `/services/${svc}/health?environment=production`],
      ['/services/{id}/health', `/services/${svc}/health?environment=staging`],
      ['/services/{id}/metrics', `/services/${svc}/metrics?name=error_rate`],
      ['/services/{id}/detection-rules', `/services/${svc}/detection-rules`],
      ['/services/{id}/deployments', `/services/${svc}/deployments`],
      ['/environments', '/environments'],
      ...deployments.flatMap((d): [string, string][] => [
        ['/deployments/{id}', `/deployments/${d.id}`],
        ['/deployments/{id}/verification', `/deployments/${d.id}/verification`],
      ]),
    ]

    it.each(cases)('GET %s (%s) matches the 200 schema', async (template, url) => {
      const response = await fetch(`${BASE}${url}`)
      expect(response.status).toBe(200)
      const validate = responseValidator(template)
      expect(validate(await response.json()), describeErrors(validate)).toBe(true)
    })

    it('the timeline endpoint serves exactly the wrapped fixture, ordered by sequence', async () => {
      const body = await (await fetch(`${BASE}/incidents/${inc}/timeline`)).json()
      expect(body).toEqual(happy)
      const after = await (await fetch(`${BASE}/incidents/${inc}/timeline?afterSequence=60`)).json()
      expect(after.map((e: { sequence: number }) => e.sequence)).toEqual([61, 62, 63, 64])
    })
  })
})
