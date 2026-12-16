/** Sorts deployments by their start, the newest first. */
export const newestFirst = <T extends { startedAt: string }>(a: T, b: T) => Date.parse(b.startedAt) - Date.parse(a.startedAt)
