import { ShieldCheck } from 'lucide-react'
import ShiftToggle from '@/theme/ShiftToggle'
import { useId, useState, type FormEvent } from 'react'
import { Navigate, useLocation, useNavigate } from 'react-router'
import { useMutation } from '@tanstack/react-query'
import { login } from '@/api/generated/auth/auth'
import { LoginRequest } from '@/api/generated/model/loginRequest.zod'
import { ApiError, ResponseValidationError } from '@/api/http'
import { useAuth } from '@/auth/auth-context'
import { returnPath } from '@/auth/return-path'
import { Button } from '@/components/ui/button'
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card'

type Field = 'email' | 'password'
type FieldErrors = Partial<Record<Field, string>>

const FIELDS: readonly Field[] = ['email', 'password']

/** Client-side check with the generated LoginRequest schema (email format, password min 1). */
function validate(values: Record<Field, string>): FieldErrors {
  const result = LoginRequest.safeParse(values)
  if (result.success) return {}
  const errors: FieldErrors = {}
  for (const issue of result.error.issues) {
    const field = issue.path[0]
    if ((field === 'email' || field === 'password') && !errors[field]) {
      errors[field] = field === 'email'
        ? values.email.trim() === '' ? 'Enter your email address.' : 'Enter a valid email address.'
        : 'Enter your password.'
    }
  }
  return errors
}

/** Maps a 400 problem's `errors` (keys may be camel or Pascal case) onto the form fields. */
function serverFieldErrors(error: ApiError): FieldErrors {
  const errors: FieldErrors = {}
  for (const [key, messages] of Object.entries(error.fieldErrors ?? {})) {
    const field = FIELDS.find((f) => f === key.toLowerCase())
    if (field && messages.length > 0) errors[field] = messages.join(' ')
  }
  return errors
}

function formMessage(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.isUnauthorized) return 'Invalid email or password.'
    if (error.isRateLimited) return 'Too many sign-in attempts. Wait a minute and try again.'
    if (error.status === 400) return error.problem?.detail ?? 'Check the highlighted fields.'
    const detail = error.problem?.detail?.trim()
    return `Sign-in failed because of a server error.${detail ? ` ${detail}` : ''} Try again shortly.`
  }
  if (error instanceof ResponseValidationError) {
    return 'The server sent an unexpected response. Try again shortly.'
  }
  return 'Could not reach the Sentinel API. Check your connection and try again.'
}

const inputClass =
  'h-9 w-full rounded-md border border-input bg-transparent px-3 text-sm text-foreground shadow-xs outline-none ' +
  'focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 ' +
  'aria-invalid:border-destructive aria-invalid:ring-destructive/20'

export default function LoginPage() {
  const { session, endReason, signIn } = useAuth()
  const location = useLocation()
  const navigate = useNavigate()
  const id = useId()
  const [values, setValues] = useState<Record<Field, string>>({ email: '', password: '' })
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({})

  const mutation = useMutation({
    mutationFn: (request: LoginRequest) => login(request),
    onSuccess: (response) => {
      signIn(response)
      navigate(returnPath(location.state), { replace: true })
    },
    onError: (error) => {
      if (error instanceof ApiError && error.status === 400) {
        setFieldErrors(serverFieldErrors(error))
      }
      // Never keep a rejected password in the form.
      setValues((current) => ({ ...current, password: '' }))
    },
  })

  // Already signed in (e.g. the user opened /login directly): go on, without a loop back here.
  if (session && !mutation.isPending && !mutation.isSuccess) {
    return <Navigate to={returnPath(location.state)} replace />
  }

  const onSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (mutation.isPending) return
    const errors = validate(values)
    setFieldErrors(errors)
    mutation.reset()
    if (Object.keys(errors).length > 0) return
    mutation.mutate({ email: values.email.trim(), password: values.password })
  }

  const onChange = (field: Field) => (event: React.ChangeEvent<HTMLInputElement>) => {
    const value = event.target.value
    setValues((current) => ({ ...current, [field]: value }))
    if (fieldErrors[field]) setFieldErrors((current) => ({ ...current, [field]: undefined }))
  }

  const notice = mutation.isError
    ? formMessage(mutation.error)
    : null
  const info = !notice && endReason === 'expired'
    ? 'Your session has expired. Sign in again to continue.'
    : !notice && endReason === 'signed-out'
      ? 'You have signed out.'
      : null

  return (
    <main className="shift-wash relative flex min-h-screen items-center justify-center bg-background p-6 text-foreground">
      <div className="absolute right-4 top-4">
        <ShiftToggle />
      </div>
      <Card tone="none" className="w-full max-w-sm">
        <CardHeader>
          <div className="mb-2 flex items-center gap-2.5">
            <span className="flex size-8 items-center justify-center rounded-md bg-primary text-shift-accent dark:bg-accent">
              <ShieldCheck className="size-4.5" aria-hidden="true" />
            </span>
            <span className="text-sm font-semibold tracking-wide">Sentinel</span>
          </div>
          <CardTitle className="text-xl">
            <h1>Report for duty</h1>
          </CardTitle>
          <CardDescription>Sign in to watch over production. Approvers sign off fixes; viewers keep watch.</CardDescription>
        </CardHeader>
        <CardContent>
          <form noValidate onSubmit={onSubmit} className="flex flex-col gap-4" aria-busy={mutation.isPending}>
            {notice && (
              <p role="alert" className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive">
                {notice}
              </p>
            )}
            {info && (
              <p role="status" className="rounded-md border border-border bg-muted/40 px-3 py-2 text-sm text-muted-foreground">
                {info}
              </p>
            )}
            {FIELDS.map((field) => {
              const inputId = `${id}-${field}`
              const errorId = `${inputId}-error`
              const error = fieldErrors[field]
              return (
                <div key={field} className="flex flex-col gap-1.5">
                  <label htmlFor={inputId} className="text-sm font-medium">
                    {field === 'email' ? 'Email' : 'Password'}
                  </label>
                  <input
                    id={inputId}
                    name={field}
                    type={field === 'email' ? 'email' : 'password'}
                    autoComplete={field === 'email' ? 'username' : 'current-password'}
                    value={values[field]}
                    onChange={onChange(field)}
                    aria-invalid={error ? true : undefined}
                    aria-describedby={error ? errorId : undefined}
                    className={inputClass}
                  />
                  {error && (
                    <p id={errorId} className="text-xs text-destructive">
                      {error}
                    </p>
                  )}
                </div>
              )
            })}
            <Button type="submit" className="w-full" disabled={mutation.isPending}>
              {mutation.isPending ? 'Signing in…' : 'Sign in'}
            </Button>
          </form>
        </CardContent>
      </Card>
    </main>
  )
}
