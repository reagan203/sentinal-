/**
 * A small unified-diff parser for GET /remediations/{id}/diff (text/x-diff). It turns the text into
 * plain data; the viewer renders every line as a React text node, so nothing in a diff is ever
 * interpreted as HTML.
 */

export type DiffLineKind = 'hunk' | 'add' | 'remove' | 'context' | 'note'

export interface DiffLine {
  kind: DiffLineKind
  /** The line without its leading '+', '-' or ' ' marker (hunk and note lines are kept whole). */
  text: string
  /** Line number in the old file, for removed and context lines. */
  oldNumber: number | null
  /** Line number in the new file, for added and context lines. */
  newNumber: number | null
}

export interface DiffFile {
  /** Path before the change; null when the file is new. */
  oldPath: string | null
  /** Path after the change; null when the file is deleted. */
  newPath: string | null
  additions: number
  deletions: number
  lines: DiffLine[]
}

const HUNK = /^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@/

/** 'a/src/x.cs' -> 'src/x.cs'; '/dev/null' -> null. */
function stripPrefix(path: string): string | null {
  const trimmed = path.split('\t')[0].trim()
  if (trimmed === '/dev/null') return null
  return trimmed.replace(/^[ab]\//, '')
}

/** The path a file is known by: the new path, or the old one when the file was deleted. */
export function displayPath(file: DiffFile): string {
  return file.newPath ?? file.oldPath ?? 'unknown file'
}

export function parseUnifiedDiff(text: string): DiffFile[] {
  const files: DiffFile[] = []
  let file: DiffFile | null = null
  let oldLine = 0
  let newLine = 0
  let inHunk = false

  const startFile = (oldPath: string | null, newPath: string | null): DiffFile => {
    const started: DiffFile = { oldPath, newPath, additions: 0, deletions: 0, lines: [] }
    files.push(started)
    inHunk = false
    return started
  }

  const rawLines = text.replace(/\r\n/g, '\n').split('\n')
  // The newline that ends the text is not an extra empty line.
  if (rawLines.at(-1) === '') rawLines.pop()

  for (const raw of rawLines) {
    if (raw.startsWith('diff --git ')) {
      const match = /^diff --git a\/(.+) b\/(.+)$/.exec(raw)
      file = startFile(match ? match[1] : null, match ? match[2] : null)
      continue
    }
    // Header lines before the first hunk of a file.
    if (!inHunk && raw.startsWith('--- ')) {
      const oldPath = stripPrefix(raw.slice(4))
      if (!file) file = startFile(oldPath, null)
      else file.oldPath = oldPath
      continue
    }
    if (!inHunk && raw.startsWith('+++ ')) {
      if (!file) file = startFile(null, null)
      file.newPath = stripPrefix(raw.slice(4))
      continue
    }
    const current = file
    if (!current) continue // anything before the first file header (commit message, index lines)

    const hunk = HUNK.exec(raw)
    if (hunk) {
      oldLine = Number(hunk[1])
      newLine = Number(hunk[2])
      inHunk = true
      current.lines.push({ kind: 'hunk', text: raw, oldNumber: null, newNumber: null })
      continue
    }
    if (!inHunk) continue // index, mode and similarity lines

    if (raw.startsWith('+')) {
      current.lines.push({ kind: 'add', text: raw.slice(1), oldNumber: null, newNumber: newLine++ })
      current.additions++
    } else if (raw.startsWith('-')) {
      current.lines.push({ kind: 'remove', text: raw.slice(1), oldNumber: oldLine++, newNumber: null })
      current.deletions++
    } else if (raw.startsWith('\\')) {
      current.lines.push({ kind: 'note', text: raw, oldNumber: null, newNumber: null })
    } else if (raw.startsWith(' ') || raw === '') {
      current.lines.push({ kind: 'context', text: raw.slice(1), oldNumber: oldLine++, newNumber: newLine++ })
    }
  }

  return files
}
