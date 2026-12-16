import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, it } from 'node:test';
import {
  GRACEFUL_STOP,
  OUTCOMES,
  REQUEST_TIMEOUT,
  durationSeconds,
  PAYMENT_BODY,
  buildPaymentRequest,
  buildThresholds,
  classifyResponse,
  parseConfig,
  statusTag,
} from '../lib/load-config.js';
import { toolsDir } from './helpers.mjs';

const STAGING = 'http://localhost:5101';
/** parseConfig with a valid BASE_URL plus overrides. */
const cfg = (env = {}) => parseConfig({ BASE_URL: STAGING, ...env });

describe('parseConfig', () => {
  for (const [name, env] of [
    ['missing', {}],
    ['empty', { BASE_URL: '' }],
    ['blank', { BASE_URL: '   ' }],
  ]) {
    it(`requires BASE_URL (${name}), with no default target`, () => {
      assert.throws(() => parseConfig(env), /BASE_URL is required.*No requests were sent/);
    });
  }

  it('uses the documented defaults for everything except BASE_URL', () => {
    const config = cfg();
    assert.equal(config.baseUrl, STAGING);
    assert.equal(config.rps, 20);
    assert.equal(config.duration, '10m');
    assert.equal(config.synthetic, false);
    assert.equal(config.mode, 'demo');
  });

  it('accepts the UI-T10 smoke settings', () => {
    const config = cfg({ RPS: '20', DURATION: '60s', MODE: 'smoke', SYNTHETIC: 'false' });
    assert.equal(config.rps, 20);
    assert.equal(config.duration, '60s');
    assert.equal(config.mode, 'smoke');
  });

  it('builds the payments URL and strips trailing slashes', () => {
    assert.equal(parseConfig({ BASE_URL: 'http://localhost:5101/' }).url, 'http://localhost:5101/payments');
    assert.equal(parseConfig({ BASE_URL: 'https://pay.example.test//' }).url, 'https://pay.example.test/payments');
  });

  it('sizes VUs to hold the rate while requests wait for the pool', () => {
    const config = cfg({ RPS: '20' });
    assert.equal(config.preAllocatedVUs, 40);
    assert.equal(config.maxVUs, 400);
    assert.ok(config.maxVUs >= config.rps * 15, 'enough VUs for 15 s pool waits');
  });

  for (const [name, env] of [
    ['non-http BASE_URL', { BASE_URL: 'localhost:5201' }],
    ['BASE_URL with no host', { BASE_URL: 'http://' }],
    ['zero RPS', { RPS: '0' }],
    ['fractional RPS', { RPS: '2.5' }],
    ['text RPS', { RPS: 'fast' }],
    ['RPS above the cap', { RPS: '201' }],
    ['DURATION without a unit', { DURATION: '60' }],
    ['DURATION with a bad unit', { DURATION: '5d' }],
    ['SYNTHETIC not a boolean', { SYNTHETIC: 'yes' }],
    ['unknown MODE', { MODE: 'soak' }],
  ]) {
    it(`rejects ${name}`, () => {
      assert.throws(() => cfg(env), /load\.js configuration/);
    });
  }

  it('accepts compound durations and case-insensitive booleans', () => {
    assert.equal(cfg({ DURATION: '1m30s' }).duration, '1m30s');
    assert.equal(cfg({ SYNTHETIC: 'TRUE' }).synthetic, true);
  });
});

describe('buildPaymentRequest', () => {
  it('posts the exact payment body as JSON', () => {
    const request = buildPaymentRequest(cfg({}));
    assert.equal(request.method, 'POST');
    assert.equal(request.url, 'http://localhost:5101/payments');
    assert.equal(request.body, '{"amount":10.00,"currency":"EUR"}');
    assert.equal(request.body, PAYMENT_BODY);
    assert.equal(request.params.headers['Content-Type'], 'application/json');
  });

  it('adds X-Synthetic only when SYNTHETIC=true', () => {
    assert.equal(buildPaymentRequest(cfg({ SYNTHETIC: 'true' })).params.headers['X-Synthetic'], 'true');
    assert.equal(buildPaymentRequest(cfg({ SYNTHETIC: 'false' })).params.headers['X-Synthetic'], undefined);
    assert.equal(buildPaymentRequest(cfg({})).params.headers['X-Synthetic'], undefined);
  });

  it('tags requests with a fixed name, never an id', () => {
    const { tags } = buildPaymentRequest(cfg({})).params;
    assert.deepEqual(tags, { name: 'POST /payments' });
  });
});

