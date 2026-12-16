import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import type { ConnectRepositoryRequest, ProjectDetail, Repository, Service } from '@/api/generated/model'
import { connectRepository, createProject, createService, disconnectRepository } from '@/api/generated/projects/projects'
import { updateService } from '@/api/generated/services/services'
import Field, { fieldClass } from '@/components/Field'
import FormDialog from '@/components/FormDialog'
import { Button } from '@/components/ui/button'
import { describeError } from '@/lib/api-error'
import {
  approvalField,
  ENVIRONMENT_NAMES,
  LIMITS,
  readDeliveryForm,
  readServiceForm,
  urlField,
  type DeliveryErrors,
  type DeliveryField,
  type ServiceErrors,
} from './service-form'

const CATALOG_PATHS = ['/projects', '/services', '/environments', '/repositories']
const inputClass = `${fieldClass} h-9`

/** One dialog's request. Success refreshes everything that shows the catalog, then closes the dialog. */
function useCatalogDialog<T>(request: (input: T) => Promise<unknown>) {
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const mutation = useMutation({
    mutationFn: request,
    onSuccess: async () => {
      await queryClient.invalidateQueries({
        predicate: ({ queryKey }: { queryKey: QueryKey }) => {
          const path = queryKey[0]
          return typeof path === 'string' && CATALOG_PATHS.some((prefix) => path.startsWith(prefix))
        },
      })
      setOpen(false)
    },
  })
  const onOpenChange = (next: boolean) => {
    if (next) mutation.reset()
    setOpen(next)
  }
  return { mutation, dialog: { open, onOpenChange, pending: mutation.isPending } }
}

const trigger = (label: string, name?: string) => (
  <Button size="sm" variant="outline" aria-label={name ? `${label}: ${name}` : undefined}>
    {label}
  </Button>
)

export function AddProject() {
  const { mutation, dialog } = useCatalogDialog((name: string) => createProject({ name }))
  const [error, setError] = useState<string>()
  return (
    <FormDialog
      {...dialog}
      onOpenChange={(next) => {
        setError(undefined)
        dialog.onOpenChange(next)
      }}
      trigger={trigger('Add project')}
      title="Add a project"
      description="A project groups services with the repositories that hold their code."
      submitLabel="Add project"
      pendingLabel="Adding…"
      error={mutation.isError ? describeError(mutation.error, 'add the project') : null}
      onSubmit={(form) => {
        const name = String(form.get('name') ?? '').trim()
        setError(name ? undefined : 'Enter a name.')
        if (name) mutation.mutate(name)
      }}
    >
      <Field label="Name" error={error}>
        {(props) => <input {...props} name="name" maxLength={LIMITS.project} autoComplete="off" className={inputClass} />}
      </Field>
    </FormDialog>
  )
}

export function AddService({ project }: { project: ProjectDetail }) {
  const { mutation, dialog } = useCatalogDialog((request: Parameters<typeof createService>[1]) =>
    createService(project.id, request),
  )
  return (
    <ServiceDialog
      {...dialog}
      trigger={trigger('Add service', project.name)}
      title={`Add a service to ${project.name}`}
      description="It starts with the default alert rules."
      submitLabel="Add service"
      pendingLabel="Adding…"
      error={mutation.isError ? describeError(mutation.error, 'add the service') : null}
      repositories={project.repositories}
      onRequest={(request) => mutation.mutate(request)}
    />
  )
}

export function EditService({ service, repositories }: { service: Service; repositories: readonly Repository[] }) {
  const { mutation, dialog } = useCatalogDialog((request: Parameters<typeof updateService>[1]) =>
    updateService(service.id, request),
  )
  return (
    <ServiceDialog
      {...dialog}
      trigger={trigger('Edit', service.name)}
      title={`Edit ${service.name}`}
      description="The name stays as it is: telemetry is matched on it."
      submitLabel="Save"
      pendingLabel="Saving…"
      error={mutation.isError ? describeError(mutation.error, 'save the service') : null}
      repositories={repositories}
      service={service}
      onRequest={({ language, repositoryId, environments }) =>
        mutation.mutate({ language, environments, ...(repositoryId ? { repositoryId } : {}) })
      }
    />
  )
}

