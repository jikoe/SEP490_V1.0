import { esc, localTime, money, request } from './page-ui.js';
import { offtakeWorkflowMessages as workflow } from '../messages/offtake-workflows.js';
import { showBuyerRefunds } from './offtake-workflow-panels.js';
import { badge, buyerDepositText, byId, date, dateRange, detailMarkup, facts, hasBuyerParty, loadBuyerParty, notice, number, statusName, thumbnail } from './offtake-ui.js';


const params = new URLSearchParams(location.search);
const path = '/b2b/contracts';
const disputeLabels = { Open: 'Chờ nông dân phản hồi', UnderReview: 'Customer Support đang xem xét',
  WaitingEvidence: 'Chờ bổ sung bằng chứng', Resolved: 'Đã có quyết định cuối' };
const disputeStatus = value => disputeLabels[value] ?? statusName(value);
const partyName = value => value === 'Farmer' ? 'nông dân' : 'doanh nghiệp';
const faultName = value => value === 'Farmer' ? 'Nông dân' : value === 'WholesaleBuyer' ? 'Doanh nghiệp mua hàng'
  : 'Chưa đủ căn cứ quy lỗi';
const requestStatus = value => ({ Pending: 'Đang chờ phản hồi', Answered: 'Đã phản hồi', Expired: 'Đã quá hạn',
  Closed: 'Đã đóng' })[value] ?? value;

// UC-WB-07 / UC-CS-03: the buyer adds an explanation and files to the shared ticket.
async function submitDisputeEvidence(form) {
  const values = new FormData(form);
  const note = String(values.get('note') ?? '').trim();
  const files = Array.from(form.elements.files.files ?? []);
  if (note.length < 15 || files.length < 1 || files.length > 5) {
    notice(pdfNotice, 'Nhập giải trình từ 15 ký tự và chọn 1–5 tệp bằng chứng.', true);
    return;
  }
  const id = detailId;
  const { signal } = pendingDetail;
  const button = form.querySelector('button[type="submit"]');
  button.disabled = true;
  try {
    const evidence = [];
    for (const file of files) {
      const body = new FormData();
      body.append('file', file);
      evidence.push((await request(path + '/' + id + '/evidence', { method: 'POST', body, signal })).url);
    }
    const result = await request('/offtake/disputes/' + form.dataset.disputeEvidence + '/evidence',
      { method: 'POST', body: { note, evidence }, signal });
    if (!signal.aborted) {
      await openDetail(id);
      notice(pdfNotice, result.message, false);
    }
  } catch (error) {
    if (!signal.aborted) notice(pdfNotice, error.message, true);
  } finally {
    button.disabled = false;
  }
}
const filters = byId('tracking-filters');
const statusFilter = byId('tracking-status');
const contractStatuses = ['Draft', 'PendingApproval', 'Negotiating', 'Signed', 'AwaitingDeposit',
  'Active', 'Completed', 'Rejected', 'Closed', 'Expired', 'Cancelled', 'Terminated'];
const results = byId('tracking-result');
const retry = byId('tracking-retry');
const exportButton = byId('export-list');
const pageSize = byId('tracking-page-size');
const dialog = byId('tracking-detail');
const detailContent = byId('tracking-detail-content');
const downloadButton = byId('download-offtake');
const pdfNotice = byId('tracking-pdf-notice');
const editRevisionLink = byId('edit-offtake-revision');
const terminationLink = byId('open-offtake-termination');
const depositButton = byId('pay-offtake-deposit');
const confirmDepositButton = byId('confirm-offtake-deposit');
const depositPanel = byId('tracking-deposit');
const depositNotice = byId('tracking-deposit-notice');
const invoiceNotice = byId('tracking-invoice-notice');
const list = byId('tracking-list');
const pagination = byId('tracking-pagination');
let query = {};
let page = 1;
let pending;
let pendingDetail;
let pendingTransfer;
let paymentTimer;
let contractDetail;
let detailId;

function url(pageNumber, size, activeFilters = query) {
  return path + '?' + API.toQueryString({ ...activeFilters, page: pageNumber, pageSize: size });
}

function renderStats(counts) {
  const count = (...statuses) => counts.filter(item => statuses.includes(item.status))
    .reduce((sum, item) => sum + item.count, 0);
  const groups = [
    ['Tổng số hợp đồng', counts.reduce((sum, item) => sum + item.count, 0), 'green'],
    ['Đang thương thảo', count('UnderNegotiation', 'Negotiating'), 'blue'],
    ['Chờ xác nhận', count('PendingApproval', 'AwaitingConfirmation', 'Pending'), 'warm'],
    ['Đã ký kết / xác nhận', count('Signed', 'Executed', 'AwaitingDeposit', 'Active',
      'InProgress', 'Fulfilling', 'Completed'), 'green'],
  ];
  byId('tracking-stats').innerHTML = groups.map(([label, value, color], i) =>
    '<div class="panel offtake-stat"><span aria-hidden="true" class="offtake-badge ' + color + '">'
    + ['▣', '↔', '◷', '✓'][i] + '</span><div>' + esc(label) + '<strong>'
    + number(value) + '</strong></div></div>').join('');
}

