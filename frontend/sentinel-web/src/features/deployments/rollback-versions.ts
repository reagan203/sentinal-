import type { Deployment, EnvironmentStatus } from '@/api/generated/model'
import { newestFirst } from './deployment-order'

/** Versions that ran in the environment before, newest first, without the one running now. */
export function earlierVersions(deployments: readonly Deployment[], environment: EnvironmentStatus): string[] {
  const versions = deployments
    .filter((d) => d.environment === environment.name && d.status === 'Succeeded' && d.version !== environment.currentVersion)
    .sort(newestFirst)
    .map((d) => d.version)
  return [...new Set(versions)]
}