const DELIVERY_FIELDS: readonly { name: DeliveryField; label: string; hint: string }[] = [
  { name: 'codePath', label: 'Code folder', hint: "Where this service's code is in the repository. Use . for all of it." },
  { name: 'patchFolders', label: 'Folders a fix may change', hint: 'Inside the code folder, separated by commas: src, tests.' },
  { name: 'sandboxImage', label: 'Sandbox image', hint: 'Builds and tests a fix without internet. Its name starts with sentinel-sandbox-.' },
  { name: 'databaseConnectionName', label: 'Test database', hint: 'Its connection string name. Leave empty if the tests need none.' },
  { name: 'ciWorkflow', label: 'CI workflow', hint: 'The name of the GitHub workflow that tests the pull request.' },
  { name: 'cdWorkflow', label: 'Deployment workflow', hint: 'The name of the one that deploys staging, then production.' },
  { name: 'rollbackWorkflow', label: 'Rollback workflow file', hint: 'For example rollback.yml. Leave empty to rule out rollbacks.' },
]

export function EditDelivery({ service }: { service: Service }) {
  const { mutation, dialog } = useCatalogDialog((delivery: Parameters<typeof updateService>[1]['delivery']) =>
    updateService(service.id, { delivery }),
  )
  const [errors, setErrors] = useState<DeliveryErrors>({})
  const current: Record<DeliveryField, string | null> = {
    ...service.delivery,
    patchFolders: service.delivery.patchFolders.join(', '),
  }
  return (
    <FormDialog
      {...dialog}
      onOpenChange={(next) => {
        setErrors({})
        dialog.onOpenChange(next)
      }}
      trigger={trigger('Fix settings', service.name)}
      title={`Fix settings of ${service.name}`}
      description="Sentinel needs these to write, test and ship a fix. Until they are complete, it only diagnoses the service."
      submitLabel="Save"
      pendingLabel="Saving…"
      error={mutation.isError ? describeError(mutation.error, 'save the fix settings') : null}
      onSubmit={(form) => {
        const result = readDeliveryForm(form)
        setErrors(result.errors ?? {})
        if (result.delivery) mutation.mutate(result.delivery)
      }}
    >
      {DELIVERY_FIELDS.map(({ name, label, hint }) => (
        <Field key={name} label={label} hint={hint} error={errors[name]}>
          {(props) => (
            <input
              {...props}
              name={name}
              defaultValue={current[name] ?? ''}
              maxLength={name.endsWith('Workflow') ? LIMITS.workflow : undefined}
              autoComplete="off"
              spellCheck={false}
              className={inputClass}
            />
          )}
        </Field>
      ))}
    </FormDialog>
  )
}