function renderStatusOptions(counts = []) {
  const selected = statusFilter.value;
  const statuses = new Set([...contractStatuses, ...counts.map(item => item.status), selected]);
  statuses.delete('');
  statusFilter.replaceChildren(new Option('Tất cả', ''), ...[...statuses]
    .map(status => new Option(statusName(status), status)));
  statusFilter.value = selected;
}

function pageButton(label, target, active = false, disabled = false) {
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = label;
  button.disabled = disabled;
  button.setAttribute('aria-label', target < page && label === '‹' ? 'Trang trước'
    : label === '›' ? 'Trang sau' : 'Trang ' + target);
  if (active) {
    button.className = 'primary';
    button.setAttribute('aria-current', 'page');
  }
  button.addEventListener('click', () => load(target));
  return button;
}

function terminationUrl(id) {
  return 'offtake-termination.html?id=' + encodeURIComponent(id);
}

function rowActions(row) {
  const id = Number(row.id);
  const draft = row.status === 'Draft';
  const canCancel = draft || ['PendingApproval', 'UnderNegotiation', 'Negotiating'].includes(row.status);
  const action = (type, title, icon, enabled = true) =>
    '<button type="button" data-record="' + id + '" data-action="' + type + '"'
    + (enabled ? '' : ' disabled') + '><span aria-hidden="true">' + icon + '</span>'
    + title + '</button>';
  return '<details class="offtake-row-actions"><summary aria-label="Thao tác cho '
    + esc(row.code) + '">⋯</summary><div>'
    + action('view', 'Xem chi tiết', '◉')
    + action('edit', 'Chỉnh sửa', '✎', draft || row.canEditRevision)
    + action('submit', 'Gửi phê duyệt', '➤', draft)
    + action('pdf', 'Tải xuống PDF', '↓')
    + (canCancel ? action('termination', 'Rút đề xuất', '×')
      : ['Active', 'AwaitingDeposit', 'Terminated'].includes(row.status)
        ? action('termination', row.status === 'Terminated' ? 'Xem yêu cầu chấm dứt' : 'Chấm dứt hợp đồng', '→') : '')
    + '</div></details>';
}

function renderPage(data) {
  page = data.page;
  const start = (page - 1) * data.pageSize;
  byId('tracking-rows').innerHTML = data.items.map((row, i) => '<tr><td>' + (start + i + 1)
    + '</td><td class="offtake-code">' + esc(row.code) + '</td><td>' + esc(row.partner || '—')
    + '</td><td><span class="offtake-cell-product">' + thumbnail(row.imageUrl) + esc(row.product || '—')
    + '</span></td><td>' + esc(row.quantity == null ? '—' : number(row.quantity) + ' ' + (row.unit || ''))
    + '</td><td>' + esc(money(row.value))
    + '</td><td>' + date(row.createdAt)
    + '</td><td>' + dateRange(row.deliveryFrom, row.deliveryTo) + '</td><td>' + badge(row.status)
    + '</td><td class="offtake-action-cell">' + rowActions(row) + '</td></tr>').join('');
  list.hidden = !data.items.length;
  pagination.hidden = !data.total;
  results.textContent = data.total
    ? 'Hiển thị ' + (start + 1) + '–' + (start + data.items.length) + ' trong ' + data.total + ' hồ sơ.'
    : Object.values(query).some(Boolean) ? 'Không tìm thấy hồ sơ phù hợp với bộ lọc.'
      : 'Bạn chưa có hợp đồng Offtake.';
  exportButton.disabled = !data.total;
  const last = Math.max(1, Math.ceil(data.total / data.pageSize));
  const pages = byId('tracking-pages');
  pages.replaceChildren(pageButton('‹', page - 1, false, page === 1));
  for (let index = Math.max(1, page - 2); index <= Math.min(last, page + 2); index++) {
    pages.append(pageButton(String(index), index, page === index));
  }
  pages.append(pageButton('›', page + 1, false, page === last));
}

async function load(target = page) {
  pending?.abort();
  const controller = new AbortController();
  pending = controller;
  exportButton.disabled = true;
  list.hidden = true;
  pagination.hidden = true;
  retry.hidden = true;
  results.textContent = 'Đang tải hồ sơ…';
  try {
    const data = await request(url(target, pageSize.value), { signal: controller.signal });
    if (controller.signal.aborted) return;
    renderStats(data.statusCounts);
    renderStatusOptions(data.statusCounts);
    renderPage(data);
  } catch (error) {
    if (controller.signal.aborted) return;
    results.textContent = 'Không thể tải thông tin theo dõi. Vui lòng thử lại.';
    retry.hidden = false;
  }
}

