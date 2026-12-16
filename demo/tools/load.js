// Sentinel demo load for PaymentsApi (UI-14). Run with k6; see README.md.
//
//   BASE_URL   PaymentsApi base URL, REQUIRED (staging http://localhost:5101, production http://localhost:5201).
//              This load can exhaust the target's database pool: never aim it at production without approval.
//   RPS        requests per second (default 20)
//   DURATION   e.g. 60s, 10m (default 10m)
//   SYNTHETIC  true adds X-Synthetic: true (deploy/synthetic-load.sh sets it for staging checks)
//   MODE       demo (default): PaymentsApi's payment-failed 500s are the expected result of the planted leak
//              smoke: every non-201 is an error (UI-T10)
//
// The run never aborts on errors; failed thresholds make k6 exit non-zero at the end.
// Completing is not proof the rate was held: check dropped_iterations in the summary (smoke mode requires 0).
import http from 'k6/http';
import { check } from 'k6';
import { Counter } from 'k6/metrics';
import {
  GRACEFUL_STOP,
  buildPaymentRequest,
  buildThresholds,
  classifyResponse,
  parseConfig,
  statusTag,
  OUTCOMES,
} from './lib/load-config.js';

const config = parseConfig(__ENV);
const request = buildPaymentRequest(config);

const outcomes = new Counter('payment_outcomes');
const statuses = new Counter('payment_statuses');

// Every response counts as a "failure" in http_req_failed except 201, so real errors stay visible there.
http.setResponseCallback(http.expectedStatuses(201));

export const options = {
  scenarios: {
    payments: {
      executor: 'constant-arrival-rate',
      rate: config.rps,
      timeUnit: '1s',
      duration: config.duration,
      preAllocatedVUs: config.preAllocatedVUs,
      maxVUs: config.maxVUs,
      gracefulStop: GRACEFUL_STOP,
    },
  },
  thresholds: buildThresholds(config),
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  // Only bounded tags: never the payment id from the response.
  // 'check' must stay: without it the checks{check:payment accepted} threshold has no samples and passes vacuously.
  systemTags: ['status', 'method', 'name', 'scenario', 'expected_response', 'error_code', 'check'],
};

export function setup() {
  console.log(
    `Sentinel demo load: ${config.rps} rps for ${config.duration} -> ${config.url} ` +
      `(mode=${config.mode}, synthetic=${config.synthetic})`,
  );
}

export default function () {
  const response = http.request(request.method, request.url, request.body, request.params);
  const outcome = classifyResponse(response.status, response.body, config.mode);

  outcomes.add(1, { outcome });
  statuses.add(1, { status: statusTag(response.status) });
  check(response, { 'payment accepted': () => outcome === OUTCOMES.accepted });
}
