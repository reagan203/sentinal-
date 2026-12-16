/**
 * Sentinel HTTP client / Orval fetch mutator (UI-03.1).
 *
 * Orval's generated REST operations (src/api/generated) call `customFetch<T>(url, options)`
 * (httpClient: 'fetch'). This module is that mutator plus the shared concerns around it:
 * base URL, bearer auth via a pluggable token provider, JSON vs. text decoding, and
 * RFC 9457 (application/problem+json) error parsing.
 *
 * It deliberately owns no application state and logs nothing: auth tokens and credentials
 * must never reach the console or telemetry.
 */

/** Development default: the single server entry in contracts/openapi.yaml. */
const DEV_API_BASE_URL = 'http://localhost:8080/api/v1'
/** Production default: the host that serves this app also proxies the API (nginx.conf.template). */
const SAME_ORIGIN_API_PATH = '/api/v1'

/**
 * Resolves the API base URL. VITE_API_BASE_URL overrides it. Without one, development uses the
 * contract's server, and a production build calls its own origin, so one image runs on any host.
 */
export function getApiBaseUrl(): string {
  const configured = import.meta.env.VITE_API_BASE_URL
  const base = configured && configured.length > 0 ? configured : import.meta.env.PROD ? SAME_ORIGIN_API_PATH : DEV_API_BASE_URL
  return base.replace(/\/+$/, '')
}

/**
 * Supplies the JWT bearer token for outgoing requests. Auth state lives elsewhere
 * (PL-06 / UI-06); this abstraction keeps the mutator free of credential storage.
 * `getToken` may be sync or async so a future provider can refresh transparently.
 */
interface TokenProvider {
  getToken(): string | null | undefined | Promise<string | null | undefined>
}

/** Anonymous until the auth layer registers its provider. */
let tokenProvider: TokenProvider = { getToken: () => null }

/** Registers the token provider (called once at app startup by the auth layer). */
export function setTokenProvider(provider: TokenProvider): void {
  tokenProvider = provider
}

/** The current token, for transports that cannot go through customFetch (the SignalR hub). */
export function getAccessToken(): ReturnType<TokenProvider['getToken']> {
  return tokenProvider.getToken()
}

/**
 * RFC 9457 problem details (contracts/openapi.yaml #/components/schemas/ProblemDetails).
 * `errors` maps a field name to its validation messages (400 only).
 */
export interface ProblemDetails {
  type?: string
  title?: string
  status?: number
  detail?: string
  instance?: string
  traceId?: string
  errors?: Record<string, string[]>
}

/**
 * Error thrown for any non-2xx response. Preserves the HTTP status and, when the body is
 * application/problem+json, the parsed problem details (type, detail, traceId, field errors).
 */
export class ApiError extends Error {
  readonly status: number
  readonly problem?: ProblemDetails
  readonly body: unknown

  constructor(message: string, status: number, body: unknown, problem?: ProblemDetails) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.body = body
    this.problem = problem
  }

  /** The W3C trace id from the problem details, when present. */
  get traceId(): string | undefined {
    return this.problem?.traceId
  }

  /** Field validation errors from a 400 problem+json, when present. */
  get fieldErrors(): Record<string, string[]> | undefined {
    return this.problem?.errors
  }

  /** All field messages as one text; empty when there are none. */
  get fieldText(): string {
    return Object.values(this.fieldErrors ?? {}).flat().join(' ')
  }

  /** The request itself was wrong (400): the messages belong to its fields. */
  get isInvalid(): boolean {
    return this.status === 400
  }

  get isUnauthorized(): boolean {
    return this.status === 401
  }

  get isForbidden(): boolean {
    return this.status === 403
  }

  get isNotFound(): boolean {
    return this.status === 404
  }

  get isConflict(): boolean {
    return this.status === 409
  }

  get isRateLimited(): boolean {
    return this.status === 429
  }

  /** Any 4xx: asking again gets the same answer. */
  get isClientError(): boolean {
    return this.status >= 400 && this.status < 500
  }
}

