import { esc, icon, localTime, money, request, safeUrl } from './page-ui.js';
import { readContractTerms } from './offtake-terms.js';

export const byId = id => document.getElementById(id);
export const number = value => value == null ? '—' : Number(value).toLocaleString('vi-VN');
export function date(value) {
  if (!value) return '—';
  return value.length === 10 ? value.split('-').reverse().join('/')
    : localTime(value).match(/\d{2}\/\d{2}\/\d{4}/)?.[0] || '—';
}
function deadlineTime(value) {
  if (!value) return '—';
  const ms = Date.parse(value);
  if (!Number.isFinite(ms)) return localTime(value);
  const vnOffset = 7 * 60 * 60 * 1000;
  return (ms + vnOffset) % 86400000 === 0
    ? localTime(new Date(ms - 1000).toISOString())
    : localTime(value);
}
export const dateRange = (from, to) => from === to || !to ? date(from) : date(from) + ' – ' + date(to);
export const facts = entries => entries.map(([label, value]) =>
  '<div><dt>' + esc(label) + '</dt><dd>' + esc(value ?? '—') + '</dd></div>').join('');

export async function loadBuyerParty() {
  const profile = await request('/profile/business');
  return { name: profile.companyName, representative: profile.representativeName,
    address: profile.businessAddress, taxCode: profile.taxCode };
}

export const hasBuyerParty = party =>
  [party?.name, party?.representative, party?.address, party?.taxCode].every(value => value?.trim());

const statuses = {
  Draft: ['Bản nháp', 'warm'],
  Pending: ['Đang chờ', 'warm'],
  UnderNegotiation: ['Đang thương thảo', 'blue'],
  Negotiating: ['Đang thương thảo', 'blue'],
  PendingApproval: ['Chờ phản hồi', 'warm'],
  AwaitingConfirmation: ['Chờ xác nhận', 'warm'],
  PendingConfirmation: ['Chờ xác nhận', 'warm'],
  AwaitingDeposit: ['Chờ đặt cọc', 'warm'],
  Signed: ['Đã ký kết', 'green'],
  Executed: ['Đã xác nhận', 'green'],
  Active: ['Đang thực hiện', 'green'],
  InProgress: ['Đang thực hiện', 'green'],
  Fulfilling: ['Đang thực hiện', 'green'],
  Rejected: ['Bị từ chối', 'red'],
  Cancelled: ['Đã hủy', 'red'],
  Withdrawn: ['Đã rút', 'red'],
  Superseded: ['Đã thay thế', 'red'],
  Completed: ['Hoàn thành', 'green'],
  Terminated: ['Đã chấm dứt', 'red'],
  Confirmed: ['Đã xác nhận', 'green'],
  Approved: ['Đã phê duyệt', 'green'],
  Unpaid: ['Chưa thanh toán', 'warm'],
  Overdue: ['Quá hạn thanh toán', 'red'],
  Paid: ['Đã thanh toán', 'green'],
  Delivered: ['Đã giao', 'green'],
  Received: ['Đã nhận', 'green'],
  Accepted: ['Đã nghiệm thu', 'green'],
  Disputed: ['Có chênh lệch', 'red'],
  Resolved: ['Đã xử lý', 'green'],
  Open: ['Chờ phản hồi', 'warm'],
  UnderReview: ['Đang xem xét', 'blue'],
  Issued: ['Đã phát hành', 'blue'],
  PartiallyPaid: ['Thanh toán một phần', 'warm'],
  Growing: ['Đang chăm sóc', 'green'],
  Harvesting: ['Đang thu hoạch', 'green'],
  Shipped: ['Đã gửi hàng', 'blue'],
  PendingPayment: ['Chờ thanh toán', 'warm'],
  Shipping: ['Đang giao hàng', 'blue'],
  InTransit: ['Đang giao hàng', 'blue'],
  PartiallyShipped: ['Đã giao một phần', 'blue'],
  Reconciled: ['Đã đối soát', 'green'],
  PendingReview: ['Chờ xem xét', 'warm'],
  Closed: ['Đã đóng', 'green'],
  Succeeded: ['Đã xác minh thành công', 'green'],
  Verified: ['Đã xác minh', 'green'],
  Refunded: ['Đã hoàn tiền', 'green'],
  PartiallyRefunded: ['Đã hoàn tiền một phần', 'warm'],
  Processing: ['Đang xử lý', 'blue'],
  Processed: ['Đã chuyển thành công', 'green'],
  NeedsReconciliation: ['Cần đối soát', 'warm'],
  Failed: ['Thất bại', 'red'],
  Approved: ['Đã phê duyệt', 'green'],
  Expired: ['Hết hạn', 'red'],
};
export const statusName = (status, fallback = status) =>
  Object.hasOwn(statuses, status) ? statuses[status][0] : fallback;
export const badge = status => '<span class="offtake-badge '
  + (Object.hasOwn(statuses, status) ? statuses[status][1] : '') + '">'
  + esc(statusName(status)) + '</span>';

export function thumbnail(url) {
  const source = safeUrl(url);
  return '<span class="offtake-thumb">' + (source
    ? '<img src="' + esc(source) + '" alt="" loading="lazy">' : icon('leaf')) + '</span>';
}