function renderDetail(id, data) {
  detailContent.innerHTML = detailMarkup(data, buyerDepositText(data));
  renderFulfillment(data);
  contractDetail = data;
  if (data.status === 'Active') void renderSchedule(id);
  if (['Terminated', 'Cancelled'].includes(data.status)) {
    const refunds = document.createElement('section');
    detailContent.append(refunds);
    void showBuyerRefunds(refunds, id);
  }
  confirmDepositButton.hidden = !(data.canConfirmFarmerDeposit && data.confirmationVersion > 0
    && data.confirmationDeposit != null);
  if (!confirmDepositButton.hidden) {
    detailContent.insertAdjacentHTML('beforeend', '<section><h3>Mức cọc do nông dân đề xuất</h3><dl class="offtake-facts">'
      + facts([['Phiên bản cần xác nhận', data.confirmationVersion], ['Tiền cọc', money(data.confirmationDeposit)],
        ['Hạn phản hồi', localTime(data.confirmationDueAtUtc)]])
      + '</dl><p>Mức cọc chính thức do nông dân đề xuất. Nếu chưa đồng ý, hãy gửi lý do để nông dân xem lại và gửi phiên bản mới.</p>'
      + '<div class="offtake-actions"><button type="button" data-return-deposit>'
      + esc(workflow.returnDeposit) + '</button></div></section>');
  }
  terminationLink.hidden = !data.canWithdraw && !data.termination
    && !['Active', 'AwaitingDeposit'].includes(data.status);
  terminationLink.href = terminationUrl(id);
  terminationLink.textContent = data.canWithdraw ? 'Rút đề xuất'
    : data.termination ? 'Xem yêu cầu chấm dứt' : 'Chấm dứt hợp đồng';
  const awaitingDeposit = !data.depositConfirmed && data.status === 'AwaitingDeposit' && data.deposit > 0;
  depositButton.hidden = !awaitingDeposit || data.depositOverdue;
  byId('close-rejected-proposal').hidden = data.status !== 'Rejected';
  notice(depositNotice, data.depositConfirmed
    ? 'Đặt cọc thành công. Hệ thống đã xác nhận nhận đủ tiền cọc.'
    : data.depositOverdue ? 'Đã quá hạn đặt cọc ngày ' + date(data.depositDue)
    : awaitingDeposit && data.depositDue ? 'Vui lòng đặt cọc chậm nhất ngày ' + date(data.depositDue)
    : awaitingDeposit ? 'Đang chờ hệ thống xác nhận nhận đủ tiền cọc…' : '');
  const paidInvoices = data.invoices.filter(invoice => invoice.status === 'Paid' && invoice.number.startsWith('OFT-INV-'));
  notice(invoiceNotice, paidInvoices.length
    ? 'Thanh toán hóa đơn thành công. Đã thanh toán đủ ' + paidInvoices.map(invoice => invoice.number).join(', ') + '.' : '');
  downloadButton.hidden = false;
  editRevisionLink.hidden = !data.canEditRevision;
  if (data.canEditRevision) editRevisionLink.href = 'offtake-proposal.html?edit=' + id;
  return awaitingDeposit || data.invoices.some(invoice => invoice.canPay);
}

async function renderSchedule(id) {
  const panel = document.createElement('section');
  detailContent.append(panel);
  try {
    const rows = await request(path + '/' + id + '/schedule-proposals');
    if (!rows.length) return;
    panel.innerHTML = '<h3>Đề nghị đổi lịch giao</h3>' + rows.map(row =>
      '<div><p>' + esc(date(row.date)) + ' · ' + esc(number(row.quantity))
      + ' · ' + esc(row.reason) + ' · ' + esc(workflow.scheduleStatus[row.status]) + '</p>'
      + (row.decision ? '<p>' + esc(row.decision.reason) + '</p>' : '')
      + (row.status === 'Pending' ? '<p><button type="button" data-schedule="' + esc(row.id)
        + '" data-approve="true">' + esc(workflow.approveSchedule)
        + '</button> <button type="button" data-schedule="' + esc(row.id)
        + '" data-approve="false">' + esc(workflow.rejectSchedule) + '</button></p>' : '')
      + '</div>').join('');
  } catch (error) {
    if (panel.isConnected) notice(pdfNotice, error.message, true);
  }
}

function openReasonForm(button) {
  byId('contract-reason-form')?.remove();
  const returning = button.hasAttribute('data-return-deposit');
  const approve = button.dataset.approve === 'true';
  const title = returning ? workflow.returnDeposit : approve ? workflow.approveSchedule : workflow.rejectSchedule;
  const min = returning ? 20 : 1;
  const anchor = button.closest('section, div') ?? button;
  anchor.insertAdjacentHTML('afterend', '<form id="contract-reason-form" novalidate><h3>' + esc(title) + '</h3>'
    + '<label>' + esc(returning ? 'Lý do đề nghị xem lại mức cọc (20–500 ký tự)' : 'Lý do quyết định lịch giao (tối đa 500 ký tự)')
    + ' <textarea name="reason" rows="3" minlength="' + min + '" maxlength="500" required></textarea></label>'
    + '<p class="offtake-notice" data-reason-count>0/500</p>'
    + '<p id="contract-reason-notice" role="alert" class="offtake-notice" hidden></p><div class="offtake-actions">'
    + '<button type="button" data-cancel-reason>Hủy</button><button type="submit" class="primary">'
    + esc(returning ? 'Gửi đề nghị' : 'Xác nhận') + '</button></div></form>');
  const form = byId('contract-reason-form');
  const field = form.elements.reason;
  field.addEventListener('input', () => {
    form.querySelector('[data-reason-count]').textContent = field.value.trim().length + '/500';
  });
  form.querySelector('[data-cancel-reason]').addEventListener('click', () => form.remove());
  form.addEventListener('submit', event => {
    event.preventDefault();
    const reason = field.value.trim();
    if (reason.length < min || reason.length > 500) {
      notice(byId('contract-reason-notice'), returning
        ? 'Lý do phải từ 20 đến 500 ký tự.' : 'Nhập lý do, tối đa 500 ký tự.', true);
      field.focus();
      return;
    }
    void decideContractAction(button, reason, form.querySelector('[type=submit]'));
  });
  field.focus();
}

