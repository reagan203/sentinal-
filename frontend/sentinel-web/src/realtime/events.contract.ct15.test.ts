/**
 * CT-15: the frontend Zod event schemas agree with contracts/events.schema.json in both directions.
 *
 * Inputs are the contract's own example (openapi.yaml IncidentEvent.example; events.schema.json has
 * none), every INC-1042 fixture payload wrapped the way replay.ts wraps it, and mutants generated
 * from the JSON Schema definitions (missing required fields, unknown fields, wrong enums, wrong
 * types, length and range limits, nulls). Each input is run through ajv and Zod; they must agree,
 * and mutants must be rejected (or accepted) for the reason the contract gives.
 */
import { eventTypes, safeParseIncidentEvent } from './events.schema'
import { rawReplayEvents, synthesizeReplay } from './replay'
import {
  describeErrors,
  eventsSchemaValidator,
  readEventsSchema,
  readOpenApi,
  type JsonSchemaNode,
} from '@/test/contract-validators'

const schema = readEventsSchema()
const ajvValidate = eventsSchemaValidator()

interface Verdicts {
  ajv: boolean
  zod: boolean
  ajvErrors: string
  zodErrors: string
}
function judge(input: unknown): Verdicts {
  const ajv = ajvValidate(input)
  const zod = safeParseIncidentEvent(input)
  return {
    ajv,
    zod: zod.success,
    ajvErrors: ajv ? '' : describeErrors(ajvValidate),
    zodErrors: zod.success ? '' : zod.error.issues.map((i) => `/${i.path.join('/')} ${i.message}`).join('; '),
  }
}

const happy = synthesizeReplay(rawReplayEvents('happy')).map((r) => r.envelope)
const failure = synthesizeReplay(rawReplayEvents('failure')).map((r) => r.envelope)
const fixtureEnvelopes = [...happy, ...failure]

/** First fixture envelope of each type: the valid base every mutant starts from. */
const baseByType = new Map(fixtureEnvelopes.map((e) => [e.type, e] as const).reverse())

const clone = <T,>(v: T): T => structuredClone(v)
const defFor = (type: string) => schema.$defs[`${type}Payload`]
const resolveRef = (node: JsonSchemaNode): JsonSchemaNode =>
  node.$ref ? schema.$defs[node.$ref.replace('#/$defs/', '')] : node

/** 'Passed' -> 'passed', 'staging' -> 'Staging': enums are case-sensitive in both validators. */
function flipFirstCase(value: string): string {
  const first = value.charAt(0)
  const flipped = first === first.toLowerCase() ? first.toUpperCase() : first.toLowerCase()
  return flipped + value.slice(1)
}

interface Mutant {
  name: string
  input: Record<string, unknown>
  /** What the contract says should happen. */
  expectValid: boolean
}

/** Mutants for one payload object (recursing into nested objects such as DeploymentVerified.baseline). */
function payloadMutants(
  def: JsonSchemaNode,
  payload: Record<string, unknown>,
  wrap: (p: Record<string, unknown>) => Record<string, unknown>,
  label: string,
): Mutant[] {
  const out: Mutant[] = []
  const props = def.properties ?? {}
  const required = new Set(def.required ?? [])

  if (def.additionalProperties === false) {
    out.push({ name: `${label}: unknown field`, input: wrap({ ...payload, unexpectedField: 'x' }), expectValid: false })
  }
  for (const [key, raw] of Object.entries(props)) {
    const prop = resolveRef(raw)
    const set = (value: unknown) => wrap({ ...payload, [key]: value })
    if (key in payload) {
      const rest = { ...payload }
      delete rest[key]
      const expectValid = !required.has(key) && !def.oneOf
      out.push({ name: `${label}: without ${key}`, input: wrap(rest), expectValid })
    }
    const types = Array.isArray(prop.type) ? prop.type : prop.type ? [prop.type] : []
    const nullable = types.includes('null') || (prop.enum?.includes(null) ?? false)
    out.push({ name: `${label}: ${key} = null`, input: set(null), expectValid: nullable })

    if (prop.enum) {
      out.push({ name: `${label}: ${key} not in enum`, input: set('NotAContractValue'), expectValid: false })
      out.push({ name: `${label}: ${key} wrong case`, input: set(flipFirstCase(String(prop.enum[0]))), expectValid: false })
      continue
    }
    if (types.includes('string')) {
      out.push({ name: `${label}: ${key} as number`, input: set(12345), expectValid: false })
      if (prop.maxLength !== undefined) {
        out.push({ name: `${label}: ${key} at maxLength`, input: set('a'.repeat(prop.maxLength)), expectValid: !prop.format })
        out.push({ name: `${label}: ${key} over maxLength`, input: set('a'.repeat(prop.maxLength + 1)), expectValid: false })
      }
      if (prop.format) out.push({ name: `${label}: ${key} bad ${prop.format}`, input: set('not a valid value'), expectValid: false })
    }
    if (types.includes('integer')) {
      out.push({ name: `${label}: ${key} fractional`, input: set(1.5), expectValid: false })
      out.push({ name: `${label}: ${key} as string`, input: set('1'), expectValid: false })
    }
    if (types.includes('number')) {
      out.push({ name: `${label}: ${key} as string`, input: set('0.5'), expectValid: false })
      if (prop.minimum !== undefined) out.push({ name: `${label}: ${key} below minimum`, input: set(prop.minimum - 0.01), expectValid: false })
      if (prop.maximum !== undefined) out.push({ name: `${label}: ${key} above maximum`, input: set(prop.maximum + 0.01), expectValid: false })
    }
    if (types.includes('boolean')) out.push({ name: `${label}: ${key} as string`, input: set('true'), expectValid: false })
    if (types.includes('array')) {
      out.push({ name: `${label}: ${key} not an array`, input: set('x'), expectValid: false })
      out.push({ name: `${label}: ${key} empty`, input: set([]), expectValid: true })
      out.push({ name: `${label}: ${key} bad item`, input: set([12345]), expectValid: false })
    }
    if (types.includes('object')) {
      out.push({ name: `${label}: ${key} not an object`, input: set('x'), expectValid: false })
      const nested = (payload[key] ?? {}) as Record<string, unknown>
      out.push(...payloadMutants(prop, nested, (n) => wrap({ ...payload, [key]: n }), `${label}.${key}`))
    }
  }
  return out
}

