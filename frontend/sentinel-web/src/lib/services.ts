import type { EnvironmentStatus } from '@/api/generated/model'

export interface ServiceName {
  id: string
  name: string
}

/** The services behind GET /environments, once each, in the order the API lists them. */
export function servicesOf(environments: readonly EnvironmentStatus[]): ServiceName[] {
  const byId = new Map(environments.map((env) => [env.serviceId, env.serviceName]))
  return [...byId].map(([id, name]) => ({ id, name }))
}
