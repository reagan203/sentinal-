import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter } from 'react-router'
import type { User } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import { approver, IDS, loginResponseFor, project, service, viewer } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import ServicesPage from './ServicesPage'

const api = (path: string) => `*/api/v1${path}`
const repository = `${project.repositories[0].owner}/${project.repositories[0].name}`

function renderAs(user: User) {
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(user)))
  sessionStore.reload()
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <AuthProvider>
        <MemoryRouter>
          <ServicesPage />
        </MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>,
  )
}

const card = async (name: string) => (await screen.findByRole('heading', { level: 3, name })).closest('li')!
const open = async (button: string, title: string) => {
  fireEvent.click(await screen.findByRole('button', { name: button }))
  return within(screen.getByRole('dialog', { name: title }))
}
const fill = (form: ReturnType<typeof within>, label: string | RegExp, value: string) =>
  fireEvent.change(form.getByLabelText(label), { target: { value } })
const dialogGone = () => waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())

describe('Services page', () => {
  it('shows each project with its services, environments and repositories', async () => {
    renderAs(viewer)
    const payments = await card(service.name)
    expect(payments).toHaveTextContent(repository)
    expect(payments).toHaveTextContent('http://localhost:5201Reviewer in GitHub')
    expect(within(payments).getByRole('link', { name: `Alert rules of ${service.name}` })).toHaveAttribute(
      'href',
      `/alert-rules?service=${IDS.service}`,
    )
    expect(screen.getByRole('list', { name: `Repositories of ${project.name}` })).toHaveTextContent(`${repository} (branch main)`)
    expect(screen.getByText(/Changing them needs the Approver role/)).toBeInTheDocument()
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
  })

  it('reads every page of projects', async () => {
    const pages: number[] = []
    server.use(
      http.get(api('/projects'), ({ request }) => {
        const page = Number(new URL(request.url).searchParams.get('page'))
        pages.push(page)
        const { name, createdAt } = project
        const item = { id: `5e6d0a2b-0000-4000-8000-00000000000${page}`, name: `${name} ${page}`, createdAt }
        return HttpResponse.json({ items: [item], page, pageSize: 100, total: 2 })
      }),
    )
    renderAs(viewer)
    expect(await screen.findByRole('heading', { level: 2, name: `${project.name} 2` })).toBeInTheDocument()
    expect(pages).toEqual([1, 2])
  })

  it('adds a service, after checking the form', async () => {
    renderAs(approver)
    const form = await open(`Add service: ${project.name}`, `Add a service to ${project.name}`)
    const submit = () => fireEvent.click(form.getByRole('button', { name: 'Add service' }))
    submit()
    expect(form.getByText('Enter a name.')).toBeInTheDocument()
    expect(form.getByText('Enter the address of at least one environment.')).toBeInTheDocument()
    fill(form, 'Name', 'orders-api')
    fill(form, 'Language', 'Go')
    fill(form, 'Staging address', 'ftp://orders')
    submit()
    expect(form.getByText('Enter a full address that starts with http:// or https://.')).toBeInTheDocument()
    fill(form, 'Staging address', 'https://orders.acme.test')
    submit()
    await dialogGone()
    const orders = await card('orders-api')
    expect(orders).toHaveTextContent('https://orders.acme.test')
    expect(orders).not.toHaveTextContent('Reviewer in GitHub')
  })

  it('says why the server refused a name', async () => {
    renderAs(approver)
    const form = await open(`Add service: ${project.name}`, `Add a service to ${project.name}`)
    fill(form, 'Name', service.name)
    fill(form, 'Language', 'C#')
    fill(form, 'Production address', 'https://payments.acme.test')
    fireEvent.click(form.getByRole('button', { name: 'Add service' }))
    expect(await form.findByRole('alert')).toHaveTextContent(`A service named ${service.name} already exists.`)
  })

  it('edits a service but never renames it or drops an environment', async () => {
    renderAs(approver)
    const form = await open(`Edit: ${service.name}`, `Edit ${service.name}`)
    expect(form.queryByLabelText('Name')).not.toBeInTheDocument()
    fill(form, 'Staging address', '')
    fireEvent.click(form.getByRole('button', { name: 'Save' }))
    expect(form.getByText('An environment cannot be removed. Enter its address.')).toBeInTheDocument()
    fill(form, 'Staging address', 'https://staging.acme.test')
    fireEvent.change(form.getByLabelText('Repository'), { target: { value: IDS.repository } })
    fireEvent.click(form.getByRole('button', { name: 'Save' }))
    await dialogGone()
    expect(await card(service.name)).toHaveTextContent('https://staging.acme.test')
  })

  it('says how a service is fixed, and what is missing after a setting is cleared', async () => {
    renderAs(approver)
    expect(await card(service.name)).toHaveTextContent('In demo/PaymentsApi, shipped by payments-cd')
    const form = await open(`Fix settings: ${service.name}`, `Fix settings of ${service.name}`)
    expect(form.getByLabelText('Folders a fix may change')).toHaveValue('src, tests')
    fill(form, 'Sandbox image', '')
    fireEvent.click(form.getByRole('button', { name: 'Save' }))
    await dialogGone()
    expect(await card(service.name)).toHaveTextContent('Diagnosis only. Not set: sandbox image')
  })

  it('sets up fixes for a service of its own kind, after checking the form', async () => {
    let sent: unknown
    server.use(
      http.patch(api('/services/:id'), async ({ request }) => {
        sent = await request.json()
        return HttpResponse.json(service)
      }),
    )
    renderAs(approver)
    const form = await open(`Fix settings: ${service.name}`, `Fix settings of ${service.name}`)
    const save = () => fireEvent.click(form.getByRole('button', { name: 'Save' }))
    fill(form, 'Code folder', '../secrets')
    fill(form, 'Folders a fix may change', 'app, .github')
    fill(form, 'Sandbox image', 'alpine')
    fill(form, 'Rollback workflow file', 'orders-rollback')
    fill(form, 'CI workflow', 'orders')
    fill(form, 'Deployment workflow', 'Orders')
    save()
    expect(form.getByText(/Enter a folder such as services\/orders/)).toBeInTheDocument()
    expect(form.getByText(/Enter up to 10 folders/)).toBeInTheDocument()
    expect(form.getByText(/whose name starts with sentinel-sandbox-/)).toBeInTheDocument()
    expect(form.getByText('Enter a file name that ends in .yml or .yaml.')).toBeInTheDocument()
    expect(sent).toBeUndefined()

    fill(form, 'Code folder', 'services/orders')
    fill(form, 'Folders a fix may change', 'app, specs,')
    fill(form, 'Sandbox image', 'sentinel-sandbox-orders:current')
    fill(form, 'Test database', '')
    fill(form, 'Rollback workflow file', 'orders-rollback.yml')
    save()
    expect(form.getByText('Testing and deploying need two different workflows.')).toBeInTheDocument()
    fill(form, 'Deployment workflow', 'orders-cd')
    save()
    await dialogGone()
    expect(sent).toEqual({
      delivery: {
        codePath: 'services/orders',
        patchFolders: ['app', 'specs'],
        sandboxImage: 'sentinel-sandbox-orders:current',
        databaseConnectionName: null,
        ciWorkflow: 'orders',
        cdWorkflow: 'orders-cd',
        rollbackWorkflow: 'orders-rollback.yml',
      },
    })
  })

  it('connects and disconnects repositories, and warns when none is chosen', async () => {
    renderAs(approver)
    const form = await open(`Connect repository: ${project.name}`, `Connect a repository to ${project.name}`)
    fireEvent.click(form.getByRole('button', { name: 'Connect' }))
    expect(form.getByText('Enter the owner.')).toBeInTheDocument()
    fill(form, 'Owner', 'acme')
    fill(form, 'Repository name', 'orders')
    fill(form, 'Default branch', 'trunk')
    fireEvent.click(form.getByRole('button', { name: 'Connect' }))
    await dialogGone()
    expect(await screen.findByText('(branch trunk)')).toBeInTheDocument()
    expect(await card(service.name)).toHaveTextContent('Not chosen, so Sentinel cannot propose a fix')

    const confirm = await open('Disconnect: acme/orders', 'Disconnect acme/orders')
    fireEvent.click(confirm.getByRole('button', { name: 'Disconnect' }))
    await dialogGone()
    expect(screen.queryByText('(branch trunk)')).not.toBeInTheDocument()
    expect(await card(service.name)).toHaveTextContent(repository)
  })

  it('adds a project', async () => {
    renderAs(approver)
    const form = await open('Add project', 'Add a project')
    fill(form, 'Name', '  Orders ')
    fireEvent.click(form.getByRole('button', { name: 'Add project' }))
    await dialogGone()
    expect(await screen.findByRole('heading', { level: 2, name: 'Orders' })).toBeInTheDocument()
    expect(await screen.findByText('No services in this project yet.')).toBeInTheDocument()
  })
})
