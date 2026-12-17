import type { Setting } from '@/api/generated/model'

interface Option {
  value: string
  label: string
}

/** "Fake" is the developers' word for an adapter that replays recorded data. */
const modeLabels: Record<string, string> = { Fake: 'Simulated', Real: 'Real' }

const yesNo: readonly Option[] = [
  { value: 'true', label: 'Yes' },
  { value: 'false', label: 'No' },
]

/** The choices of a setting; empty for one that is typed. */
export function optionsOf(setting: Setting): readonly Option[] {
  if (setting.kind === 'Toggle') return yesNo
  return setting.options.map((value) => ({ value, label: setting.kind === 'Mode' ? (modeLabels[value] ?? value) : value }))
}

/** A value in the words of the page. */
export function displayValue(setting: Setting, value: string): string {
  return optionsOf(setting).find((option) => option.value === value)?.label ?? (value || '(empty)')
}

/** The groups in the order the server lists them. */
export function groupSettings(settings: readonly Setting[]): [string, Setting[]][] {
  const groups = new Map<string, Setting[]>()
  for (const setting of settings) groups.set(setting.group, [...(groups.get(setting.group) ?? []), setting])
  return [...groups]
}

const PROVIDER = 'llm.provider'
const MODEL = /^llm\.(.+)Model$/

/** Leaves out the models of the AI providers that are not chosen: only one of them is ever used. */
export function visibleSettings(settings: readonly Setting[], valueOf: (setting: Setting) => string): Setting[] {
  const provider = settings.find((setting) => setting.key === PROVIDER)
  if (!provider) return [...settings]
  const chosen = valueOf(provider).toLowerCase()
  return settings.filter((setting) => {
    const vendor = MODEL.exec(setting.key)?.[1]
    return vendor === undefined || vendor === chosen
  })
}
