import { useMutation } from '@tanstack/react-query'
import { useId, useState, type ChangeEvent, type FormEvent } from 'react'
import { useNavigate } from 'react-router'
import { changePassword } from '@/api/generated/auth/auth'
import {
  changePasswordRequestNewPasswordMin as MIN_PASSWORD_LENGTH,
  type ChangePasswordRequest,
} from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useAuth } from '@/auth/auth-context'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { PasswordInput } from '@/components/ui/password-input'
import { screens } from '@/lib/precinct'
import PageHeader from '../../components/PageHeader'
import { authInputClass, FormAlert } from '../auth/AuthShell'

type Field = 'currentPassword' | 'newPassword' | 'confirm'
type Values = Record<Field, string>
type FieldErrors = Partial<Record<Field, string>>

const EMPTY: Values = { currentPassword: '', newPassword: '', confirm: '' }
const FIELDS: readonly { field: Field; label: string; autoComplete: string }[] = [
  { field: 'currentPassword', label: 'Current password', autoComplete: 'current-password' },
  { field: 'newPassword', label: 'New password', autoComplete: 'new-password' },
  { field: 'confirm', label: 'Confirm new password', autoComplete: 'new-password' },
]

function validate(values: Values): FieldErrors {
  const errors: FieldErrors = {}
  if (!values.currentPassword) errors.currentPassword = 'Enter your current password.'
  if (values.newPassword.length < MIN_PASSWORD_LENGTH) errors.newPassword = `Use at least ${MIN_PASSWORD_LENGTH} characters.`
  else if (values.newPassword === values.currentPassword) errors.newPassword = 'Choose a password you are not using now.'
  if (!values.confirm) errors.confirm = 'Enter the new password again.'
  else if (values.confirm !== values.newPassword) errors.confirm = 'The passwords do not match.'
  return errors
}

/** A 400's field errors, keyed in camel or Pascal case. */
function serverFieldErrors(error: unknown): FieldErrors {
  const errors: FieldErrors = {}
  if (!(error instanceof ApiError) || error.status !== 400) return errors
  for (const [key, messages] of Object.entries(error.fieldErrors ?? {})) {
    const field = FIELDS.find((f) => f.field.toLowerCase() === key.toLowerCase())?.field
    if (field && messages.length > 0) errors[field] = messages.join(' ')
  }
  return errors
}

function formMessage(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not reach the Sentinel API. Check your connection and try again.'
  if (error.isRateLimited) return 'Too many attempts. Wait a minute and try again.'
  if (error.status === 400) return 'The password was not changed. Check the highlighted fields.'
  return 'The password was not changed because of a server error. Try again shortly.'
}

/**
 * The signed-in user changes their own password (PL-22). That ends every session of the account, so the
 * server answers with a new one for this tab. Someone with a temporary password lands here first
 * (RequireAuth) and goes on to Overview afterwards.
 */
export default function PasswordPage() {
  const { user, signIn } = useAuth()
  const navigate = useNavigate()
  const temporary = user?.mustChangePassword ?? false
  const id = useId()
  const [values, setValues] = useState(EMPTY)
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({})
  const [shown, setShown] = useState(false)

  const change = useMutation({
    mutationFn: (request: ChangePasswordRequest) => changePassword(request),
    onSuccess: (session) => {
      signIn(session)
      if (temporary) void navigate('/overview', { replace: true })
    },
    onError: (error) => setFieldErrors(serverFieldErrors(error)),
    onSettled: () => {
      setValues(EMPTY)
      setShown(false)
    },
  })

  const onSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (change.isPending) return
    const errors = validate(values)
    setFieldErrors(errors)
    change.reset()
    if (Object.keys(errors).length > 0) return
    change.mutate({ currentPassword: values.currentPassword, newPassword: values.newPassword })
  }

  const onChange = (field: Field) => (event: ChangeEvent<HTMLInputElement>) => {
    const value = event.target.value
    setValues((current) => ({ ...current, [field]: value }))
    if (fieldErrors[field]) setFieldErrors((current) => ({ ...current, [field]: undefined }))
  }

  return (
    <section>
      <PageHeader title={screens.password.title} />
      <Card className="max-w-md p-6">
        <form noValidate onSubmit={onSubmit} className="flex flex-col gap-4" aria-busy={change.isPending}>
          {temporary ? (
            <p className="text-sm">You signed in with a temporary password. Choose your own to continue.</p>
          ) : null}
          {change.isError ? <FormAlert>{formMessage(change.error)}</FormAlert> : null}
          {change.isSuccess ? (
            <p role="status" className="text-sm text-status-healthy">
              Password changed. You stay signed in here; every other session has ended.
            </p>
          ) : null}
          {/* Lets a password manager save the new password against the right account. */}
          <input type="text" name="username" autoComplete="username" value={user?.email ?? ''} readOnly hidden />
          {FIELDS.map(({ field, label, autoComplete }) => {
            const inputId = `${id}-${field}`
            const error = fieldErrors[field]
            const inputProps = {
              id: inputId,
              name: field,
              autoComplete,
              value: values[field],
              onChange: onChange(field),
              'aria-invalid': error ? true : undefined,
              'aria-describedby': error ? `${inputId}-error` : undefined,
              className: authInputClass,
            }
            return (
              <div key={field} className="flex flex-col gap-1.5">
                <label htmlFor={inputId} className="text-sm font-medium">
                  {label}
                </label>
                {field === 'newPassword' ? (
                  <PasswordInput {...inputProps} shown={shown} onShownChange={setShown} />
                ) : (
                  // Both follow the eye on the new password, so all three read the same.
                  <input type={shown ? 'text' : 'password'} {...inputProps} />
                )}
                {error ? (
                  <p id={`${inputId}-error`} className="text-xs text-destructive">
                    {error}
                  </p>
                ) : null}
              </div>
            )
          })}
          <Button type="submit" disabled={change.isPending}>
            {change.isPending ? 'Changing password…' : 'Change password'}
          </Button>
        </form>
      </Card>
    </section>
  )
}