function envelopeMutants(base: Record<string, unknown>): Mutant[] {
  const out: Mutant[] = []
  for (const key of schema.required as string[]) {
    const rest = { ...base }
    delete rest[key]
    out.push({ name: `envelope: without ${key}`, input: rest, expectValid: false })
  }
  out.push(
    { name: 'envelope: unknown field', input: { ...base, extra: 1 }, expectValid: false },
    { name: 'envelope: unknown type', input: { ...base, type: 'SomethingElse' }, expectValid: false },
    { name: 'envelope: sequence 0', input: { ...base, sequence: 0 }, expectValid: false },
    { name: 'envelope: sequence fractional', input: { ...base, sequence: 1.5 }, expectValid: false },
    { name: 'envelope: bad incidentKey', input: { ...base, incidentKey: 'inc-1042' }, expectValid: false },
    { name: 'envelope: bad incidentId', input: { ...base, incidentId: 'nope' }, expectValid: false },
    { name: 'envelope: occurredAt not a date-time', input: { ...base, occurredAt: '28/11/2026' }, expectValid: false },
    { name: 'envelope: occurredAt with offset', input: { ...base, occurredAt: '2026-11-28T16:31:05+02:00' }, expectValid: true },
    { name: 'envelope: payload not an object', input: { ...base, payload: 'x' }, expectValid: false },
  )
  return out
}

describe('CT-15: Zod event schemas match contracts/events.schema.json', () => {
  it('Zod and the contract list the same 18 event types', () => {
    expect([...schema.properties.type.enum].sort()).toEqual([...eventTypes].sort())
    expect(eventTypes).toHaveLength(18)
  })

  it('the INC-1042 fixtures cover all 18 event types', () => {
    expect([...baseByType.keys()].sort()).toEqual([...eventTypes].sort())
  })

  it('the contract example (openapi.yaml IncidentEvent.example) passes both validators', () => {
    const example = (readOpenApi().components.schemas.IncidentEvent as { example: unknown }).example
    expect(judge(example)).toMatchObject({ ajv: true, zod: true })
  })

  it.each(fixtureEnvelopes.map((e) => [`${e.sequence} ${e.type}`, e] as const))(
    'fixture event %s passes both validators',
    (_name, envelope) => {
      const v = judge(envelope)
      expect(v, v.ajvErrors || v.zodErrors).toMatchObject({ ajv: true, zod: true })
    },
  )

  describe.each([...eventTypes])('%s', (type) => {
    const base = clone(baseByType.get(type)!) as unknown as Record<string, unknown>
    const payload = base.payload as Record<string, unknown>
    const mutants = [
      ...payloadMutants(defFor(type), payload, (p) => ({ ...base, payload: p }), 'payload'),
      ...(type === 'IncidentDetected' ? envelopeMutants(base) : []),
    ]

    it.each(mutants.map((m) => [m.name, m] as const))('%s', (_name, mutant) => {
      const v = judge(mutant.input)
      // Both directions: Zod must agree with the JSON Schema, and both must follow the contract.
      expect({ zod: v.zod, why: v.zodErrors }).toMatchObject({ zod: v.ajv })
      expect({ ajv: v.ajv, why: v.ajvErrors }).toMatchObject({ ajv: mutant.expectValid })
    })
  })

  describe('ApprovalRequired: exactly one of remediationId or rollbackId', () => {
    const base = clone(baseByType.get('ApprovalRequired')!) as unknown as Record<string, unknown>
    const id = '00000300-0000-4000-8000-000000000300'
    const rb = '00000400-0000-4000-8000-000000000400'
    it.each([
      ['remediationId only', { remediationId: id }, true],
      ['rollbackId only', { rollbackId: rb }, true],
      ['both', { remediationId: id, rollbackId: rb }, false],
      ['neither', {}, false],
      ['rollbackId null', { remediationId: id, rollbackId: null }, false],
    ] as const)('%s', (_name, payload, valid) => {
      const v = judge({ ...base, payload })
      expect(v).toMatchObject({ ajv: valid, zod: valid })
    })
  })

  it('a payload over 16 KB is rejected by Zod (the limit is stated in the contract description only)', () => {
    const base = clone(baseByType.get('RemediationGenerated')!) as unknown as Record<string, unknown>
    const big = { ...(base.payload as object), filesChanged: Array.from({ length: 80 }, () => 'a'.repeat(250)) }
    const v = judge({ ...base, payload: big })
    expect(v.zod).toBe(false)
    // events.schema.json states the 16 KB cap in prose only, so a JSON Schema validator accepts it.
    expect(v.ajv).toBe(true)
  })
})