function isJsonContentType(contentType: string): boolean {
  // Covers application/json and application/problem+json (and +json suffixes generally).
  return /\bapplication\/(problem\+)?json\b/i.test(contentType) || /\+json\b/i.test(contentType)
}

function isProblemDetails(value: unknown): value is ProblemDetails {
  return typeof value === 'object' && value !== null && ('title' in value || 'status' in value)
}

/**
 * Reads the response body once, decoding JSON when the content type says so and otherwise
 * returning text. Markdown reports (text/markdown) and unified diffs (text/x-diff) come back
 * as plain strings, matching their OpenAPI schema (type: string).
 */
async function readBody(response: Response): Promise<unknown> {
  if (response.status === 204 || response.status === 205) {
    return undefined
  }
  const contentType = response.headers.get('content-type') ?? ''
  const raw = await response.text()
  if (raw.length === 0) {
    return undefined
  }
  if (isJsonContentType(contentType)) {
    try {
      return JSON.parse(raw)
    } catch {
      // Malformed JSON: surface the raw text rather than throwing a parse error here.
      return raw
    }
  }
  return raw
}

function toApiError(response: Response, body: unknown): ApiError {
  const problem = isProblemDetails(body) ? body : undefined
  const message =
    problem?.title ??
    problem?.detail ??
    (typeof body === 'string' && body.length > 0 ? body : undefined) ??
    `Request failed with status ${response.status}`
  return new ApiError(message, response.status, body, problem)
}

/**
 * Minimal structural shape of a response validator. Orval hands customFetch the operation's
 * generated Zod schema (e.g. IncidentDetail, or zod.array(IncidentEvent)); all we need from it
 * is `parse`. Kept structural so http.ts does not depend on a specific Zod version.
 */
interface ResponseSchema {
  parse(data: unknown): unknown
}

/**
 * Request options accepted by the mutator: a standard RequestInit plus the optional Zod
 * `schema` that Orval appends when runtime validation + includeSchemaInArguments are on.
 */
type RequestOptions = RequestInit & {
  schema?: ResponseSchema
}

/**
 * Thrown when a 2xx response body does not match the contract's schema. Distinct from
 * {@link ApiError} (an HTTP-level failure): this signals the server and the OpenAPI contract
 * have drifted. The underlying Zod error is attached as `cause`.
 */
export class ResponseValidationError extends Error {
  readonly url: string

  constructor(url: string, cause: unknown) {
    super(`Response validation failed for ${url}`, { cause })
    this.name = 'ResponseValidationError'
    this.url = url
  }
}

/**
 * Orval fetch mutator and the app's single HTTP boundary. The generated operation passes a
 * (base-relative) URL and {@link RequestOptions}; this adds the base URL and bearer token,
 * performs the request, decodes the body, throws {@link ApiError} on non-2xx (preserving status
 * and problem details), and — when Orval supplied a schema — validates the decoded body against
 * it, throwing {@link ResponseValidationError} on a contract mismatch. Endpoints without an
 * object/array schema (e.g. the Markdown report and the diff) carry no schema and pass through.
 */
export async function customFetch<T>(url: string, options: RequestOptions = {}): Promise<T> {
  const { schema, ...init } = options

  const token = await tokenProvider.getToken()

  const headers = new Headers(init.headers)
  if (token) {
    headers.set('Authorization', `Bearer ${token}`)
  }

  const requestUrl = /^https?:\/\//i.test(url)
    ? url
    : `${getApiBaseUrl()}${url.startsWith('/') ? '' : '/'}${url}`

  const response = await fetch(requestUrl, { ...init, headers })
  const body = await readBody(response)

  if (!response.ok) {
    throw toApiError(response, body)
  }

  if (schema) {
    try {
      return schema.parse(body) as T
    } catch (error) {
      throw new ResponseValidationError(requestUrl, error)
    }
  }

  return body as T
}

export default customFetch
