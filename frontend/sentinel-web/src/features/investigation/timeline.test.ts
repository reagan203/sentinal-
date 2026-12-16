import { buildTimeline, findings } from '@/mocks/fixtures'
import { parseIncidentEvent } from '@/realtime/events.schema'
import { rankByConfidence } from './findings'
import { describeEvent, replayStatus, timelineReducer } from './timeline'

const recorded = buildTimeline().map(parseIncidentEvent)
const sequences = (timeline: readonly { sequence: number }[]) => timeline.map((event) => event.sequence)

describe('timelineReducer', () => {
  it('UI-T19: drops duplicate sequences and keeps sequence order', () => {
    const [first, second, third, fourth] = recorded
    const timeline = timelineReducer([first, third], [fourth, second, third, first, fourth])
    expect(sequences(timeline)).toEqual([1, 2, 3, 4])
  })

  it('keeps the event it already has when a sequence arrives again', () => {
    const timeline = timelineReducer([], [recorded[0]])
    // The same array, so nothing re-renders.
    expect(timelineReducer(timeline, [{ ...recorded[1], sequence: 1 }])).toBe(timeline)
  })
})

describe('replayStatus', () => {
  it('follows the recorded incident from detection to resolution', () => {
    expect(replayStatus([])).toEqual({ state: null, escalation: null })
    expect(replayStatus(recorded.slice(0, 1)).state).toBe('Detected')
    expect(replayStatus(recorded.slice(0, 16)).state).toBe('Diagnosing')
    expect(replayStatus(recorded)).toEqual({ state: 'Resolved', escalation: null })
  })
})

describe('describeEvent', () => {
  it('gives every recorded event a title', () => {
    expect(recorded.map((event) => describeEvent(event).title).every((title) => title.length > 0)).toBe(true)
    expect(describeEvent(recorded[17])).toEqual({
      title: 'Hypothesis (91% confidence)',
      detail: 'DB connections are not released in ProcessPaymentAsync',
    })
  })
})

describe('rankByConfidence', () => {
  it('puts findings without a confidence last and leaves them without one', () => {
    const unscored = { ...findings[0], id: 'unscored', confidence: null }
    const zero = { ...findings[0], id: 'zero', confidence: 0 }
    const high = { ...findings[0], id: 'high', confidence: 0.9 }
    const ranked = rankByConfidence([unscored, zero, high])
    expect(ranked.map((finding) => finding.id)).toEqual(['high', 'zero', 'unscored'])
    expect(ranked[2].confidence).toBeNull()
  })
})
