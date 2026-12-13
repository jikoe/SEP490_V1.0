// IT-ADM01-05 (UI part): the real inline script of Administrator/dashboard.html with a stubbed DOM and fake timers.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const html = readFileSync(new URL('../Administrator/dashboard.html', import.meta.url), 'utf8');
const inline = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(m => m[1]);
assert.equal(inline.length, 1, 'dashboard.html must have one inline script');

function loadDashboard(responses) {
  const elements = {};
  const element = id => (elements[id] ??= {
    id, textContent: '', innerHTML: '', value: '', style: { display: '' },
    classList: { _set: new Set(), toggle(name, on) { on ? this._set.add(name) : this._set.delete(name); }, contains(n) { return this._set.has(n); } }
  });
  const listeners = {};
  const timers = [];
  const calls = [];
  const context = vm.createContext({
    document: { getElementById: element, hidden: false, addEventListener: (name, fn) => { listeners[name] = fn; } },
    setInterval: (fn, ms) => { timers.push({ fn, ms }); return timers.length; },
    Date, Object, String, Math, console,
    Utils: { formatDate: s => s, formatDateTime: s => s, formatVND: n => `${n} ₫`, escapeHtml: s => s, showToast() {} },
    API: {
      toQueryString: () => '',
      request: async url => { calls.push(url); return responses.shift(); }
    }
  });
  vm.runInContext(inline[0], context);
  return { elements, element, listeners, timers, calls };
}

const flush = () => new Promise(resolve => setImmediate(resolve));
const data = (gmv, unavailable) => ({
  success: true,
  data: {
    from: '2026-10-04', to: '2026-11-02', updatedAt: '2026-11-02T06:00:00Z', gmv, unavailable,
    orders: { total: 2, delivered: 1, deliveryFinished: 1, deliverySuccessRate: 100, cancelled: 0, cancellationRate: 0 },
    newUsers: { total: 1, retailCustomer: 1, farmer: 0, wholesaleBuyer: 0 },
    pendingSummary: { total: 0, overSla: 0 }, pendingWork: []
  }
});

test('IT-ADM01-05 UI: GMV unavailable shows MSG-DB-03, never 0, and the 60-second refresh reloads it', async () => {
  const page = loadDashboard([data(null, ['Gmv']), data(1_500_000, [])]);

  page.listeners.DOMContentLoaded();
  await flush();

  assert.deepEqual(page.calls, ['/admin/dashboard']);
  assert.equal(page.element('partial-error').textContent,
    'Không tải được một phần dữ liệu (GMV). Bấm Làm mới để thử lại.');
  assert.equal(page.element('partial-error').style.display, 'block');
  assert.equal(page.element('stat-gmv').textContent, 'Không tải được');
  assert.ok(page.element('stat-gmv').classList.contains('unavailable'));
  assert.equal(page.element('stat-orders').textContent, '2');
  assert.equal(page.element('stat-users').textContent, '1');

  assert.equal(page.timers.length, 1);
  assert.equal(page.timers[0].ms, 60000);
  page.timers[0].fn();
  await flush();

  assert.deepEqual(page.calls, ['/admin/dashboard', '/admin/dashboard']);
  assert.equal(page.element('partial-error').textContent, '');
  assert.equal(page.element('partial-error').style.display, 'none');
  assert.equal(page.element('stat-gmv').textContent, '1500000 ₫');
  assert.ok(!page.element('stat-gmv').classList.contains('unavailable'));
});
