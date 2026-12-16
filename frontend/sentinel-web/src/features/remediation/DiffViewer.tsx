import { FileCode2 } from 'lucide-react'
import { useId } from 'react'
import { cn } from '@/lib/utils'
import { displayPath, type DiffFile, type DiffLine } from './diff'

const lineStyles: Record<DiffLine['kind'], string> = {
  add: 'bg-status-healthy/10',
  remove: 'bg-status-critical/10',
  context: '',
  hunk: 'bg-muted/60 text-muted-foreground',
  note: 'text-muted-foreground italic',
}

const markers: Record<DiffLine['kind'], { visible: string; spoken: string; tone: string }> = {
  add: { visible: '+', spoken: 'Added: ', tone: 'text-status-healthy' },
  remove: { visible: '-', spoken: 'Removed: ', tone: 'text-status-critical' },
  context: { visible: ' ', spoken: '', tone: '' },
  hunk: { visible: '', spoken: '', tone: '' },
  note: { visible: '', spoken: '', tone: '' },
}

/** Additions and deletions for one file, e.g. "+1 −3", with a spoken form. */
export function ChangeCounts({ additions, deletions }: { additions: number; deletions: number }) {
  return (
    <span className="flex shrink-0 items-center gap-2 font-mono text-xs tabular-nums">
      <span className="sr-only">
        {additions} {additions === 1 ? 'addition' : 'additions'}, {deletions} {deletions === 1 ? 'deletion' : 'deletions'}
      </span>
      <span aria-hidden="true" className="text-status-healthy">
        +{additions}
      </span>
      <span aria-hidden="true" className="text-status-critical">
        −{deletions}
      </span>
    </span>
  )
}

function FileDiff({ file }: { file: DiffFile }) {
  const headingId = useId()
  const path = displayPath(file)
  const renamed = file.oldPath && file.newPath && file.oldPath !== file.newPath
  return (
    <section aria-labelledby={headingId} className="overflow-hidden rounded-md border">
      <div className="flex flex-wrap items-center justify-between gap-2 border-b bg-muted/40 px-3 py-2">
        <h3 id={headingId} className="flex min-w-0 items-center gap-2 font-mono text-sm font-medium [overflow-wrap:anywhere]">
          <FileCode2 className="size-4 shrink-0 text-shift-accent" aria-hidden="true" />
          {renamed ? `${file.oldPath} → ${file.newPath}` : path}
          {file.oldPath === null ? <span className="text-xs font-normal text-muted-foreground">(new file)</span> : null}
          {file.newPath === null ? <span className="text-xs font-normal text-muted-foreground">(deleted)</span> : null}
        </h3>
        <ChangeCounts additions={file.additions} deletions={file.deletions} />
      </div>
      {/* Long lines scroll inside the file, never the page. Focusable so the keyboard can scroll it too. */}
      <div
        tabIndex={0}
        role="group"
        aria-labelledby={headingId}
        className="overflow-x-auto focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
      >
        <ol aria-label={`Changes in ${path}`} className="min-w-max font-mono text-xs leading-5">
          {file.lines.map((line, index) => {
            const marker = markers[line.kind]
            return (
              <li key={index} data-kind={line.kind} className={cn('flex', lineStyles[line.kind])}>
                {line.kind === 'hunk' || line.kind === 'note' ? (
                  <span className="whitespace-pre px-3">{line.text}</span>
                ) : (
                  <>
                    <span aria-hidden="true" className="w-10 shrink-0 select-none pr-2 text-right text-muted-foreground">
                      {line.oldNumber ?? ''}
                    </span>
                    <span aria-hidden="true" className="w-10 shrink-0 select-none pr-2 text-right text-muted-foreground">
                      {line.newNumber ?? ''}
                    </span>
                    <span aria-hidden="true" className={cn('w-4 shrink-0 select-none text-center font-semibold', marker.tone)}>
                      {marker.visible}
                    </span>
                    <span className="whitespace-pre pr-4">
                      {marker.spoken ? <span className="sr-only">{marker.spoken}</span> : null}
                      {line.text}
                    </span>
                  </>
                )}
              </li>
            )
          })}
        </ol>
      </div>
    </section>
  )
}

/** The proposed change, one block per file. */
export default function DiffViewer({ files }: { files: readonly DiffFile[] }) {
  if (files.length === 0) {
    return <p className="text-sm text-muted-foreground">The fix has no code changes to show.</p>
  }
  return (
    <div className="space-y-4">
      {files.map((file, index) => (
        <FileDiff key={`${displayPath(file)}-${index}`} file={file} />
      ))}
    </div>
  )
}
