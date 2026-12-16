interface Page<T> {
  items: T[]
  pageSize: number
  total: number
}

/** Reads every page of a list endpoint. The first page says how many there are; the rest are read together. */
export async function fetchAllPages<T extends { id: string }>(read: (page: number) => Promise<Page<T>>): Promise<T[]> {
  const first = await read(1)
  const others = Math.max(0, Math.ceil(first.total / first.pageSize) - 1)
  const rest = await Promise.all(Array.from({ length: others }, (_, i) => read(i + 2)))
  // An item created between two page reads can push another onto both pages.
  const byId = new Map([first, ...rest].flatMap((page) => page.items).map((item) => [item.id, item]))
  return [...byId.values()]
}