async function decideContractAction(button, reason, submit) {
  const id = detailId;
  const returning = button.hasAttribute('data-return-deposit');
  if (submit.disabled) return;
  submit.disabled = true;
  button.disabled = true;
  const suffix = returning ? '/farmer-deposit/return'
    : '/schedule-proposals/' + encodeURIComponent(button.dataset.schedule) + '/decision';
  try {
    const result = await request(path + '/' + id + suffix, { method: 'POST', body: returning
      ? { version: contractDetail.confirmationVersion, reason }
      : { approve: button.dataset.approve === 'true', reason } });
    if (detailId === id && dialog.open) {
      await openDetail(id);
      notice(pdfNotice, result.message);
    }
  } catch (error) {
    const formNotice = byId('contract-reason-notice');
    if (detailId === id) notice(formNotice ?? pdfNotice, error.message, true);
  } finally {
    button.disabled = false;
    submit.disabled = false;
  }
}

async function openDetail(id, download = false) {
  pendingDetail?.abort();
  clearTimeout(paymentTimer);
  stopTransfer();
  const controller = new AbortController();
  pendingDetail = controller;
  contractDetail = null;
  detailId = id;
  terminationLink.hidden = true;
  depositButton.hidden = true;
  confirmDepositButton.hidden = true;
  depositButton.disabled = false;
  depositPanel.hidden = true;
  byId('tracking-deposit-qr').removeAttribute('src');
  downloadButton.hidden = true;
  notice(depositNotice, '');
  notice(invoiceNotice, '');
  notice(pdfNotice, '');
  byId('close-rejected-proposal').hidden = true;
  editRevisionLink.hidden = true;
  detailContent.innerHTML = '<p role="status">Đang tải chi tiết…</p>';
  if (!dialog.open) dialog.showModal();
  try {
    const data = await request(path + '/' + id, { signal: controller.signal });
    if (controller.signal.aborted) return;
    if (renderDetail(id, data)) watchPayments(id, controller.signal);
    if (download) await downloadPdf();
  } catch (error) {
    if (controller.signal.aborted) return;
    if (error.status === 404) {
      dialog.close();
      notice(byId('tracking-notice'), 'Hồ sơ không còn khả dụng.', true);
      load();
      return;
    }
    detailContent.innerHTML = '<p role="alert">Không thể tải chi tiết. Vui lòng thử lại.</p>'
      + '<button type="button" id="detail-retry">Thử lại</button>';
    byId('detail-retry').addEventListener('click', () => openDetail(id, download));
  }
}