export function notice(element, message, isError = false) {
  element.textContent = message || '';
  element.hidden = !message;
  element.setAttribute('role', isError ? 'alert' : 'status');
}

export function termsMarkup(terms, paymentTerms) {
  const articles = readContractTerms(terms, paymentTerms)
    .map(({ title, body }, index) => '<h4>Điều ' + (index + 1) + ': ' + esc(title) + '</h4>'
      + '<p>' + esc(body || 'Chưa nhập nội dung bổ sung') + '</p>').join('');
  return articles ? '<section class="offtake-terms"><h3>Điều khoản hợp đồng</h3>'
    + articles + '</section>' : '';
}

export function buyerDepositText(detail, format = money) {
  return detail.deposit == null || detail.deposit === 0 ? 'Chưa đề xuất' : format(detail.deposit);
}

export function detailMarkup(detail, depositText = money(detail.deposit)) {
  const info = [['Đối tác', detail.partner], ['Trạng thái', statusName(detail.status)]];
  if (detail.version != null) {
    info.push(['Phiên bản', detail.version], ['Hiệu lực', dateRange(detail.validFrom, detail.validUntil)],
      ['Tiền cọc', depositText]);
  }
  if (detail.responseDueAtUtc) info.push(['Hạn trả lời đề xuất', localTime(detail.responseDueAtUtc)]);
  if (detail.depositDue) info.push(['Hạn đặt cọc', date(detail.depositDue)]);
  const feedback = [];
  if (detail.rejectedAt) feedback.push(['Bên từ chối', detail.partner], ['Thời điểm từ chối', localTime(detail.rejectedAt)]);
  if (detail.feedbackReason) feedback.push([
    ['Rejected', 'Closed'].includes(detail.status) ? 'Lý do từ chối' : 'Lý do đề nghị sửa', detail.feedbackReason,
  ]);
  if (detail.proposedChanges) feedback.push(['Nội dung đề nghị thay đổi', detail.proposedChanges]);
  return '<h3>' + esc(detail.code) + '</h3><dl class="offtake-facts">' + facts(info) + '</dl>'
    + (detail.versions?.length ? detailTable('Lịch sử phiên bản',
      ['Phiên bản', 'Ngày tạo', 'Trạng thái', 'Phản hồi', ...(detail.remainingResubmissions == null ? [] : ['Tiền cọc'])],
      detail.versions.map(v => [v.version, localTime(v.createdAt), statusName(v.status), v.feedback || '—',
        ...(detail.remainingResubmissions == null ? [] : [v.deposit == null ? 'Chưa đề xuất' : money(v.deposit)])])) : '')
    + detailTable('Sản phẩm', ['Sản phẩm', 'Số lượng', 'Giá / cơ chế giá'], detail.lines.map(line =>
      [line.product, number(line.quantity) + ' ' + line.unit, line.priceFormula || money(line.unitPrice)]))
    + (detail.version == null ? '' : termsMarkup(detail.terms, detail.paymentTerms))
    + (feedback.length ? '<section><h3>Phản hồi của nông dân</h3><dl class="offtake-facts">'
      + facts(feedback) + '</dl></section>' : '')
    + (detail.version == null ? '' : detailTable('Mốc giao hàng',
      ['Mốc', 'Ngày dự kiến', 'Cam kết', 'Đã giao', 'Đã chấp nhận', 'Tiến độ', 'Thanh toán'],
      detail.milestones.map(item => [item.title, date(item.dueDate), number(item.quantity),
        number(item.delivered), number(item.accepted), statusName(item.status), statusName(item.paymentStatus)])))
    + detailTable('Thông tin vận chuyển', ['Mã vận đơn', 'Dự kiến', 'Đã gửi', 'Đã giao', 'Trạng thái'],
      detail.shipments.map(item => [item.trackingNumber, localTime(item.plannedAt),
        localTime(item.shippedAt), localTime(item.deliveredAt), statusName(item.status)]))
    + detailTable('Hóa đơn', ['Số hóa đơn', 'Ngày lập', 'Hạn thanh toán', 'Giá trị', 'Trạng thái'],
      detail.invoices.map(item => [item.number, localTime(item.issuedAt), deadlineTime(item.dueAt),
        money(item.amount), statusName(item.status) + (item.isOverdue ? ' · Quá hạn thanh toán' : '')]));
}

function detailTable(title, headings, rows) {
  return '<section><h3>' + esc(title) + '</h3>' + (!rows.length
    ? '<p class="muted">Chưa có dữ liệu.</p>'
    : '<table class="offtake-detail-table" role="table"><thead role="rowgroup"><tr role="row">'
      + headings.map(heading => '<th scope="col" role="columnheader">' + esc(heading) + '</th>').join('')
      + '</tr></thead><tbody role="rowgroup">' + rows.map(row => '<tr role="row">'
        + row.map((value, index) => '<td role="cell"><span class="offtake-mobile-label" aria-hidden="true">'
          + esc(headings[index]) + '</span><span>' + esc(value ?? '—')
          + '</span></td>').join('') + '</tr>').join('')
      + '</tbody></table>') + '</section>';
}
