import { buildTimeline } from '@/mocks/fixtures'
import { parseIncidentEvent } from '@/realtime/events.schema'
import { logChannel, matchesFilter } from './log-channel'

const recorded = buildTimeline().map(parseIncidentEvent)
const first = (type: string) => recorded.find((event) => event.type === type)!

describe('logChannel', () => {
  it('tags each event with the part of the system it came from', () => {
    expect(logChannel(first('IncidentDetected'))).toBe('detect')
    expect(logChannel(first('EvidenceCollected'))).toBe('evidence')
    expect(logChannel(first('AgentStarted'))).toBe('agent')
    expect(logChannel(first('IncidentResolved'))).toBe('closed')
  })

  it('gives every recorded event a channel', () => {
    for (const event of recorded) expect(logChannel(event)).toBeTruthy()
  })
})

describe('matchesFilter', () => {
  it('keeps everything under All and only matching channels otherwise', () => {
    const evidence = first('EvidenceCollected')
    expect(matchesFilter(evidence, 'all')).toBe(true)
    expect(matchesFilter(evidence, 'evidence')).toBe(true)
    expect(matchesFilter(evidence, 'agent')).toBe(false)
    expect(matchesFilter(first('IncidentDetected'), 'state')).toBe(true)
  })
})
