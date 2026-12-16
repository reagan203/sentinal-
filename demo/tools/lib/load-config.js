// Pure logic for load.js (UI-14). No k6 imports, so Node's test runner can exercise it (tests/load-config.test.mjs).

/** No default target on purpose: load can exhaust the target's database pool, so the caller must name it. */
export const BASE_URL_EXAMPLES = 'http://localhost:5101 (staging) or http://localhost:5201 (production)';
export const DEFAULT_RPS = 20;
export const DEFAULT_DURATION = '10m';
export const MAX_RPS = 200;

/** Longest a request may take: Npgsql waits 15 s for a pooled connection before failing. */
export const REQUEST_TIMEOUT = '30s';
/** Longer than REQUEST_TIMEOUT so in-flight requests finish (or time out) instead of being cut off at the end. */
export const GRACEFUL_STOP = '35s';

/** Seconds in a k6 duration such as 30s, 10m or 1m30s. */
export function durationSeconds(duration) {
  const match = /^(?=\d)(?:(\d+)h)?(?:(\d+)m)?(?:(\d+)s)?$/.exec(duration);
  if (!match) throw new Error(`Not a k6 duration: ${duration}`);
  return Number(match[1] ?? 0) * 3600 + Number(match[2] ?? 0) * 60 + Number(match[3] ?? 0);
}

/** Exactly the body the handover specifies; a literal so 10.00 keeps its two decimals on the wire. */
export const PAYMENT_BODY = '{"amount":10.00,"currency":"EUR"}';

/** The 500 problem title PaymentsApi returns when a payment cannot be saved (PaymentEndpoints.CreateAsync). */
export const PAYMENT_FAILED_TITLE = 'Payment could not be processed';

export const OUTCOMES = Object.freeze({
  accepted: 'accepted',
  expectedFailure: 'expected_failure',
  unexpected: 'unexpected',
  transportError: 'transport_error',
});

const DURATION_PATTERN = /^(?=\d)(\d+h)?(\d+m)?(\d+s)?$/;

function fail(message) {
  throw new Error(`load.js configuration: ${message}`);
}

function parseBoolean(name, raw, fallback) {
  if (raw === undefined || raw === '') return fallback;
  const value = String(raw).trim().toLowerCase();
  if (value === 'true') return true;
  if (value === 'false') return false;
  return fail(`${name} must be true or false (got "${raw}").`);
}

/**
 * Reads and validates the environment (k6 passes it as __ENV).
 * MODE=smoke treats every non-201 as an error (UI-T10). MODE=demo (default) counts PaymentsApi's own 500
 * "Payment could not be processed" as the expected result of pool exhaustion, and everything else as unexpected.
 */
export function parseConfig(env = {}) {
  const rawBase = (env.BASE_URL ?? '').trim();
  if (rawBase === '') {
    fail(`BASE_URL is required, e.g. ${BASE_URL_EXAMPLES}. No requests were sent.`);
  }
  if (!/^https?:\/\/[^\s/]+/i.test(rawBase)) {
    fail(`BASE_URL must be an http(s) URL such as ${BASE_URL_EXAMPLES} (got "${rawBase}").`);
  }
  const baseUrl = rawBase.replace(/\/+$/, '');

  const rawRps = (env.RPS ?? '').trim();
  const rps = rawRps === '' ? DEFAULT_RPS : Number(rawRps);
  if (!Number.isInteger(rps) || rps < 1 || rps > MAX_RPS) {
    fail(`RPS must be a whole number from 1 to ${MAX_RPS} (got "${rawRps}").`);
  }

  const duration = (env.DURATION ?? '').trim() || DEFAULT_DURATION;
  if (!DURATION_PATTERN.test(duration)) {
    fail(`DURATION must look like 60s, 10m or 1m30s (got "${duration}").`);
  }

  const synthetic = parseBoolean('SYNTHETIC', env.SYNTHETIC, false);

  const mode = ((env.MODE ?? '').trim() || 'demo').toLowerCase();
  if (mode !== 'demo' && mode !== 'smoke') {
    fail(`MODE must be demo or smoke (got "${env.MODE}").`);
  }

  return {
    baseUrl,
    url: `${baseUrl}/payments`,
    rps,
    duration,
    synthetic,
    mode,
    // Enough VUs to keep the rate while every request waits the full pool timeout: rps x ~15 s, with margin.
    preAllocatedVUs: Math.max(10, rps * 2),
    maxVUs: Math.max(50, rps * 20),
  };
}

/** The HTTP request each iteration sends. Tags are fixed strings: no ids reach the metrics. */
export function buildPaymentRequest(config) {
  const headers = { 'Content-Type': 'application/json' };
  if (config.synthetic) headers['X-Synthetic'] = 'true';
  return {
    method: 'POST',
    url: config.url,
    body: PAYMENT_BODY,
    params: {
      headers,
      timeout: REQUEST_TIMEOUT,
      tags: { name: 'POST /payments' },
    },
  };
}

function problemTitle(body) {
  if (typeof body !== 'string' || body.length === 0) return undefined;
  try {
    const parsed = JSON.parse(body);
    return typeof parsed?.title === 'string' ? parsed.title : undefined;
  } catch {
    return undefined;
  }
}

/**
 * Sorts a response into one outcome.
 * - transport_error: no HTTP response (status 0: refused, reset, timeout).
 * - accepted: 201.
 * - expected_failure: only in demo mode, only PaymentsApi's own payment-failed 500.
 * - unexpected: anything else, including 400 (a script bug) and other 500s (not the planted failure).
 */
export function classifyResponse(status, body, mode) {
  if (!status) return OUTCOMES.transportError;
  if (status === 201) return OUTCOMES.accepted;
  if (status === 500 && mode === 'demo' && problemTitle(body) === PAYMENT_FAILED_TITLE) {
    return OUTCOMES.expectedFailure;
  }
  return OUTCOMES.unexpected;
}

/** Status codes shown separately in the summary; anything else is still counted under "other". */
export const REPORTED_STATUSES = ['201', '400', '500', '503', '0'];

export function statusTag(status) {
  const value = String(status || 0);
  return REPORTED_STATUSES.includes(value) ? value : 'other';
}

/**
 * Pass/fail rules. Transport errors and unexpected responses always fail the run (k6 exits non-zero), but never
 * abort it: the load keeps running through the planted failure.
 * dropped_iterations counts arrivals k6 could not start because no VU was free, i.e. the target rate was NOT
 * held. Smoke mode requires zero; demo mode reports it (exhaustion may legitimately drop some).
 * The count>=0 entries exist only so k6 prints each value in its end-of-test summary.
 */
export function buildThresholds(config) {
  const thresholds = {
    'payment_outcomes{outcome:transport_error}': ['count==0'],
    'payment_outcomes{outcome:unexpected}': ['count==0'],
    'payment_outcomes{outcome:accepted}': ['count>=0'],
    'payment_outcomes{outcome:expected_failure}': ['count>=0'],
    http_req_duration: ['p(95)>=0'],
    dropped_iterations: ['count>=0'],
    iterations: ['count>=0'],
  };
  for (const status of [...REPORTED_STATUSES, 'other']) {
    thresholds[`payment_statuses{status:${status}}`] = ['count>=0'];
  }
  if (config.mode === 'smoke') {
    thresholds.dropped_iterations = ['count==0'];
    thresholds['checks{check:payment accepted}'] = ['rate==1'];
  }
  return thresholds;
}
