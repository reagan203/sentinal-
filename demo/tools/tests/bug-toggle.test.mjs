import assert from 'node:assert/strict';
import { after, before, describe, it } from 'node:test';
import { bashPath, closedPort, isWindows, realisticAdmin, runBash, runPowerShell, startMockAdmin } from './helpers.mjs';

const TOKEN = 'test-token-7f3a9c'; // a throwaway value for the mock server only

const variants = [
  { name: 'bug-toggle.ps1', run: (args, options) => runPowerShell('bug-toggle.ps1', args, options), skip: !isWindows && 'Windows PowerShell only' },
  { name: 'bug-toggle.sh', run: (args, options) => runBash('bug-toggle.sh', args, options), skip: !bashPath && 'bash not found' },
];

for (const variant of variants) {
  describe(variant.name, { skip: variant.skip }, () => {
    let admin;
    before(async () => {
      admin = await startMockAdmin(realisticAdmin(TOKEN));
    });
    after(() => admin.close());

    const env = (overrides = {}) => ({ BASE_URL: admin.baseUrl, PAYMENTS_ADMIN_TOKEN: TOKEN, PAYMENTS_LEAK_RATE: '', ...overrides });
    const assertNoToken = (result) => {
      assert.ok(!result.stdout.includes(TOKEN), 'token not on stdout');
      assert.ok(!result.stderr.includes(TOKEN), 'token not on stderr');
    };

    it('turns the leak on with the token header and JSON body', async () => {
      const before = admin.requests.length;
      const result = await variant.run(['on'], { env: env() });
      assert.equal(result.code, 0, result.stderr);
      const request = admin.requests[before];
      assert.equal(request.method, 'PUT');
      assert.equal(request.url, '/admin/leak');
      assert.equal(request.headers['x-admin-token'], TOKEN);
      assert.match(request.headers['content-type'], /application\/json/);
      assert.deepEqual(JSON.parse(request.body), { enabled: true, rate: 0.05 });
      assert.match(result.stdout, /Leak ON/);
      assertNoToken(result);
    });

    it('turns the leak off and explains that a restart is needed', async () => {
      const before = admin.requests.length;
      const result = await variant.run(['off'], { env: env() });
      assert.equal(result.code, 0, result.stderr);
      assert.deepEqual(JSON.parse(admin.requests[before].body), { enabled: false, rate: 0.05 });
      assert.match(result.stdout, /Leak OFF/);
      assert.match(result.stdout, /restart/i);
      assertNoToken(result);
    });

    it('sends PAYMENTS_LEAK_RATE', async () => {
      const before = admin.requests.length;
      const result = await variant.run(['on'], { env: env({ PAYMENTS_LEAK_RATE: '0.25' }) });
      assert.equal(result.code, 0, result.stderr);
      assert.deepEqual(JSON.parse(admin.requests[before].body), { enabled: true, rate: 0.25 });
    });

    for (const args of [[], ['maybe'], ['ON ']]) {
      it(`rejects arguments ${JSON.stringify(args)} without a request`, async () => {
        const before = admin.requests.length;
        const result = await variant.run(args, { env: env() });
        assert.equal(result.code, 1);
        assert.match(result.stderr, /Usage/);
        assert.equal(admin.requests.length, before);
      });
    }

    for (const rate of ['1.5', '-0.1', 'abc']) {
      it(`rejects PAYMENTS_LEAK_RATE=${rate} without a request`, async () => {
        const before = admin.requests.length;
        const result = await variant.run(['on'], { env: env({ PAYMENTS_LEAK_RATE: rate }) });
        assert.equal(result.code, 1);
        assert.match(result.stderr, /PAYMENTS_LEAK_RATE/);
        assert.equal(admin.requests.length, before);
      });
    }

    it('refuses to run without PAYMENTS_ADMIN_TOKEN', async () => {
      const before = admin.requests.length;
      const result = await variant.run(['on'], { env: env({ PAYMENTS_ADMIN_TOKEN: '' }) });
      assert.equal(result.code, 1);
      assert.match(result.stderr, /PAYMENTS_ADMIN_TOKEN is not set/);
      assert.equal(admin.requests.length, before);
    });

    it('reports a wrong token (401) without printing it', async () => {
      const wrong = 'wrong-token-55aa';
      const result = await variant.run(['on'], { env: env({ PAYMENTS_ADMIN_TOKEN: wrong }) });
      assert.equal(result.code, 2);
      assert.match(result.stderr, /401/);
      assert.ok(!result.stderr.includes(wrong) && !result.stdout.includes(wrong));
    });

    it('requires BASE_URL and sends nothing without it', async () => {
      const before = admin.requests.length;
      const result = await variant.run(['on'], { env: env({ BASE_URL: '' }) });
      assert.equal(result.code, 1);
      assert.match(result.stderr, /BASE_URL is required/);
      assert.equal(admin.requests.length, before);
    });

    it('rejects a non-http BASE_URL', async () => {
      const result = await variant.run(['on'], { env: env({ BASE_URL: 'localhost:5201' }) });
      assert.equal(result.code, 1);
      assert.match(result.stderr, /BASE_URL/);
    });

    it('reports an unreachable app', async () => {
      const port = await closedPort();
      const result = await variant.run(['on'], { env: env({ BASE_URL: `http://127.0.0.1:${port}` }) });
      assert.equal(result.code, 2);
      assert.match(result.stderr, /Could not reach PaymentsApi/);
      assertNoToken(result);
    });

    describe('against unusual responses', () => {
      let odd;
      let reply;
      before(async () => {
        odd = await startMockAdmin(() => reply);
      });
      after(() => odd.close());

      const cases = [
        ['404 (app has no admin token configured)', { status: 404 }, 2, /no PAYMENTS_ADMIN_TOKEN configured/],
        ['an unexpected 500', { status: 500, body: '{}' }, 2, /Unexpected response.*500/],
        ['a 400', { status: 400, body: '{}' }, 2, /400/],
        ['200 with a different setting', { status: 200, body: '{"enabled":false,"rate":0.05}' }, 3, /different setting/],
        ['200 with a different rate', { status: 200, body: '{"enabled":true,"rate":0.5}' }, 3, /different setting/],
        ['200 without JSON', { status: 200, body: 'ok' }, 3, /./],
      ];
      for (const [name, response, code, message] of cases) {
        it(`does not claim success on ${name}`, async () => {
          reply = response;
          const result = await variant.run(['on'], { env: env({ BASE_URL: odd.baseUrl }) });
          assert.equal(result.code, code, result.stderr);
          assert.match(result.stderr, message);
          assert.doesNotMatch(result.stdout, /Leak ON/);
          assertNoToken(result);
        });
      }
    });
  });
}
