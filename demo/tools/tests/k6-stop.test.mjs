// Stop-script targeting. Real k6 is not needed: a copy of node named k6(.exe) runs a sleeper script called "run",
// so "k6 run <path>/load.js" looks exactly like a real k6 process to the stop scripts.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { copyFileSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';
import { bashPath, isWindows, run, runPowerShell, toolsDir } from './helpers.mjs';

const loadJs = path.join(toolsDir, 'load.js');

function alive(pid) {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
}

async function waitFor(predicate, timeoutMs = 10_000) {
  const end = Date.now() + timeoutMs;
  while (Date.now() < end) {
    if (predicate()) return true;
    await new Promise((resolve) => setTimeout(resolve, 100));
  }
  return predicate();
}

describe('k6-stop.ps1 and k6-start.ps1', { skip: !isWindows && 'Windows PowerShell only' }, () => {
  let dir;
  let fakeK6;
  const children = [];
  const pidFile = () => path.join(dir, 'demo-k6.pid');

  const startFake = (executable, args) => {
    const child = spawn(executable, args, { cwd: dir, stdio: 'ignore', windowsHide: true });
    children.push(child);
    return child;
  };

  before(() => {
    dir = mkdtempSync(path.join(os.tmpdir(), 'sentinel-k6-test-'));
    fakeK6 = path.join(dir, 'k6.exe');
    copyFileSync(process.execPath, fakeK6);
    writeFileSync(path.join(dir, 'run'), 'setInterval(() => {}, 1000);\n');
  });

  after(async () => {
    for (const child of children) if (alive(child.pid)) child.kill();
    await waitFor(() => children.every((child) => !alive(child.pid)));
    // Windows keeps the copied exe and logs locked briefly after the processes exit.
    rmSync(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  });

  it('reports when nothing is running', async () => {
    const result = await runPowerShell('k6-stop.ps1', [], { env: { SENTINEL_K6_PID_FILE: pidFile() } });
    assert.equal(result.code, 0, result.stderr);
    assert.match(result.stdout, /No Sentinel demo load is running/);
  });

  it('stops only the k6 process running this load.js', async () => {
    const target = startFake(fakeK6, ['run', loadJs]);
    const forwardSlashes = startFake(fakeK6, ['run', loadJs.replaceAll('\\', '/')]);
    const otherScript = startFake(fakeK6, ['run', path.join(dir, 'other', 'load.js')]);
    const otherK6 = startFake(fakeK6, ['run', path.join(dir, 'unrelated.js')]);
    const notK6 = startFake(process.execPath, [path.join(dir, 'run'), loadJs]);
    await new Promise((resolve) => setTimeout(resolve, 500));

    const result = await runPowerShell('k6-stop.ps1', [], { env: { SENTINEL_K6_PID_FILE: pidFile() } });
    assert.equal(result.code, 0, result.stderr);
    assert.ok(await waitFor(() => !alive(target.pid) && !alive(forwardSlashes.pid)), 'demo k6 stopped');
    assert.match(result.stdout, new RegExp(`PID ${target.pid}`));
    assert.ok(alive(otherScript.pid), 'k6 running a different load.js untouched');
    assert.ok(alive(otherK6.pid), 'unrelated k6 untouched');
    assert.ok(alive(notK6.pid), 'non-k6 process with the same path untouched');
  });

  it('k6-start.ps1 records a PID that k6-stop.ps1 then stops', async () => {
    const env = { SENTINEL_K6_PID_FILE: pidFile(), SENTINEL_K6_BIN: fakeK6, BASE_URL: 'http://127.0.0.1:9' };
    const started = await runPowerShell('k6-start.ps1', [], { env, cwd: dir });
    assert.equal(started.code, 0, started.stderr);
    const pid = Number(readFileSync(pidFile(), 'utf8').trim());
    assert.ok(pid > 0 && alive(pid), 'started process is alive');

    const again = await runPowerShell('k6-start.ps1', [], { env, cwd: dir });
    assert.equal(again.code, 1);
    assert.match(again.stderr, /already running/);

    const stopped = await runPowerShell('k6-stop.ps1', [], { env });
    assert.equal(stopped.code, 0, stopped.stderr);
    assert.ok(await waitFor(() => !alive(pid)), 'started process stopped');
    assert.ok(!existsSync(pidFile()), 'PID file removed');
  });

  it('k6-start.ps1 refuses to start without BASE_URL', async () => {
    const result = await runPowerShell('k6-start.ps1', [], {
      env: { SENTINEL_K6_PID_FILE: pidFile(), SENTINEL_K6_BIN: fakeK6, BASE_URL: '' },
      cwd: dir,
    });
    assert.equal(result.code, 1);
    assert.match(result.stderr, /BASE_URL is required/);
    assert.ok(!existsSync(pidFile()), 'nothing started');
  });

  it('k6-start.ps1 explains a missing k6', async () => {
    const result = await runPowerShell('k6-start.ps1', [], {
      env: { SENTINEL_K6_PID_FILE: pidFile(), SENTINEL_K6_BIN: path.join(dir, 'missing-k6.exe'), BASE_URL: 'http://127.0.0.1:9' },
    });
    assert.equal(result.code, 1);
    assert.match(result.stderr, /k6 was not found/);
  });
});

describe('k6-stop.sh (POSIX path)', { skip: !bashPath && 'bash not found' }, () => {
  // Runs inside one bash so the sleepers, the fake ps and kill all share the same process table.
  const toolsPosix = toolsDir.replaceAll('\\', '/');
  const script = String.raw`
set -euo pipefail
tools="$1"
work="$(mktemp -d)"
sleep 300 & target=$!
sleep 300 & other_script=$!
sleep 300 & not_k6=$!
# The real absolute path the stop script computes.
load_js="$(cd "$tools" && pwd -P)/load.js"
mkdir -p "$work/bin"
cat > "$work/bin/ps" <<EOF
#!/usr/bin/env bash
echo "  $target /usr/local/bin/k6 k6 run $load_js"
echo "  $other_script /usr/local/bin/k6 k6 run /srv/other/load.js"
echo "  $not_k6 /usr/bin/node node $load_js"
EOF
chmod +x "$work/bin/ps"
out="$(PATH="$work/bin:$PATH" SENTINEL_K6_STOP_POSIX=1 SENTINEL_K6_PID_FILE="$work/pid" "$tools/k6-stop.sh")"
echo "$out"
sleep 0.5
if kill -0 "$target" 2>/dev/null; then echo "TARGET_ALIVE"; fi
if kill -0 "$other_script" 2>/dev/null; then echo "OTHER_ALIVE"; fi
if kill -0 "$not_k6" 2>/dev/null; then echo "NOTK6_ALIVE"; fi
kill "$other_script" "$not_k6" 2>/dev/null || true
cat > "$work/bin/ps" <<EOF
#!/usr/bin/env bash
echo "  999999 /usr/local/bin/k6 k6 run /srv/other/load.js"
EOF
PATH="$work/bin:$PATH" SENTINEL_K6_STOP_POSIX=1 SENTINEL_K6_PID_FILE="$work/pid" "$tools/k6-stop.sh"
rm -rf "$work"
`;

  it('stops only the k6 running this load.js, and reports when nothing is running', async () => {
    const result = await run(bashPath, ['-c', script, 'bash', toolsPosix]);
    assert.equal(result.code, 0, result.stderr);
    assert.match(result.stdout, /Stopped Sentinel demo load \(k6 PID \d+\)/);
    assert.doesNotMatch(result.stdout, /TARGET_ALIVE/);
    assert.match(result.stdout, /OTHER_ALIVE/);
    assert.match(result.stdout, /NOTK6_ALIVE/);
    assert.match(result.stdout, /No Sentinel demo load is running/);
  });
});
