/**
 * Turns the raw INC-1042 replay inputs ({ offsetMs, type, payload }) into event envelopes.
 * Shared by the MSW timeline (src/mocks/fixtures.ts) and the fake stream, so the REST timeline
 * and the live events always agree on sequence and occurredAt.
 */
import type { IncidentEvent } from '@/api/generated/model'
import eventsFixture from '../../../../fixtures/inc-1042/events.json'
import failureFixture from '../../../../fixtures/inc-1042/events-failure-paths.json'

export interface RawReplayEvent {
  offsetMs: number
  type: string
  payload: Record<string, unknown>
}

export interface ReplayItem {
  offsetMs: number
  /** Not yet validated against the strict event schema; the stream does that before dispatch. */
  envelope: IncidentEvent
}

export type ReplayScenario = 'happy' | 'failure'

/** When INC-1042 was opened (fixtures/inc-1042/README.md, "Time base"). */
export const REPLAY_STARTED_AT = '2026-11-28T14:31:05Z'

/** A function, not a constant: reading the JSON at module load would keep it in production builds. */
export function rawReplayEvents(scenario: ReplayScenario): readonly RawReplayEvent[] {
  return scenario === 'happy' ? eventsFixture.events : failureFixture
}

/** Keeps fixture order: sequence = index + 1, occurredAt = startedAt + offsetMs. */
export function synthesizeReplay(
  raw: readonly RawReplayEvent[],
  startedAt: string = REPLAY_STARTED_AT,
): ReplayItem[] {
  const start = Date.parse(startedAt)
  return raw.map(({ offsetMs, type, payload }, index) => ({
    offsetMs,
    envelope: {
      incidentId: eventsFixture.incidentId,
      incidentKey: eventsFixture.incidentKey,
      sequence: index + 1,
      type,
      occurredAt: new Date(start + offsetMs).toISOString(),
      payload,
    },
  }))
}

/** The failure path is its own replay, with its own sequence starting at 1. */
export function loadReplay(scenario: ReplayScenario, startedAt?: string): ReplayItem[] {
  return synthesizeReplay(rawReplayEvents(scenario), startedAt)
}