describe('classifyResponse', () => {
  const paymentFailed = JSON.stringify({ title: 'Payment could not be processed', status: 500 });

  it('counts 201 as accepted', () => {
    assert.equal(classifyResponse(201, '{"id":"x","status":"Accepted"}', 'demo'), OUTCOMES.accepted);
    assert.equal(classifyResponse(201, '', 'smoke'), OUTCOMES.accepted);
  });

  it('counts the payment-failed 500 as expected only in demo mode', () => {
    assert.equal(classifyResponse(500, paymentFailed, 'demo'), OUTCOMES.expectedFailure);
    assert.equal(classifyResponse(500, paymentFailed, 'smoke'), OUTCOMES.unexpected);
  });

  it('counts any other 500 as unexpected', () => {
    assert.equal(classifyResponse(500, '{"title":"Something else"}', 'demo'), OUTCOMES.unexpected);
    assert.equal(classifyResponse(500, 'not json', 'demo'), OUTCOMES.unexpected);
    assert.equal(classifyResponse(500, '', 'demo'), OUTCOMES.unexpected);
  });

  it('counts 400 and other statuses as unexpected', () => {
    assert.equal(classifyResponse(400, '{}', 'demo'), OUTCOMES.unexpected);
    assert.equal(classifyResponse(404, '', 'demo'), OUTCOMES.unexpected);
    assert.equal(classifyResponse(503, '', 'demo'), OUTCOMES.unexpected);
  });

  it('counts a missing response as a transport error', () => {
    assert.equal(classifyResponse(0, null, 'demo'), OUTCOMES.transportError);
    assert.equal(classifyResponse(undefined, undefined, 'smoke'), OUTCOMES.transportError);
  });
});

describe('metrics', () => {
  it('keeps status tags bounded', () => {
    assert.equal(statusTag(201), '201');
    assert.equal(statusTag(0), '0');
    assert.equal(statusTag(418), 'other');
  });

  it('fails the run on transport errors and unexpected responses without aborting', () => {
    const thresholds = buildThresholds(cfg({}));
    assert.deepEqual(thresholds['payment_outcomes{outcome:transport_error}'], ['count==0']);
    assert.deepEqual(thresholds['payment_outcomes{outcome:unexpected}'], ['count==0']);
    for (const rules of Object.values(thresholds)) {
      for (const rule of rules) assert.equal(typeof rule, 'string', 'no abortOnFail objects');
    }
  });

  it('reports dropped iterations in demo mode without failing on them', () => {
    const thresholds = buildThresholds(cfg({}));
    assert.deepEqual(thresholds.dropped_iterations, ['count>=0']);
    assert.deepEqual(thresholds.iterations, ['count>=0']);
  });

  it('requires zero dropped iterations and every request accepted in smoke mode', () => {
    const thresholds = buildThresholds(cfg({ MODE: 'smoke' }));
    assert.deepEqual(thresholds.dropped_iterations, ['count==0']);
    assert.deepEqual(thresholds['checks{check:payment accepted}'], ['rate==1']);
    assert.deepEqual(thresholds['payment_outcomes{outcome:unexpected}'], ['count==0']);
    assert.deepEqual(thresholds['payment_outcomes{outcome:transport_error}'], ['count==0']);
  });
});

describe('timeouts', () => {
  it('parses k6 durations', () => {
    assert.equal(durationSeconds('30s'), 30);
    assert.equal(durationSeconds('1m30s'), 90);
    assert.equal(durationSeconds('1h'), 3600);
    assert.throws(() => durationSeconds('30'));
  });

  it('gives in-flight requests longer than their timeout to finish (gracefulStop >= 35 s > request timeout)', () => {
    assert.ok(durationSeconds(GRACEFUL_STOP) >= 35, `gracefulStop ${GRACEFUL_STOP} is at least 35s`);
    assert.ok(
      durationSeconds(GRACEFUL_STOP) > durationSeconds(REQUEST_TIMEOUT),
      `gracefulStop ${GRACEFUL_STOP} exceeds request timeout ${REQUEST_TIMEOUT}`,
    );
  });

  it('applies the request timeout to every payment request', () => {
    assert.equal(buildPaymentRequest(cfg()).params.timeout, REQUEST_TIMEOUT);
  });
});

describe('load.js', () => {
  const source = readFileSync(path.join(toolsDir, 'load.js'), 'utf8');

  it('uses a constant-arrival-rate scenario with a graceful stop', () => {
    assert.match(source, /executor: 'constant-arrival-rate'/);
    assert.match(source, /gracefulStop: GRACEFUL_STOP/);
    assert.match(source, /timeUnit: '1s'/);
  });

  it('keeps the check tag so the smoke-mode check threshold has data', () => {
    assert.match(source, /systemTags: \[[^\]]*'check'/);
  });

  it('does not abort on failures or tag metrics with response data', () => {
    assert.doesNotMatch(source, /abortOnFail/);
    assert.doesNotMatch(source, /\.json\(\)/);
    assert.doesNotMatch(source, /fail\(/);
  });
});
