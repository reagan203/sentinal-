/**
 * Test-only JSON Schema validators for the shared contracts (CT-15, CT-16). The contracts are read
 * from disk as they are, so a change to contracts/ is picked up without touching these tests.
 */
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import Ajv2020, { type ValidateFunction } from 'ajv/dist/2020'
import addFormats from 'ajv-formats'
import { parse as parseYaml } from 'yaml'

const repoRoot = resolve(__dirname, '../../../..')

export const contractPath = (file: string) => resolve(repoRoot, 'contracts', file)

export function readEventsSchema(): Record<string, unknown> & {
  $defs: Record<string, JsonSchemaNode>
  properties: { type: { enum: string[] } }
} {
  return JSON.parse(readFileSync(contractPath('events.schema.json'), 'utf8'))
}

export interface JsonSchemaNode {
  type?: string | string[]
  enum?: unknown[]
  format?: string
  maxLength?: number
  minimum?: number
  maximum?: number
  required?: string[]
  additionalProperties?: boolean
  properties?: Record<string, JsonSchemaNode>
  items?: JsonSchemaNode
  oneOf?: JsonSchemaNode[]
  $ref?: string
}

/** OpenAPI 3.1 schemas are JSON Schema 2020-12; `example` and friends are annotations (strict off). */
function newAjv() {
  const ajv = new Ajv2020({ strict: false, allErrors: true })
  addFormats(ajv)
  return ajv
}

/** Validator for the event envelope in contracts/events.schema.json. */
export function eventsSchemaValidator(): ValidateFunction {
  return newAjv().compile(readEventsSchema())
}

export interface OpenApiDocument {
  paths: Record<string, Record<string, { operationId?: string; responses?: Record<string, OpenApiResponse> }>>
  components: { schemas: Record<string, unknown> }
}
interface OpenApiResponse {
  content?: Record<string, { schema?: unknown }>
}

export function readOpenApi(): OpenApiDocument {
  return parseYaml(readFileSync(contractPath('openapi.yaml'), 'utf8')) as OpenApiDocument
}

/**
 * Builds a validator for the JSON body of `GET <pathTemplate>` with the given status, resolving
 * `#/components/...` references against the whole document.
 */
export function openApiResponseValidator(doc: OpenApiDocument) {
  const ajv = newAjv()
  ajv.addSchema({ ...doc, $id: 'openapi' })
  return (pathTemplate: string, status = '200', method = 'get'): ValidateFunction => {
    const response = doc.paths[pathTemplate]?.[method]?.responses?.[status]
    const schema = response?.content?.['application/json']?.schema
    if (!schema) throw new Error(`openapi.yaml has no JSON ${status} response for ${method.toUpperCase()} ${pathTemplate}`)
    return ajv.compile(rebase(schema) as object)
  }
}

/** Rewrites local `#/components/...` refs so a sub-schema compiled on its own resolves them. */
function rebase(node: unknown): unknown {
  if (Array.isArray(node)) return node.map(rebase)
  if (node && typeof node === 'object') {
    return Object.fromEntries(
      Object.entries(node).map(([k, v]) => [
        k,
        k === '$ref' && typeof v === 'string' && v.startsWith('#/') ? `openapi${v}` : rebase(v),
      ]),
    )
  }
  return node
}

/** Short, payload-free description of ajv errors for assertion messages. */
export function describeErrors(validate: ValidateFunction): string {
  return (validate.errors ?? []).map((e) => `${e.instancePath || '/'} ${e.message ?? ''}`).join('; ')
}
