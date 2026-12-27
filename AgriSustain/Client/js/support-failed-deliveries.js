import { esc, localTime, request, showNotice } from './page-ui.js';

const byId = (id) => document.getElementById(id);
const endpoint = '/support/failed-deliveries';
const filters = byId('fd-filters');
const form = byId('fd-form');
const output = byId('fd-notice');
const RECIPIENT = ['recipientName', 'phone', 'detail'];
let current = null;
let page = 1;

const statusText = (status) => status === 'DeliveryFailed' ? 'Giao thất bại' : 'Đang giao lại';
const fact = (name, value) => `<p><strong>${esc(name)}:</strong> ${esc(value || '—')}</p>`;

async function list(next = 1) {
  try {
    const query = new URLSearchParams({ keyword: filters.elements.keyword.value.trim(), page: next });
    const found = await request(`${endpoint}?${query}`);
    current = null;
    page = found.page;
    byId('fd-list').hidden = false;
    byId('fd-detail').hidden = true;
    byId('fd-rows').innerHTML = found.items.map((item) => `<tr>${[item.sellerOrderCode, item.trackingNumber || '—',
      item.farmName, item.recipientName, localTime(item.failedAt), statusText(item.status)]
      .map((cell) => `<td>${esc(cell)}</td>`).join('')}
      <td><button class="cs-btn" type="button" data-order="${esc(item.sellerOrderId)}">Xử lý</button></td></tr>`).join('');
    byId('fd-range').textContent = found.total
      ? `${(page - 1) * found.pageSize + 1}–${Math.min(page * found.pageSize, found.total)} / ${found.total}`
      : 'Không có đơn giao thất bại nào.';
    byId('fd-prev').disabled = page <= 1;
    byId('fd-next').disabled = page * found.pageSize >= found.total;
    showNotice(output, '');
  } catch (error) {
    showNotice(output, error.message);
  }
}

async function detail(id) {
  try {
    const data = await request(`${endpoint}/${id}`);
    current = data;
    render(data);
    showNotice(output, '');
    return true;
  } catch (error) {
    showNotice(output, error.message);
    return false;
  }
}

function render(data) {
  byId('fd-list').hidden = true;
  byId('fd-detail').hidden = false;
  byId('fd-summary').innerHTML = fact('Mã đơn', data.sellerOrderCode) + fact('Trạng thái', statusText(data.status))
    + fact('Mã vận đơn', data.trackingNumber)
    + fact('Nông trại', [data.farmName, data.farmPhone].filter(Boolean).join(' · '));
  byId('fd-history').innerHTML = data.history
    .map((entry) => `<li>${esc(localTime(entry.at))} — ${esc(entry.text)}</li>`).join('');
  void ShipmentJourney.load(byId('fd-journey'), data.sellerOrderId, `${endpoint}/${data.sellerOrderId}/journey`);
  form.reset();
  form.elements.recipientName.value = data.recipientName;
  form.elements.phone.value = data.recipientPhone;
  form.elements.detail.value = data.addressDetail;
  for (const name of RECIPIENT) form.elements[name].readOnly = !data.canEditRecipient;
  byId('fd-area').textContent = data.addressArea || '—';
  form.querySelectorAll('[data-error]').forEach((el) => { el.textContent = ''; });
  for (const field of form.elements) field.disabled = Boolean(data.blockedReason);
  showError(data.blockedReason || (data.canEditRecipient ? ''
    : 'Một kiện khác của đơn đã giao đến địa chỉ này nên chỉ có thể yêu cầu giao lại với thông tin cũ.'));
  checkAddress();
}

function showError(message) {
  byId('fd-error').textContent = message;
  byId('fd-error').hidden = !message;
}

const values = () => Object.fromEntries([...RECIPIENT, 'note'].map((name) => [name, form.elements[name].value.trim()]));
const recipientChanged = (body) => body.recipientName !== current.recipientName || body.phone !== current.recipientPhone
  || body.detail !== current.addressDetail;

function checkAddress() {
  const warning = AddressCheck.warning(form.elements.detail.value, (current?.addressArea || '').split(', '));
  byId('fd-warning').textContent = warning;
  byId('fd-warning').hidden = !warning;
  byId('fd-submit').textContent = current && recipientChanged(values()) ? 'Lưu và yêu cầu giao lại' : 'Yêu cầu giao lại';
}

form.oninput = checkAddress;
form.onsubmit = async (event) => {
  event.preventDefault();
  const id = current.sellerOrderId;
  const body = values();
  const errors = {};
  if (recipientChanged(body)) {
    if (body.recipientName.length < 2) errors.recipientName = 'Nhập tên người nhận (2–100 ký tự).';
    if (!/^(0[35789][0-9]{8}|\+84[35789][0-9]{8})$/.test(body.phone)) errors.phone = 'Số điện thoại di động Việt Nam không hợp lệ.';
    if (!body.detail) errors.detail = 'Nhập số nhà, tên đường.';
    else if (AddressCheck.error(body.detail)) errors.detail = AddressCheck.error(body.detail);
  }
  if (body.note.length < 3) errors.note = 'Ghi nội dung đã xác nhận với khách.';
  form.querySelectorAll('[data-error]').forEach((el) => { el.textContent = errors[el.dataset.error] || ''; });
  showError('');
  if (Object.keys(errors).length) return;
  const button = byId('fd-submit');
  button.disabled = true;
  try {
    const result = await request(`${endpoint}/${id}/redelivery`, {
      method: 'POST', body: { ...body, version: current.version, requestKey: crypto.randomUUID() },
    });
    await detail(id);
    showNotice(output, result.message, !result.requested);
    output.scrollIntoView({ block: 'center' });
  } catch (error) {
    showError(error.message);
  } finally {
    button.disabled = Boolean(current?.blockedReason);
  }
};

filters.onsubmit = (event) => { event.preventDefault(); void list(); };
byId('fd-prev').onclick = () => list(page - 1);
byId('fd-next').onclick = () => list(page + 1);
byId('fd-back').onclick = () => list(page);
byId('fd-rows').onclick = (event) => {
  const button = event.target.closest('[data-order]');
  if (button) void detail(Number(button.dataset.order));
};

if (Auth.requireAuth('CustomerSupport')) {
  const requested = Number(new URLSearchParams(location.search).get('id'));
  if (!(requested > 0) || !await detail(requested)) await list();
}
