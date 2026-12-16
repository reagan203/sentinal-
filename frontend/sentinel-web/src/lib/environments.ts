import { RollbackRequest } from '@/api/generated/model'

/** An environment Sentinel deploys to. The contract is the only list of them. */
export type EnvironmentName = RollbackRequest['environment']

/** In delivery order: a release reaches staging before production. */
export const environmentNames: readonly EnvironmentName[] = RollbackRequest.shape.environment.options

export const PRODUCTION: EnvironmentName = 'production'

const position = (name: string) => {
  const index = environmentNames.findIndex((known) => known === name)
  return index === -1 ? environmentNames.length : index
}

/** Sorts in delivery order, with names the contract does not know last. */
export const byDeliveryOrder = <T extends { name: string }>(a: T, b: T) => position(a.name) - position(b.name)

/** 'staging' -> 'Staging' */
export const environmentLabel = (name: string) => name.charAt(0).toUpperCase() + name.slice(1)
