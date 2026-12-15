/** The file name for a downloaded report: `<incident-ref>-report.md`, safe on every OS. */
export function reportFileName(incidentRef: string): string {
  return `${incidentRef.replace(/[^A-Za-z0-9._-]/g, '_')}-report.md`
}

/** Saves the Markdown as a text/markdown file. Throws when the browser cannot create it. */
export function downloadMarkdown(markdown: string, fileName: string): void {
  const blob = new Blob([markdown], { type: 'text/markdown' })
  const url = URL.createObjectURL(blob)
  try {
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = fileName
    anchor.rel = 'noopener'
    document.body.append(anchor)
    anchor.click()
    anchor.remove()
  } finally {
    // Revoke after the click has been handled, or some browsers cancel the download.
    setTimeout(() => URL.revokeObjectURL(url), 0)
  }
}
