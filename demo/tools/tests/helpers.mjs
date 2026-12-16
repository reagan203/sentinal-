import { spawn } from 'node:child_process';
import { existsSync } from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const toolsDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
export const isWindows = process.platform === 'win32';

/** Git Bash on Windows (not WSL's bash.exe), plain bash elsewhere. */
export const bashPath = (() => {
  if (!isWindows) return 'bash';
  const candidates = ['C:\\Program Files\\Git\\bin\\bash.exe', 'C:\\Program Files (x86)\\Git\\bin\\bash.exe'];
  return candidates.find((candidate) => existsSync(candidate));
})();

/** Runs a command, never through a shell, and collects its output. */
export function run(command, args, { env = {}, cwd = toolsDir, timeoutMs = 60_000 } = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(command, args, { cwd, env: { ...process.env, ...env }, windowsHide: true });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (chunk) => (stdout += chunk));
    child.stderr.on('data', (chunk) => (stderr += chunk));
    const timer = setTimeout(() => child.kill(), timeoutMs);
    child.on('error', reject);
    // Resolve on exit (plus a moment to drain output), not on close: a background process the script starts
    // (k6-start) can inherit the pipes and keep them open long after the script itself has finished.
    child.on('exit', (code) => {
      clearTimeout(timer);
      setTimeout(() => resolve({ code, stdout, stderr }), 300);
    });
  });
}

export function runPowerShell(script, args = [], options) {
  return run('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', path.join(toolsDir, script), ...args], options);
}

export function runBash(script, args = [], options) {
  return run(bashPath, [path.join(toolsDir, script).replaceAll('\\', '/'), ...args], options);
}

/**
 * A stand-in for PaymentsApi's /admin/leak. `respond(request)` returns { status, body } and every request is recorded.
 */
export async function startMockAdmin(respond) {
  const requests = [];
  const server = http.createServer((req, res) => {
    let body = '';
    req.on('data', (chunk) => (body += chunk));
    req.on('end', () => {
      const recorded = { method: req.method, url: req.url, headers: req.headers, body };
      requests.push(recorded);
      const reply = respond(recorded);
      res.writeHead(reply.status, { 'Content-Type': 'application/json' });
      res.end(reply.body ?? '');
    });
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const { port } = server.address();
  return {
    baseUrl: `http://127.0.0.1:${port}`,
    requests,
    close: () => new Promise((resolve) => server.close(resolve)),
  };
}

/** Mirrors PaymentsApi: echoes the settings back when the token matches. */
export function realisticAdmin(token) {
  return (request) => {
    if (request.headers['x-admin-token'] !== token) return { status: 401 };
    const settings = JSON.parse(request.body);
    if (settings.rate < 0 || settings.rate > 1) return { status: 400, body: '{"errors":{"rate":["bad"]}}' };
    return { status: 200, body: JSON.stringify({ enabled: settings.enabled, rate: settings.rate }) };
  };
}

/** A port nothing listens on: bind, read the port, close. */
export async function closedPort() {
  const server = http.createServer();
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const { port } = server.address();
  await new Promise((resolve) => server.close(resolve));
  return port;
}
