import type { PipelineRun } from '@/api/generated/model'
import { buildTimeline } from '@/mocks/fixtures'
import { parseIncidentEvent, type IncidentEventEnvelope } from '@/realtime/events.schema'
import { timelineReducer } from '../investigation/timeline'
import { buildStages, isWaitingForApproval, safeHttpsUrl, stageStatus } from './pipeline'

const recorded = buildTimeline().map(parseIncidentEvent)
const pipelineEvents = recorded.filter((e) => e.type === 'PipelineStageChanged')

const run = (overrides: Partial<PipelineRun> = {}): PipelineRun => ({
  id: '00000600-0000-4000-8000-000000000600',
  externalRunId: 1188233,
  workflow: 'ci.yml',
  job: 'build',
  status: 'Completed',
  conclusion: 'Success',
  url: 'https://github.com/example-org/sentinel-demo/actions/runs/1188233',
  startedAt: null,
  completedAt: null,
  ...overrides,
})

const labels = (events: readonly IncidentEventEnvelope[], runs?: PipelineRun[]) =>
  buildStages({ runs, events, restIsCurrent: true }).map((s) => `${s.workflow}/${s.job}: ${stageStatus(s).label}`)

describe('buildStages (UI-T27)', () => {
  it('builds one stage per job named by the fixture events, in first-seen order', () => {
    expect(labels(pipelineEvents)).toEqual([
      'ci.yml/build: Succeeded',
      'ci.yml/unit: Succeeded',
      'ci.yml/regression: Succeeded',
      'cd.yml/build-push: Succeeded',
      'cd.yml/deploy-staging: Succeeded',
      'cd.yml/production: Succeeded',
    ])
  })

  it('gives the same result for events received out of order or twice, once sequenced', () => {
    const shuffled = [...pipelineEvents].reverse()
    const withDuplicates = [...shuffled, ...pipelineEvents.slice(0, 3)]
    const sequenced = timelineReducer([], withDuplicates)
    expect(labels(sequenced)).toEqual(labels(pipelineEvents))
  })

  it('never moves a stage backwards', () => {
    const [queued, inProgress, completed] = pipelineEvents
    expect(labels([completed, { ...inProgress, sequence: completed.sequence + 1 }])).toEqual(['ci.yml/build: Succeeded'])
    expect(labels([queued])).toEqual(['ci.yml/build: Queued'])
  })

  it('keeps the REST row when an older event arrives for the same job', () => {
    const [queued] = pipelineEvents
    expect(labels([queued], [run()])).toEqual(['ci.yml/build: Succeeded'])
  })

  it('ignores REST in the replay and shows only announced stages', () => {
    const stages = buildStages({ runs: [run()], events: pipelineEvents.slice(0, 1), restIsCurrent: false })
    expect(stages.map((s) => stageStatus(s).label)).toEqual(['Queued'])
  })

  it('marks a queued job with ActionRequired as waiting for approval', () => {
    const production = pipelineEvents.find((e) => e.type === 'PipelineStageChanged' && e.payload.conclusion === 'ActionRequired')!
    const [stage] = buildStages({ runs: undefined, events: [production], restIsCurrent: true })
    expect(isWaitingForApproval(stage)).toBe(true)
    expect(stageStatus(stage).label).toBe('Waiting for approval')
  })
})

describe('safeHttpsUrl', () => {
  it.each([
    ['https://github.com/o/r/actions/runs/1', 'https://github.com/o/r/actions/runs/1'],
    ['http://github.com/o/r/actions/runs/1', null],
    ['javascript:alert(1)', null],
    ['/relative/path', null],
    ['', null],
    [null, null],
    [undefined, null],
  ])('%s -> %s', (input, expected) => {
    expect(safeHttpsUrl(input)).toBe(expected)
  })
})
