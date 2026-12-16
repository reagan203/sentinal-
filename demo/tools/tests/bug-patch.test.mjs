import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { resolve } from 'node:path'
import { test } from 'node:test'

const root = resolve(import.meta.dirname, '../../..')
const applies = (patch, ...options) =>
  spawnSync('git', ['apply', '--check', '--quiet', ...options, patch], { cwd: root }).status === 0

// scripts/demo-ship-bug.ps1 needs both patches to fit the code on main, before and after a rehearsal.
for (const patch of ['demo/tools/bug.patch', 'fixtures/inc-1042/repo/expected-fix.diff']) {
  test(`${patch} applies to the current code, or is already in it`, () => {
    assert.notEqual(applies(patch), applies(patch, '--reverse'))
  })
}
