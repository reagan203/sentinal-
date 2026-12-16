import { useCallback, useId, useState, type FormEvent } from 'react'
import { Link, Navigate, useLocation, useNavigate } from 'react-router'
import { useMutation } from '@tanstack/react-query'
import { login } from '@/api/generated/auth/auth'
import { LoginRequest } from '@/api/generated/model/loginRequest.zod'
import { ApiError, ResponseValidationError } from '@/api/http'
import { useAuth } from '@/auth/auth-context'
import { returnPath } from '@/auth/return-path'
import { Button } from '@/components/ui/button'
import { PasswordInput } from '@/components/ui/password-input'
import { Toast } from '@/components/ui/toast'
import { AuthShell, authInputClass, FormAlert } from './AuthShell'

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
    if (error.isForbidden) return error.problem?.detail ?? 'This account cannot sign in. Ask an Approver.'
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

export default function LoginPage() {
  const { session, endReason, signIn } = useAuth()
  const location = useLocation()
  const navigate = useNavigate()
  const id = useId()
  const [values, setValues] = useState<Record<Field, string>>({ email: '', password: '' })
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({})
  const [showPassword, setShowPassword] = useState(false)
  const [toastDismissed, setToastDismissed] = useState(false)
  const dismissToast = useCallback(() => setToastDismissed(true), [])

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
      // Never keep a rejected password in the form, and never leave it on show.
      setValues((current) => ({ ...current, password: '' }))
      setShowPassword(false)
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
  // Why the last session ended arrives as a toast, so the card holds only the form and its errors.
  const info = toastDismissed
    ? null
    : endReason === 'expired'
      ? 'Your session has expired. Sign in again to continue.'
      : endReason === 'signed-out'
        ? 'You have signed out.'
        : null

  return (
    <AuthShell
      title="Sign in"
      overlay={info ? <Toast onDismiss={dismissToast}>{info}</Toast> : null}
      footer={
        <>
          New to Sentinel?{' '}
          <Link to="/signup" state={location.state} className="font-medium text-shift-accent hover:underline">
            Create an account
          </Link>
        </>
      }
    >
      <form noValidate onSubmit={onSubmit} className="flex flex-col gap-4" aria-busy={mutation.isPending}>
        {notice ? <FormAlert>{notice}</FormAlert> : null}
        {FIELDS.map((field) => {
          const inputId = `${id}-${field}`
          const errorId = `${inputId}-error`
          const error = fieldErrors[field]
          const inputProps = {
            id: inputId,
            name: field,
            autoComplete: field === 'email' ? 'username' : 'current-password',
            value: values[field],
            onChange: onChange(field),
            'aria-invalid': error ? true : undefined,
            'aria-describedby': error ? errorId : undefined,
            className: authInputClass,
          }
          return (
            <div key={field} className="flex flex-col gap-1.5">
              <label htmlFor={inputId} className="text-sm font-medium">
                {field === 'email' ? 'Email' : 'Password'}
              </label>
              {field === 'password' ? (
                <PasswordInput {...inputProps} shown={showPassword} onShownChange={setShowPassword} />
              ) : (
                <input type="email" {...inputProps} />
              )}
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
    </AuthShell>
  )
}
