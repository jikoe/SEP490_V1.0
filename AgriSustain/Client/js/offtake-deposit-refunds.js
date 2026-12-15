import { esc, localTime, money, request, safeUrl, showNotice } from './page-ui.js';
import { offtakeWorkflowMessages as msg } from '../messages/offtake-workflows.js';

const $ = id => document.getElementById(id);
const base = '/finance/offtake-refunds';
const filter = $('refund-filter');
const notice = $('refund-notice');
const status = (key, confirmed, canOpenQr = true) =>
  (key === 'Pending' && confirmed ? (canOpenQr ? msg.status.Ready : msg.status.WaitingFunds) : msg.status[key]) || '—';
const slaDeadline = value => value ? localTime(new Date(Date.parse(value) - 1000).toISOString()) : '—';
const fact = (heading, value) => '<p><strong>' + esc(heading) + '</strong> ' + esc(value ?? '—') + '</p>';
const sources = { Overdue: msg.overdue, Cancellation: msg.cancellation, Termination: msg.termination,
  ShortageSurplus: msg.shortageSurplus, FarmerPayout: msg.farmerPayout };
let page = 1;
let current = null;
let busy = false;
let lateRows = [];

// UC-FIN-10: refund/payout tickets and late deposits are two separate tabs with their own filters.
function selectTab(late) {
  $('tab-refunds').setAttribute('aria-selected', String(!late));
  $('tab-late').setAttribute('aria-selected', String(late));
  $('tab-refunds').tabIndex = late ? -1 : 0;
  $('tab-late').tabIndex = late ? 0 : -1;
  $('refund-list').hidden = late;
  $('late-deposits').hidden = !late;
  $('refund-detail').hidden = true;
  if (late) void loadLate();
  else void loadList(page);
}

async function loadList(next = 1) {
  $('refund-list').hidden = false;
  $('late-deposits').hidden = true;
  $('refund-detail').hidden = true;
  $('refund-qr').hidden = true;
  current = null;
  const params = new URLSearchParams(new FormData(filter));
  params.set('page', String(next));
  try {
    const data = await request(base + '?' + params);
    page = data.page;
    $('refund-rows').innerHTML = data.items.map(item => {
      const slaTag = item.accountReminderOverdue ? ' · ' + msg.accountReminderShort
        : item.isProcessingSlaOverdue ? ' · ' + msg.processingSlaOverdue : '';
      return '<tr><td>' + esc(item.code)
        + '</td><td>' + esc(item.contractNumber) + '</td><td>'
        + esc((msg.beneficiary[item.beneficiary] ?? '') + ' · '
          + (item.beneficiary === 'Farmer' ? item.farmer : item.buyer)) + '</td><td>'
        + esc(money(item.amount)) + '</td><td>' + esc(status(item.status, item.accountConfirmed, item.capabilities?.openRefundQr) + slaTag)
        + '</td><td><button class="cs-btn" type="button" data-id="' + esc(item.id)
        + '">' + esc(msg.detail) + '</button></td></tr>';
    }).join('')
      || '<tr><td colspan="6">' + esc(msg.empty) + '</td></tr>';
    $('refund-count').textContent = data.total ? page + ' / ' + Math.ceil(data.total / data.pageSize) : '';
    $('refund-prev').disabled = page < 2;
    $('refund-next').disabled = page * data.pageSize >= data.total;
  } catch (error) {
    showNotice(notice, error.message || msg.unavailable);
  }
}

function renderLate() {
  const keyword = String(new FormData($('late-filter')).get('keyword') ?? '').trim().toLowerCase();
  const rows = lateRows.filter(row => !keyword || [row.contractNumber, row.transactionCode, row.providerTransactionReference]
    .some(value => String(value ?? '').toLowerCase().includes(keyword)));
  $('late-rows').innerHTML = rows.map(row => '<tr><td>' + esc(row.contractNumber) + '</td><td>'
    + esc(row.transactionCode) + '</td><td>' + esc(row.providerTransactionReference ?? '—') + '</td><td>'
    + esc(money(row.amount)) + '</td><td>' + esc(localTime(row.paidAt)) + '</td><td>'
    + '<button type="button" class="cs-btn" data-credit="' + esc(row.id) + '">' + esc(msg.confirmUnapplied)
    + '</button></td></tr>').join('') || '<tr><td colspan="6">' + esc(msg.empty) + '</td></tr>';
}