function renderFulfillment(data) {
  const blocks = [];
  if (data.status === 'Active') {
    for (const milestone of data.milestones.filter(m => m.delivered > 0 && m.accepted < m.quantity && m.status !== 'Delivered')) {
      blocks.push('<p class="offtake-note">' + esc(milestone.title
        + ' · Còn thiếu theo nghiệm thu: ' + number(milestone.quantity - milestone.accepted)) + '</p>');
    }
  }
  if (data.production?.length || data.deliveryEvents?.length) {
    blocks.push('<section><h3>Tiến độ sản xuất</h3>' + (data.production ?? []).map(season =>
      '<h4>' + esc(season.product + ' · ' + season.season) + '</h4><dl class="offtake-facts">' + facts([
        ['Trạng thái', statusName(season.status)], ['Dự kiến thu hoạch', date(season.estimatedHarvest)],
        ['Thu hoạch thực tế', date(season.actualHarvest)], ['Sản lượng đã thu hoạch', number(season.harvested) + ' ' + season.unit],
      ]) + '</dl>' + (season.behindSchedule ? '<p class="offtake-note">Mùa vụ đã quá ngày dự kiến thu hoạch.</p>' : '')
      + season.logs.map(log => '<p>' + esc(date(log.date) + ' · ' + log.activity + (log.description ? ' · ' + log.description : '')) + '</p>').join('')
    ).join('') + (data.deliveryEvents ?? []).map(event => '<p class="offtake-note">' + esc(
      'Báo chậm hoặc thiếu hàng · ' + date(event.at) + ' · ' + (event.reason ?? '')
      + (event.proposedDate ? ' · Đề xuất giao ' + number(event.quantity) + ' ngày ' + date(event.proposedDate) : '')
    ) + '</p>').join('') + '</section>');
  }
  for (const shipment of data.shipments ?? []) {
    if (!shipment.items?.length) continue;
    blocks.push('<section><h3>Lô giao #' + esc(shipment.id) + '</h3>'
      + shipment.items.map(item => '<dl class="offtake-facts">' + facts([
        ['Sản phẩm', item.product], ['Mã lô', item.batch], ['Đã giao', number(item.shipped) + ' ' + item.unit],
        ['Thực nhận', item.received == null ? '—' : number(item.received) + ' ' + item.unit],
        ['Chấp nhận', item.accepted == null ? '—' : number(item.accepted) + ' ' + item.unit],
        ['Phẩm cấp', item.grade], ['Kiểm nhận', statusName(item.status)],
      ]) + '</dl>').join('')
      + (shipment.canInspect ? '<button type="button" data-inspect="' + esc(shipment.id) + '">Kiểm nhận lô giao</button>' : '')
      + '</section>');
  }
  if (data.discrepancies?.length) {
    blocks.push('<section><h3>Tranh chấp giao hàng</h3>' + data.discrepancies.map(ticket =>
      '<h4>Hồ sơ DSP-' + esc(ticket.id) + '</h4><dl class="offtake-facts">' + facts([
        ['Trạng thái', disputeStatus(ticket.displayStatus ?? ticket.status)], ['Lý do ghi nhận', ticket.description],
        [ticket.decidedAt ? 'Căn cứ quyết định' : 'Ghi chú xử lý', ticket.resolution],
        ...(ticket.decidedAt ? [['Bên có lỗi', faultName(ticket.faultParty)], ['Thời điểm quyết định', localTime(ticket.decidedAt)]] : []),
      ]) + '</dl>'
      + (ticket.requests ?? []).map(item => '<p>' + esc('Yêu cầu bổ sung cho ' + partyName(item.party) + ': ' + (item.note ?? '')
        + (item.dueAt ? ' · Hạn ' + localTime(item.dueAt) : '') + ' · ' + requestStatus(item.status)) + '</p>').join('') + ticket.replies.map(reply => '<dl class="offtake-facts">' + facts([
        ['Nông dân phản hồi', date(reply.at)], ['Lô số', reply.shipmentItemId], ['Giải trình', reply.reason],
        ['Phương án đề xuất', reply.resolution], ['Số lượng đề xuất', reply.quantity == null ? '—' : number(reply.quantity)],
      ]) + '</dl>').join('') + ticket.evidence.map(evidence => '<button type="button" data-evidence="'
        + esc(evidence.id) + '">Xem bằng chứng #' + esc(evidence.id)
        + (evidence.fromBuyer ? ' của bên mua' : ' của nông dân') + '</button>').join(' ')
      + (ticket.status === 'Open' && data.status === 'Active'
        ? '<form class="offtake-actions" data-discrepancy="' + esc(ticket.id) + '">'
          + (ticket.replies.length ? '<label><input type="checkbox" name="settleWithinTolerance"> Chốt nếu tổng lượng chấp nhận nằm trong dung sai ±5%</label>'
            + '<button type="submit" value="accept">Chốt theo phản hồi của nông dân</button>' : '')
          + '<label>Lý do chuyển xem xét <input name="reason" maxlength="500"></label>'
          + '<button type="submit" value="review">Chuyển hỗ trợ xem xét</button></form>' : '')
      + ((ticket.displayStatus ?? ticket.status) !== 'Resolved'
        ? '<form class="offtake-actions" data-dispute-evidence="' + esc(ticket.id) + '">'
          + '<label>Giải trình gửi Customer Support <textarea name="note" minlength="15" maxlength="2000" required></textarea></label>'
          + '<label>Tệp bằng chứng (1–5 tệp JPG, PNG, PDF) <input type="file" name="files" multiple required accept=".jpg,.jpeg,.png,.pdf"></label>'
          + '<button type="submit">Gửi giải trình và bằng chứng</button></form>' : '')
    ).join('') + '</section>');
  }
  for (const invoice of (data.invoices ?? []).filter(item => item.canPay)) {
    blocks.push('<p><button type="button" data-pay-invoice="' + esc(invoice.milestoneId)
      + '">Thanh toán hóa đơn ' + esc(invoice.number) + '</button></p>');
  }
  detailContent.insertAdjacentHTML('beforeend', blocks.join(''));
}

