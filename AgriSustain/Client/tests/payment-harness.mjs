// Loads the real inline script of RetailCustomer/payment.html (UC-RC-03 QR Payment & Transfer screen)
// into an isolated context with a stubbed DOM, a fixed clock and fake timers.
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

export const pageHtml = readFileSync(new URL('../RetailCustomer/payment.html', import.meta.url), 'utf8');
const inline = [...pageHtml.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(m => m[1]);
if (inline.length !== 1) throw new Error(`expected one inline script in payment.html, found ${inline.length}`);
const pageScript = inline[0];

export const NOW = Date.UTC(2026, 10, 2, 6, 0, 0); // 02/11/2026 13:00 (UTC+7)

export function loadPaymentPage({ search = '', apiGet = async () => null } = {}) {
  const elements = {};
  const element = id => (elements[id] ??= {
    id, textContent: '', innerHTML: '', src: '', alt: '', className: '', disabled: false,
    style: { display: '' }, classList: { add() {}, remove() {} }
  });
  const timers = [];
  const cleared = new Set();
  let nextId = 1;
  const addTimer = (kind) => (fn, ms) => { const id = nextId++; timers.push({ id, kind, fn, ms }); return id; };
  const storage = new Map();
  const apiCalls = [];
  const location = { search, hash: '', href: 'payment.html' + search, pathname: '/RetailCustomer/payment.html' };

  class FixedDate extends Date {
    constructor(...args) { super(...(args.length ? args : [NOW])); }
    static now() { return NOW; }
  }

  const context = vm.createContext({
    window: { location, confirm: () => true }, location,
    document: { getElementById: element, addEventListener() {} },
    localStorage: { getItem: k => storage.get(k) ?? null, setItem: (k, v) => storage.set(k, String(v)) },
    navigator: {},
    Date: FixedDate, URLSearchParams, Number, String, Math, isNaN, console,
    setInterval: addTimer('interval'), setTimeout: addTimer('timeout'),
    clearInterval: id => cleared.add(id), clearTimeout: id => cleared.add(id),
    Components: { init() {} },
    Utils: { formatVND: n => `${n} ₫`, formatDateTime: s => s },
    API: { get: async (url, opts) => { apiCalls.push(url); return apiGet(url, opts); } }
  });
  vm.runInContext(pageScript, context);
  const run = code => vm.runInContext(code, context);
  return { run, elements, element, timers, cleared, storage, apiCalls, location };
}

export const flush = () => new Promise(resolve => setImmediate(resolve));
