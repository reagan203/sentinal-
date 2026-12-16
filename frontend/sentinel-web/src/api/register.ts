import * as zod from 'zod'
import { LoginResponse } from './generated/model/loginResponse.zod'
import { customFetch } from './http'

/*
  Self-service sign-up. NOT in contracts/openapi.yaml yet: the SRS (FR auth, PL-06) only has
  seeded users and POST /auth/login. This hand-written client matches the endpoint proposed to
  Dev 1 and in a shared-contract PR:

    POST /api/v1/auth/register  { name, email, password }
      201 -> LoginResponse (the new user is signed in; role is always Viewer)
      400 -> problem+json with field errors
      409 -> problem+json, the email already has an account

  Until the real server has it, the MSW mock answers (src/mocks/handlers.ts). Against a server
  without it the call returns 404, which the sign-up page explains. When the contract lands,
  replace this file with the generated client.
*/

export const RegisterRequest = zod.object({
  name: zod.string().trim().min(1).max(100),
  email: zod.email(),
  password: zod.string().min(8).max(200),
})
export type RegisterRequest = zod.input<typeof RegisterRequest>

export const MIN_PASSWORD_LENGTH = 8

export function register(request: RegisterRequest): Promise<LoginResponse> {
  return customFetch<LoginResponse>('/auth/register', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
    schema: LoginResponse,
  })
}
