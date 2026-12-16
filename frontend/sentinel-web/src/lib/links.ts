/** The URL, if it is an absolute https: URL; anything else is not linked. */
export function safeHttpsUrl(value: string | null | undefined): string | null {
  if (!value) return null
  try {
    const url = new URL(value)
    // "https://github.com@other.example" opens other.example: an address with a user name in it is never linked.
    return url.protocol === 'https:' && !url.username && !url.password ? url.href : null
  } catch {
    return null
  }
}

/** An https address in running text, without the full stop, comma or bracket after it. ASCII only: no look-alike hosts. */
const HTTPS_ADDRESS = /(https:\/\/[\w.~:/?#@!$&*+=%[\]-]*[\w/=&#%+~-])/

/** Cuts a text into plain parts and addresses that are safe to link. */
export function splitLinks(text: string): { text: string; href: string | null }[] {
  return text
    .split(HTTPS_ADDRESS)
    .map((part, index) => ({ text: part, href: index % 2 === 1 ? safeHttpsUrl(part) : null }))
    .filter((part) => part.text !== '')
}
