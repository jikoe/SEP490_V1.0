import { esc, localTime, money, request } from './page-ui.js';
import { offtakeWorkflowMessages as workflow } from '../messages/offtake-workflows.js';
import { showBuyerRefunds } from './offtake-workflow-panels.js';
import { badge, buyerDepositText, byId, date, dateRange, detailMarkup, facts, hasBuyerParty, loadBuyerParty, notice, number, statusName, thumbnail } from './offtake-ui.js';


const params = new URLSearchParams(location.search);
const path = '/b2b/contracts';
const disputeStatus = value => workflow.caseStatus[value] ?? statusName(value);
const partyName = value => workflow.party[value] ?? "—";
const shortText = (value, size = 80) => !value ? '' : value.length > size ? value.slice(0, size - 1) + '…' : value;
const percent = value => value == null ? '—' : Number(value).toLocaleString('vi-VN') + '%';
const detailTabs = [['overview', 'Tổng quan & Điều khoản'], ['delivery', 'Giao nhận & Kiểm lô'],
  ['disputes', 'Khiếu nại giao hàng'], ['payment', 'Thanh toán & Đặt cọc']];
let activeTab = 'overview';
const tabPanel = name => byId('detail-tab-' + name);

// UC-WB-07: either party adds a message (files optional) to the shared DSP case.
async function submitDisputeMessage(form, submitter) {
  const values = new FormData(form);
  const note = String(values.get('note') ?? '').trim();
  const files = Array.from(form.elements.files.files ?? []);
  const referral = submitter?.value === "refer";
  const requestId = form.dataset.evidenceRequest;
  const existingEvidenceIds = referral ? values.getAll("existingEvidence").map(Number) : [];
  const output = form.querySelector('[role=alert]');
  if (!note || note.length > 500) {
    notice(output, workflow.invalidBuyerMessage, true);
    return;
  }
  if (files.length + existingEvidenceIds.length > 5 || files.some(file => file.size > 5 * 1024 * 1024)) {
    notice(output, workflow.invalidCaseFiles, true);
    return;
  }
  if (referral && files.length + existingEvidenceIds.length === 0) {
    notice(output, workflow.invalidReferralEvidence, true);
    return;
  }
  if (requestId && files.length === 0) {
    notice(output, workflow.supplementRequired, true);
    return;
  }
  if (referral && !window.confirm(workflow.confirmReferral)) return;
  const id = detailId;
  const ticketId = form.dataset.disputeMessage;
  const { signal } = pendingDetail;
  const buttons = [...form.querySelectorAll('button[type="submit"]')];
  buttons.forEach(button => { button.disabled = true; });
  try {
    const evidence = [];
    for (const file of files) {
      const body = new FormData();
      body.append('file', file);
      evidence.push((await request(path + '/' + id + '/evidence', { method: 'POST', body, signal })).url);
    }
    const result = await request(referral ? '/offtake/disputes/referrals' : '/offtake/disputes/' + ticketId + '/evidence',
      { method: 'POST', body: referral
        ? { note, evidence, existingEvidenceIds, contractId:Number(id), shipmentId:Number(form.dataset.shipment) }
        : { note, evidence, requestId: requestId ? Number(requestId) : undefined }, signal });
    if (!signal.aborted) {
      await openDetail(id, false, { dispute: result.id ?? ticketId });
      notice(pdfNotice, result.message, false);
    }
  } catch (error) {
    if (!signal.aborted) notice(output, error.message, true);
  } finally {
    buttons.forEach(button => { button.disabled = false; });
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
  const canCancel = draft || ['PendingApproval', 'UnderNegotiation', 'Negotiating', 'AwaitingDeposit'].includes(row.status);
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
    + (canCancel ? action('termination', 'Hủy hợp đồng', '×')
      : ['Active', 'Terminated'].includes(row.status)
        ? action('termination', row.status === 'Terminated' ? 'Xem thông tin chấm dứt' : 'Chấm dứt hợp đồng', '→') : '')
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

// UC-WB-05/07: the contract detail is split into four tabs. detailMarkup is shared with the Farmer screen, so its
// sections are moved into the tabs here instead of changing the shared markup.
function renderTabs(data) {
  const source = document.createElement('div');
  source.innerHTML = detailMarkup(data, buyerDepositText(data));
  const header = document.createElement('div');
  const panels = Object.fromEntries(detailTabs.map(([name]) => [name, []]));
  for (const node of [...source.children]) {
    const title = node.matches('section') ? node.querySelector('h3')?.textContent : null;
    if (title == null) header.append(node);
    else (['Mốc giao hàng', 'Thông tin vận chuyển'].includes(title) ? panels.delivery
      : title === 'Hóa đơn' ? panels.payment : panels.overview).push(node);
  }
  if (data.remainingResubmissions != null && ['Draft', 'PendingApproval', 'Negotiating', 'UnderNegotiation', 'Rejected'].includes(data.status)) {
    header.querySelector('dl')?.insertAdjacentHTML('beforeend', facts([
      ...(data.awaitingTermsParty ? [['Bên cần phản hồi', data.awaitingTermsParty === 'Farmer' ? 'Nông dân' : 'Doanh nghiệp']] : []),
      ['Lượt gửi lại còn lại', data.remainingResubmissions],
    ]));
  }
  if (data.goodsValue != null || data.depositRevisionReason) {
    header.querySelector('dl')?.insertAdjacentHTML('beforeend', facts([
      ...(data.goodsValue != null ? [['Tổng giá trị hàng hóa', money(data.goodsValue)], ['Tỷ lệ cọc trên giá trị hàng', percent(data.depositRate)]] : []),
      ...(data.depositRevisionReason ? [['Lý do phản hồi cọc của nông dân', data.depositRevisionReason]] : []),
    ]));
  }
  const disputes = data.discrepancies?.length ?? 0;
  detailContent.replaceChildren(header);
  detailContent.insertAdjacentHTML('beforeend', '<div class="offtake-tabs" role="tablist" aria-label="Nội dung hợp đồng">'
    + detailTabs.map(([name, label]) => '<button type="button" role="tab" id="detail-tab-button-' + name
      + '" aria-controls="detail-tab-' + name + '" data-detail-tab="' + name + '">'
      + esc(label + (name === 'disputes' && disputes ? ' (' + disputes + ')' : '')) + '</button>').join('')
    + '</div>' + detailTabs.map(([name]) => '<div role="tabpanel" class="offtake-tab-panel" id="detail-tab-' + name
      + '" aria-labelledby="detail-tab-button-' + name + '" tabindex="0"></div>').join('')
    + '<section id="detail-subview" class="offtake-subview" tabindex="-1" hidden></section>');
  for (const [name, nodes] of Object.entries(panels)) tabPanel(name).append(...nodes);
  selectTab(activeTab);
}

function selectTab(name) {
  closeSubview();
  activeTab = name;
  for (const [tab] of detailTabs) {
    const selected = tab === name;
    const button = byId('detail-tab-button-' + tab);
    button?.setAttribute('aria-selected', String(selected));
    button?.setAttribute('tabindex', selected ? '0' : '-1');
    if (tabPanel(tab)) tabPanel(tab).hidden = !selected;
  }
}

// Inspection and DSP detail open as their own panel in place of the tabs.
function openSubview(html) {
  const view = byId('detail-subview');
  detailContent.querySelector('[role=tablist]').hidden = true;
  detailTabs.forEach(([tab]) => { tabPanel(tab).hidden = true; });
  const back = detailTabs.find(([tab]) => tab === activeTab)?.[1] ?? '';
  view.innerHTML = '<button type="button" data-close-subview>‹ Quay lại ' + esc(back) + '</button>' + html;
  view.hidden = false;
  view.focus();
  return view;
}

function closeSubview() {
  const view = byId('detail-subview');
  if (!view || view.hidden) return;
  view.hidden = true;
  view.replaceChildren();
  detailContent.querySelector('[role=tablist]').hidden = false;
  tabPanel(activeTab).hidden = false;
}

function renderDetail(id, data, focus = {}) {
  contractDetail = data;
  if (focus.dispute) activeTab = 'disputes';
  else if (focus.tab) activeTab = focus.tab;
  renderTabs(data);
  renderFulfillment(data);
  if (['Active', 'Completed', 'Terminated'].includes(data.status)) void renderSchedule(id, data);
  if (['Active', 'Completed', 'Terminated', 'Cancelled'].includes(data.status)) {
    const refunds = document.createElement('section');
    tabPanel('payment').append(refunds);
    void showBuyerRefunds(refunds, id);
  }
  confirmDepositButton.hidden = !(data.canConfirmFarmerDeposit && data.confirmationVersion > 0
    && data.confirmationDeposit != null);
  if (!confirmDepositButton.hidden) {
    const rate = data.confirmationDepositRate;
    tabPanel('payment').insertAdjacentHTML('afterbegin', '<section><h3>Mức cọc do nông dân đề xuất</h3><dl class="offtake-facts">'
      + facts([['Phiên bản cần xác nhận', data.confirmationVersion], ['Tiền cọc', money(data.confirmationDeposit)],
        ['Tổng giá trị hàng hóa', money(data.confirmationGoodsValue)], ['Tỷ lệ cọc trên giá trị hàng', percent(rate)],
        ...(data.confirmationDepositReason ? [['Lý do phản hồi của nông dân', data.confirmationDepositReason]] : []),
        ['Hạn phản hồi', localTime(data.confirmationDueAtUtc)],
        ['Thời hạn thanh toán cọc sau xác nhận', data.depositWindowDays + ' ngày làm việc']])
      + '</dl>' + (rate != null && (rate < 10 || rate > 80)
        ? '<p class="offtake-note">Mức cọc phải từ 10% đến 80% tổng giá trị hàng hóa. Hãy đề nghị nông dân xem lại mức cọc.</p>' : '')
      + '<p>Mức cọc chính thức do nông dân đề xuất. Nếu chưa đồng ý, hãy gửi lý do để nông dân xem lại và gửi phiên bản mới.</p>'
      + '<div class="offtake-actions"><button type="button" data-return-deposit>'
      + esc(workflow.returnDeposit) + '</button></div></section>');
  }
  terminationLink.hidden = !data.canWithdraw && !data.termination
    && !['Active', 'AwaitingDeposit'].includes(data.status);
  terminationLink.href = terminationUrl(id);
  terminationLink.textContent = data.canWithdraw ? 'Hủy hợp đồng'
    : data.status === 'Active' ? 'Chấm dứt hợp đồng' : 'Xem thông tin chấm dứt';
  const awaitingDeposit = !data.depositConfirmed && data.status === 'AwaitingDeposit' && data.deposit > 0;
  depositButton.hidden = !awaitingDeposit || data.depositOverdue;
  byId('close-rejected-proposal').hidden = data.status !== 'Rejected';
  notice(depositNotice, data.status === 'Expired' ? 'MSG-OC-09 – Đề xuất đã hết hạn phản hồi.'
    : data.depositConfirmed
    ? 'Đặt cọc thành công. Hệ thống đã xác nhận nhận đủ tiền cọc.'
    : data.depositOverdue ? 'MSG-OC-10 – Đã quá hạn đặt cọc' + (data.depositDue ? ' ngày ' + date(data.depositDue) : '.')
    : awaitingDeposit && data.depositDue ? 'Vui lòng đặt cọc chậm nhất ngày ' + date(data.depositDue)
    : awaitingDeposit ? 'Đang chờ hệ thống xác nhận nhận đủ tiền cọc…' : '');
  const paidInvoices = data.invoices.filter(invoice => invoice.status === 'Paid' && invoice.number.startsWith('OFT-INV-'));
  notice(invoiceNotice, paidInvoices.length
    ? 'Thanh toán hóa đơn thành công. Đã thanh toán đủ ' + paidInvoices.map(invoice => invoice.number).join(', ') + '.' : '');
  downloadButton.hidden = false;
  editRevisionLink.hidden = !data.canEditRevision;
  if (data.canEditRevision) editRevisionLink.href = 'offtake-proposal.html?edit=' + id;
  if (focus.dispute) openDispute(focus.dispute);
  return awaitingDeposit || data.invoices.some(invoice => invoice.canPay);
}

// UC-WB-07: decide delivery proposals and keep their history visible.
async function renderSchedule(id, data) {
  const panel = document.createElement('section');
  tabPanel('delivery').append(panel);
  const unit = data.lines?.[0]?.unit ?? '';
  try {
    const rows = await request(path + '/' + id + '/schedule-proposals');
    if (!rows.length || !panel.isConnected) return;
    panel.innerHTML = '<h3>' + esc(workflow.deliveryRequestTitle) + '</h3>' + rows.map(row => {
      const milestone = data.milestones.find(item => item.id === row.milestoneId);
      const remaining = milestone ? Math.max(0, (milestone.quantity ?? 0) - milestone.delivered) : null;
      const shortage = row.proposalType === 'ShortageSettlement';
      const title = shortage ? workflow.shortageProposal : workflow.rescheduleProposal;
      const quantityLabel = value => value == null ? '—' : number(value) + (unit ? ' ' + unit : '');
      const expired = row.status === 'Pending' && row.responseDeadlineAt && Date.parse(row.responseDeadlineAt) <= Date.now();
      return '<div><h4>' + esc(title + (milestone ? ' · ' + milestone.title : '')) + '</h4>'
        + '<dl class="offtake-facts">' + facts([
          [workflow.deliveryCommitment, quantityLabel(milestone?.quantity)],
          [workflow.accepted, quantityLabel(milestone?.accepted)],
          [workflow.currentDeliveryDate, milestone ? date(milestone.dueDate) : '—'],
          ...(shortage ? [[workflow.shortageProposedQuantity, quantityLabel(row.quantity)]]
            : [[workflow.remainingDelivery, quantityLabel(remaining)],
              [workflow.proposedDeliveryDate, date(row.date)], [workflow.rescheduledQuantity, quantityLabel(row.quantity)]]),
          ...(row.status === 'Pending' && row.responseDeadlineAt
            ? [[workflow.proposalDeadline, localTime(row.responseDeadlineAt)]] : []),
          [workflow.reasonLabel, row.reason],
          [workflow.stateLabel, row.autoRejected ? workflow.proposalAutoRejected : (workflow.scheduleStatus[row.status] ?? statusName(row.status))],
          ...(row.decision ? [[workflow.decideDeliveryReason, row.decision.reason]] : []),
          ...(row.settlementReason ? [[workflow.shortageSettlementNote, row.settlementReason]] : []),
        ]) + '</dl>'
        + (expired ? '<p class="offtake-note">' + esc(workflow.proposalAutoRejected) + '</p>' : '')
        + (data.status === 'Active' && row.status === 'Pending' && !expired ? '<p><button type="button" data-schedule="' + esc(row.id)
          + '" data-proposal-type="' + esc(row.proposalType) + '" data-approve="true">' + esc(shortage ? workflow.approveShortage : workflow.approveSchedule)
          + '</button> <button type="button" data-schedule="' + esc(row.id)
          + '" data-proposal-type="' + esc(row.proposalType) + '" data-approve="false">' + esc(shortage ? workflow.rejectShortage : workflow.rejectSchedule)
          + '</button></p>' : '')
        + '</div>';
    }).join('');
  } catch (error) {
    if (panel.isConnected) notice(pdfNotice, error.message, true);
  }
}

function openReasonForm(button) {
  byId('contract-reason-form')?.remove();
  const returning = button.hasAttribute('data-return-deposit');
  const approve = button.dataset.approve === 'true';
  const shortage = button.dataset.proposalType === 'ShortageSettlement';
  const title = returning ? workflow.returnDeposit
    : shortage ? (approve ? workflow.approveShortage : workflow.rejectShortage)
      : (approve ? workflow.approveSchedule : workflow.rejectSchedule);
  const anchor = button.closest('section, div') ?? button;
  anchor.insertAdjacentHTML('afterend', '<form id="contract-reason-form" novalidate><h3>' + esc(title) + '</h3>'
    + '<label>' + esc(returning ? workflow.buyerDepositReturnTitle
      : shortage ? workflow.shortageDecisionReason : workflow.scheduleReason)
    + ' <textarea name="reason" rows="3" maxlength="500" required></textarea></label>'
    + '<p id="contract-reason-notice" role="alert" class="offtake-notice" hidden></p><div class="offtake-actions">'
    + '<button type="button" data-cancel-reason>Hủy</button><button type="submit" class="primary">'
    + esc(returning ? 'Gửi đề nghị' : 'Xác nhận') + '</button></div></form>');
  const form = byId('contract-reason-form');
  const field = form.elements.reason;
  form.querySelector('[data-cancel-reason]').addEventListener('click', () => form.remove());
  form.addEventListener('submit', event => {
    event.preventDefault();
    const reason = field.value.trim();
    if (!reason || reason.length > 500) {
      notice(byId('contract-reason-notice'), workflow.enterReason, true);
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

async function openDetail(id, download = false, focus = {}) {
  pendingDetail?.abort();
  clearTimeout(paymentTimer);
  stopTransfer();
  const controller = new AbortController();
  pendingDetail = controller;
  contractDetail = null;
  if (String(detailId) !== String(id)) activeTab = 'overview';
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
    if (renderDetail(id, data, focus)) watchPayments(id, controller.signal);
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
    byId('detail-retry').addEventListener('click', () => openDetail(id, download, focus));
  }
}

function renderFulfillment(data) {
  const delivery = [];
  if (data.status === 'Active') {
    for (const milestone of data.milestones.filter(m => m.delivered > 0 && m.accepted < m.quantity && m.status !== 'Delivered')) {
      delivery.push('<p class="offtake-note">' + esc(milestone.title
        + ' · Còn thiếu theo nghiệm thu: ' + number(milestone.quantity - milestone.accepted)) + '</p>');
      if (milestone.canSettleShortage && milestone.shortageProposalId) {
        delivery.push('<div class="offtake-actions"><button type="button" data-settle-shortage="' + esc(milestone.id)
          + '">Chốt đợt giao theo thực tế (' + esc(number(milestone.accepted) + '/' + number(milestone.quantity)) + ')</button></div>');
      } else {
        delivery.push('<p class="muted">' + esc(milestone.shortageProposalId
          ? workflow.shortageWaitingInspection : workflow.shortageWaitingApproval) + '</p>');
      }
    }
  }
  for (const milestone of data.milestones.filter(m => m.shortageSettled)) {
    delivery.push('<p class="offtake-note">' + esc(milestone.title
      + ' · Đã chốt theo thực tế ' + number(milestone.accepted) + '/' + number(milestone.quantity)
      + ' (không giao bổ sung phần thiếu).') + '</p>');
  }
  if (data.production?.length || data.deliveryEvents?.length) {
    delivery.push('<section><h3>Tiến độ sản xuất</h3>' + (data.production ?? []).map(season =>
      '<h4>' + esc(season.product + ' · ' + season.season) + '</h4><dl class="offtake-facts">' + facts([
        ['Trạng thái', statusName(season.status)], ['Dự kiến thu hoạch', date(season.estimatedHarvest)],
        ['Thu hoạch thực tế', date(season.actualHarvest)], ['Sản lượng đã thu hoạch', number(season.harvested) + ' ' + season.unit],
      ]) + '</dl>' + (season.behindSchedule ? '<p class="offtake-note">Mùa vụ đã quá ngày dự kiến thu hoạch.</p>' : '')
      + season.logs.map(log => '<p>' + esc(date(log.date) + ' · ' + log.activity + (log.description ? ' · ' + log.description : '')) + '</p>').join('')
    ).join('') + (data.deliveryEvents ?? []).map(event => '<p class="offtake-note">' + esc(
      (event.action === 'ShortageProposal' ? 'Đề nghị chốt giao thiếu · ' : 'Báo chậm hoặc thiếu hàng · ')
      + date(event.at) + (event.reason ? ' · ' + event.reason : '')
      + (event.proposedDate && !String(event.proposedDate).startsWith('0001-')
        ? ' · Đề xuất giao ' + number(event.quantity) + ' ngày ' + date(event.proposedDate)
        : event.action === 'ShortageProposal' && event.quantity != null
          ? ' · Tổng số lượng đề nghị chốt: ' + number(event.quantity)
          : '')
    ) + '</p>').join('') + '</section>');
  }
  for (const shipment of data.shipments ?? []) {
    if (!shipment.items?.length) continue;
    const ticket = (data.discrepancies ?? []).find(item => item.shipmentId === shipment.id
      || (item.shipmentId == null && item.sellerOrderId === shipment.sellerOrderId));
    delivery.push('<section><h3>Lô giao #' + esc(shipment.id) + '</h3>'
      + (shipment.canInspect && shipment.inspectionDueAt
        ? '<p class="' + (shipment.inspectionOverdue ? 'offtake-note' : 'muted') + '">'
          + esc(shipment.inspectionOverdue
            ? workflow.inspectionOverdue
            : workflow.inspectionDeadline + ': ' + localTime(shipment.inspectionDueAt)) + '</p>'
        : '')
      + shipment.items.map(item => '<dl class="offtake-facts">' + facts([
        ['Sản phẩm', item.product], ['Mã lô', item.batch], ['Đã giao', number(item.shipped) + ' ' + item.unit],
        ['Thực nhận', item.received == null ? '—' : number(item.received) + ' ' + item.unit],
        ['Chấp nhận', item.accepted == null ? '—' : number(item.accepted) + ' ' + item.unit],
        ['Kiểm nhận', statusName(item.status)],
      ]) + '</dl>').join('')
      + '<div class="offtake-actions">'
      + (shipment.canInspect ? '<button type="button" class="primary" data-inspect="' + esc(shipment.id) + '">Kiểm nhận lô giao</button>' : '')
      + (ticket ? '<button type="button" data-dispute="' + esc(ticket.id) + '">Xem khiếu nại DSP-' + esc(ticket.id)
        + ' · ' + esc(disputeStatus(ticket.displayStatus ?? ticket.status)) + '</button>' : '')
      + '</div></section>');
  }
  tabPanel('delivery').insertAdjacentHTML('beforeend', delivery.join('')
    || '<p class="muted">Chưa có lô giao nào cần kiểm nhận.</p>');

  const tickets = data.discrepancies ?? [];
  tabPanel('disputes').innerHTML = '<section><h3>Khiếu nại giao hàng</h3>'
    + '<p class="muted">Mỗi chuyến giao dùng chung một hồ sơ DSP. Hai bên có thể trao đổi hoặc chuyển hồ sơ đến Bộ phận hỗ trợ.</p>'
    + (tickets.length ? tickets.map(ticket => {
      const status = ticket.displayStatus ?? ticket.status;
      return '<article class="offtake-dispute-row"><h4>DSP-' + esc(ticket.id)
        + (ticket.shipmentId ? ' · Lô giao #' + esc(ticket.shipmentId) : '') + '</h4><dl class="offtake-facts">' + facts([
          ['Trạng thái', disputeStatus(status)], ['Mở lúc', localTime(ticket.createdAt)],
          ...(['Resolved', 'Agreed'].includes(status) ? [] : [['Bên cần phản hồi tiếp', ticket.awaitingParty ? partyName(ticket.awaitingParty) : '—'],
            ['Hạn nhắc phản hồi', localTime(ticket.responseDueAt)]]),
        ]) + '</dl>'
        + (!ticket.referred && ticket.bilateralResponseExpired
          ? '<p class="offtake-note">' + esc(workflow.bilateralExpiredNote) + '</p>' : '')
        + '<button type="button" data-dispute="' + esc(ticket.id) + '">Xem hồ sơ</button></article>';
    }).join('') : '<p class="muted">Chưa có khiếu nại giao hàng.</p>') + '</section>';

  const overdueAlerts = (data.invoices ?? []).filter(item => item.isOverdue).map(invoice =>
    '<p class="offtake-note">' + esc('Hóa đơn ' + invoice.number + ' · ' + workflow.invoiceOverdueBadge
      + (invoice.overdueReminderElapsed ? ' · ' + workflow.invoiceOverdue24hNote : '')
      + (invoice.supportRequested ? ' · ' + workflow.invoiceSupportRequested : '')) + '</p>');
  const pay = (data.invoices ?? []).filter(item => item.canPay).map(invoice => '<p><button type="button" data-pay-invoice="'
    + esc(invoice.milestoneId) + '">Thanh toán hóa đơn ' + esc(invoice.number) + '</button></p>');
  tabPanel('payment').insertAdjacentHTML('beforeend', overdueAlerts.join('') + pay.join(''));
}

// UC-WB-07: per-lot quantities of the shipment behind a DSP case. After the case is settled the received
// quantity is the verified one and the accepted quantity is final.
function disputeLots(ticket, status) {
  const shipment = (contractDetail?.shipments ?? []).find(item => item.id === ticket.shipmentId);
  const shipmentItems = shipment?.items ?? [];
  const snapshots = ticket.decision?.lots ?? [];
  const lots = snapshots.length ? snapshots.map(lot => {
    const item = shipmentItems.find(line => line.id === lot.itemId);
    return { ...item, id: lot.itemId, received: lot.received, accepted: lot.accepted };
  }) : shipmentItems;
  if (!lots.length) return '';
  const settled = ['Resolved', 'Agreed'].includes(status);
  const quantity = (value, unit) => value == null ? '—' : [number(value), unit].filter(Boolean).join(' ');
  return '<h4>' + esc(workflow.caseLots) + '</h4><table class="offtake-lots"><thead><tr><th>Lô</th><th>'
    + esc(workflow.shipped) + '</th><th>' + esc(settled ? workflow.verifiedReceived : workflow.recordedReceived)
    + '</th><th>' + esc(settled ? workflow.finalAccepted : workflow.accepted) + '</th></tr></thead><tbody>'
    + lots.map(item => '<tr><td>' + esc([item.batch, item.product].filter(Boolean).join(' · ') || 'Lô #' + item.id) + '</td><td>'
      + esc(quantity(item.shipped, item.unit)) + '</td><td>'
      + esc(quantity(item.received, item.unit)) + '</td><td>'
      + esc(quantity(item.accepted, item.unit)) + '</td></tr>').join('')
    + '</tbody></table>';
}

// UC-WB-07: evidence requests raised by Support, with the party that must answer and the deadline.
const buyerCanAnswer = request => request.party === 'WholesaleBuyer' && request.status === 'Pending';

function disputeRequests(ticket, open) {
  const requests = ticket.requests ?? [];
  if (!requests.length) return '';
  return '<h4>' + esc(workflow.caseRequests) + '</h4><ul class="offtake-evidence">' + requests.map(item =>
    '<li><dl class="offtake-facts">' + facts([
      ['Bên cần bổ sung', partyName(item.party)], ['Trạng thái', workflow.requestStatus[item.status] ?? item.status],
      ['Ngày gửi', localTime(item.requestedAt)], [workflow.caseDeadline, localTime(item.dueAt)],
    ]) + '</dl>' + (item.note ? '<p>' + item.note.split(/\r?\n/).map(esc).join('<br>') + '</p>' : '')
    + (open && buyerCanAnswer(item) ? disputeMessageForm(ticket, [], item.id) : '') + '</li>').join('') + '</ul>';
}

function disputeMessageForm(ticket, evidence, requestId) {
  const submitLabel = ticket.referred ? workflow.addCaseEvidence : workflow.replyCase;
  const canRefer = !ticket.referred && ticket.shipmentId;
  return '<form data-dispute-message="' + esc(ticket.id) + '" data-shipment="' + esc(ticket.shipmentId) + '"'
    + (requestId ? ' data-evidence-request="' + esc(requestId) + '"' : '') + '><h4>' + esc(submitLabel) + '</h4>'
    + '<label>Nội dung trao đổi <textarea name="note" rows="3" maxlength="500" required></textarea></label>'
    + '<label>Tệp bằng chứng (' + (requestId ? 'bắt buộc' : 'không bắt buộc') + ', tối đa 5 tệp JPG, PNG, PDF)'
    + '<input type="file" name="files" multiple accept=".jpg,.jpeg,.png,.pdf"' + (requestId ? ' required' : '') + '></label>'
    + (canRefer && evidence.some(item => item.fromBuyer)
      ? '<label>' + esc(workflow.existingCaseEvidence) + '<select name="existingEvidence" multiple>'
        + evidence.filter(item => item.fromBuyer).map((item, index) => '<option value="' + esc(item.id) + '">'
          + esc(shortText(item.description) || workflow.evidenceFile + ' ' + (index + 1)) + '</option>').join('')
        + '</select></label>' : '')
    + '<p role="alert" class="offtake-notice" hidden></p><div class="offtake-actions"><button type="submit">'
    + esc(submitLabel) + '</button>'
    + (canRefer ? '<button type="submit" value="refer">' + esc(workflow.referToSupport) + '</button>' : '')
    + '</div></form>';
}

// Evidence attached to one message, opened in a new tab without showing internal ids.
function messageEvidence(item, evidence) {
  const ids = (item.evidenceIds ?? []).filter(id => evidence.some(file => file.id === id));
  return ids.length ? '<p>' + ids.map(id => '<button type="button" data-evidence="' + esc(id) + '">'
    + esc(workflow.evidenceFile + ' ' + (evidence.findIndex(file => file.id === id) + 1)) + '</button>').join(' ') + '</p>' : '';
}

// UC-WB-07: one DSP case in its own panel — replies, messages, evidence and the buyer's actions.
function openDispute(ticketId) {
  const ticket = contractDetail?.discrepancies?.find(item => String(item.id) === String(ticketId));
  if (!ticket) return;
  const status = ticket.displayStatus ?? ticket.status;
  const settled = ['Resolved', 'Agreed'].includes(status);
  const decision = ticket.decision;
  const open = !['Resolved', 'Agreed'].includes(status) && ['Active', 'Terminated'].includes(contractDetail.status);
  const evidence = ticket.evidence.filter(item => item.id > 0);
  const messages = ticket.messages ?? [];
  openSubview('<h3>Hồ sơ DSP-' + esc(ticket.id) + (ticket.shipmentId ? ' · Lô giao #' + esc(ticket.shipmentId) : '') + '</h3>'
    + '<dl class="offtake-facts">' + facts([
      ['Trạng thái', disputeStatus(status)], ['Lý do ghi nhận', ticket.description], ['Mở lúc', localTime(ticket.createdAt)],
      ...(!settled ? [['Bên cần phản hồi tiếp', partyName(ticket.awaitingParty)],
        ['Hạn nhắc phản hồi', localTime(ticket.responseDueAt)]] : []),
    ]) + '</dl>'
    + (open && ticket.referred ? '<p class="offtake-note">' + esc(workflow.referredNote) + '</p>'
      : open ? '<p class="offtake-note">' + esc(workflow.invoiceHeldNote) + '</p>'
        + (ticket.bilateralResponseExpired ? '<p class="offtake-note">' + esc(workflow.bilateralExpiredNote) + '</p>' : '')
      : '')
    + (decision ? '<section><h4>Kết luận của Support</h4><dl class="offtake-facts">' + facts([
      ['Kết luận', workflow.deliveryFinding[decision.finding] ?? decision.finding],
      ['Căn cứ', decision.reason], ['Thời điểm quyết định', localTime(decision.resolvedAt)],
    ]) + '</dl>' + disputeLots(ticket, status) + '</section>'
      : (settled && ticket.resolution ? '<dl class="offtake-facts">' + facts([['Kết quả nghiệm thu', ticket.resolution]]) + '</dl>' : '')
        + disputeLots(ticket, status))
    + disputeRequests(ticket, open)
    + '<h4>Phản hồi của nông dân</h4>' + (ticket.replies.length ? ticket.replies.map(reply => '<dl class="offtake-facts">' + facts([
      ['Thời điểm', localTime(reply.at)], ['Giải trình', reply.reason], ['Phương án đề xuất', reply.resolution],
      ['Số lượng đề xuất', reply.quantity == null ? '—' : number(reply.quantity)],
    ]) + '</dl>').join('') : '<p class="muted">Nông dân chưa phản hồi.</p>')
    + '<h4>Trao đổi giữa hai bên</h4>' + (messages.length ? '<ol class="offtake-timeline">' + messages.map(item =>
      '<li><strong>' + esc(partyName(item.fromBuyer ? 'WholesaleBuyer' : 'Farmer')) + '</strong> · '
      + esc([workflow.caseEntry[item.kind], localTime(item.at)].filter(Boolean).join(' · '))
      + '<p>' + esc(item.note ?? '') + '</p>'
      + (item.quantity == null ? '' : '<p class="muted">' + esc(workflow.proposedQuantity + ': ' + number(item.quantity)) + '</p>')
      + messageEvidence(item, evidence) + '</li>').join('') + '</ol>'
      : '<p class="muted">' + esc(workflow.noCaseMessages) + '</p>')
    + '<h4>Bằng chứng</h4>' + (evidence.length ? '<ul class="offtake-evidence">' + evidence.map((item, index) =>
      '<li><button type="button" data-evidence="' + esc(item.id) + '">Xem bằng chứng ' + (index + 1) + '</button> <span class="muted">'
      + esc([partyName(item.fromBuyer ? 'WholesaleBuyer' : 'Farmer'), shortText(item.description),
        item.submittedAt ? localTime(item.submittedAt) : ''].filter(Boolean).join(' · ')) + '</span></li>').join('') + '</ul>'
      : '<p class="muted">Chưa có bằng chứng.</p>')
    + (open && !ticket.referred && ticket.replies.length ? '<form class="offtake-actions" data-discrepancy="' + esc(ticket.id) + '">'
      + '<label><input type="checkbox" name="settleWithinTolerance"> Chốt nếu tổng lượng chấp nhận nằm trong dung sai ±5%</label>'
      + '<button type="submit" class="primary">Chấp nhận phản hồi của nông dân</button></form>' : '')
    + (open && !(ticket.requests ?? []).some(buyerCanAnswer) ? disputeMessageForm(ticket, evidence) : ''));
}

// UC-WB-07: inspection defaults to "Kiểm nhận đạt"; reporting a discrepancy is a separate mode.
function openInspection(shipment) {
  const milestoneQty = (contractDetail?.milestones ?? []).reduce((total, m) => total + (m.quantity ?? 0), 0);
  const view = openSubview('<form id="delivery-inspection" novalidate>'
    + '<h3>Kiểm nhận lô giao #' + esc(shipment.id) + '</h3>'
    + '<input type="hidden" name="mode" value="pass">'
    + '<div class="offtake-mode-switch" role="group" aria-label="Kết quả kiểm nhận">'
    + '<button type="button" class="offtake-mode-btn" data-inspect-mode="pass" aria-pressed="true">'
    + '<strong>Kiểm nhận đạt</strong><small>Nhận đủ và chấp nhận toàn bộ lô giao</small></button>'
    + '<button type="button" class="offtake-mode-btn" data-inspect-mode="issue" aria-pressed="false">'
    + '<strong>Báo chênh lệch / Khiếu nại lô giao</strong><small>Khi thực nhận, chất lượng hoặc số giao không đúng hợp đồng</small></button>'
    + '</div>'
    + shipment.items.map(item => '<fieldset class="offtake-article-input"><legend>' + esc(item.batch + ' · ' + item.product)
      + '</legend><p>Đã giao: ' + esc(number(item.shipped) + ' ' + item.unit)
      + (milestoneQty > 0 ? ' · Cam kết hợp đồng: ' + esc(number(milestoneQty) + ' ' + item.unit) : '')
      + '</p><div class="offtake-fields">'
      + '<label data-issue hidden>Thực nhận (' + esc(item.unit) + ') <input name="received" type="number" min="0" max="'
      + esc(item.shipped) + '" step="0.001" value="' + esc(item.shipped) + '"></label>'
      + '<label data-issue hidden>Chấp nhận (' + esc(item.unit) + ') <input name="accepted" type="number" min="0" max="'
      + esc(item.shipped) + '" step="0.001" value="' + esc(item.shipped) + '"></label></div></fieldset>').join('')
    + '<div data-issue hidden><label>Lý do chênh lệch <textarea name="reason" rows="3" maxlength="500"></textarea></label>'
    + '<label>Bằng chứng chênh lệch (1–5 tệp JPG, PNG, PDF) <input name="evidence" type="file" multiple accept=".jpg,.jpeg,.png,.pdf"></label>'
    + '<label><input type="checkbox" name="settleWithinTolerance"> Chốt nếu tổng lượng chấp nhận nằm trong dung sai ±5%</label></div>'
    + '<p id="delivery-inspection-notice" role="status" class="offtake-notice" hidden></p><div class="offtake-actions">'
    + '<button type="button" data-close-subview>Quay lại</button>'
    + '<button type="submit" class="primary">Xác nhận kiểm nhận đạt</button></div></form>');
  const form = view.querySelector('form');
  const modeField = form.elements.namedItem('mode');
  const submitBtn = form.querySelector('[type=submit]');
  view.querySelectorAll('[data-inspect-mode]').forEach(button => {
    button.addEventListener('click', () => {
      const mode = button.dataset.inspectMode;
      const issue = mode === 'issue';
      modeField.value = mode;
      view.querySelectorAll('[data-inspect-mode]').forEach(other => {
        other.setAttribute('aria-pressed', String(other === button));
      });
      form.querySelectorAll('[data-issue]').forEach(node => { node.hidden = !issue; });
      submitBtn.textContent = issue ? 'Gửi chênh lệch cho nông dân' : 'Xác nhận kiểm nhận đạt';
      submitBtn.className = issue ? 'offtake-danger' : 'primary';
      notice(byId('delivery-inspection-notice'), '');
    });
  });
  form.addEventListener('submit', event => {
    event.preventDefault();
    saveInspection(form, shipment);
  });
}

async function saveInspection(form, shipment) {
  const submit = form.querySelector('[type=submit]');
  if (submit.disabled) return;
  const values = new FormData(form);
  const issue = values.get('mode') === 'issue';
  const received = values.getAll('received');
  const accepted = values.getAll('accepted');
  const items = shipment.items.map((item, i) => ({
    itemId: item.id,
    received: issue ? Number(received[i]) : item.shipped,
    accepted: issue ? Number(accepted[i]) : item.shipped,
    grade: null,
  }));
  const reason = issue ? values.get('reason').trim() : '';
  const files = issue ? [...form.elements.namedItem('evidence').files] : [];
  const output = byId('delivery-inspection-notice');
  if (issue) {
    if (items.some((item, i) => !Number.isFinite(item.received) || !Number.isFinite(item.accepted) || item.received < 0
      || item.accepted < 0 || item.received > shipment.items[i].shipped || item.accepted > item.received)) {
      notice(output, 'Số lượng chấp nhận không vượt quá số lượng thực nhận, và thực nhận không vượt quá số đã giao.', true);
      return;
    }
    if (!reason || !files.length) {
      notice(output, 'Vui lòng nhập lý do và đính kèm bằng chứng chênh lệch.', true);
      return;
    }
    if (files.length > 5 || files.some(file => file.size > 5 * 1024 * 1024)) {
      notice(output, 'Chọn tối đa 5 tệp, mỗi tệp tối đa 5 MB.', true);
      return;
    }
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
      method: 'POST', body: { items, reason, evidence, settleWithinTolerance: issue && values.has('settleWithinTolerance') }, signal,
    });
    if (signal.aborted) return;
    await openDetail(id, false, result.ticketId ? { dispute: result.ticketId } : { tab: 'delivery' });
    if (detailId === id && dialog.open) notice(pdfNotice, result.ticketId
      ? 'Đã gửi chênh lệch cho nông dân phản hồi.' : 'Đã lưu kết quả kiểm nhận.');
    load();
  } catch (error) {
    if (!signal.aborted) notice(output, error.message, true);
  } finally {
    submit.disabled = false;
  }
}

// Evidence opens inline in a new tab instead of being downloaded.
async function viewEvidence(id) {
  const viewer = window.open('', '_blank');
  try {
    const response = await fetch(CONFIG.API_BASE_URL + path + '/' + detailId + '/evidence/' + id, {
      headers: { Authorization: 'Bearer ' + Auth.getAccessToken() }, signal: pendingDetail.signal,
    });
    if (!response.ok) throw new Error('Không thể mở bằng chứng.');
    const url = URL.createObjectURL(await response.blob());
    if (viewer) viewer.location.href = url;
    else window.open(url, '_blank');
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  } catch (error) {
    viewer?.close();
    if (error.name !== 'AbortError') notice(pdfNotice, error.message, true);
  }
}

function openShortageSettlement(milestone) {
  const unit = contractDetail?.lines?.[0]?.unit ?? '';
  const unitLabel = unit ? ' ' + unit : '';
  const view = openSubview('<form id="shortage-settlement-form" novalidate>'
    + '<h3>Chốt đợt giao theo thực tế</h3>'
    + '<dl class="offtake-facts">' + facts([
      ['Đợt giao', milestone.title],
      ['Cam kết hợp đồng', number(milestone.quantity) + unitLabel],
      ['Đã nghiệm thu', number(milestone.accepted) + unitLabel],
      ['Phần thiếu', number(Math.max(0, milestone.quantity - milestone.accepted)) + unitLabel],
    ]) + '</dl>'
    + '<p class="offtake-note">Dùng khi nông dân không đủ hàng giao tiếp và hai bên đã thỏa thuận đền bù bên ngoài. '
    + 'Hệ thống sẽ dừng nhận thêm hàng cho đợt này, lập hóa đơn theo đúng lượng đã nghiệm thu và tạo phiếu hoàn phần cọc dư (nếu có) về doanh nghiệp.</p>'
    + '<label>Lý do / ghi chú thỏa thuận * <textarea name="reason" rows="3" maxlength="500" required></textarea></label>'
    + '<label><input type="checkbox" name="outsideSettlementConfirmed" required> '
    + esc(workflow.shortageAgreement) + '</label>'
    + '<p id="shortage-settlement-notice" role="status" class="offtake-notice" hidden></p>'
    + '<div class="offtake-actions"><button type="button" data-close-subview>Quay lại</button>'
    + '<button type="submit" class="primary">Xác nhận chốt đợt giao</button></div></form>');
  const form = view.querySelector('form');
  const field = form.elements.reason;
  const confirmation = form.elements.outsideSettlementConfirmed;
  const output = byId('shortage-settlement-notice');
  form.addEventListener('submit', async event => {
    event.preventDefault();
    const submit = form.querySelector('[type=submit]');
    if (submit.disabled) return;
    const reason = field.value.trim();
    if (!reason || reason.length > 500) {
      notice(output, 'Vui lòng nhập lý do chốt đợt giao, tối đa 500 ký tự.', true);
      field.focus();
      return;
    }
    if (!confirmation.checked) {
      notice(output, workflow.shortageAgreementRequired, true);
      confirmation.focus();
      return;
    }
    const id = detailId;
    const { signal } = pendingDetail;
    submit.disabled = true;
    notice(output, 'Đang chốt đợt giao…');
    try {
      const result = await request(path + '/' + id + '/milestones/' + encodeURIComponent(milestone.id) + '/settle-shortage', {
        method: 'POST', body: { reason, proposalId: milestone.shortageProposalId, outsideSettlementConfirmed: true }, signal,
      });
      if (signal.aborted) return;
      await openDetail(id, false, { tab: 'payment' });
      if (detailId === id && dialog.open) notice(pdfNotice, result?.message ?? 'Đã chốt đợt giao theo thực tế.');
      load();
    } catch (error) {
      if (!signal.aborted) notice(output, error.message, true);
    } finally {
      submit.disabled = false;
    }
  });
  field.focus();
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
    if (button?.dataset.detailTab) selectTab(button.dataset.detailTab);
    if (button?.hasAttribute('data-close-subview')) closeSubview();
    if (button?.dataset.dispute) openDispute(button.dataset.dispute);
    if (button?.dataset.inspect) {
      const shipment = contractDetail?.shipments.find(item => String(item.id) === button.dataset.inspect && item.canInspect);
      if (shipment) openInspection(shipment);
    }
    if (button?.dataset.settleShortage) {
      const milestone = contractDetail?.milestones.find(item => String(item.id) === button.dataset.settleShortage && item.canSettleShortage);
      if (milestone) openShortageSettlement(milestone);
    }
    if (button?.dataset.evidence) viewEvidence(button.dataset.evidence);
    if (button?.dataset.payInvoice) showTransfer(button, '/milestones/' + button.dataset.payInvoice + '/payment', false);
  });
  detailContent.addEventListener('keydown', event => {
    const tab = event.target.closest('[role=tab]');
    if (!tab || !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
    event.preventDefault();
    const names = detailTabs.map(([name]) => name);
    const index = names.indexOf(tab.dataset.detailTab);
    const next = event.key === 'Home' ? 0 : event.key === 'End' ? names.length - 1
      : (index + (event.key === 'ArrowRight' ? 1 : -1) + names.length) % names.length;
    selectTab(names[next]);
    byId('detail-tab-button-' + names[next]).focus();
  });
  detailContent.addEventListener('submit', async event => {
    const form = event.target;
    if (form.dataset.disputeMessage) {
      event.preventDefault();
      await submitDisputeMessage(form, event.submitter);
      return;
    }
    if (!form.dataset.discrepancy) return;
    event.preventDefault();
    // UC-WB-07: the buyer settles the case by accepting the Farmer's latest reply; there is no escalation.
    const ticket = contractDetail.discrepancies.find(item => String(item.id) === form.dataset.discrepancy);
    const shipment = contractDetail.shipments.find(item => ticket?.shipmentId != null ? item.id === ticket.shipmentId
      : item.sellerOrderId === ticket?.sellerOrderId && item.items.some(line => line.status === 'Disputed'));
    if (!shipment || !ticket.replies.length) {
      notice(pdfNotice, 'Chọn phản hồi của nông dân để xác nhận thỏa thuận.', true);
      return;
    }
    const buttons = form.querySelectorAll('button');
    buttons.forEach(button => { button.disabled = true; });
    const id = detailId;
    const { signal } = pendingDetail;
    try {
      const result = await request(path + '/' + id + '/shipments/' + shipment.id + '/discrepancies/' + ticket.id + '/decision', {
        method: 'POST', body: { accept: true, reason: null, replyAt: ticket.replies[0].at,
          settleWithinTolerance: form.elements.settleWithinTolerance?.checked === true }, signal,
      });
      if (!signal.aborted) {
        await openDetail(id, false, { dispute: ticket.id });
        notice(pdfNotice, result?.message ?? 'Đã thống nhất theo phản hồi của nông dân.');
      }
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
    const dispute = params.get('dispute');
    openDetail(id, false, { dispute: /^\d+$/.test(dispute ?? '') ? dispute : null });
  }
}