function ServiceDialog({
  service,
  repositories,
  onRequest,
  onOpenChange,
  ...dialog
}: {
  trigger: ReactNode
  title: string
  description: string
  submitLabel: string
  pendingLabel: string
  open: boolean
  onOpenChange: (open: boolean) => void
  pending: boolean
  error: string | null
  /** Set when editing. */
  service?: Service
  repositories: readonly Repository[]
  onRequest: (request: Parameters<typeof createService>[1]) => void
}) {
  const [errors, setErrors] = useState<ServiceErrors>({})
  return (
    <FormDialog
      {...dialog}
      onOpenChange={(next) => {
        setErrors({})
        onOpenChange(next)
      }}
      onSubmit={(form) => {
        const result = readServiceForm(form, service)
        setErrors(result.errors ?? {})
        if (result.request) onRequest(result.request)
      }}
    >
      {service ? null : (
        <Field label="Name" hint="The service.name in its telemetry, for example orders-api." error={errors.name}>
          {(props) => <input {...props} name="name" maxLength={LIMITS.service} autoComplete="off" className={inputClass} />}
        </Field>
      )}
      <Field label="Language" error={errors.language}>
        {(props) => (
          <input
            {...props}
            name="language"
            defaultValue={service?.language}
            maxLength={LIMITS.language}
            autoComplete="off"
            className={inputClass}
          />
        )}
      </Field>
      {repositories.length > 0 ? (
        <Field label="Repository" hint="Where Sentinel reads the code and opens pull requests.">
          {(props) => (
            <select {...props} name="repository" defaultValue={service?.repositoryId ?? ''} className={inputClass}>
              {service?.repositoryId ? null : (
                <option value="">{repositories.length === 1 ? "The project's only repository" : 'Not chosen'}</option>
              )}
              {repositories.map((repository) => (
                <option key={repository.id} value={repository.id}>
                  {repository.owner}/{repository.name}
                </option>
              ))}
            </select>
          )}
        </Field>
      ) : null}
      <p className="text-sm text-muted-foreground">
        Give the address of at least one environment. Reviewers are set up in GitHub; the boxes only tell Sentinel about
        them.
      </p>
      {ENVIRONMENT_NAMES.map((name) => {
        const current = service?.environments.find((env) => env.name === name)
        return (
          <fieldset key={name} className="grid gap-2">
            <legend className="sr-only">{name}</legend>
            <Field label={`${name === 'staging' ? 'Staging' : 'Production'} address`} error={errors[name]}>
              {(props) => (
                <input
                  {...props}
                  name={urlField(name)}
                  type="url"
                  defaultValue={current?.baseUrl}
                  placeholder="https://"
                  autoComplete="off"
                  className={inputClass}
                />
              )}
            </Field>
            <label className="flex items-center gap-2 text-sm">
              <input
                type="checkbox"
                name={approvalField(name)}
                defaultChecked={current?.requiresApproval ?? name === 'production'}
                className="size-4 accent-primary"
              />
              Deploys to {name} need a reviewer in GitHub
            </label>
          </fieldset>
        )
      })}
    </FormDialog>
  )
}

export function ConnectRepository({ project }: { project: ProjectDetail }) {
  const { mutation, dialog } = useCatalogDialog((request: ConnectRepositoryRequest) => connectRepository(project.id, request))
  const [errors, setErrors] = useState<Partial<Record<'owner' | 'name', string>>>({})
  return (
    <FormDialog
      {...dialog}
      onOpenChange={(next) => {
        setErrors({})
        dialog.onOpenChange(next)
      }}
      trigger={trigger('Connect repository', project.name)}
      title={`Connect a repository to ${project.name}`}
      description="A GitHub repository that Sentinel's GitHub App can access."
      submitLabel="Connect"
      pendingLabel="Connecting…"
      error={mutation.isError ? describeError(mutation.error, 'connect the repository') : null}
      onSubmit={(form) => {
        const value = (key: string) => String(form.get(key) ?? '').trim()
        const [owner, name, defaultBranch] = [value('owner'), value('name'), value('branch')]
        setErrors({ ...(owner ? {} : { owner: 'Enter the owner.' }), ...(name ? {} : { name: 'Enter the repository name.' }) })
        if (owner && name) mutation.mutate({ owner, name, ...(defaultBranch ? { defaultBranch } : {}) })
      }}
    >
      <Field label="Owner" hint="The GitHub user or organization." error={errors.owner}>
        {(props) => <input {...props} name="owner" maxLength={100} autoComplete="off" className={inputClass} />}
      </Field>
      <Field label="Repository name" error={errors.name}>
        {(props) => <input {...props} name="name" maxLength={100} autoComplete="off" className={inputClass} />}
      </Field>
      <Field label="Default branch" hint="Leave empty for main.">
        {(props) => <input {...props} name="branch" maxLength={100} autoComplete="off" className={inputClass} />}
      </Field>
    </FormDialog>
  )
}

export function DisconnectRepository({ repository }: { repository: Repository }) {
  const { mutation, dialog } = useCatalogDialog(() => disconnectRepository(repository.id))
  const name = `${repository.owner}/${repository.name}`
  return (
    <FormDialog
      {...dialog}
      trigger={trigger('Disconnect', name)}
      title={`Disconnect ${name}`}
      description="Sentinel stops reading this code and opening pull requests here. Nothing changes on GitHub."
      submitLabel="Disconnect"
      pendingLabel="Disconnecting…"
      destructive
      error={mutation.isError ? describeError(mutation.error, 'disconnect the repository') : null}
      onSubmit={() => mutation.mutate(undefined)}
    />
  )
}
