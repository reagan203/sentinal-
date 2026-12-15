import { remediationDiff } from '@/mocks/fixtures'
import { displayPath, parseUnifiedDiff } from './diff'

describe('parseUnifiedDiff', () => {
  it('reads the INC-1042 fix: one file, one addition, three deletions', () => {
    const files = parseUnifiedDiff(remediationDiff)
    expect(files).toHaveLength(1)
    const [file] = files
    expect(displayPath(file)).toBe('demo/PaymentsApi/src/Services/PaymentProcessor.cs')
    expect(file.additions).toBe(1)
    expect(file.deletions).toBe(3)
    expect(file.lines[0]).toMatchObject({ kind: 'hunk', text: '@@ -9,9 +9,7 @@' })
  })

  it('numbers old and new lines from the hunk header', () => {
    const [file] = parseUnifiedDiff(remediationDiff)
    const removed = file.lines.filter((line) => line.kind === 'remove')
    const added = file.lines.filter((line) => line.kind === 'add')
    expect(removed.map((line) => line.oldNumber)).toEqual([12, 13, 14])
    expect(added).toEqual([
      { kind: 'add', text: '        await using var conn = await _dataSource.OpenConnectionAsync(ct);', oldNumber: null, newNumber: 12 },
    ])
    // The last context line closes the hunk on both sides: 9 old lines from 9, 7 new lines from 9.
    expect(file.lines.at(-1)).toMatchObject({ kind: 'context', oldNumber: 17, newNumber: 15 })
  })

  it('keeps the trailing newline from adding an empty line', () => {
    const [withNewline] = parseUnifiedDiff(remediationDiff)
    const [without] = parseUnifiedDiff(remediationDiff.replace(/\n$/, ''))
    expect(withNewline.lines).toEqual(without.lines)
  })

  it('splits several files and marks new and deleted ones', () => {
    const text = [
      'diff --git a/src/Old.cs b/src/Old.cs',
      '--- a/src/Old.cs',
      '+++ /dev/null',
      '@@ -1,2 +0,0 @@',
      '-line one',
      '-line two',
      'diff --git a/tests/NewTests.cs b/tests/NewTests.cs',
      'new file mode 100644',
      'index 0000000..1111111',
      '--- /dev/null',
      '+++ b/tests/NewTests.cs',
      '@@ -0,0 +1,1 @@',
      '+[Fact] public void Works() {}',
      '\\ No newline at end of file',
    ].join('\r\n')
    const files = parseUnifiedDiff(text)
    expect(files.map((file) => [file.oldPath, file.newPath, file.additions, file.deletions])).toEqual([
      ['src/Old.cs', null, 0, 2],
      [null, 'tests/NewTests.cs', 1, 0],
    ])
    expect(displayPath(files[0])).toBe('src/Old.cs')
    expect(files[1].lines.at(-1)).toMatchObject({ kind: 'note' })
  })

  it('treats a line that looks like a header inside a hunk as content', () => {
    const [file] = parseUnifiedDiff(['--- a/x.txt', '+++ b/x.txt', '@@ -1,1 +1,1 @@', '--- old', '+++ new'].join('\n'))
    expect(file.lines.slice(1).map((line) => [line.kind, line.text])).toEqual([
      ['remove', '-- old'],
      ['add', '++ new'],
    ])
  })

  it('returns no files for empty text', () => {
    expect(parseUnifiedDiff('')).toEqual([])
  })
})
