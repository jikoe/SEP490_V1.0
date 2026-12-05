/* UC-FAR-05 Manage Pre-Order Campaign: list, create (Draft / open), edit, close early, reschedule once, cancel. */
(function () {
  const BASE = '/farmer/preorder-campaigns';
  const STATUS = {
    Draft: ['Nháp', '#eef3ef', '#4d695a'], Upcoming: ['Sắp mở', '#e6f3fa', '#1d5f8a'],
    Active: ['Đang nhận đặt', '#e6efe5', '#1e5a3c'], Closed: ['Đã đóng', '#fbf3dc', '#8b6b26'],
    Fulfilling: ['Đang giao', '#e6f3fa', '#1d5f8a'], Completed: ['Hoàn tất', '#e6efe5', '#1e5a3c'],
    Cancelled: ['Đã hủy', '#f8eeea', '#ad6955']
  };
  const ORDER_STATUS = {
    PendingPayment: 'Chờ thanh toán', AwaitingHarvest: 'Chờ thu hoạch', Cancelled: 'Đã hủy', Pending: 'Đã phân bổ hàng'
  };
  const esc = (v) => Utils.escapeHtml(v == null ? '' : String(v));
  const clean = (v) => String(v ?? '').replace(/\bMSG\d+\b:?\s*/g, '').trim();
  const day = (d) => d ? String(d).slice(0, 10).split('-').reverse().join('/') : '—';
  const qty = (v) => Number(v || 0).toLocaleString('vi-VN', { maximumFractionDigits: 3 });
  const state = { page: 1, pageSize: 10, keyword: '', status: '', items: [], options: null, editing: null, action: null };

  function notice(message) {
    const box = document.getElementById('page-notice');
    box.textContent = clean(message || '');
    box.style.display = message ? 'block' : 'none';
  }

  function badge(status) {
    const s = STATUS[status] || [status, '#eef3ef', '#4d695a'];
    return `<span class="po-badge" style="background:${s[1]}; color:${s[2]};">● ${esc(s[0])}</span>`;
  }

  async function load() {
    const params = new URLSearchParams({ page: state.page, pageSize: state.pageSize });
    if (state.keyword) params.set('keyword', state.keyword);
    if (state.status) params.set('status', state.status);
    const box = document.getElementById('campaign-list');
    const res = await API.request(`${BASE}?${params}`, { suppressErrorToast: true });
    if (!res.success) {
      box.innerHTML = '';
      notice(res.status === 403 ? res.error : `Không tải được danh sách chiến dịch. ${res.error || ''}`);
      if (res.status === 403) document.getElementById('btn-new').style.display = 'none';
      return;
    }
    notice('');
    const page = res.data;
    state.items = page.items || [];
    if (!state.items.length) {
      box.innerHTML = '<p class="muted" style="padding:20px;">Không có chiến dịch nào phù hợp.</p>';
    } else {
      box.innerHTML = `<div class="table-wrap" style="min-height:0;"><table style="min-width:0;"><thead><tr>
        <th>Chiến dịch</th><th>Sản phẩm / mùa vụ</th><th>Trạng thái</th><th>Giá</th><th>Đã đặt / mục tiêu</th><th>Khung giao</th><th>Thao tác</th></tr></thead><tbody>
        ${state.items.map((c) => {
          const pct = c.targetQuantity > 0 ? Math.min(100, (c.committedQuantity / c.targetQuantity) * 100) : 0;
          return `<tr>
            <td><strong>${esc(c.campaignName)}</strong><div class="acc-hint">Bán ${day(c.startDate)} – ${day(c.cutOffDate)}</div></td>
            <td>${esc(c.productName)}<div class="acc-hint">${esc(c.seasonName)} · thu hoạch ${day(c.estimatedHarvestDate)}</div></td>
            <td>${badge(c.status)}${c.rescheduled ? '<div class="acc-hint">Đã dời lịch giao</div>' : ''}</td>
            <td>${Utils.formatVND(c.preOrderPrice)}<div class="acc-hint">/ ${esc(c.unit)}</div></td>
            <td>${qty(c.committedQuantity)} / ${qty(c.targetQuantity)} ${esc(c.unit)}<div class="po-progress"><span style="width:${pct}%"></span></div>
              ${c.heldQuantity > 0 ? `<div class="acc-hint">Đang giữ chờ thanh toán: ${qty(c.heldQuantity)}</div>` : ''}</td>
            <td>${day(c.deliveryFrom)} – ${day(c.deliveryTo)}</td>
            <td><div class="po-actions"><button type="button" class="acc-btn" data-act="view" data-id="${c.id}">Xem</button>
              ${(c.actions || []).map((a) => `<button type="button" class="acc-btn" data-act="${esc(a)}" data-id="${c.id}">${{ edit: 'Sửa', close: 'Đóng sớm', reschedule: 'Dời lịch', cancel: 'Hủy', allocate: 'Phân bổ hàng' }[a] || esc(a)}</button>`).join('')}</div></td>
          </tr>`;
        }).join('')}</tbody></table></div>`;
    }
    const pages = Math.max(1, Math.ceil((page.total || 0) / state.pageSize));
    document.getElementById('pager').innerHTML = `<span class="muted">Trang ${state.page}/${pages} · ${page.total || 0} chiến dịch</span>
      <button type="button" class="acc-btn" id="prev" ${state.page <= 1 ? 'disabled' : ''}>‹ Trước</button>
      <button type="button" class="acc-btn" id="next" ${state.page >= pages ? 'disabled' : ''}>Sau ›</button>`;
    document.getElementById('prev').onclick = () => { state.page--; load(); };
    document.getElementById('next').onclick = () => { state.page++; load(); };
  }

  // ---------- create / edit ----------

  function setErrors(form, map) {
    form.querySelectorAll('[data-error]').forEach((el) => { el.textContent = clean((map || {})[el.dataset.error] || ''); });
  }

  function fieldErrors(res) {
    const raw = (res.data && res.data.errors) || {};
    const map = {};
    Object.entries(raw).forEach(([k, v]) => { map[k.charAt(0).toLowerCase() + k.slice(1)] = Array.isArray(v) ? v[0] : v; });
    return map;
  }

  async function loadOptions() {
    const res = await API.request(`${BASE}/options`, { suppressErrorToast: true });
    if (!res.success) { Utils.showToast(clean(res.error), 'error'); return null; }
    state.options = res.data;
    return res.data;
  }

  function fillSeasons(form, selected) {
    const productId = Number(form.productId.value);
    const seasons = (state.options?.seasons || []).filter((s) => s.productId === productId);
    if (selected && !seasons.some((s) => s.cropSeasonId === selected.id)) {
      seasons.unshift({ cropSeasonId: selected.id, seasonName: selected.name, estimatedHarvestDate: selected.harvest, maxTarget: null });
    }
    form.cropSeasonId.innerHTML = '<option value="">-- Chọn mùa vụ --</option>'
      + seasons.map((s) => `<option value="${s.cropSeasonId}">${esc(s.seasonName)} · thu hoạch ${day(s.estimatedHarvestDate)}</option>`).join('');
    if (selected) form.cropSeasonId.value = String(selected.id);
    showCapacity(form);
  }

  function showCapacity(form) {
    const season = (state.options?.seasons || []).find((s) => s.cropSeasonId === Number(form.cropSeasonId.value));
    const product = (state.options?.products || []).find((p) => p.productId === Number(form.productId.value));
    const box = document.getElementById('capacity-box');
    if (!season) { box.textContent = 'Chọn mùa vụ để xem sản lượng còn nhận được.'; return; }
    const unit = product ? product.unit : season.yieldUnit;
    box.innerHTML = `Sản lượng dự kiến <strong>${qty(season.estimatedYield)} ${esc(season.yieldUnit)}</strong>
      · Đã cam kết bao tiêu ${qty(season.offtakeCommitted)} ${esc(season.yieldUnit)}
      · Chiến dịch khác ${qty(season.otherCampaigns)} ${esc(season.yieldUnit)}
      <br>Mục tiêu tối đa còn nhận: <strong>${qty(season.maxTarget)} ${esc(unit)}</strong> · Thu hoạch dự kiến ${day(season.estimatedHarvestDate)}`;
  }

  async function openForm(campaign) {
    const options = state.options || await loadOptions();
    if (!options) return;
    if (!campaign && !(options.products || []).length) { Utils.showToast(clean(options.message || 'Chưa có sản phẩm hoặc mùa vụ đủ điều kiện.'), 'error'); return; }
    state.editing = campaign || null;
    const form = document.getElementById('campaign-form');
    form.reset();
    setErrors(form, {});
    document.getElementById('campaign-title').textContent = campaign ? 'Sửa chiến dịch đặt trước' : 'Tạo chiến dịch đặt trước';
    const products = [...(options.products || [])];
    if (campaign && !products.some((p) => p.productId === campaign.productId)) {
      products.unshift({ productId: campaign.productId, productName: campaign.productName, unit: campaign.unit });
    }
    form.productId.innerHTML = '<option value="">-- Chọn sản phẩm --</option>'
      + products.map((p) => `<option value="${p.productId}">${esc(p.productName)} (${esc(p.unit)})${p.hasOpenCampaign && (!campaign || campaign.productId !== p.productId) ? ' · đang có chiến dịch mở' : ''}</option>`).join('');
    const locked = campaign && campaign.status === 'Active';
    if (campaign) {
      form.campaignName.value = campaign.campaignName;
      form.productId.value = String(campaign.productId);
      fillSeasons(form, { id: campaign.cropSeasonId, name: campaign.seasonName, harvest: campaign.estimatedHarvestDate });
      form.preOrderPrice.value = campaign.preOrderPrice;
      form.targetQuantity.value = campaign.targetQuantity;
      form.maxPerCustomer.value = campaign.maxPerCustomer ?? '';
      form.startDate.value = campaign.startDate;
      form.cutOffDate.value = campaign.cutOffDate;
      form.deliveryFrom.value = campaign.deliveryFrom || '';
      form.deliveryTo.value = campaign.deliveryTo || '';
    } else {
      fillSeasons(form, null);
      form.startDate.value = new Date(Date.now() + 7 * 3600 * 1000).toISOString().slice(0, 10);
    }
    ['productId', 'cropSeasonId', 'preOrderPrice', 'startDate', 'cutOffDate', 'deliveryFrom', 'deliveryTo']
      .forEach((name) => { form[name].disabled = !!locked; });
    document.getElementById('locked-hint').style.display = locked ? 'block' : 'none';
    document.getElementById('btn-draft').style.display = campaign && campaign.status !== 'Draft' ? 'none' : '';
    document.getElementById('btn-open').textContent = campaign && campaign.status !== 'Draft' ? 'Lưu thay đổi' : 'Mở chiến dịch';
    document.getElementById('campaign-dialog').showModal();
  }

  function validate(form) {
    const e = {};
    const need = ['campaignName', 'productId', 'cropSeasonId', 'preOrderPrice', 'targetQuantity', 'maxPerCustomer', 'startDate', 'cutOffDate', 'deliveryFrom', 'deliveryTo'];
    need.forEach((k) => { if (!String(form[k].value).trim()) e[k] = 'Trường này là bắt buộc.'; });
    if (form.campaignName.value.trim() && form.campaignName.value.trim().length < 3) e.campaignName = 'Tên chiến dịch gồm 3–255 ký tự.';
    ['preOrderPrice', 'targetQuantity', 'maxPerCustomer'].forEach((k) => { if (form[k].value && Number(form[k].value) <= 0) e[k] = 'Giá trị phải lớn hơn 0.'; });
    if (Number(form.maxPerCustomer.value) > Number(form.targetQuantity.value)) e.maxPerCustomer = 'Không được vượt sản lượng mục tiêu.';
    const d = (k) => form[k].value;
    if (d('startDate') && d('cutOffDate') && d('startDate') > d('cutOffDate')) e.cutOffDate = 'Hạn chót phải từ ngày bắt đầu trở đi.';
    if (d('deliveryFrom') && d('deliveryTo') && d('deliveryFrom') > d('deliveryTo')) e.deliveryTo = 'Ngày giao đến phải sau ngày giao từ.';
    const season = (state.options?.seasons || []).find((s) => s.cropSeasonId === Number(form.cropSeasonId.value));
    if (season && !state.editing && season.maxTarget != null && Number(form.targetQuantity.value) > season.maxTarget) {
      e.targetQuantity = `Vượt mức mùa vụ còn nhận được. Tối đa: ${qty(season.maxTarget)}.`;
    }
    return e;
  }

  async function submitForm(event) {
    event.preventDefault();
    const form = event.target;
    const open = event.submitter ? event.submitter.value === 'open' : true;
    const e = validate(form);
    setErrors(form, e);
    if (Object.keys(e).length) return;
    const c = state.editing;
    const body = {
      campaignName: form.campaignName.value.trim(),
      productId: Number(form.productId.value), cropSeasonId: Number(form.cropSeasonId.value),
      preOrderPrice: Number(form.preOrderPrice.value), targetQuantity: Number(form.targetQuantity.value),
      maxPerCustomer: Number(form.maxPerCustomer.value),
      startDate: form.startDate.value, cutOffDate: form.cutOffDate.value,
      deliveryFrom: form.deliveryFrom.value, deliveryTo: form.deliveryTo.value,
      open, version: c ? c.version : null
    };
    const buttons = form.querySelectorAll('button[type=submit]');
    buttons.forEach((b) => { b.disabled = true; });
    const res = c
      ? await API.request(`${BASE}/${c.id}`, { method: 'PUT', body, suppressErrorToast: true })
      : await API.request(BASE, { method: 'POST', body, suppressErrorToast: true });
    buttons.forEach((b) => { b.disabled = false; });
    if (!res.success) {
      setErrors(form, fieldErrors(res));
      Utils.showToast(clean(res.error), 'error');
      if (res.code === 'MSG122') { document.getElementById('campaign-dialog').close(); load(); }
      return;
    }
    document.getElementById('campaign-dialog').close();
    state.options = null;
    Utils.showToast(clean(res.data.message), 'success');
    load();
  }

  // ---------- close / reschedule / cancel ----------

  async function openAction(kind, campaign) {
    let preview = null;
    if (kind === 'allocate') {
      const res = await API.request(`${BASE}/${campaign.id}/allocation`, { suppressErrorToast: true });
      if (!res.success) { Utils.showToast(clean(res.error), 'error'); return; }
      preview = res.data;
    }
    state.action = { kind, campaign };
    const title = { close: 'Đóng sớm chiến dịch', reschedule: 'Dời lịch giao', cancel: 'Hủy chiến dịch', allocate: 'Phân bổ hàng thu hoạch' }[kind];
    document.getElementById('action-title').textContent = `${title}: ${campaign.campaignName}`;
    const body = document.getElementById('action-body');
    if (kind === 'close') {
      body.innerHTML = '<p>Chiến dịch sẽ ngừng nhận đặt trước mới. Các đơn đặt trước hiện có được giữ nguyên điều khoản.</p>';
    } else if (kind === 'allocate') {
      const u = esc(preview.unit);
      body.innerHTML = `<p style="margin-top:0;">Hàng trong kho của mùa vụ được giao cho các đơn đặt trước đã thanh toán, theo thứ tự ai thanh toán trước. Đơn đã phân bổ chuyển sang <a href="orders.html">Xử lý đơn hàng</a> để xác nhận và giao như đơn thường. Phần còn dư trong lô vẫn bán như hàng thường.</p>
        <div class="po-capacity">Tồn kho khả dụng: <strong>${qty(preview.availableQuantity)} ${u}</strong> · Đơn chờ: <strong>${preview.waitingOrders}</strong> (${qty(preview.waitingQuantity)} ${u})<br>
        Nếu phân bổ bây giờ: đủ hàng cho <strong>${preview.servedOrdersNow}</strong> đơn (${qty(preview.servedNow)} ${u}).</div>
        ${preview.batches.length ? `<p class="acc-hint">Lô: ${preview.batches.map((b) => `${esc(b.batchCode)} (${qty(b.availableQuantity)} ${u})`).join(', ')}</p>` : '<p class="acc-hint">Chưa có lô thu hoạch nào của mùa vụ này trong kho. Hãy ghi nhận lô ở "Quản lý lô thu hoạch" trước.</p>'}
        <label style="display:flex; gap:8px; align-items:flex-start;"><input type="checkbox" name="lastHarvest" style="margin-top:4px;">
        <span>Đây là lần thu hoạch cuối của mùa vụ: đơn kế tiếp được giao phần còn lại, mọi phần thiếu được hoàn 100% cho khách.</span></label>`;
    } else if (kind === 'reschedule') {
      body.innerHTML = `<p class="muted" style="margin-top:0;">Chỉ được dời lịch một lần, sang khung giao kết thúc muộn hơn ${day(campaign.deliveryTo)}. Khách có đơn đang chờ sẽ được thông báo và có thể hủy để được hoàn 100%.</p>
        <div class="acc-grid"><label class="field"><span>Giao từ ngày *</span><input type="date" name="deliveryFrom" value="${esc(campaign.deliveryFrom || '')}"><small class="acc-err" data-error="deliveryFrom"></small></label>
        <label class="field"><span>Giao đến ngày *</span><input type="date" name="deliveryTo"><small class="acc-err" data-error="deliveryTo"></small></label></div>
        <label class="field"><span>Lý do (tối thiểu 20 ký tự) *</span><textarea name="reason" rows="3" maxlength="500"></textarea><small class="acc-err" data-error="reason"></small></label>`;
    } else {
      body.innerHTML = `<p>Mọi đơn đặt trước chưa thanh toán sẽ bị hủy; <strong>${Number(campaign.paidPreOrders || 0)}</strong> đơn đã thanh toán sẽ bị hủy và được tạo yêu cầu hoàn 100% (gồm phí giao) gửi bộ phận tài chính.</p>
        <label class="field"><span>Lý do (tối thiểu 20 ký tự) *</span><textarea name="reason" rows="3" maxlength="500"></textarea><small class="acc-err" data-error="reason"></small></label>`;
    }
    document.getElementById('action-submit').textContent = kind === 'cancel' ? 'Hủy chiến dịch' : kind === 'allocate' ? 'Phân bổ' : 'Xác nhận';
    document.getElementById('action-dialog').showModal();
  }

  async function submitAction(event) {
    event.preventDefault();
    const form = event.target;
    const { kind, campaign } = state.action;
    const body = { version: campaign.version };
    const e = {};
    if (kind === 'reschedule') {
      body.deliveryFrom = form.deliveryFrom.value; body.deliveryTo = form.deliveryTo.value;
      if (!body.deliveryFrom) e.deliveryFrom = 'Trường này là bắt buộc.';
      if (!body.deliveryTo) e.deliveryTo = 'Trường này là bắt buộc.';
      else if (campaign.deliveryTo && body.deliveryTo <= campaign.deliveryTo) e.deliveryTo = 'Phải muộn hơn ngày giao đến hiện tại.';
    }
    if (kind === 'allocate') body.lastHarvest = form.lastHarvest.checked;
    if (kind === 'reschedule' || kind === 'cancel') {
      body.reason = form.reason.value.trim();
      if (body.reason.length < 20) e.reason = 'Lý do gồm ít nhất 20 ký tự.';
    }
    setErrors(form, e);
    if (Object.keys(e).length) return;
    const button = document.getElementById('action-submit');
    button.disabled = true;
    const res = await API.request(`${BASE}/${campaign.id}/${kind}`, { method: 'POST', body, suppressErrorToast: true });
    button.disabled = false;
    if (!res.success) {
      setErrors(form, fieldErrors(res));
      Utils.showToast(clean(res.error), 'error');
      if (res.code === 'MSG122' || res.code === 'MSG202') { document.getElementById('action-dialog').close(); load(); }
      return;
    }
    document.getElementById('action-dialog').close();
    Utils.showToast(clean(res.data.message), 'success');
    load();
  }

  async function view(campaign) {
    const res = await API.request(`${BASE}/${campaign.id}`, { suppressErrorToast: true });
    if (!res.success) { Utils.showToast(clean(res.error), 'error'); return; }
    const c = res.data.campaign;
    const rows = res.data.preOrders || [];
    document.getElementById('detail-title').textContent = c.campaignName;
    document.getElementById('detail-body').innerHTML = `
      <p style="margin-top:0;">${badge(c.status)} · ${esc(c.productName)} · ${esc(c.seasonName)}</p>
      <p>Giá ${Utils.formatVND(c.preOrderPrice)} / ${esc(c.unit)} · Đã đặt ${qty(c.committedQuantity)} / ${qty(c.targetQuantity)} ${esc(c.unit)} · Còn nhận ${qty(c.remainingQuantity)} ${esc(c.unit)}</p>
      <p>Bán ${day(c.startDate)} – ${day(c.cutOffDate)} · Giao ${day(c.deliveryFrom)} – ${day(c.deliveryTo)}${c.rescheduled ? ` · <em>Đã dời lịch: ${esc(c.rescheduleReason)}</em>` : ''}</p>
      ${c.cancelReason ? `<p style="color:#ad6955;">Lý do hủy: ${esc(c.cancelReason)}</p>` : ''}
      <h3 style="margin:18px 0 8px;">Đơn đặt trước (${rows.length})</h3>
      ${!rows.length ? '<p class="muted">Chưa có đơn đặt trước.</p>' : `<div class="table-wrap" style="min-height:0;"><table style="min-width:0;"><thead><tr><th>Mã đơn</th><th>Khách hàng</th><th>Số lượng</th><th>Thành tiền</th><th>Thanh toán lúc</th><th>Trạng thái</th></tr></thead><tbody>
        ${rows.map((r) => `<tr><td>${esc(r.orderCode)}</td><td>${esc(r.customerName)}</td><td>${qty(r.quantity)} ${esc(c.unit)}</td><td>${Utils.formatVND(r.amount)}</td>
          <td>${r.paidAt ? esc(new Date(r.paidAt.endsWith('Z') ? r.paidAt : `${r.paidAt}Z`).toLocaleString('vi-VN')) : '—'}</td><td>${esc(ORDER_STATUS[r.status] || r.status)}</td></tr>`).join('')}
      </tbody></table></div>`}`;
    document.getElementById('detail-dialog').showModal();
  }

  document.addEventListener('DOMContentLoaded', () => {
    if (!Auth.requireAuth('Farmer')) return;
    document.getElementById('filter-form').onsubmit = (event) => {
      event.preventDefault();
      state.keyword = event.target.keyword.value.trim();
      state.status = event.target.status.value;
      state.page = 1;
      load();
    };
    document.getElementById('btn-new').onclick = () => openForm(null);
    const form = document.getElementById('campaign-form');
    form.onsubmit = submitForm;
    form.productId.onchange = () => fillSeasons(form, null);
    form.cropSeasonId.onchange = () => showCapacity(form);
    document.getElementById('action-form').onsubmit = submitAction;
    document.querySelectorAll('dialog [data-close]').forEach((b) => { b.onclick = () => b.closest('dialog').close(); });
    document.getElementById('campaign-list').addEventListener('click', (event) => {
      const button = event.target.closest('button[data-act]');
      if (!button) return;
      const campaign = state.items.find((c) => c.id === Number(button.dataset.id));
      if (!campaign) return;
      const act = button.dataset.act;
      if (act === 'view') view(campaign);
      else if (act === 'edit') openForm(campaign);
      else openAction(act, campaign);
    });
    load();
  });
})();