async function loadLate() {
  try {
    lateRows = await request(base + '/unapplied');
    renderLate();
  } catch (error) {
    showNotice(notice, error.message || msg.unavailable);
  }
}

$('late-rows').onclick = async event => {
  const button = event.target.closest('[data-credit]');
  if (!button) return;
  const note = window.prompt(msg.creditNote)?.trim();
  if (!note) return;
  button.disabled = true;
  try {
    const result = await request(base + '/unapplied/' + button.dataset.credit + '/confirm', {
      method: 'POST', body: { note },
    });
    await loadLate();
    showNotice(notice, result.message, false);
  } catch (error) {
    showNotice(notice, error.message);
  } finally {
    button.disabled = false;
  }
};

function showQr(plan) {
  const qr = safeUrl(plan.qrUrl);
  $('refund-qr').innerHTML = (qr ? '<img width="190" height="190" src="' + esc(qr)
    + '" alt="' + esc(msg.qrAlt) + '">' : '') + '<div>'
    + fact(msg.source, plan.sourceBankName + ' · ' + plan.sourceAccountNumber)
    + fact(msg.receiver, plan.recipientBankCode + ' · ' + plan.recipientAccountNumber)
    + fact(msg.amount, money(plan.amount)) + fact(msg.transferCode, plan.operationKey) + '</div>';
  $('refund-qr').hidden = false;
}

async function show(id) {
  const r = await request(base + '/' + id);
  current = r;
  $('refund-list').hidden = true;
  $('late-deposits').hidden = true;
  $('refund-detail').hidden = false;
  $('refund-summary').innerHTML = '<h2>' + esc(r.code) + '</h2>'
    + fact('Hợp đồng', r.contractNumber) + fact('Doanh nghiệp', r.buyer) + fact('Nông dân', r.farmer)
    + fact('Người thụ hưởng', (msg.beneficiary[r.beneficiary] ?? '') + ' · ' + (r.beneficiaryName ?? ''))
    + fact('Căn cứ', sources[r.source] ?? '—') + fact('Lý do', r.reason)
    + fact('Cọc đã xác minh', money(r.captured)) + fact('Cọc đã phân bổ cho nghĩa vụ', money(r.applied))
    + fact('Đã giữ cho phiếu khác', money(r.reserved)) + fact(msg.amount, money(r.amount))
    + fact(msg.receiver, r.accountConfirmed ? r.receiverBankCode + ' · ' + r.account : msg.accountRequired)
    + fact('Trạng thái', status(r.status, r.accountConfirmed, r.capabilities?.openRefundQr))
    + (!r.accountConfirmed && r.accountConfirmationDueAt ? fact(msg.accountConfirmationDeadline, localTime(r.accountConfirmationDueAt)) : '')
    + (r.accountReminderOverdue ? '<p class="termination-error" role="alert">' + esc(msg.accountReminderOverdue) + '</p>' : '')
    + (r.accountConfirmed && r.processingSlaDueAt ? fact(msg.processingSlaDeadline, slaDeadline(r.processingSlaDueAt)) : '')
    + (r.isProcessingSlaOverdue ? '<p class="termination-error" role="alert">' + esc(msg.processingSlaOverdue) + '</p>' : '')
    + (r.gatewayReference ? fact('Tham chiếu ngân hàng', r.gatewayReference) : '');
  $('refund-history').innerHTML = r.history.map(h =>
    '<li>' + esc(localTime(h.occurredAt)) + ' · ' + esc(msg.activity[h.action] || '—') + '</li>').join('');
  const can = r.capabilities ?? {};
  $('refund-open').hidden = !can.openRefundQr;
  $('refund-open').disabled = false;
  $('refund-check').hidden = !can.checkTransfer;
  // A ticket waiting for the bank result shows the QR saved when it was opened, with the same reference.
  if (can.viewRefundQr && r.transfer) showQr(r.transfer);
  else $('refund-qr').hidden = true;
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
    await show(id);
    showNotice(notice, data.message || '', false);
  } catch (error) {
    showNotice(notice, error.message);
  } finally {
    busy = false;
    $('refund-open').disabled = false;
    $('refund-check').disabled = false;
    $('refund-back').disabled = false;
  }
}

if (Auth.requireAuth('FinanceStaff')) {
  filter.onsubmit = e => { e.preventDefault(); void loadList(); };
  $('late-filter').onsubmit = e => { e.preventDefault(); renderLate(); };
  $('tab-refunds').onclick = () => selectTab(false);
  $('tab-late').onclick = () => selectTab(true);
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