function openInspection(shipment) {
  const previous = byId('delivery-inspection');
  previous?.remove();
  detailContent.insertAdjacentHTML('beforeend', '<form id="delivery-inspection">'
    + '<h3>Kiểm nhận lô giao #' + esc(shipment.id) + '</h3>'
    + shipment.items.map(item => '<fieldset class="offtake-article-input"><legend>' + esc(item.batch + ' · ' + item.product)
      + '</legend><div class="offtake-fields"><label>Thực nhận (' + esc(item.unit) + ') <input name="received" type="number" min="0" max="'
      + esc(item.shipped) + '" step="0.001" value="' + esc(item.shipped) + '" required></label>'
      + '<label>Chấp nhận (' + esc(item.unit) + ') <input name="accepted" type="number" min="0" max="'
      + esc(item.shipped) + '" step="0.001" value="' + esc(item.shipped) + '" required></label>'
      + '<label>Phẩm cấp thực tế <input name="grade" maxlength="255" required></label></div></fieldset>').join('')
    + '<label>Lý do chênh lệch <textarea name="reason" rows="3" maxlength="500"></textarea></label>'
    + '<label>Bằng chứng chênh lệch (JPG, PNG, PDF) <input name="evidence" type="file" multiple accept=".jpg,.jpeg,.png,.pdf"></label>'
    + '<label><input type="checkbox" name="settleWithinTolerance"> Chốt nếu tổng lượng chấp nhận nằm trong dung sai ±5%</label>'
    + '<p id="delivery-inspection-notice" role="status" class="offtake-notice" hidden></p><div class="offtake-actions">'
    + '<button type="button" data-cancel-inspection>Quay lại</button><button type="submit" class="primary">Lưu kiểm nhận</button></div></form>');
  const form = byId('delivery-inspection');
  form.querySelector('input').focus();
  form.addEventListener('submit', event => {
    event.preventDefault();
    saveInspection(form, shipment);
  });
}

async function saveInspection(form, shipment) {
  const submit = form.querySelector('[type=submit]');
  if (submit.disabled) return;
  const values = new FormData(form);
  const received = values.getAll('received');
  const accepted = values.getAll('accepted');
  const grades = values.getAll('grade');
  const items = shipment.items.map((item, i) => ({
    itemId: item.id, received: Number(received[i]), accepted: Number(accepted[i]), grade: grades[i].trim(),
  }));
  const reason = values.get('reason').trim();
  const files = [...form.elements.namedItem('evidence').files];
  const output = byId('delivery-inspection-notice');
  if (items.some(item => item.accepted > item.received || !item.grade)) {
    notice(output, 'Nhập phẩm cấp và số lượng chấp nhận không vượt quá số lượng thực nhận.', true);
    return;
  }
  if ((reason || items.some((item, i) => item.accepted < shipment.items[i].shipped)) && (!reason || !files.length)) {
    notice(output, 'Vui lòng nhập lý do và đính kèm bằng chứng chênh lệch.', true);
    return;
  }
  if (files.length > 5 || files.some(file => file.size > 5 * 1024 * 1024)) {
    notice(output, 'Chọn tối đa 5 tệp, mỗi tệp tối đa 5 MB.', true);
    return;
  }
  const id = detailId;
  const { signal } = pendingDetail;
  submit.disabled = true;
  notice(output, 'Đang lưu kiểm nhận…');
  try {
    const evidence = [];
    for (const file of files) {
      const body = new FormData();
      body.append('file', file);
      evidence.push((await request(path + '/' + id + '/evidence', { method: 'POST', body, signal })).url);
    }
    const result = await request(path + '/' + id + '/shipments/' + shipment.id + '/inspection', {
      method: 'POST', body: { items, reason, evidence, settleWithinTolerance: values.has('settleWithinTolerance') }, signal,
    });
    if (signal.aborted) return;
    await openDetail(id);
    if (detailId === id && dialog.open) notice(pdfNotice, result.ticketId
      ? 'Đã gửi chênh lệch cho nông dân phản hồi.' : 'Đã lưu kết quả kiểm nhận.');
    load();
  } catch (error) {
    if (!signal.aborted) notice(output, error.message, true);
  } finally {
    submit.disabled = false;
  }
}

async function viewEvidence(id) {
  try {
    const response = await fetch(CONFIG.API_BASE_URL + path + '/' + detailId + '/evidence/' + id, {
      headers: { Authorization: 'Bearer ' + Auth.getAccessToken() }, signal: pendingDetail.signal,
    });
    if (!response.ok) throw new Error('Không thể mở bằng chứng.');
    const file = await response.blob();
    const url = URL.createObjectURL(file);
    const link = document.createElement('a');
    link.href = url;
    link.download = 'bang-chung-' + id + ({ 'application/pdf': '.pdf', 'image/png': '.png', 'image/jpeg': '.jpg' }[file.type] ?? '');
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  } catch (error) {
    if (error.name !== 'AbortError') notice(pdfNotice, error.message, true);
  }
}

function stopTransfer() {
  pendingTransfer?.abort();
}

function watchPayments(id, signal) {
  paymentTimer = setTimeout(async () => {
    if (signal.aborted || !dialog.open) return;
    try {
      const detail = await request(path + '/' + id, { signal });
      if (signal.aborted || !dialog.open) return;
      const invoiceChanged = contractDetail.invoices.some(invoice => invoice.canPay
        && !detail.invoices.some(next => next.number === invoice.number && next.canPay && next.status === invoice.status));
      if (detail.depositOverdue !== contractDetail.depositOverdue || detail.depositConfirmed !== contractDetail.depositConfirmed || detail.status !== contractDetail.status || invoiceChanged) {
        stopTransfer();
        depositPanel.hidden = true;
        byId('tracking-deposit-qr').removeAttribute('src');
        notice(pdfNotice, '');
        const stillPending = renderDetail(id, detail);
        load();
        if (!stillPending) return;
      }
    } catch (error) {
      if (signal.aborted || !dialog.open) return;
      if ([401, 403, 404].includes(error.status)) {
        notice(contractDetail.status === 'AwaitingDeposit' ? depositNotice : invoiceNotice, error.message, true);
        return;
      }
    }
    watchPayments(id, signal);
  }, 2000);
}

