// UC-AUTH-05 Log Out - client component tests (Report 3 §1.5 steps 4-8, postconditions).
// Loads the real js/config.js, js/utils.js, js/auth.js and js/api.js into an isolated
// context with stubbed browser objects (sessionStorage, localStorage, fetch, location).
// Run: npm test   (node --test tests/)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const root = new URL('../js/', import.meta.url);
const sources = ['config.js', 'utils.js', 'auth.js', 'api.js'].map(f => readFileSync(new URL(f, root), 'utf8'));

class MemoryStorage {
  constructor() { this.map = new Map(); }
  getItem(k) { return this.map.has(k) ? this.map.get(k) : null; }
  setItem(k, v) { this.map.set(k, String(v)); }
  removeItem(k) { this.map.delete(k); }
  keys() { return [...this.map.keys()]; }
}

function load({ fetchImpl, pathname = '/RetailCustomer/orders.html' }) {
  const sessionStorage = new MemoryStorage();
  const localStorage = new MemoryStorage();
  const calls = [];
  const toasts = [];
  const location = { port: '5173', hostname: 'localhost', pathname, href: pathname };
  const window = { location };
  const context = vm.createContext({
    window, location, sessionStorage, localStorage, console: { error() {}, warn() {}, log() {} },
    URLSearchParams, FormData: class {}, setTimeout,
    fetch: async (url, config) => { calls.push({ url, config }); return fetchImpl(url, config); }
  });
  for (const src of sources) vm.runInContext(src, context);
  vm.runInContext('Utils.showToast = (m, t) => __toasts.push([m, t]);', Object.assign(context, { __toasts: toasts }));
  return { context, sessionStorage, localStorage, calls, toasts, location, API: vm.runInContext('API', context) };
}

function signIn(env) {
  env.sessionStorage.setItem('agri_access_token', 'access-123');
  env.sessionStorage.setItem('agri_refresh_token', 'refresh-456');
  env.sessionStorage.setItem('agri_user_info', JSON.stringify({ userId: 10, role: 'RetailCustomer' }));
  env.sessionStorage.setItem('agrisustain:session', JSON.stringify({ accessToken: 'access-123' }));
  env.sessionStorage.setItem('agrisustain:current-user', JSON.stringify({ userId: 10 }));
  env.sessionStorage.setItem('agrisustain:demo-fixture', 'x');
  env.localStorage.setItem('agri_user_info', '{}');
}

const noContent = async () => ({ status: 204, ok: true, headers: { get: () => '' }, text: async () => '' });

test('UTC-AUTH05-01 Logout sends the token to POST /auth/logout, clears the session and opens the login page', async () => {
  const env = load({ fetchImpl: noContent });
  signIn(env);

  await env.API.logout();

  assert.equal(env.calls.length, 1);
  assert.equal(env.calls[0].url, '/api/auth/logout');
  assert.equal(env.calls[0].config.method, 'POST');
  assert.equal(env.calls[0].config.headers.Authorization, 'Bearer access-123');
  assert.deepEqual(JSON.parse(env.calls[0].config.body), { refreshToken: 'refresh-456' });
  assert.deepEqual(env.sessionStorage.keys(), []);
  assert.deepEqual(env.localStorage.keys(), []);
  assert.equal(env.location.href, '../Guest/login.html');
  assert.equal(vm.runInContext('Auth.isAuthenticated()', env.context), false);
});

test('UTC-AUTH05-05 Logout still clears the session and opens the login page when the API fails (network error or 500)', async () => {
  for (const fetchImpl of [
    async () => { throw new TypeError('Failed to fetch'); },
    async () => ({ status: 500, ok: false, headers: { get: () => 'application/json' }, json: async () => ({ title: 'Server error' }) })
  ]) {
    const env = load({ fetchImpl });
    signIn(env);

    await assert.doesNotReject(() => env.API.logout());

    assert.deepEqual(env.sessionStorage.keys(), []);
    assert.equal(env.location.href, '../Guest/login.html');
    assert.deepEqual(env.toasts, [], 'logout uses suppressErrorToast, so no error toast is shown');
  }
});
