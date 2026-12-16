import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import type { Project, ProjectDetail, Repository, Service } from '@/api/generated/model'
import { getListProjectsQueryKey, listProjects, useGetProject } from '@/api/generated/projects/projects'
import { useAuth } from '@/auth/auth-context'
import { canApprove } from '@/auth/roles'
import PageHeader from '@/components/PageHeader'
import QueryPanel from '@/components/QueryPanel'
import { Badge } from '@/components/ui/badge'
import { Card } from '@/components/ui/card'
import { screens } from '@/lib/precinct'
import { AddProject, AddService, ConnectRepository, DisconnectRepository, EditDelivery, EditService } from './CatalogDialogs'

const PAGE_SIZE = 100

/** Every project: the API pages them, and this screen shows them all. */
async function allProjects(signal: AbortSignal): Promise<Project[]> {
  const projects: Project[] = []
  for (let page = 1; ; page++) {
    const { items, total } = await listProjects({ page, pageSize: PAGE_SIZE }, { signal })
    projects.push(...items)
    if (items.length === 0 || projects.length >= total) return projects
  }
}

/** What Sentinel watches: projects with their services, environments and repositories. Approvers set them up. */
export default function ServicesPage() {
  const { user } = useAuth()
  const editable = canApprove(user?.role)
  const projects = useQuery({
    queryKey: [...getListProjectsQueryKey(), 'all'],
    queryFn: ({ signal }) => allProjects(signal),
  })

  return (
    <section>
      <PageHeader title={screens.services.title} />
      <div className="space-y-6">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <p className="max-w-2xl text-sm text-muted-foreground">
            What Sentinel watches, and the repositories it reads and fixes.
            {editable ? null : ' Changing them needs the Approver role.'}
          </p>
          {editable ? <AddProject /> : null}
        </div>
        <QueryPanel name="projects" query={projects}>
          {(data) =>
            data.length === 0 ? (
              <Card className="p-6 text-sm text-muted-foreground">
                No projects yet. {editable ? 'Add one, then add its first service.' : null}
              </Card>
            ) : (
              <div className="space-y-8">
                {data.map((project) => (
                  <ProjectSection key={project.id} project={project} editable={editable} />
                ))}
              </div>
            )
          }
        </QueryPanel>
      </div>
    </section>
  )
}

function ProjectSection({ project, editable }: { project: Project; editable: boolean }) {
  const detail = useGetProject(project.id)
  const titleId = `project-${project.id}`
  return (
    <section aria-labelledby={titleId} className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id={titleId} className="text-lg font-semibold">
          {project.name}
        </h2>
        {editable && detail.data ? (
          <div className="flex flex-wrap gap-2">
            <AddService project={detail.data} />
            <ConnectRepository project={detail.data} />
          </div>
        ) : null}
      </div>
      <QueryPanel name={project.name} query={detail}>
        {(data) => <ProjectContent project={data} editable={editable} />}
      </QueryPanel>
    </section>
  )
}

function ProjectContent({ project, editable }: { project: ProjectDetail; editable: boolean }) {
  const { services, repositories } = project
  return (
    <div className="space-y-4">
      {services.length === 0 ? (
        <Card className="p-4 text-sm text-muted-foreground">No services in this project yet.</Card>
      ) : (
        <ul aria-label={`Services of ${project.name}`} className="grid items-start gap-4 lg:grid-cols-2">
          {services.map((service) => (
            <li key={service.id} className="min-w-0">
              <ServiceCard service={service} repositories={repositories} editable={editable} />
            </li>
          ))}
        </ul>
      )}
      <Card className="p-4">
        <h3 className="text-sm font-semibold">Repositories</h3>
        {repositories.length === 0 ? (
          <p className="mt-1 text-sm text-muted-foreground">
            None. Without one, Sentinel can investigate but not read code or propose a fix.
          </p>
        ) : (
          <ul aria-label={`Repositories of ${project.name}`} className="mt-2 divide-y">
            {repositories.map((repository) => (
              <li key={repository.id} className="flex flex-wrap items-center justify-between gap-2 py-2 text-sm">
                <span className="min-w-0 break-words">
                  {repository.owner}/{repository.name}{' '}
                  <span className="text-muted-foreground">(branch {repository.defaultBranch})</span>
                </span>
                {editable ? <DisconnectRepository repository={repository} /> : null}
              </li>
            ))}
          </ul>
        )}
      </Card>
    </div>
  )
}

/** The repository Sentinel uses for a service: the chosen one, else the project's only one (EfServiceDirectory). */
function repositoryText(service: Service, repositories: readonly Repository[]): string {
  const repository =
    repositories.find((candidate) => candidate.id === service.repositoryId) ??
    (repositories.length === 1 ? repositories[0] : undefined)
  if (repository) return `${repository.owner}/${repository.name}`
  return repositories.length === 0 ? 'None connected' : 'Not chosen, so Sentinel cannot propose a fix'
}

/** Same rule as the orchestrator: without all of these it stops after the diagnosis. */
function fixesText({ delivery }: Service): string {
  return delivery.missing.length === 0
    ? `In ${delivery.codePath}, shipped by ${delivery.cdWorkflow}`
    : `Diagnosis only. Not set: ${delivery.missing.join(', ')}`
}

function ServiceCard({ service, repositories, editable }: { service: Service; repositories: readonly Repository[]; editable: boolean }) {
  return (
    <Card className="p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-semibold break-words">{service.name}</h3>
        {editable ? (
          <div className="flex flex-wrap gap-2">
            <EditDelivery service={service} />
            <EditService service={service} repositories={repositories} />
          </div>
        ) : null}
      </div>
      <dl className="mt-3 space-y-2 text-sm">
        <div className="flex flex-wrap justify-between gap-x-3">
          <dt className="text-muted-foreground">Language</dt>
          <dd>{service.language}</dd>
        </div>
        <div className="flex flex-wrap justify-between gap-x-3">
          <dt className="text-muted-foreground">Repository</dt>
          <dd className="min-w-0 break-words">{repositoryText(service, repositories)}</dd>
        </div>
        <div className="flex flex-wrap justify-between gap-x-3">
          <dt className="text-muted-foreground">Fixes</dt>
          <dd className="min-w-0 break-words">{fixesText(service)}</dd>
        </div>
        {service.environments.map((environment) => (
          <div key={environment.id} className="flex flex-wrap items-center justify-between gap-x-3">
            <dt className="text-muted-foreground capitalize">{environment.name}</dt>
            <dd className="flex min-w-0 flex-wrap items-center gap-2 break-all">
              {environment.baseUrl}
              {environment.requiresApproval ? <Badge variant="outline">Reviewer in GitHub</Badge> : null}
            </dd>
          </div>
        ))}
      </dl>
      <Link
        to={`/alert-rules?service=${service.id}`}
        aria-label={`Alert rules of ${service.name}`}
        className="mt-3 inline-flex min-h-6 items-center text-sm text-shift-accent underline-offset-4 hover:underline"
      >
        Alert rules
      </Link>
    </Card>
  )
}
