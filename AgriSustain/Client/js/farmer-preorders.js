/* UC-FAR-05: the farm's pre-orders across all campaigns, grouped by where they are in the flow. */
(function () {
  const BASE = '/farmer/preorder-campaigns';
  const GROUPS = [
    ['', 'Tất cả'], ['AwaitingPayment', 'Chờ thanh toán'], ['AwaitingHarvest', 'Chờ thu hoạch'],
    ['Processing', 'Đang xử lý'], ['Done', 'Hoàn tất'], ['Cancelled', 'Đã hủy'], ['CancelRequested', 'Khách yêu cầu hủy']
  ];
  const COLORS = {
    AwaitingPayment: ['#fbf3dc', '#8b6b26'], AwaitingHarvest: ['#fff3e0', '#9a5b00'],
    Processing: ['#e6f3fa', '#1d5f8a'], Done: ['#e6efe5', '#1e5a3c'], Cancelled: ['#f8eeea', '#ad6955']
  };
  const esc = (v) => Utils.escapeHtml(v == null ? '' : String(v));
  const clean = (v) => String(v ?? '').replace(/\bMSG\d+\b:?\s*/g, '').trim();
  const day = (d) => d ? String(d).slice(0, 10).split('-').reverse().join('/') : '—';
  const when = (d) => {
    if (!d) return '—';
    const t = new Date(String(d).endsWith('Z') ? d : `${d}Z`);
    const two = (n) => String(n).padStart(2, '0');
    return `${two(t.getDate())}/${two(t.getMonth() + 1)}/${t.getFullYear()} ${two(t.getHours())}:${two(t.getMinutes())}`;
  };
  // Pre-order codes are long (RC- + 32 hex); show the start, keep the full code in the tooltip and search.
  const shortCode = (c) => (c && c.length > 18 ? `${c.slice(0, 11).toUpperCase()}…` : c || '');
  const qty = (v) => Number(v || 0).toLocaleString('vi-VN', { maximumFractionDigits: 3 });
  const params = new URLSearchParams(window.location.search);
  const state = { page: 1, pageSize: 10, keyword: '', group: '', campaignId: params.get('campaignId') || '' };

  function notice(message) {
    const box = document.getElementById('page-notice');
    box.textContent = clean(message || '');
    box.style.display = message ? 'block' : 'none';
  }

  function badge(group) {
    const label = (GROUPS.find((g) => g[0] === group) || [group, group])[1];
    const c = COLORS[group] || ['#eef3ef', '#4d695a'];
    return `<span class="po-badge" style="background:${c[0]}; color:${c[1]};">● ${esc(label)}</span>`;
  }

  const asked = (row) => row.cancelRequestStatus === 'Requested' && row.group === 'Processing';

  function action(row) {
    if (asked(row)) {
      return `<a class="po-link" style="color:#b3261e; font-weight:600;" href="orders.html?sellerOrderId=${encodeURIComponent(row.sellerOrderId)}">Xử lý yêu cầu hủy →</a>`;
    }
    if (row.group === 'Processing' || row.group === 'Done') {
      return `<a class="po-link" href="orders.html" title="Tìm theo mã ${esc(row.sellerOrderCode)}">Xử lý đơn →</a>`;
    }
    if (row.group === 'AwaitingHarvest') {
      return '<a class="po-link" href="preorder-campaigns.html">Phân bổ hàng →</a>';
    }
    return '';
  }

  function renderTabs(counts) {
    const total = Object.entries(counts || {}).filter(([k]) => k !== 'CancelRequested').reduce((a, [, b]) => a + b, 0);
    document.getElementById('group-tabs').innerHTML = GROUPS.map(([key, label]) =>
      `<button type="button" data-group="${key}" class="${state.group === key ? 'active' : ''}">${esc(label)}<b>${key ? (counts?.[key] || 0) : total}</b></button>`).join('');
  }

  async function loadCampaigns() {
    const res = await API.request(`${BASE}?page=1&pageSize=50`, { suppressErrorToast: true });
    if (!res.success) return;
    const select = document.querySelector('#filter-form [name="campaignId"]');
    (res.data.items || []).forEach((c) => {
      select.insertAdjacentHTML('beforeend', `<option value="${c.id}">${esc(c.campaignName)}</option>`);
    });
    select.value = state.campaignId;
  }

  async function load() {
    const query = new URLSearchParams({ page: state.page, pageSize: state.pageSize });
    if (state.keyword) query.set('keyword', state.keyword);
    if (state.group) query.set('group', state.group);
    if (state.campaignId) query.set('campaignId', state.campaignId);
    const box = document.getElementById('order-list');
    const res = await API.request(`${BASE}/orders?${query}`, { suppressErrorToast: true });
    if (!res.success) {
      box.innerHTML = '';
      notice(`Không tải được danh sách đơn đặt trước. ${res.error || ''}`);
      return;
    }
    notice('');
    const page = res.data;
    renderTabs(page.counts);
    const items = page.items || [];
    box.innerHTML = !items.length
      ? '<p class="muted" style="padding:20px;">Chưa có đơn đặt trước nào phù hợp.</p>'
      : `<div class="table-wrap" style="min-height:0;"><table class="po-table"><thead><tr>
        <th>Mã đơn</th><th>Khách hàng</th><th>Sản phẩm / chiến dịch</th><th class="nw">Số lượng</th><th class="nw">Thành tiền</th><th>Đặt / thanh toán</th><th>Khung giao</th><th>Trạng thái</th><th>Thao tác</th></tr></thead><tbody>
        ${items.map((r) => `<tr${asked(r) ? ' style="background:#fff8ec;"' : ''}>
          <td class="nw"><strong title="${esc(r.sellerOrderCode)}">${esc(shortCode(r.sellerOrderCode))}</strong></td>
          <td class="nw">${esc(r.customerName)}</td>
          <td class="po-wide"><strong>${esc(r.productName)}</strong><div class="acc-hint" title="${esc(r.campaignName)}">${esc(r.campaignName)}</div></td>
          <td class="nw">${qty(r.quantity)} ${esc(r.unit)}</td>
          <td class="nw">${Utils.formatVND(r.amount)}</td>
          <td class="nw">${when(r.orderDate)}<div class="acc-hint">${r.paidAt ? `Đã trả ${when(r.paidAt)}` : 'Chưa thanh toán'}</div></td>
          <td class="nw">${r.deliveryFrom ? `${day(r.deliveryFrom)}<div class="acc-hint">đến ${day(r.deliveryTo)}</div>` : '—'}</td>
          <td class="nw">${badge(r.group)}${r.queuePosition ? `<div class="acc-hint">Thứ tự giao #${r.queuePosition}</div>` : ''}${r.group === 'AwaitingHarvest' && r.deliveryTo && String(r.deliveryTo).slice(0, 10) < new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Ho_Chi_Minh' }) ? '<div class="acc-hint" style="color:#ad3b2b; font-weight:600;">Đơn bị trễ</div>' : ''}${asked(r) ? '<div><span class="po-badge" style="background:#fbf3dc; color:#8b6b26; margin-top:4px;">● Khách yêu cầu hủy</span></div>' : ''}</td>
          <td class="nw">${action(r)}</td></tr>`).join('')}</tbody></table></div>`;
    const pages = Math.max(1, Math.ceil((page.total || 0) / state.pageSize));
    document.getElementById('pager').innerHTML = `<span class="muted">Trang ${state.page}/${pages} · ${page.total || 0} đơn</span>
      <button type="button" class="acc-btn" id="prev" ${state.page <= 1 ? 'disabled' : ''}>‹ Trước</button>
      <button type="button" class="acc-btn" id="next" ${state.page >= pages ? 'disabled' : ''}>Sau ›</button>`;
    document.getElementById('prev').onclick = () => { state.page--; load(); };
    document.getElementById('next').onclick = () => { state.page++; load(); };
  }

  document.addEventListener('DOMContentLoaded', () => {
    if (!Auth.requireAuth('Farmer')) return;
    document.getElementById('group-tabs').addEventListener('click', (event) => {
      const button = event.target.closest('button[data-group]');
      if (!button) return;
      state.group = button.dataset.group;
      state.page = 1;
      load();
    });
    document.getElementById('filter-form').onsubmit = (event) => {
      event.preventDefault();
      state.keyword = event.target.keyword.value.trim();
      state.campaignId = event.target.campaignId.value;
      state.page = 1;
      load();
    };
    loadCampaigns();
    load();
  });
})();
