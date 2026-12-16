import { keepPreviousData, useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { useState } from 'react'
import { UserRole, type PagedUser, type User } from '@/api/generated/model'
import { updateUser, useListUsers } from '@/api/generated/users/users'
import { ApiError } from '@/api/http'
import { useAuth } from '@/auth/auth-context'
import { ApproverOnly } from '@/auth/guards'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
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
            <p className="mt-1 text-sm text-muted-foreground">Listing users and changing roles need the Approver role.</p>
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

function roleError(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not change the role. Check your connection and try again.'
  if (error.isForbidden) return 'Only an Approver can change roles.'
  if (error.isNotFound) return 'This user no longer exists.'
  if (error.isConflict) return error.problem?.detail ?? 'This role cannot be changed.'
  return `Could not change the role (HTTP ${error.status}). Try again.`
}

const withArticle = (role: UserRole) => (role === 'Approver' ? 'an Approver' : 'a Viewer')

function UserTable({ data, onPage }: { data: PagedUser; onPage: (page: number) => void }) {
  const { user: me } = useAuth()
  const queryClient = useQueryClient()
  const change = useMutation({
    mutationFn: ({ id, role }: { id: string; role: UserRole }) => updateUser(id, { role }),
    onSettled: () =>
      queryClient.invalidateQueries({ predicate: ({ queryKey }: { queryKey: QueryKey }) => queryKey[0] === '/users' }),
  })
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))

  return (
    <div className="space-y-3">
      <p className="text-sm text-muted-foreground">
        Approvers can approve fixes and rollbacks; Viewers can only read. A new role applies the next time that person
        signs in.
      </p>
      {change.isError ? (
        <p role="alert" className="text-sm text-status-critical">
          {roleError(change.error)}
        </p>
      ) : null}
      {change.isSuccess ? (
        <p role="status" className="text-sm text-status-healthy">
          {change.data.name} is now {withArticle(change.data.role)}.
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
              {['User', 'Role', 'Change role'].map((h) => (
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
                onChange={(role) => change.mutate({ id: user.id, role })}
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
}: {
  user: User
  isMe: boolean
  pending: boolean
  onChange: (role: UserRole) => void
}) {
  const others = UserRole.options.filter((role) => role !== user.role)
  return (
    <tr className="border-t align-middle">
      <th scope="row" className="py-2 pr-3 font-medium [overflow-wrap:anywhere]">
        {user.name}
        {isMe ? <span className="font-normal text-muted-foreground"> (you)</span> : null}
        <span className="block text-xs font-normal text-muted-foreground">{user.email}</span>
      </th>
      <td className="py-2 pr-3">
        <Badge variant="outline">{user.role}</Badge>
      </td>
      <td className="py-2">
        {isMe ? (
          <span className="text-muted-foreground">Ask another Approver</span>
        ) : (
          others.map((role) => (
            <Button
              key={role}
              size="sm"
              variant="outline"
              aria-label={`Make ${role}: ${user.name}`}
              disabled={pending}
              onClick={() => onChange(role)}
            >
              Make {role}
            </Button>
          ))
        )}
      </td>
    </tr>
  )
}
