// IT-ADM03-17 (UI part): the real inline script of Administrator/users.html with a stubbed DOM.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const html = readFileSync(new URL('../Administrator/users.html', import.meta.url), 'utf8');
const inline = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(m => m[1]);
assert.equal(inline.length, 1, 'users.html must have one inline script');

function loadUsersPage(response) {
  const elements = {};
  const element = id => (elements[id] ??= {
    id, textContent: '', innerHTML: '', value: '', disabled: false, required: false, style: { display: '' },
    closed: 0, close() { this.closed++; }, showModal() {}
  });
  const calls = [];
  const context = vm.createContext({
    document: { getElementById: element, addEventListener() {} },
    Object, String, Math, console,
    Utils: { escapeHtml: s => s, formatDate: s => s, formatDateTime: s => s, showToast() {} },
    API: { request: async (url, options) => { calls.push({ url, options }); return response; } }
  });
  vm.runInContext(inline[0], context);
  return { run: code => vm.runInContext(code, context), element, calls };
}

const MSG_UM_10 = 'Không thể cập nhật tài khoản. Chưa có thay đổi nào được lưu. Hãy tải lại trước khi thử lại.';

test('IT-ADM03-17 UI: a 500 on Suspend shows MSG-UM-10 in the dialog and does not report success', async () => {
  const page = loadUsersPage({ success: false, status: 500, error: 'Không thể hoàn tất thao tác. Vui lòng thử lại.' });
  page.run(`pendingAction = { user: { id: 2, status: 'Active', lockedUntil: null }, action: 'suspend' }`);
  page.element('action-reason-choice').value = 'Vi phạm điều khoản sử dụng';

  await page.run('handleStatusSubmit({ preventDefault() {} })');

  assert.equal(page.calls.length, 1, 'no list reload after a failed commit');
  assert.equal(page.calls[0].url, '/users/2/status-actions');
  assert.deepEqual(JSON.parse(JSON.stringify(page.calls[0].options.body)), {
    action: 'suspend', reason: 'Vi phạm điều khoản sử dụng', confirmed: true, expectedStatus: 'Active', expectedLockedUntil: null
  });
  assert.equal(page.element('modal-action-error').textContent, MSG_UM_10);
  assert.equal(page.element('modal-action-error').style.display, 'block');
  assert.equal(page.element('status-action-modal').closed, 0, 'the dialog stays open');
  assert.equal(page.element('alert-notice').textContent, '', 'no success notice');
  assert.equal(page.element('modal-action-btn').disabled, false);
});
