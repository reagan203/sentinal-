import { useMutation } from '@tanstack/react-query'
import { useId, useState, type ChangeEvent, type FormEvent } from 'react'
import { Link, Navigate, useLocation, useNavigate } from 'react-router'
import { register } from '@/api/generated/auth/auth'
import { registerRequestPasswordMin as MIN_PASSWORD_LENGTH, type RegisterRequest } from '@/api/generated/model'
import { ApiError, ResponseValidationError } from '@/api/http'
import { useAuth } from '@/auth/auth-context'
import { returnPath } from '@/auth/return-path'
import { Button } from '@/components/ui/button'
import { PasswordInput } from '@/components/ui/password-input'
import { AuthShell, authInputClass, FormAlert } from './AuthShell'

type Field = 'name' | 'email' | 'password' | 'confirm'
type Values = Record<Field, string>
type FieldErrors = Partial<Record<Field, string>>

const FIELDS: readonly { field: Field; label: string; autoComplete: string }[] = [
  { field: 'name', label: 'Full name', autoComplete: 'name' },
  { field: 'email', label: 'Email', autoComplete: 'email' },
  { field: 'password', label: 'Password', autoComplete: 'new-password' },
  { field: 'confirm', label: 'Confirm password', autoComplete: 'new-password' },
]

const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

function validate(values: Values): FieldErrors {
  const errors: FieldErrors = {}
  if (!values.name.trim()) errors.name = 'Enter your name.'
  if (!values.email.trim()) errors.email = 'Enter your email address.'
  else if (!EMAIL.test(values.email.trim())) errors.email = 'Enter a valid email address.'
  if (values.password.length < MIN_PASSWORD_LENGTH) {
    errors.password = `Use at least ${MIN_PASSWORD_LENGTH} characters.`
  }
  if (!values.confirm) errors.confirm = 'Enter the password again.'
  else if (values.confirm !== values.password) errors.confirm = 'The passwords do not match.'
  return errors
}

/** Maps a 400 problem's `errors` (camel or Pascal case keys) onto the form fields. */
function serverFieldErrors(error: ApiError): FieldErrors {
  const errors: FieldErrors = {}
  for (const [key, messages] of Object.entries(error.fieldErrors ?? {})) {
    const field = FIELDS.find((f) => f.field === key.toLowerCase())?.field
    if (field && messages.length > 0) errors[field] = messages.join(' ')
  }
  return errors
}

function formMessage(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.isConflict) return 'An account with this email already exists. Sign in instead.'
    // The server can turn sign-up off (Sentinel:Auth:RegistrationEnabled); its detail says who to ask.
    if (error.isForbidden) {
      return error.problem?.detail ?? 'Sign-up is turned off on this server. Ask an Approver for an account.'
    }
    if (error.isRateLimited) return 'Too many attempts. Wait a minute and try again.'
    if (error.status === 400) return error.problem?.detail ?? 'Check the highlighted fields.'
    return 'Sign-up failed because of a server error. Try again shortly.'
  }
  if (error instanceof ResponseValidationError) return 'The server sent an unexpected response. Try again shortly.'
  return 'Could not reach the Sentinel API. Check your connection and try again.'
}

export default function SignupPage() {
  const { session, signIn } = useAuth()
  const location = useLocation()
  const navigate = useNavigate()
  const id = useId()
  const [values, setValues] = useState<Values>({ name: '', email: '', password: '', confirm: '' })
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({})
  const [showPassword, setShowPassword] = useState(false)

  const mutation = useMutation({
    mutationFn: (request: RegisterRequest) => register(request),
    onSuccess: (response) => {
      signIn(response)
      navigate(returnPath(location.state), { replace: true })
    },
    onError: (error) => {
      if (error instanceof ApiError && error.status === 400) setFieldErrors(serverFieldErrors(error))
      setValues((current) => ({ ...current, password: '', confirm: '' }))
      setShowPassword(false)
    },
  })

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
    mutation.mutate({ name: values.name.trim(), email: values.email.trim(), password: values.password })
  }

  const onChange = (field: Field) => (event: ChangeEvent<HTMLInputElement>) => {
    const value = event.target.value
    setValues((current) => ({ ...current, [field]: value }))
    if (fieldErrors[field]) setFieldErrors((current) => ({ ...current, [field]: undefined }))
  }

  return (
    <AuthShell
      title="Create an account"
      footer={
        <>
          Already have an account?{' '}
          <Link to="/login" state={location.state} className="font-medium text-shift-accent hover:underline">
            Sign in
          </Link>
        </>
      }
    >
      <form noValidate onSubmit={onSubmit} className="flex flex-col gap-4" aria-busy={mutation.isPending}>
        {mutation.isError ? <FormAlert>{formMessage(mutation.error)}</FormAlert> : null}
        {FIELDS.map(({ field, label, autoComplete }) => {
          const inputId = `${id}-${field}`
          const errorId = `${inputId}-error`
          const hintId = `${inputId}-hint`
          const error = fieldErrors[field]
          const describedBy = [field === 'password' && !error ? hintId : null, error ? errorId : null]
            .filter(Boolean)
            .join(' ')
          const inputProps = {
            id: inputId,
            name: field,
            autoComplete,
            value: values[field],
            onChange: onChange(field),
            'aria-invalid': error ? true : undefined,
            'aria-describedby': describedBy || undefined,
            className: authInputClass,
          }
          return (
            <div key={field} className="flex flex-col gap-1.5">
              <label htmlFor={inputId} className="text-sm font-medium">
                {label}
              </label>
              {field === 'password' ? (
                <PasswordInput {...inputProps} shown={showPassword} onShownChange={setShowPassword} />
              ) : field === 'confirm' ? (
                // Follows the eye on the password field, so both read the same.
                <input type={showPassword ? 'text' : 'password'} {...inputProps} />
              ) : (
                <input type={field === 'email' ? 'email' : 'text'} {...inputProps} />
              )}
              {field === 'password' && !error ? (
                <p id={hintId} className="text-xs text-muted-foreground">
                  At least {MIN_PASSWORD_LENGTH} characters. New accounts start as Viewer.
                </p>
              ) : null}
              {error ? (
                <p id={errorId} className="text-xs text-destructive">
                  {error}
                </p>
              ) : null}
            </div>
          )
        })}
        <Button type="submit" className="w-full" disabled={mutation.isPending}>
          {mutation.isPending ? 'Creating account…' : 'Create account'}
        </Button>
      </form>
    </AuthShell>
  )
}
