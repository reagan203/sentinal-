import { Download, FileText, X } from 'lucide-react'
import { useId, useState } from 'react'
import Markdown, { type Components } from 'react-markdown'
import { Link } from 'react-router'
import { getIncidentReport, useGetIncidentReport } from '@/api/generated/incidents/incidents'
import { ApiError } from '@/api/http'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import QueryPanel from '../../components/QueryPanel'
import { downloadMarkdown, reportFileName } from './report-download'

/** Reports above this size are shown in part; the download always has all of it. */
const RENDER_LIMIT = 200_000

/**
 * Markdown elements. Raw HTML is skipped (skipHtml) and react-markdown's default urlTransform drops
 * unsafe URLs such as javascript:. Headings move down two levels so the report sits under this
 * card's h2, and links open in a new tab without access to this page.
 */
// Each element receives only its children (and a link its href): no other attribute from the
// Markdown reaches the DOM.
const components: Components = {
  h1: ({ children }) => <h3 className="mt-4 text-lg font-semibold first:mt-0">{children}</h3>,
  h2: ({ children }) => <h4 className="mt-4 text-base font-semibold">{children}</h4>,
  h3: ({ children }) => <h5 className="mt-3 font-semibold">{children}</h5>,
  h4: ({ children }) => <h6 className="mt-3 font-medium">{children}</h6>,
  h5: ({ children }) => <h6 className="mt-3 font-medium">{children}</h6>,
  h6: ({ children }) => <h6 className="mt-3 font-medium">{children}</h6>,
  p: ({ children }) => <p className="mt-2 [overflow-wrap:anywhere]">{children}</p>,
  ul: ({ children }) => <ul className="mt-2 list-disc space-y-1 pl-5">{children}</ul>,
  ol: ({ children }) => <ol className="mt-2 list-decimal space-y-1 pl-5">{children}</ol>,
  li: ({ children }) => <li>{children}</li>,
  a: ({ children, href }) => (
    <a href={href} target="_blank" rel="noopener noreferrer" className="underline underline-offset-4">
      {children}{' '}
      <span className="sr-only">(opens in a new tab)</span>
    </a>
  ),
  // A wide code block scrolls on its own and can be reached from the keyboard.
  pre: ({ children }) => (
    <pre
      tabIndex={0}
      className="relative mt-2 overflow-x-auto rounded-md bg-muted p-3 text-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
    >
      {children}
    </pre>
  ),
  code: ({ children }) => <code className="font-mono [overflow-wrap:anywhere]">{children}</code>,
  img: ({ alt }) => <span>{alt ? `[image: ${alt}]` : '[image]'}</span>,
}

export default function ReportPanel({ incidentRef, closeTo }: { incidentRef: string; closeTo: string }) {
  // An empty text/markdown body decodes to undefined, which a query cannot resolve to; treat it as ''.
  const report = useGetIncidentReport(incidentRef, {
    query: { queryFn: async ({ signal }) => (await getIncidentReport(incidentRef, { signal })) ?? '', retry: false },
  })
  const [downloadError, setDownloadError] = useState<string | null>(null)
  const headingId = useId()
  const missing = report.error instanceof ApiError && report.error.isNotFound

  return (
    <Card aria-labelledby={headingId} role="region">
      <CardHeader className="flex-row flex-wrap items-center justify-between gap-2">
        <CardTitle>
          <h2 id={headingId} className="flex items-center gap-2 text-base">
            <FileText className="size-4 text-shift-accent" aria-hidden="true" />
            Report for {incidentRef}
          </h2>
        </CardTitle>
        <div className="flex flex-wrap items-center gap-2">
          <Button
            size="sm"
            disabled={!report.data}
            onClick={() => {
              setDownloadError(null)
              try {
                downloadMarkdown(report.data ?? '', reportFileName(incidentRef))
              } catch {
                setDownloadError('Could not save the report file. Try again, or copy the text from the page.')
              }
            }}
          >
            <Download aria-hidden="true" />
            Download .md
          </Button>
          <Button asChild size="sm" variant="outline">
            <Link to={closeTo}>
              <X aria-hidden="true" />
              Close report
            </Link>
          </Button>
        </div>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        {downloadError ? <p role="alert" className="text-status-critical">{downloadError}</p> : null}
        {missing || report.data === '' ? (
          <p>
            There is no report for {incidentRef} yet. Sentinel writes it when the incident is resolved.
          </p>
        ) : (
          <QueryPanel name="the report" query={report}>
            {(markdown) => <ReportBody markdown={markdown} headingId={headingId} />}
          </QueryPanel>
        )}
      </CardContent>
    </Card>
  )
}

function ReportBody({ markdown, headingId }: { markdown: string; headingId: string }) {
  const large = markdown.length > RENDER_LIMIT
  return (
    <>
      {large ? (
        <p role="note" className="text-muted-foreground">
          This report is long ({markdown.length.toLocaleString('en-US')} characters). The first{' '}
          {RENDER_LIMIT.toLocaleString('en-US')} are shown; download the file for all of it.
        </p>
      ) : null}
      <div
        tabIndex={0}
        role="group"
        aria-labelledby={headingId}
        className="relative max-h-[70vh] overflow-y-auto rounded-md border p-4 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        <Markdown skipHtml components={components}>
          {large ? markdown.slice(0, RENDER_LIMIT) : markdown}
        </Markdown>
      </div>
    </>
  )
}
