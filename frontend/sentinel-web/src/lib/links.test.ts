import { safeHttpsUrl, splitLinks } from './links'

describe('safeHttpsUrl', () => {
  it.each([
    ['https://github.com/o/r/actions/runs/1', 'https://github.com/o/r/actions/runs/1'],
    ['http://github.com/o/r/actions/runs/1', null],
    ['https://github.com@evil.example/o/r', null],
    ['javascript:alert(1)', null],
    ['/relative/path', null],
    ['', null],
    [null, null],
    [undefined, null],
  ])('%s -> %s', (input, expected) => {
    expect(safeHttpsUrl(input)).toBe(expected)
  })
})

describe('splitLinks', () => {
  const linked = (text: string) => splitLinks(text).filter(({ href }) => href).map((part) => part.text)

  it.each([
    ['failed (payments-cd, https://github.com/acme/payments/actions/runs/99). Re-run it', ['https://github.com/acme/payments/actions/runs/99']],
    ['see https://git.acme.example:8443/team/app/-/jobs/7?tab=log#L10, then retry', ['https://git.acme.example:8443/team/app/-/jobs/7?tab=log#L10']],
    ['two: https://a.example/1 and https://b.example/2.', ['https://a.example/1', 'https://b.example/2']],
    ['plain http://a.example/1 and javascript:alert(1)', []],
    ['hidden host https://github.com@evil.example/x', []],
    ['no address at all', []],
  ])('%s', (text, expected) => {
    expect(linked(text)).toEqual(expected)
    // Nothing of the message is lost.
    expect(splitLinks(text).map((part) => part.text).join('')).toBe(text)
  })
})
