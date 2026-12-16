import { customFetch, ResponseValidationError } from './http'
import { CreateIncidentRequest, User } from '@/api/generated/model'

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  })
}

function mockFetch(response: Response) {
  const fn = vi.fn().mockResolvedValue(response)
  vi.stubGlobal('fetch', fn)
  return fn
}

async function expectValidationError(promise: Promise<unknown>): Promise<ResponseValidationError> {
  try {
    await promise
  } catch (error) {
    if (error instanceof ResponseValidationError) {
      return error
    }
    throw error
  }
  throw new Error('Expected a ResponseValidationError')
}

afterEach(() => {
  vi.unstubAllGlobals()
})

const validUser = {
  id: '15e00000-0000-4000-8000-000000000001',
  name: 'Asha Approver',
  email: 'approver@acme.test',
  role: 'Approver',
  disabled: false,
  mustChangePassword: false,
}

describe('customFetch runtime validation (generated Zod schemas)', () => {
  it('accepts a response that matches the schema', async () => {
    mockFetch(jsonResponse(validUser))

    const result = await customFetch('/auth/me', { schema: User })

    expect(result).toEqual(validUser)
  })

  it('rejects a response with an incorrect field type', async () => {
    mockFetch(jsonResponse({ ...validUser, role: 'Overlord' }))

    const error = await expectValidationError(customFetch('/auth/me', { schema: User }))

    expect(error).toBeInstanceOf(ResponseValidationError)
    expect(error.url).toContain('/auth/me')
    expect(error.cause).toBeDefined()
  })

  it('rejects a response that is missing a required field', async () => {
    const { email: _email, ...withoutEmail } = validUser
    void _email
    mockFetch(jsonResponse(withoutEmail))

    await expectValidationError(customFetch('/auth/me', { schema: User }))
  })

  it('accepts a response when an optional field is absent', async () => {
    // CreateIncidentRequest.fingerprint is optional; the rest are required.
    mockFetch(
      jsonResponse({
        serviceId: '5e6d0a2b-0000-4000-8000-000000000101',
        title: 'payments-api error rate 42.8% in production',
        severity: 'Critical',
      }),
    )

    const result = await customFetch<CreateIncidentRequest>('/incidents', { schema: CreateIncidentRequest })

    expect(result).toMatchObject({ severity: 'Critical' })
    expect((result as CreateIncidentRequest).fingerprint).toBeUndefined()
  })

  it('passes the body through untouched when no schema is supplied (text endpoints)', async () => {
    mockFetch(
      new Response('# Report', { status: 200, headers: { 'content-type': 'text/markdown' } }),
    )

    const result = await customFetch<string>('/incidents/INC-1042/report')

    expect(result).toBe('# Report')
  })
})
