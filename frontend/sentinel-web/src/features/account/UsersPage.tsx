import { keepPreviousData, useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { UserPlus } from 'lucide-react'
import { useState } from 'react'
import {
  CreateUserRequest,
  createUserRequestEmailMax as EMAIL_MAX,
  createUserRequestNameMax as NAME_MAX,
  UserRole,
  type PagedUser,
  type TemporaryPassword,
  type UpdateUserRequest,
  type User,
} from '@/api/generated/model'
import { createUser, resetUserPassword, updateUser, useListUsers } from '@/api/generated/users/users'
import { useAuth } from '@/auth/auth-context'
import { ApproverOnly } from '@/auth/guards'
import Field, { fieldClass } from '@/components/Field'
import FormDialog from '@/components/FormDialog'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { describeError } from '@/lib/api-error'
import { screens } from '@/lib/precinct'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'

const PAGE_SIZE = 20

/** Who can sign in and who may approve (PL-22). Approvers only: the list holds email addresses. */
export default function UsersPage() {
  return (
    <section>
      <PageHeader title={screens.users.title} />
      <ApproverOnly
        fallback={
          <Card className="p-6">
            <h2 className="text-lg font-semibold">Approvers only</h2>
            <p className="mt-1 text-sm text-muted-foreground">Listing and managing users need the Approver role.</p>
          </Card>
        }
      >
        <UserList />
      </ApproverOnly>
    </section>
  )
}

function UserList() {
  const [page, setPage] = useState(1)
  const users = useListUsers({ page, pageSize: PAGE_SIZE }, { query: { placeholderData: keepPreviousData } })
  return (
    <Card className="p-4">
      <QueryPanel name="users" query={users}>
        {(data) => <UserTable data={data} onPage={setPage} />}
      </QueryPanel>
    </Card>
  )
}

const withArticle = (role: UserRole) => (role === 'Approver' ? 'an Approver' : 'a Viewer')
const isUsersQuery = ({ queryKey }: { queryKey: QueryKey }) => queryKey[0] === '/users'

interface Change {
  user: User
  request: UpdateUserRequest
}

function changeText({ user, request }: Change): string {
  if (request.disabled !== undefined) {
    return request.disabled
      ? `${user.name} can no longer sign in, and their sessions have ended.`
      : `${user.name} can sign in again.`
  }
  return `${user.name} is now ${withArticle(request.role ?? user.role)}.`
}

/** Shown once: the server only keeps its hash, so closing this loses it. */
function TemporaryPasswordNotice({ result, onDone }: { result: TemporaryPassword; onDone: () => void }) {
  return (
    <div role="status" className="space-y-2 rounded-md border p-3 text-sm">
      <p>
        Temporary password for <span className="font-medium">{result.user.name}</span> ({result.user.email}):
      </p>
      <p className="font-mono text-base select-all">{result.temporaryPassword}</p>
      <p className="text-muted-foreground">
        Pass it on now; it is not shown again. They choose their own password when they sign in.
      </p>
      <Button size="sm" variant="outline" onClick={onDone}>
        Hide password
      </Button>
    </div>
  )
}

function AddUser({ onAdded }: { onAdded: (result: TemporaryPassword) => void }) {
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const [errors, setErrors] = useState<Partial<Record<'name' | 'email', string>>>({})
  const add = useMutation({
    mutationFn: (request: CreateUserRequest) => createUser(request),
    onSuccess: (result) => {
      void queryClient.invalidateQueries({ predicate: isUsersQuery })
      setOpen(false)
      onAdded(result)
    },
  })

  return (
    <FormDialog
      trigger={
        <Button size="sm" variant="outline">
          <UserPlus aria-hidden="true" />
          Add a user
        </Button>
      }
      title="Add a user"
      description="Sentinel makes a temporary password for you to pass on. It sends no email."
      submitLabel="Add user"
      pendingLabel="Adding…"
      open={open}
      onOpenChange={(next) => {
        if (next) {
          add.reset()
          setErrors({})
        }
        setOpen(next)
      }}
      pending={add.isPending}
      error={add.isError ? describeError(add.error, 'add the user') : null}
      onSubmit={(form) => {
        const parsed = CreateUserRequest.safeParse({
          name: String(form.get('name')).trim(),
          email: String(form.get('email')).trim(),
          role: form.get('role'),
        })
        const wrong = parsed.success ? [] : parsed.error.issues.map((issue) => issue.path[0])
        setErrors({
          ...(wrong.includes('name') ? { name: 'Enter a name.' } : {}),
          ...(wrong.includes('email') ? { email: 'Enter a full email address.' } : {}),
        })
        if (parsed.success) add.mutate(parsed.data)
      }}
    >
      <Field label="Name" error={errors.name}>
        {(props) => <input {...props} name="name" maxLength={NAME_MAX} autoComplete="off" className={`${fieldClass} h-9`} />}
      </Field>
      <Field label="Email" error={errors.email}>
        {(props) => (
          <input {...props} name="email" type="email" maxLength={EMAIL_MAX} autoComplete="off" className={`${fieldClass} h-9`} />
        )}
      </Field>
      <Field label="Role" hint="Approvers can approve fixes and manage users; Viewers can only read.">
        {(props) => (
          <select {...props} name="role" defaultValue={UserRole.enum.Viewer} className={`${fieldClass} h-9`}>
            {UserRole.options.map((role) => (
              <option key={role} value={role}>
                {role}
              </option>
            ))}
          </select>
        )}
      </Field>
    </FormDialog>
  )
}

function ResetPassword({ user, onReset }: { user: User; onReset: (result: TemporaryPassword) => void }) {
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const reset = useMutation({
    mutationFn: () => resetUserPassword(user.id),
    onSuccess: (result) => {
      void queryClient.invalidateQueries({ predicate: isUsersQuery })
      setOpen(false)
      onReset(result)
    },
  })
  return (
    <FormDialog
      trigger={
        <Button size="sm" variant="outline" aria-label={`Reset password: ${user.name}`}>
          Reset password
        </Button>
      }
      title={`Reset the password of ${user.name}`}
      description="Their current password stops working and their sessions end. You get a temporary password to pass on."
      submitLabel="Reset password"
      pendingLabel="Resetting…"
      open={open}
      onOpenChange={(next) => {
        if (next) reset.reset()
        setOpen(next)
      }}
      pending={reset.isPending}
      error={reset.isError ? describeError(reset.error, 'reset the password') : null}
      onSubmit={() => reset.mutate()}
    />
  )
}

function UserTable({ data, onPage }: { data: PagedUser; onPage: (page: number) => void }) {
  const { user: me } = useAuth()
  const queryClient = useQueryClient()
  const [password, setPassword] = useState<TemporaryPassword | null>(null)
  const change = useMutation({
    mutationFn: ({ user, request }: Change) => updateUser(user.id, request),
    onSettled: () => queryClient.invalidateQueries({ predicate: isUsersQuery }),
  })
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <p className="max-w-2xl text-sm text-muted-foreground">
          Approvers can approve fixes and rollbacks; Viewers can only read. Changing someone's role or access ends their
          sessions, so they sign in again.
        </p>
        <AddUser onAdded={setPassword} />
      </div>
      {password ? <TemporaryPasswordNotice result={password} onDone={() => setPassword(null)} /> : null}
      {change.isError ? (
        <p role="alert" className="text-sm text-status-critical">
          {describeError(change.error, 'change this user')}
        </p>
      ) : null}
      {change.isSuccess ? (
        <p role="status" className="text-sm text-status-healthy">
          {changeText(change.variables)}
        </p>
      ) : null}
      <div
        tabIndex={0}
        role="group"
        aria-label="Users"
        className="relative overflow-x-auto rounded-md focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        <table className="w-full text-left text-sm">
          <caption className="sr-only">
            Users, page {data.page} of {pages}
          </caption>
          <thead>
            <tr className="text-xs text-muted-foreground">
              {['User', 'Actions'].map((h) => (
                <th key={h} scope="col" className="py-1.5 pr-3 font-medium">
                  {h}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {data.items.map((user) => (
              <UserRow
                key={user.id}
                user={user}
                isMe={user.id === me?.id}
                pending={change.isPending}
                onChange={(request) => change.mutate({ user, request })}
                onReset={setPassword}
              />
            ))}
          </tbody>
        </table>
      </div>
      {pages > 1 ? (
        <nav aria-label="Pages" className="flex flex-wrap items-center justify-between gap-2 text-sm">
          <span>
            Page {data.page} of {pages}
          </span>
          <div className="flex gap-2">
            <Button size="sm" variant="outline" disabled={data.page <= 1} onClick={() => onPage(data.page - 1)}>
              Previous page
            </Button>
            <Button size="sm" variant="outline" disabled={data.page >= pages} onClick={() => onPage(data.page + 1)}>
              Next page
            </Button>
          </div>
        </nav>
      ) : null}
    </div>
  )
}

function UserRow({
  user,
  isMe,
  pending,
  onChange,
  onReset,
}: {
  user: User
  isMe: boolean
  pending: boolean
  onChange: (request: UpdateUserRequest) => void
  onReset: (result: TemporaryPassword) => void
}) {
  const others = UserRole.options.filter((role) => role !== user.role)
  return (
    <tr className="border-t align-middle">
      <th scope="row" className="py-2 pr-3 font-medium [overflow-wrap:anywhere]">
        {user.name}
        {isMe ? <span className="font-normal text-muted-foreground"> (you)</span> : null}
        <span className="block text-xs font-normal text-muted-foreground">{user.email}</span>
        <span className="mt-1 flex flex-wrap gap-1">
          <Badge variant="outline">{user.role}</Badge>
          {user.disabled ? <Badge variant="critical">Turned off</Badge> : null}
          {user.mustChangePassword ? <Badge variant="degraded">Temporary password</Badge> : null}
        </span>
      </th>
      <td className="py-2">
        {isMe ? (
          <span className="text-muted-foreground">Ask another Approver</span>
        ) : (
          <div className="flex flex-wrap gap-2">
            {others.map((role) => (
              <Button
                key={role}
                size="sm"
                variant="outline"
                aria-label={`Make ${role}: ${user.name}`}
                disabled={pending}
                onClick={() => onChange({ role })}
              >
                Make {role}
              </Button>
            ))}
            <ResetPassword user={user} onReset={onReset} />
            <Button
              size="sm"
              variant="outline"
              aria-label={`Turn ${user.disabled ? 'on' : 'off'}: ${user.name}`}
              disabled={pending}
              onClick={() => onChange({ disabled: !user.disabled })}
            >
              Turn {user.disabled ? 'on' : 'off'}
            </Button>
          </div>
        )}
      </td>
    </tr>
  )
}
