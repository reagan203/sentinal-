import {
  createProjectRequestNameMax,
  createServiceRequestLanguageMax,
  createServiceRequestNameMax,
  ServiceDeliveryInput,
  serviceDeliveryInputCdWorkflowMax,
  serviceDeliveryInputPatchFoldersMax,
  type CreateServiceRequest,
  type Service,
} from '@/api/generated/model'
import { environmentNames, type EnvironmentName } from '@/lib/environments'

export const LIMITS = {
  project: createProjectRequestNameMax,
  service: createServiceRequestNameMax,
  language: createServiceRequestLanguageMax,
  workflow: serviceDeliveryInputCdWorkflowMax,
} as const

export type ServiceErrors = Partial<Record<'name' | 'language' | EnvironmentName, string>>

const text = (form: FormData, key: string) => String(form.get(key) ?? '').trim()

export const urlField = (name: EnvironmentName) => `${name}-url`
export const approvalField = (name: EnvironmentName) => `${name}-approval`

function isHttpUrl(value: string): boolean {
  return URL.canParse(value) && ['http:', 'https:'].includes(new URL(value).protocol)
}

/**
 * The add and edit form as a request. An environment without a URL is left out, unless the service
 * already has it: the API never removes one, so clearing its URL is a mistake to point out.
 */
export function readServiceForm(
  form: FormData,
  existing?: Service,
): { request: CreateServiceRequest; errors?: undefined } | { errors: ServiceErrors; request?: undefined } {
  const errors: ServiceErrors = {}
  const name = existing?.name ?? text(form, 'name')
  const language = text(form, 'language')
  if (!name) errors.name = 'Enter a name.'
  if (!language) errors.language = 'Enter a language.'

  const environments: CreateServiceRequest['environments'] = []
  for (const environment of environmentNames) {
    const baseUrl = text(form, urlField(environment))
    if (!baseUrl) {
      if (existing?.environments.some((env) => env.name === environment)) {
        errors[environment] = 'An environment cannot be removed. Enter its address.'
      }
      continue
    }
    if (!isHttpUrl(baseUrl)) errors[environment] = 'Enter a full address that starts with http:// or https://.'
    environments.push({ name: environment, baseUrl, requiresApproval: form.get(approvalField(environment)) === 'on' })
  }
  if (environments.length === 0 && !environmentNames.some((environment) => errors[environment])) {
    errors[environmentNames[0]] = 'Enter the address of at least one environment.'
  }
  if (Object.keys(errors).length > 0) return { errors }
  return { request: { name, language, repositoryId: text(form, 'repository') || null, environments } }
}

export type DeliveryField = keyof ServiceDeliveryInput
export type DeliveryErrors = Partial<Record<DeliveryField, string>>

const FOLDER = 'no leading or trailing slash, no .., no hidden folders'
const DELIVERY_MESSAGES: Record<DeliveryField, string> = {
  codePath: `Enter a folder such as services/orders, or . for the whole repository: ${FOLDER}.`,
  patchFolders: `Enter up to ${serviceDeliveryInputPatchFoldersMax} folders separated by commas, such as src, tests: ${FOLDER}.`,
  sandboxImage: 'Enter a local image whose name starts with sentinel-sandbox-.',
  databaseConnectionName: 'Use a letter first, then letters, digits or _.',
  ciWorkflow: 'This name is too long.',
  cdWorkflow: 'This name is too long.',
  rollbackWorkflow: 'Enter a file name that ends in .yml or .yaml.',
}

/** The fix settings as a request. Everything may stay empty: the service is then diagnosed but not fixed. */
export function readDeliveryForm(
  form: FormData,
): { delivery: ServiceDeliveryInput; errors?: undefined } | { errors: DeliveryErrors; delivery?: undefined } {
  const value = (name: DeliveryField) => text(form, name) || null
  const result = ServiceDeliveryInput.safeParse({
    codePath: value('codePath'),
    patchFolders: text(form, 'patchFolders').split(',').map((folder) => folder.trim()).filter(Boolean),
    sandboxImage: value('sandboxImage'),
    databaseConnectionName: value('databaseConnectionName'),
    ciWorkflow: value('ciWorkflow'),
    cdWorkflow: value('cdWorkflow'),
    rollbackWorkflow: value('rollbackWorkflow'),
  })
  const errors: DeliveryErrors = {}
  for (const issue of result.error?.issues ?? []) {
    const field = issue.path[0] as DeliveryField
    errors[field] = DELIVERY_MESSAGES[field]
  }
  const { ciWorkflow, cdWorkflow } = result.data ?? {}
  if (ciWorkflow && ciWorkflow.toLowerCase() === cdWorkflow?.toLowerCase()) {
    errors.cdWorkflow = 'Testing and deploying need two different workflows.'
  }
  return result.data && Object.keys(errors).length === 0 ? { delivery: result.data } : { errors }
}
