/* UC-RC-09 Place Pre-Order: campaign, quantity (MSG206), address, Goship fee, confirm, then the SePay QR screen. */
(function () {
  const esc = (v) => Utils.escapeHtml(v == null ? '' : String(v));
  const clean = (v) => String(v ?? '').replace(/\bMSG(?:-CO-)?\d+\b:?\s*/g, '').trim();
  const day = (d) => d ? String(d).slice(0, 10).split('-').reverse().join('/') : '—';
  const qty = (v) => Number(v || 0).toLocaleString('vi-VN', { maximumFractionDigits: 3 });
  const campaignId = new URLSearchParams(location.search).get('campaignId');
  const state = { campaign: null, provinces: [], districts: [], wards: [], addresses: [], quote: null, busy: false };
  const ATTEMPT = `agrisustain:preorder-attempt:${campaignId}`;

  function notice(message) {
    const box = document.getElementById('page-notice');
    box.textContent = clean(message || '');
    box.style.display = message ? 'block' : 'none';
  }

  function placeKey(name = '') {
    return name.normalize('NFC').toLowerCase().replace(/\s+/g, ' ').trim()
      .replace(/^(thành phố|tỉnh|tp\.?|quận|huyện|thị xã|thị trấn|phường|xã)\s+/u, '');
  }

  function findPlace(options, code, name) {
    const byCode = code && options.find((item) => item.code === code);
    if (byCode) return byCode;
    const key = placeKey(name || '');
    const matches = key ? options.filter((item) => placeKey(item.name) === key) : [];
    return matches.length === 1 ? matches[0] : undefined;
  }

  function options(select, items, label) {
    select.innerHTML = `<option value="">${label}</option>` + items.map((x) => `<option value="${esc(x.code)}">${esc(x.name)}</option>`).join('');
  }

  async function loadDistricts(form, code, target) {
    form.districtCode.disabled = true; form.wardCode.disabled = true;
    options(form.wardCode, [], 'Chọn phường / xã');
    state.districts = [];
    if (!code) { options(form.districtCode, [], 'Chọn quận / huyện'); return; }
    const res = await API.request(`/checkout/provinces/${encodeURIComponent(code)}/districts`, { suppressErrorToast: true });
    state.districts = res.success ? res.data || [] : [];
    options(form.districtCode, state.districts, 'Chọn quận / huyện');
    form.districtCode.disabled = false;
    const found = target && findPlace(state.districts, target.districtCode, target.district);
    if (found) { form.districtCode.value = found.code; await loadWards(form, found.code, target); }
  }

  async function loadWards(form, code, target) {
    form.wardCode.disabled = true;
    state.wards = [];
    if (!code) { options(form.wardCode, [], 'Chọn phường / xã'); return; }
    const res = await API.request(`/checkout/districts/${encodeURIComponent(code)}/wards`, { suppressErrorToast: true });
    state.wards = res.success ? res.data || [] : [];
    options(form.wardCode, state.wards, 'Chọn phường / xã');
    form.wardCode.disabled = false;
    const found = target && findPlace(state.wards, target.wardCode, target.ward);
    if (found) form.wardCode.value = found.code;
  }

  async function applySaved(form, index) {
    const saved = state.addresses[index];
    if (!saved) return;
    form.recipientName.value = saved.recipientName || '';
    form.phone.value = saved.phone || '';
    form.detail.value = saved.detail || '';
    const province = findPlace(state.provinces, saved.provinceCode, saved.province);
    form.provinceCode.value = province ? province.code : '';
    await loadDistricts(form, province ? province.code : '', saved);
    invalidate();
  }

  function renderCampaign() {
    const c = state.campaign;
    document.getElementById('po-product').innerHTML = `${c.imageUrl ? `<img src="${esc(c.imageUrl)}" alt="${esc(c.productName)}">` : ''}
      <div><span class="po-badge">⏳ ${esc(clean(c.badge))}</span>
      <h2 style="margin:8px 0 2px;">${esc(c.productName)}</h2>
      <p class="muted" style="margin:0;">${esc(c.farmName)} · ${esc(c.seasonName)} · ${esc(c.campaignName)}</p>
      <p style="margin:6px 0 0;"><strong>${Utils.formatVND(c.preOrderPrice)}</strong> / ${esc(c.unit)} · Còn nhận ${qty(c.remainingQuantity)} ${esc(c.unit)}</p></div>`;
    document.getElementById('qty-hint').textContent = `Đơn vị: ${c.unit}${c.maxPerCustomer != null ? ` · Tối đa ${qty(c.maxPerCustomer)} ${c.unit} mỗi khách (tính cả đơn đặt trước đang chờ)` : ''}.`;
    document.getElementById('po-policy').innerHTML = `<strong>Chính sách hủy</strong><br>
      Hủy trước hết ngày ${day(c.cutOffDate)}: hoàn 100%. Sau ngày đó: hoàn 90% tiền hàng (10% bồi hoàn cho nông trại).
      Hoàn 100% nếu nông trại dời lịch giao hoặc đơn bị trễ (chưa giao xong khung ${day(c.deliveryFrom)} – ${day(c.deliveryTo)}).
      Khi đơn đã có hàng và đang chờ giao, bạn chỉ gửi được yêu cầu hủy: nông trại đồng ý thì hoàn 90% tiền hàng và toàn bộ phí giao
      (100% nếu đơn đã trễ hoặc bị dời lịch). Đơn đã giao cho đơn vị vận chuyển thì không hủy được. Phí giao luôn được hoàn đủ khi hàng chưa gửi đi.`;
  }

  function invalidate() {
    state.quote = null;
    paintAddressWarning();
    document.getElementById('btn-confirm').disabled = true;
    document.getElementById('po-summary').innerHTML = '<p class="muted">Thông tin đã thay đổi. Chọn “Tính phí giao hàng” để xem tổng tiền.</p>';
  }

  function paintAddressWarning() {
    const form = document.getElementById('po-form');
    const a = readForm(form).address;
    document.getElementById('detail-warning').textContent = AddressCheck.warning(a.detail, [a.ward, a.district, a.province],
      [...state.wards, ...state.districts, ...state.provinces].map((item) => item.name));
  }

  function readForm(form) {
    const province = state.provinces.find((x) => x.code === form.provinceCode.value);
    const district = state.districts.find((x) => x.code === form.districtCode.value);
    const ward = state.wards.find((x) => x.code === form.wardCode.value);
    return {
      campaignId: Number(campaignId),
      quantity: Number(form.quantity.value),
      address: {
        recipientName: form.recipientName.value.trim(), phone: form.phone.value.trim(),
        provinceCode: form.provinceCode.value, province: province ? province.name : '',
        districtCode: form.districtCode.value, district: district ? district.name : '',
        wardCode: form.wardCode.value, ward: ward ? ward.name : '',
        detail: form.detail.value.trim(), catalogVersion: ''
      },
      deliveryMethod: form.deliveryMethod.value,
      notes: form.notes.value.trim() || null
    };
  }

  function setErrors(map) {
    document.querySelectorAll('#po-form [data-error]').forEach((el) => { el.textContent = clean(map[el.dataset.error] || ''); });
  }

  // Same unit step as the ordinary cart: whole units, at least 1.
  function quantityError(raw) {
    const c = state.campaign;
    const value = Number(raw);
    if (String(raw).trim() === '' || !Number.isInteger(value) || value < 1) return `Số lượng phải là số nguyên từ 1 ${c.unit} trở lên.`;
    if (c.maxPerCustomer != null && value > c.maxPerCustomer) return `Bạn chỉ có thể đặt trước tối đa ${qty(c.maxPerCustomer)} ${c.unit}.`;
    if (value > c.remainingQuantity) return `Chiến dịch chỉ còn nhận ${qty(c.remainingQuantity)} ${c.unit}.`;
    return '';
  }

  function validate(body) {
    const e = {};
    const qtyError = quantityError(document.querySelector('#po-form [name="quantity"]').value);
    if (qtyError) e.quantity = qtyError;
    const a = body.address;
    if (a.recipientName.length < 2) e['address.recipientName'] = 'Nhập tên người nhận (2–100 ký tự).';
    if (!/^(0[35789][0-9]{8}|\+84[35789][0-9]{8})$/.test(a.phone)) e['address.phone'] = 'Số điện thoại di động Việt Nam không hợp lệ.';
    if (!a.provinceCode) e['address.provinceCode'] = 'Chọn tỉnh / thành.';
    if (!a.districtCode) e['address.districtCode'] = 'Chọn quận / huyện.';
    if (!a.wardCode) e['address.wardCode'] = 'Chọn phường / xã.';
    if (!a.detail) e['address.detail'] = 'Nhập địa chỉ chi tiết.';
    else if (AddressCheck.error(a.detail)) e['address.detail'] = AddressCheck.error(a.detail);
    return e;
  }

  function serverErrors(res) {
    const raw = (res.data && res.data.errors) || {};
    const map = {};
    Object.entries(raw).forEach(([k, v]) => {
      const key = k.split('.').map((part, i) => i === 0 ? part.charAt(0).toLowerCase() + part.slice(1) : part.charAt(0).toLowerCase() + part.slice(1)).join('.');
      map[key] = Array.isArray(v) ? v[0] : v;
    });
    return map;
  }

  async function quote() {
    const form = document.getElementById('po-form');
    const body = readForm(form);
    const e = validate(body);
    setErrors(e);
    if (Object.keys(e).length) return;
    const button = document.getElementById('btn-quote');
    button.disabled = true; button.textContent = 'Đang tính…';
    const res = await API.request('/preorders/quotes', { method: 'POST', body, suppressErrorToast: true });
    button.disabled = false; button.textContent = 'Tính phí giao hàng';
    if (!res.success) {
      setErrors(serverErrors(res));
      Utils.showToast(clean(res.error), 'error');
      if (res.code === 'MSG207' || res.code === 'PRODUCT_IN_STOCK') notice(res.error);
      return;
    }
    state.quote = res.data;
    const q = res.data;
    document.getElementById('po-summary').innerHTML = `
      <div class="po-row"><span>${esc(q.productName)} × ${qty(q.input.quantity)} ${esc(q.unit)}</span><span>${Utils.formatVND(q.subtotal)}</span></div>
      <div class="po-row"><span>Phí giao hàng</span><span>${Utils.formatVND(q.deliveryFee)}</span></div>
      <div class="po-row po-total"><span>Tổng thanh toán</span><span>${Utils.formatVND(q.total)}</span></div>
      <p class="acc-hint">Giao dự kiến ${day(q.deliveryFrom)} – ${day(q.deliveryTo)} · Bản tóm tắt có hiệu lực 5 phút.</p>`;
    document.getElementById('btn-confirm').disabled = false;
  }

  async function place() {
    if (state.busy) return;
    let pending = null;
    try { pending = JSON.parse(sessionStorage.getItem(ATTEMPT) || 'null'); } catch { pending = null; }
    if (!pending || !state.quote || pending.quoteId !== state.quote.id) {
      if (!state.quote) return;
      pending = { quoteId: state.quote.id, requestKey: crypto.randomUUID(), confirmed: true };
      sessionStorage.setItem(ATTEMPT, JSON.stringify(pending));
    }
    state.busy = true;
    const button = document.getElementById('btn-confirm');
    button.disabled = true; button.textContent = 'Đang tạo đơn…';
    const res = await API.request('/preorders', { method: 'POST', body: pending, suppressErrorToast: true });
    state.busy = false; button.textContent = 'Xác nhận đặt trước';
    if (!res.success) {
      if (res.status) sessionStorage.removeItem(ATTEMPT);
      Utils.showToast(clean(res.error), 'error');
      if (res.code === 'QUOTE_EXPIRED' || res.code === 'MSG118') { await quote(); }
      else button.disabled = false;
      return;
    }
    sessionStorage.removeItem(ATTEMPT);
    const order = res.data;
    if (order.isDuplicate) Utils.showToast('Yêu cầu đã được xử lý, đang mở đơn đặt trước đã có.', 'info');
    const target = `payment.html?orderCode=${encodeURIComponent(order.code)}&amount=${encodeURIComponent(order.total)}&method=SePay&orderId=${encodeURIComponent(order.code)}&expiresAt=${encodeURIComponent(order.reservationExpiresAt || '')}`;
    setTimeout(() => { window.location.href = target; }, order.isDuplicate ? 1500 : 0);
  }

  async function init() {
    if (!/^\d+$/.test(campaignId || '')) { notice('Vui lòng chọn sản phẩm đặt trước từ trang sản phẩm.'); return; }
    const [campaignRes, provincesRes, contextRes] = await Promise.all([
      API.request(`/preorders/campaigns/${campaignId}`, { suppressErrorToast: true }),
      API.request('/checkout/provinces', { suppressErrorToast: true }),
      API.request('/checkout', { suppressErrorToast: true })
    ]);
    if (!campaignRes.success) { notice(campaignRes.error || 'Không tìm thấy chiến dịch đặt trước.'); return; }
    state.campaign = campaignRes.data;
    if (!state.campaign.canPreOrder) {
      notice(state.campaign.message || (state.campaign.productInStock
        ? 'Sản phẩm đang có hàng sẵn. Vui lòng mua trực tiếp từ trang sản phẩm.' : 'Chiến dịch hiện không nhận đặt trước.'));
      return;
    }
    if (!provincesRes.success) { notice(provincesRes.error || 'Không tải được danh mục địa chỉ Goship.'); return; }
    state.provinces = provincesRes.data || [];
    state.addresses = contextRes.success ? contextRes.data.addresses || [] : [];
    const form = document.getElementById('po-form');
    options(form.provinceCode, state.provinces, 'Chọn tỉnh / thành');
    options(form.districtCode, [], 'Chọn quận / huyện');
    options(form.wardCode, [], 'Chọn phường / xã');
    renderCampaign();
    document.getElementById('po-page').style.display = '';
    if (state.addresses.length) {
      const select = document.getElementById('saved-address');
      select.innerHTML = state.addresses.map((a, i) => `<option value="${i}">${esc(a.recipientName)} · ${esc(a.detail)}, ${esc(a.ward)}, ${esc(a.district)}, ${esc(a.province)}</option>`).join('')
        + '<option value="">Nhập địa chỉ khác</option>';
      document.getElementById('saved-wrap').style.display = '';
      select.onchange = () => { if (select.value !== '') applySaved(form, Number(select.value)); };
      await applySaved(form, 0);
    }
    form.provinceCode.onchange = async () => { await loadDistricts(form, form.provinceCode.value, null); invalidate(); };
    form.districtCode.onchange = async () => { await loadWards(form, form.districtCode.value, null); invalidate(); };
    form.wardCode.onchange = invalidate;
    ['quantity', 'recipientName', 'phone', 'detail', 'deliveryMethod', 'notes'].forEach((name) => form[name].addEventListener('input', invalidate));
    form.quantity.addEventListener('input', () => {
      const el = form.querySelector('[data-error="quantity"]');
      if (el) el.textContent = quantityError(form.quantity.value);
    });
    form.onsubmit = (event) => { event.preventDefault(); quote(); };
    document.getElementById('btn-quote').onclick = quote;
    document.getElementById('btn-confirm').onclick = place;
  }

  document.addEventListener('DOMContentLoaded', () => {
    if (!Auth.requireAuth('RetailCustomer')) return;
    init();
  });
})();