async function showTransfer(button, endpoint, deposit) {
  if (button.disabled) return;
  stopTransfer();
  const controller = new AbortController();
  pendingTransfer = controller;
  const id = detailId;
  button.disabled = true;
  depositPanel.hidden = true;
  notice(pdfNotice, 'Đang tải thông tin chuyển khoản…');
  try {
    const data = await request(path + '/' + id + endpoint, { method: deposit ? 'POST' : 'GET', signal: controller.signal });
    if (controller.signal.aborted) return;
    byId('tracking-deposit-title').textContent = deposit ? 'Chuyển khoản đặt cọc' : 'Chuyển khoản thanh toán hóa đơn';
    byId('tracking-deposit-bank').innerHTML = facts([
      [deposit ? 'Số tiền cọc còn lại' : 'Số tiền còn phải trả', money(data.amount)], ['Ngân hàng', data.bankName],
      ['Chủ tài khoản', data.accountName], ['Số tài khoản', data.accountNumber],
      ['Nội dung chuyển khoản', data.reference],
    ]);
    byId('tracking-deposit-qr').src = data.qrUrl;
    depositPanel.hidden = false;
    depositPanel.scrollIntoView({ block: 'nearest' });
    notice(pdfNotice, deposit ? '' : 'Đang chờ hệ thống xác nhận thanh toán hóa đơn…');
  } catch (error) {
    if (!controller.signal.aborted) notice(pdfNotice, error.message, true);
  } finally {
    button.disabled = false;
  }
}

async function downloadPdf() {
  const detail = contractDetail;
  if (!detail) return;
  downloadButton.disabled = true;
  notice(pdfNotice, 'Đang tạo tệp PDF…');
  try {
    const buyer = hasBuyerParty(detail.document?.buyer) ? detail.document.buyer : await loadBuyerParty();
    if (!hasBuyerParty(buyer)) {
      notice(pdfNotice, 'Vui lòng bổ sung thông tin Bên B trong hồ sơ doanh nghiệp trước khi tải PDF.', true);
      return;
    }
    const { downloadOfftakePdf } = await import('./offtake-pdf.js');
    await downloadOfftakePdf({ ...detail, document: { ...detail.document, buyer } });
    notice(pdfNotice, '');
  } catch {
    notice(pdfNotice, 'Không thể tải tệp PDF. Vui lòng thử lại.', true);
  } finally {
    downloadButton.disabled = false;
  }
}

function csvField(value) {
  const text = String(value ?? '');
  const safe = /^[\s]*[=+@-]/.test(text) || /^[\t\r\n]/.test(text) ? "'" + text : text;
  return '"' + safe.replaceAll('"', '""') + '"';
}

async function exportList() {
  exportButton.disabled = true;
  const activeFilters = { ...query };
  const lines = [['Mã hợp đồng', 'Đối tác', 'Sản phẩm',
    'Khối lượng', 'Đơn vị', 'Giá trị VND', 'Ngày tạo', 'Giao hàng', 'Trạng thái']];
  try {
    let pages = 1;
    for (let index = 1; index <= pages; index++) {
      const data = await request(url(index, 100, activeFilters));
      if (data.page !== index) break;
      pages = Math.ceil(data.total / 100);
      lines.push(...data.items.map(row => [row.code, row.partner, row.product, row.quantity,
        row.unit, row.value, date(row.createdAt), dateRange(row.deliveryFrom, row.deliveryTo),
        statusName(row.status)]));
    }
    const csv = '\uFEFF' + lines.map(line => line.map(csvField).join(',')).join('\r\n');
    const href = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = href;
    link.download = 'hop-dong-offtake.csv';
    link.click();
    setTimeout(() => URL.revokeObjectURL(href), 1000);
  } catch {
    notice(byId('tracking-notice'), 'Không thể xuất danh sách. Vui lòng thử lại.', true);
  } finally {
    exportButton.disabled = list.hidden;
  }
}

