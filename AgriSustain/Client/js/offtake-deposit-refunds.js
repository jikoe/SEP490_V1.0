import { esc, localTime, money, request, safeUrl, showNotice } from './page-ui.js';
import { offtakeWorkflowMessages as msg } from '../messages/offtake-workflows.js';

const $ = id => document.getElementById(id);
const base = '/finance/offtake-refunds';
const filter = $('refund-filter');
const notice = $('refund-notice');
const status = key => msg.status[key] || '—';
const fact = (heading, value) => '<p><strong>' + esc(heading) + '</strong> ' + esc(value ?? '—') + '</p>';
let page = 1;
let current = null;
let busy = false;

async function loadList(next = 1) {
  $('refund-list').hidden = false;
  $('refund-detail').hidden = true;
  $('refund-qr').hidden = true;
  current = null;
  const params = new URLSearchParams(new FormData(filter));
  params.set('page', String(next));
  try {
    const data = await request(base + '?' + params);
    page = data.page;
    $('refund-rows').innerHTML = data.items.map(item => '<tr><td>' + esc(item.code)
      + '</td><td>' + esc(item.contractNumber) + '</td><td>' + esc(item.buyer) + '</td><td>'
      + esc(money(item.amount)) + '</td><td>' + esc(status(item.status))
      + '</td><td><button class="cs-btn" type="button" data-id="' + esc(item.id)
      + '">' + esc(msg.detail) + '</button></td></tr>').join('')
      || '<tr><td colspan="6">' + esc(msg.empty) + '</td></tr>';
    $('refund-count').textContent = data.total ? page + ' / ' + Math.ceil(data.total / data.pageSize) : '';
    $('refund-prev').disabled = page < 2;
    $('refund-next').disabled = page * data.pageSize >= data.total;
    void showUnapplied();
  } catch (error) {
    showNotice(notice, error.message || msg.unavailable);
  }
}

async function showUnapplied() {
  const panel = $('late-deposits');
  try {
    const rows = await request(base + '/unapplied');
    panel.hidden = !rows.length;
    panel.innerHTML = '<h2>Cọc cần đối soát trước khi hoàn</h2>' + rows.map(row => '<p>'
      + esc(row.contractNumber) + ' · ' + esc(row.transactionCode) + ' · ' + esc(money(row.amount))
      + ' <button type="button" class="cs-btn" data-credit="' + esc(row.id) + '">'
      + esc(msg.confirmUnapplied) + '</button></p>').join('');
  } catch (error) {
    showNotice(notice, error.message);
  }
}

$('late-deposits').onclick = async event => {
  const button = event.target.closest('[data-credit]');
  if (!button) return;
  const note = window.prompt(msg.creditNote)?.trim();
  if (!note) return;
  button.disabled = true;
  try {
    const result = await request(base + '/unapplied/' + button.dataset.credit + '/confirm', {
      method: 'POST', body: { note },
    });
    await loadList(page);
    showNotice(notice, result.message, false);
  } catch (error) {
    showNotice(notice, error.message);
  } finally {
    button.disabled = false;
  }
};

async function show(id) {
  const r = await request(base + '/' + id);
  current = r;
  $('refund-list').hidden = true;
  $('refund-detail').hidden = false;
  $('refund-summary').innerHTML = '<h2>' + esc(r.code) + '</h2>'
    + fact('Hợp đồng', r.contractNumber) + fact('Doanh nghiệp', r.buyer)
    + fact('Căn cứ', r.source === 'Overdue' ? msg.overdue : msg.termination)
    + fact('Cọc đã xác minh', money(r.captured)) + fact('Cọc đã phân bổ', money(r.applied))
    + fact('Các khoản hoàn khác', money(r.reserved)) + fact(msg.amount, money(r.amount))
    + fact(msg.receiver, r.accountConfirmed ? r.receiverBankCode + ' · ' + r.account : msg.accountRequired)
    + fact('Trạng thái', status(r.status))
    + (r.gatewayReference ? fact('Tham chiếu ngân hàng', r.gatewayReference) : '');
  $('refund-history').innerHTML = r.history.map(h =>
    '<li>' + esc(localTime(h.occurredAt)) + ' · ' + esc(msg.activity[h.action] || '—') + '</li>').join('');
  $('refund-open').hidden = r.status !== 'Pending';
  $('refund-open').disabled = !r.accountConfirmed;
  $('refund-check').hidden = !['Processing', 'NeedsReconciliation'].includes(r.status);
  if (r.status === 'Completed') $('refund-qr').hidden = true;
}

async function action(kind) {
  if (!current || busy) return;
  if (kind === 'qr' && !window.confirm(msg.qrConfirm)) return;
  const id = current.id;
  busy = true;
  $('refund-open').disabled = true;
  $('refund-check').disabled = true;
  $('refund-back').disabled = true;
  try {
    const data = await request(base + '/' + id + '/' + kind, { method: 'POST' });
    if (kind === 'qr') {
      const qr = safeUrl(data.qrUrl);
      $('refund-qr').innerHTML = '<img width="190" height="190" src="' + esc(qr)
        + '" alt="' + esc(msg.qrAlt) + '"><div>'
        + fact(msg.source, data.sourceBankName + ' · ' + data.sourceAccountNumber)
        + fact(msg.receiver, data.recipientBankCode + ' · ' + data.recipientAccountNumber)
        + fact(msg.amount, money(data.amount)) + fact(msg.transferCode, data.operationKey) + '</div>';
      $('refund-qr').hidden = false;
    }
    await show(id);
    showNotice(notice, data.message || '', false);
  } catch (error) {
    showNotice(notice, error.message);
  } finally {
    busy = false;
    $('refund-open').disabled = !current?.accountConfirmed;
    $('refund-check').disabled = false;
    $('refund-back').disabled = false;
  }
}

if (Auth.requireAuth('FinanceStaff')) {
  filter.onsubmit = e => { e.preventDefault(); void loadList(); };
  $('refund-back').onclick = () => loadList(page);
  $('refund-prev').onclick = () => loadList(page - 1);
  $('refund-next').onclick = () => loadList(page + 1);
  $('refund-open').onclick = () => action('qr');
  $('refund-check').onclick = () => action('check');
  $('refund-rows').onclick = async e => {
    const button = e.target.closest('[data-id]');
    if (!button) return;
    showNotice(notice, '');
    try { await show(button.dataset.id); }
    catch (error) { showNotice(notice, error.message); }
  };
  void loadList();
}
