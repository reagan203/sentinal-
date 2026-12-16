import {
  ApiError,
  customFetch,
  getApiBaseUrl,
  setTokenProvider,
} from './http'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  })
}

function problemResponse(problem: Record<string, unknown>, status: number): Response {
  return new Response(JSON.stringify(problem), {
    status,
    headers: { 'content-type': 'application/problem+json' },
  })
}

function mockFetch(response: Response) {
  const fn = vi.fn().mockResolvedValue(response)
  vi.stubGlobal('fetch', fn)
  return fn
}

/** Awaits a request expected to reject, and returns the ApiError it threw. */
async function expectApiError(promise: Promise<unknown>): Promise<ApiError> {
  try {
    await promise
  } catch (error) {
    if (error instanceof ApiError) {
      return error
    }
    throw error
  }
  throw new Error('Expected the request to reject with an ApiError')
}

afterEach(() => {
  vi.unstubAllGlobals()
  vi.unstubAllEnvs()
  setTokenProvider({ getToken: () => null })
})

describe('getApiBaseUrl', () => {
  it('defaults to the contract development server when unset', () => {
    expect(getApiBaseUrl()).toBe('http://localhost:8080/api/v1')
  })

  it('calls its own origin in a production build, so one image runs on any host', () => {
    vi.stubEnv('PROD', true)
    expect(getApiBaseUrl()).toBe('/api/v1')
  })

  it('honours VITE_API_BASE_URL and trims a trailing slash', () => {
    vi.stubEnv('VITE_API_BASE_URL', 'https://sentinel.example/api/v1/')
    expect(getApiBaseUrl()).toBe('https://sentinel.example/api/v1')
  })
})

describe('customFetch request building', () => {
  it('prepends the base URL to a relative path', async () => {
    const fetchMock = mockFetch(jsonResponse({ ok: true }))

    await customFetch('/incidents/INC-1042')

    expect(fetchMock).toHaveBeenCalledWith(
      'http://localhost:8080/api/v1/incidents/INC-1042',
      expect.objectContaining({ headers: expect.any(Headers) }),
    )
  })

  it('attaches a bearer token from the token provider', async () => {
    const fetchMock = mockFetch(jsonResponse({ ok: true }))
    setTokenProvider({ getToken: () => 'jwt-abc' })

    await customFetch('/auth/me')

    const headers = fetchMock.mock.calls[0][1].headers as Headers
    expect(headers.get('Authorization')).toBe('Bearer jwt-abc')
  })

  it('sends no Authorization header when there is no token', async () => {
    const fetchMock = mockFetch(jsonResponse({ ok: true }))

    await customFetch('/auth/me')

    const headers = fetchMock.mock.calls[0][1].headers as Headers
    expect(headers.has('Authorization')).toBe(false)
  })
})

describe('customFetch response decoding', () => {
  it('parses JSON bodies', async () => {
    mockFetch(jsonResponse({ key: 'INC-1042', state: 'Diagnosing' }))

    const result = await customFetch<{ key: string; state: string }>('/incidents/INC-1042')

    expect(result).toEqual({ key: 'INC-1042', state: 'Diagnosing' })
  })

  it('returns Markdown reports as a string', async () => {
    mockFetch(
      new Response('# Incident report\n\nRoot cause: connection leak', {
        status: 200,
        headers: { 'content-type': 'text/markdown' },
      }),
    )

    const result = await customFetch<string>('/incidents/INC-1042/report')

    expect(typeof result).toBe('string')
    expect(result).toContain('# Incident report')
  })

  it('returns unified diffs as a string', async () => {
    mockFetch(
      new Response('--- a/File.cs\n+++ b/File.cs\n', {
        status: 200,
        headers: { 'content-type': 'text/x-diff' },
      }),
    )

    const result = await customFetch<string>('/remediations/abc/diff')

    expect(result).toContain('+++ b/File.cs')
  })

  it('returns undefined for a 204 No Content response', async () => {
    mockFetch(new Response(null, { status: 204 }))

    const result = await customFetch<undefined>('/something')

    expect(result).toBeUndefined()
  })
})

describe('customFetch error handling (RFC 9457)', () => {
  it('throws ApiError preserving status, problem details and traceId on 404', async () => {
    mockFetch(
      problemResponse(
        {
          type: 'https://tools.ietf.org/html/rfc9110#section-15.5.5',
          title: 'Not Found',
          status: 404,
          detail: "Incident 'INC-9999' was not found.",
          traceId: '00-trace-404-01',
        },
        404,
      ),
    )

    const error = await expectApiError(customFetch('/incidents/INC-9999'))

    expect(error.status).toBe(404)
    expect(error.isNotFound).toBe(true)
    expect(error.message).toBe('Not Found')
    expect(error.traceId).toBe('00-trace-404-01')
    expect(error.problem?.detail).toBe("Incident 'INC-9999' was not found.")
  })

  it('exposes field errors from a 400 validation problem', async () => {
    mockFetch(
      problemResponse(
        {
          title: 'Validation failed',
          status: 400,
          errors: { severity: ['must be one of Low, Medium, High, Critical'] },
        },
        400,
      ),
    )

    const error = await expectApiError(customFetch('/incidents'))

    expect(error.status).toBe(400)
    expect(error.fieldErrors).toEqual({
      severity: ['must be one of Low, Medium, High, Critical'],
    })
  })

  it.each([
    [401, 'isUnauthorized'],
    [403, 'isForbidden'],
    [409, 'isConflict'],
    [429, 'isRateLimited'],
  ] as const)('classifies a %i response', async (status, flag) => {
    mockFetch(problemResponse({ title: 'x', status }, status))

    const error = await expectApiError(customFetch('/incidents'))

    expect(error.status).toBe(status)
    expect(error[flag]).toBe(true)
  })

  it('still throws ApiError for a non-problem 500 with a text body', async () => {
    mockFetch(new Response('upstream exploded', { status: 500 }))

    const error = await expectApiError(customFetch('/incidents'))

    expect(error.status).toBe(500)
    expect(error.isClientError).toBe(false)
    expect(error.message).toBe('upstream exploded')
    expect(error.problem).toBeUndefined()
  })
})