if (Auth.requireAuth('WholesaleBuyer')) {
  renderStatusOptions();
  byId('close-rejected-proposal').addEventListener('click', async event => {
    const button = event.currentTarget;
    const id = detailId;
    button.disabled = true;
    try {
      await request(path + '/' + id + '/versions/' + contractDetail.version + '/close', { method: 'POST' });
      if (detailId === id && dialog.open) await openDetail(id);
      await load(page);
    } catch (error) {
      if (detailId === id) notice(pdfNotice, error.message, true);
    } finally { button.disabled = false; }
  });
  depositButton.addEventListener('click', () => showTransfer(depositButton, '/deposit', true));
  confirmDepositButton.addEventListener('click', async () => {
    const id = detailId;
    const proposal = contractDetail;
    if (!proposal?.canConfirmFarmerDeposit || confirmDepositButton.disabled) return;
    const { confirmationVersion, confirmationDeposit } = proposal;
    if (!window.confirm('Xác nhận phiên bản ' + confirmationVersion + ' với mức cọc ' + money(confirmationDeposit) + '?')) return;
    const { signal } = pendingDetail;
    confirmDepositButton.disabled = true;
    try {
      await request(path + '/' + id + '/versions/' + confirmationVersion + '/farmer-deposit/confirm',
        { method: 'POST', signal });
      if (!signal.aborted) {
        await openDetail(id);
        await load();
      }
    } catch (error) {
      if (!signal.aborted) notice(pdfNotice, error.message, true);
    } finally {
      confirmDepositButton.disabled = false;
    }
  });
  detailContent.addEventListener('click', event => {
    const button = event.target.closest('button');
    if (button?.dataset.schedule || button?.hasAttribute('data-return-deposit')) {
      openReasonForm(button);
      return;
    }
    if (button?.dataset.inspect) {
      const shipment = contractDetail?.shipments.find(item => String(item.id) === button.dataset.inspect && item.canInspect);
      if (shipment) openInspection(shipment);
    }
    if (button?.dataset.evidence) viewEvidence(button.dataset.evidence);
    if (button?.dataset.payInvoice) showTransfer(button, '/milestones/' + button.dataset.payInvoice + '/payment', false);
    if (button?.hasAttribute('data-cancel-inspection')) byId('delivery-inspection')?.remove();
  });
  detailContent.addEventListener('submit', async event => {
    const form = event.target;
    if (form.dataset.disputeEvidence) {
      event.preventDefault();
      await submitDisputeEvidence(form);
      return;
    }
    if (!form.dataset.discrepancy) return;
    event.preventDefault();
    const ticket = contractDetail.discrepancies.find(item => String(item.id) === form.dataset.discrepancy);
    const shipment = contractDetail.shipments.find(item => item.sellerOrderId === ticket?.sellerOrderId
      && item.items.some(line => line.status === 'Disputed'));
    const accept = event.submitter?.value === 'accept';
    const reason = new FormData(form).get('reason').trim();
    if (!shipment || (!accept && !reason)) {
      notice(pdfNotice, 'Vui lòng nhập lý do chuyển xem xét.', true);
      return;
    }
    const buttons = form.querySelectorAll('button');
    buttons.forEach(button => { button.disabled = true; });
    const id = detailId;
    const { signal } = pendingDetail;
    try {
      await request(path + '/' + id + '/shipments/' + shipment.id + '/discrepancies/' + ticket.id + '/decision', {
        method: 'POST', body: { accept, reason, replyAt: ticket.replies[0]?.at,
          settleWithinTolerance: form.elements.settleWithinTolerance?.checked === true }, signal,
      });
      if (!signal.aborted) await openDetail(id);
    } catch (error) {
      if (!signal.aborted) notice(pdfNotice, error.message, true);
    } finally {
      buttons.forEach(button => { button.disabled = false; });
    }
  });
  filters.addEventListener('submit', event => {
    event.preventDefault();
    const nextFilters = Object.fromEntries(new FormData(filters));
    notice(byId('tracking-notice'), '');
    if (nextFilters.from && nextFilters.to && nextFilters.from > nextFilters.to) {
      notice(byId('tracking-notice'), 'Ngày bắt đầu phải trước hoặc bằng ngày kết thúc.', true);
      return;
    }
    query = nextFilters;
    load(1);
  });
  pageSize.addEventListener('change', () => load(1));
  retry.addEventListener('click', () => load());
  exportButton.addEventListener('click', exportList);
  downloadButton.addEventListener('click', downloadPdf);
  dialog.addEventListener('close', () => {
    pendingDetail?.abort();
    clearTimeout(paymentTimer);
    stopTransfer();
  });
  list.addEventListener('click', event => {
    const button = event.target.closest('[data-record]');
    if (!button || button.disabled) return;
    const actions = button.closest('details');
    const { action, record } = button.dataset;
    actions.open = false;
    actions.querySelector('summary').focus();
    if (action === 'edit' || action === 'submit') {
      location.href = 'offtake-proposal.html?edit=' + record + (action === 'submit' ? '&review=1' : '');
    } else if (action === 'termination') {
      location.href = terminationUrl(record);
    } else {
      openDetail(record, action === 'pdf');
    }
  });
  load(1);
  if (params.has('saved')) notice(byId('tracking-notice'), 'Đã lưu bản nháp hợp đồng.');
  const id = params.get('resent') || params.get('submitted') || params.get('record');
  if (id && /^\d+$/.test(id)) {
    if (params.has('resent')) notice(byId('tracking-notice'), 'Đã gửi lại đề xuất để nông dân xác nhận.');
    if (params.has('submitted')) notice(byId('tracking-notice'), 'Đã gửi đề xuất cho nhà cung cấp.');
    openDetail(id);
  }
}
