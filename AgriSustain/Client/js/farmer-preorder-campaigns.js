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
    PendingPayment: 'Chờ thanh toán', AwaitingHarvest: 'Chờ thu hoạch', Cancelled: 'Đã hủy', Pending: 'Đã phân bổ hàng',
    Processing: 'Đã phân bổ, đang xử lý giao', Completed: 'Hoàn thành'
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
    if (state.productId) params.set('productId', state.productId);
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
    fillProductFilter(state.items);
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
            <td>${badge(c.status)}${c.rescheduled ? '<div class="acc-hint">Đã dời lịch giao</div>' : ''}${stockHint(c)}</td>
            <td>${Utils.formatVND(c.preOrderPrice)}<div class="acc-hint">/ ${esc(c.unit)}</div></td>
            <td>${qty(c.committedQuantity)} / ${qty(c.targetQuantity)} ${esc(c.unit)}<div class="po-progress"><span style="width:${pct}%"></span></div>
              ${c.heldQuantity > 0 ? `<div class="acc-hint">Đang giữ chờ thanh toán: ${qty(c.heldQuantity)}</div>` : ''}</td>
            <td>${day(c.deliveryFrom)} – ${day(c.deliveryTo)}</td>
            <td><div class="po-actions"><button type="button" class="acc-btn" data-act="view" data-id="${c.id}">Xem</button>
              ${(c.actions || []).map((a) => `<button type="button" class="acc-btn" data-act="${esc(a)}" data-id="${c.id}">${{ edit: 'Sửa', close: 'Đóng sớm', reschedule: 'Dời lịch', cancel: 'Hủy', allocate: 'Phân bổ hàng', releaseStock: 'Mở bán thường' }[a] || esc(a)}</button>`).join('')}</div></td>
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

  // UC-FAR-05 list filter by product: the Farmer's products from the options and from the campaigns already listed.
  const filterProducts = new Map();
  function fillProductFilter(items) {
    (state.options?.products || []).forEach((p) => filterProducts.set(String(p.productId), p.productName));
    (items || []).forEach((c) => { if (c.productId) filterProducts.set(String(c.productId), c.productName); });
    const select = document.getElementById('filter-form').productId;
    const current = select.value;
    select.innerHTML = '<option value="">Tất cả</option>' + [...filterProducts]
      .sort((a, b) => a[1].localeCompare(b[1], 'vi'))
      .map(([id, name]) => `<option value="${esc(id)}">${esc(name)}</option>`).join('');
    select.value = filterProducts.has(current) ? current : '';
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
    else if (seasons.length === 1) { form.cropSeasonId.value = String(seasons[0].cropSeasonId); suggestDates(form); }
    showCapacity(form);
  }

  function currentProduct(form) {
    return (state.options?.products || []).find((p) => p.productId === Number(form.productId.value))
      || (state.editing && state.editing.productId === Number(form.productId.value)
        ? { productId: state.editing.productId, productName: state.editing.productName, unit: state.editing.unit } : null);
  }

  function currentSeason(form) {
    const id = Number(form.cropSeasonId.value);
    return (state.options?.seasons || []).find((s) => s.cropSeasonId === id)
      || (state.editing && state.editing.cropSeasonId === id
        ? { cropSeasonId: id, seasonName: state.editing.seasonName, estimatedHarvestDate: state.editing.estimatedHarvestDate } : null);
  }

  const addDays = (iso, n) => { const d = new Date(`${iso}T00:00:00Z`); d.setUTCDate(d.getUTCDate() + n); return d.toISOString().slice(0, 10); };

  // Step 1: harvest day and the most that can be sold in advance; units follow the product ("đ/kg", "kg").
  function showCapacity(form) {
    const product = currentProduct(form);
    const season = currentSeason(form);
    const unit = product ? product.unit : '';
    document.querySelectorAll('#campaign-form [data-suffix="unit"]').forEach((el) => { el.textContent = unit; });
    document.querySelector('#campaign-form [data-suffix="price"]').textContent = unit ? `đ/${unit}` : 'đ';
    priceHint(form);
    document.getElementById('harvest-day').textContent = season ? day(season.estimatedHarvestDate) : '—';
    const box = document.getElementById('capacity-box');
    if (!season) {
      box.innerHTML = '<span class="po-chip muted">Chọn mùa vụ để xem ngày thu hoạch và số lượng có thể bán trước.</span>';
      document.getElementById('hint-target').textContent = '';
    } else {
      box.innerHTML = `<span class="po-chip">🌱 Thu hoạch dự kiến ${day(season.estimatedHarvestDate)}</span>`
        + (season.maxTarget != null ? `<span class="po-chip">📦 Có thể bán trước tối đa ${qty(seasonMax(season))} ${esc(unit)}</span>` : '');
      document.getElementById('hint-target').textContent = season.maxTarget != null && !state.editing ? `Tối đa ${qty(season.maxTarget)} ${unit}` : '';
    }
    updatePreview(form);
  }

  // Step 2: retail price for reference; above it is refused (MSG212), below half of it is only a warning.
  function priceHint(form) {
    const product = currentProduct(form);
    const hint = document.getElementById('hint-price');
    const retail = product?.baseRetailPrice;
    if (!retail) { hint.textContent = ''; hint.style.color = ''; return; }
    const price = Number(form.preOrderPrice.value);
    let text = `Giá bán lẻ hiện tại: ${Utils.formatVND(retail)}/${product.unit}. Giá đặt trước không cao hơn giá này.`;
    let color = '';
    if (price > retail) { text = `Cao hơn giá bán lẻ (${Utils.formatVND(retail)}/${product.unit}) – không được phép.`; color = '#b3261e'; }
    else if (price > 0 && price < retail / 2) { text = `Thấp hơn 50% giá bán lẻ (${Utils.formatVND(retail)}/${product.unit}). Kiểm tra lại có gõ nhầm không.`; color = '#9a5b00'; }
    hint.textContent = text;
    hint.style.color = color;
  }

  // Allocation with nothing in stock: say why (season not planted yet, or no batch recorded) and where to go.
  function noStockHint(preview) {
    const notPlanted = preview.seasonStatus === 'Planned' || preview.seasonStatus === 'Planning';
    return notPlanted
      ? '<p class="po-note">Mùa vụ của chiến dịch đang ở trạng thái <strong>Kế hoạch</strong> nên chưa ghi được lô thu hoạch. Vào <a href="crop-seasons.html">Quản lý mùa vụ</a> bấm <em>Bắt đầu trồng</em>, sau đó ghi lô ở <a href="harvest-batches.html">Quản lý lô thu hoạch</a>.</p>'
      : '<p class="po-note">Kho đặt trước của mùa vụ này hiện không còn hàng (chưa ghi lô, đã phân bổ / giữ hết, hoặc lô không còn đủ hạn sử dụng). Ghi thêm lô ở <a href="harvest-batches.html">Quản lý lô thu hoạch</a> (chọn đúng sản phẩm và mùa vụ của chiến dịch), rồi quay lại phân bổ.</p>';
  }

  // The season's room for this campaign: when editing, the campaign's own current target is part of "other campaigns".
  function seasonMax(season) {
    const own = state.editing && state.editing.cropSeasonId === season.cropSeasonId ? Number(state.editing.targetQuantity || 0) : 0;
    return Number(season.maxTarget) + own;
  }

  // Step 3: suggest dates around the harvest for a new campaign (only fills empty fields).
  // BR-PRE-07: the delivery window is at most 3 days (both ends counted): Giao đến ≤ Giao từ + 2.
  const WINDOW_DAYS = 3;
  function limitWindow(form, minTo) {
    const from = form.deliveryFrom.value;
    const to = form.deliveryTo;
    if (!from) { to.removeAttribute('min'); to.removeAttribute('max'); return; }
    const low = minTo && minTo > from ? minTo : from;
    const high = addDays(from, WINDOW_DAYS - 1);
    to.min = low;
    to.max = high;
    if (to.value && (to.value < low || to.value > high)) to.value = low <= high ? high : '';
    // Reschedule: with this Giao từ no Giao đến fits (later than the old window and at most 3 days): say which Giao từ works.
    const hint = form.querySelector('[data-error="deliveryTo"]');
    if (hint && minTo) {
      const earliestFrom = addDays(minTo, -(WINDOW_DAYS - 1));
      hint.textContent = low > high
        ? `Với Giao từ ${day(from)} không còn ngày Giao đến hợp lệ (phải sau ${day(addDays(minTo, -1))} và tối đa ${day(high)}). Hãy chọn Giao từ từ ngày ${day(earliestFrom > (form.deliveryFrom.min || '') ? earliestFrom : form.deliveryFrom.min)} trở đi.`
        : '';
    }
  }
  function windowError(from, to) {
    if (!from || !to) return null;
    if (from > to) return 'Ngày giao đến phải từ ngày giao từ trở đi.';
    return to > addDays(from, WINDOW_DAYS - 1) ? `Khung giao tối đa ${WINDOW_DAYS} ngày (đến ${day(addDays(from, WINDOW_DAYS - 1))}).` : null;
  }

  function suggestDates(form) {
    const season = currentSeason(form);
    if (state.editing || !season) return;
    const harvest = season.estimatedHarvestDate;
    const today = new Date(Date.now() + 7 * 3600 * 1000).toISOString().slice(0, 10);
    if (!form.startDate.value) form.startDate.value = today;
    if (!form.cutOffDate.value) form.cutOffDate.value = addDays(harvest, -3) >= today ? addDays(harvest, -3) : today;
    if (!form.deliveryFrom.value) form.deliveryFrom.value = addDays(harvest, 2);
    if (!form.deliveryTo.value) form.deliveryTo.value = addDays(form.deliveryFrom.value, WINDOW_DAYS - 1);
    limitWindow(form);
    const product = currentProduct(form);
    if (!form.campaignName.value.trim() && product) form.campaignName.value = `Đặt trước ${product.productName} – ${season.seasonName}`.slice(0, 255);
  }

  // Step 4: what customers will see on the product page.
  function updatePreview(form) {
    const product = currentProduct(form);
    const box = document.getElementById('po-preview');
    if (!product || !form.preOrderPrice.value) { box.innerHTML = '<span class="muted">Nhập giá để xem trước khách sẽ thấy gì.</span>'; return; }
    box.innerHTML = `<strong>Khách sẽ thấy:</strong> ⏳ Đặt trước · ${Utils.formatVND(Number(form.preOrderPrice.value))}/${esc(product.unit)}`
      + ` · Giao ${day(form.deliveryFrom.value)} – ${day(form.deliveryTo.value)} · Đặt trước hạn ${day(form.cutOffDate.value)}`
      + (form.maxPerCustomer.value ? ` · Tối đa ${qty(form.maxPerCustomer.value)} ${esc(product.unit)}/khách` : '');
  }

  async function openForm(campaign) {
    const options = state.options || await loadOptions();
    if (!options) return;
    if (!campaign && !(options.products || []).length) { Utils.showToast(clean(options.message || 'Chưa có sản phẩm hoặc mùa vụ đủ điều kiện.'), 'error'); return; }
    state.editing = campaign || null;
    const form = document.getElementById('campaign-form');
    form.reset();
    form.deliveryTo.removeAttribute('min'); form.deliveryTo.removeAttribute('max');
    delete form.dataset.checked;
    setErrors(form, {});
    document.getElementById('campaign-title').textContent = campaign ? 'Sửa chiến dịch đặt trước' : 'Tạo chiến dịch đặt trước';
    const products = [...(options.products || [])];
    if (campaign && !products.some((p) => p.productId === campaign.productId)) {
      products.unshift({ productId: campaign.productId, productName: campaign.productName, unit: campaign.unit });
    }
    form.productId.innerHTML = '<option value="">-- Chọn sản phẩm --</option>'
      + products.map((p) => `<option value="${p.productId}">${esc(p.productName)} (${esc(p.unit)})${p.hasOpenCampaign && (!campaign || campaign.productId !== p.productId) ? ' (đang có chiến dịch mở)' : ''}</option>`).join('');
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
      limitWindow(form);
      showCapacity(form);
    } else {
      if (products.length === 1) form.productId.value = String(products[0].productId);
      fillSeasons(form, null);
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
    if (Number(form.maxPerCustomer.value) > Number(form.targetQuantity.value)) e.maxPerCustomer = 'Không được vượt tổng số nhận đặt.';
    const retail = currentProduct(form)?.baseRetailPrice;
    if (!form.preOrderPrice.disabled && retail > 0 && Number(form.preOrderPrice.value) > retail) {
      e.preOrderPrice = `Giá đặt trước không được cao hơn giá bán lẻ hiện tại (${Utils.formatVND(retail)}/${currentProduct(form).unit}).`;
    }
    const d = (k) => form[k].value;
    if (d('startDate') && d('cutOffDate') && d('startDate') > d('cutOffDate')) e.cutOffDate = 'Hạn chót phải từ ngày bắt đầu trở đi.';
    const windowMsg = windowError(d('deliveryFrom'), d('deliveryTo'));
    if (windowMsg) e.deliveryTo = windowMsg;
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
    form.dataset.checked = '1';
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

  // Harvest of a pre-order season stays off the marketplace until the Farmer opens it (UC-FAR-05).
  function stockHint(c) {
    if (c.stockReleasedAt) return '<div class="acc-hint">Đã mở bán thường</div>';
    return ['Upcoming', 'Active', 'Closed', 'Fulfilling'].includes(c.status)
      ? '<div class="acc-hint">Hàng thu hoạch đang giữ cho đặt trước</div>' : '';
  }

  // ---------- close / reschedule / cancel / allocate / open for sale ----------

  // In-page confirmation (no browser alert): resolves true when the Farmer agrees.
  function askConfirm(title, html, okLabel, danger) {
    const dialog = document.getElementById('confirm-dialog');
    document.getElementById('confirm-title').textContent = title;
    document.getElementById('confirm-body').innerHTML = html;
    const ok = document.getElementById('confirm-ok');
    ok.textContent = okLabel || 'Đồng ý';
    ok.style.background = danger ? '#ad6955' : '';
    ok.style.borderColor = danger ? '#ad6955' : '';
    return new Promise((resolve) => {
      const done = (value) => { dialog.onclick = null; dialog.oncancel = null; dialog.close(); resolve(value); };
      dialog.onclick = (event) => {
        const button = event.target.closest('[data-confirm]');
        if (button) done(button.dataset.confirm === 'yes');
      };
      dialog.oncancel = (event) => { event.preventDefault(); done(false); };
      dialog.showModal();
    });
  }

  // Allocate one pre-order at a time (UC-FAR-05): the Farmer picks the order; the list shows the earliest payment first.
  function renderAllocation(body) {
    const preview = state.preview;
    const u = esc(preview.unit);
    const queue = preview.queue || [];
    const stock = preview.availableQuantity;
    body.innerHTML = `<p style="margin-top:0;">Chọn đơn để phân bổ. Danh sách xếp ai thanh toán trước lên đầu. Đơn được phân bổ chuyển sang <a href="orders.html">Xử lý đơn hàng</a> ở trạng thái <strong>Sẵn sàng giao</strong>. Hàng của mùa vụ đang được giữ cho đơn đặt trước (trên sàn hiển thị hết hàng); khi xử lý xong các đơn, bấm <strong>Mở bán thường</strong> để bán phần còn dư.</p>
      <div class="po-capacity">Tồn kho cho đặt trước: <strong>${qty(stock)} ${u}</strong> · Đơn chờ: <strong>${preview.waitingOrders}</strong> (${qty(preview.waitingQuantity)} ${u})</div>
      ${preview.batches.length ? `<p class="acc-hint">Lô: ${preview.batches.map((b) => `${esc(b.batchCode)} (${qty(b.availableQuantity)} ${u}${b.heldQuantity > 0 ? `, giữ cho đặt trước ${qty(b.heldQuantity)}` : ''})`).join(', ')}</p>` : noStockHint(preview)}
      ${!queue.length ? '<p class="muted">Không còn đơn đặt trước nào chờ hàng.</p>' : `<div class="table-wrap" style="min-height:0;"><table style="min-width:0;"><thead><tr><th>Thứ tự</th><th>Đơn / khách</th><th>Thanh toán lúc</th><th class="nw">Kho / cần</th><th>Thao tác</th></tr></thead><tbody>
        ${queue.map((r) => {
          const need = r.need ?? r.quantity;
          const kept = r.kept || 0;
          const enough = stock >= need;
          const have = kept + Math.min(stock, need);
          const replyBy = r.replyBy ? new Date(r.replyBy.endsWith('Z') ? r.replyBy : `${r.replyBy}Z`).toLocaleString('vi-VN') : '';
          const lateNote = r.late && r.hardDeadline ? `<div class="acc-hint" style="color:#ad6955;">Trễ khung giao · hạn cuối ${day(r.hardDeadline)}</div>` : '';
          const proposalNote = r.proposal === 'Pending'
            ? `<div class="acc-hint" style="color:#9a5b00;">Đã giữ ${qty(kept)} ${u} · chờ khách trả lời đề xuất giao muộn (hạn ${esc(replyBy)})</div>`
            : r.proposal === 'Wait'
              ? `<div class="acc-hint" style="color:#1d5f8a;">Khách đồng ý chờ · đã giữ ${qty(kept)} ${u} · giao đủ trước ${day(r.proposalDate)}</div>`
              : kept > 0 ? `<div class="acc-hint" style="color:#1d5f8a;">Đã giữ ${qty(kept)} ${u} cho đơn</div>` : '';
          let actions;
          if (enough) {
            actions = `<button type="button" class="acc-btn primary" data-alloc="${r.orderId}">${kept > 0 ? `Phân bổ phần còn lại (${qty(need)} ${u})` : 'Phân bổ'}</button>`;
          } else if (r.proposal === 'Pending') {
            actions = '<span class="acc-hint">Chờ khách chọn</span>';
          } else {
            actions = (stock > 0 ? `<button type="button" class="acc-btn" data-keep="${r.orderId}">Giữ cho đơn (${qty(Math.min(stock, need))} ${u})</button>` : '')
              + (r.late && !r.proposal ? `<button type="button" class="acc-btn" data-propose="${r.orderId}">Đề xuất giao muộn</button>` : '');
            if (!actions) actions = '<span class="acc-hint">Chờ thu hoạch thêm</span>';
          }
          return `<tr><td>#${r.position}</td><td>${esc(r.orderCode)}<div class="acc-hint">${esc(r.customerName)}</div>${lateNote}${proposalNote}</td>
            <td>${r.paidAt ? esc(new Date(r.paidAt.endsWith('Z') ? r.paidAt : `${r.paidAt}Z`).toLocaleString('vi-VN')) : '—'}</td>
            <td class="nw"><strong style="color:${enough ? '#2f6b4f' : '#ad6955'};">${qty(have)}/${qty(r.quantity)} ${u}</strong></td>
            <td><div class="po-actions">${actions}</div></td></tr>`;
        }).join('')}
      </tbody></table></div>`}
      <p class="po-note" style="margin-top:10px;">"Giữ cho đơn": giữ phần đang có cho khách trong khung giao (khách không bị báo); có thêm hàng thì bấm Phân bổ phần còn lại để giao một lần.<br>"Đề xuất giao muộn" (khi đơn đã trễ khung giao): hẹn ngày giao đủ, tối đa đến Giao đến + 3 ngày; khách chọn chờ / nhận phần đã giữ / hủy trong 24 giờ. Hết hạn cuối mà chưa đủ: hệ thống giao phần đã giữ (hoàn phần thiếu) hoặc hủy hoàn 100% nếu chưa giữ gì.<br>Chỉ tính lô còn ít nhất 5 ngày sử dụng khi tới tay khách (2 ngày vận chuyển).<br>Không còn thu hoạch nữa: tích <strong>"Đây là lô thu hoạch cuối của mùa vụ"</strong> ở dưới rồi bấm <strong>Phân bổ lô cuối</strong>: kho còn lại chia cho các đơn theo thứ tự thanh toán, đơn nào thiếu được hoàn tiền phần thiếu, đơn không có gì bị hủy và hoàn 100%.</p>`;
  }

  // Keep for the order inside the delivery window (no notice to the customer).
  async function keepOne(orderId) {
    const { campaign } = state.action;
    const queue = state.preview?.queue || [];
    const row = queue.find((r) => r.orderId === orderId);
    // Same soft warning as Phân bổ: an order paid earlier is still waiting (not blocked).
    const earlier = row ? queue.filter((r) => r.position < row.position) : [];
    if (earlier.length && !(await askConfirm('Bỏ qua đơn thanh toán trước?',
      `<p style="margin-top:0;">Đơn <strong>#${earlier[0].position}</strong> của <strong>${esc(earlier[0].customerName)}</strong> thanh toán trước vẫn chưa được phân bổ.</p><p>Vẫn giữ hàng cho đơn <strong>#${row.position}</strong> (${esc(row.customerName)})?</p>`,
      `Giữ cho đơn #${row.position}`))) return;
    const res = await API.request(`${BASE}/${campaign.id}/orders/${orderId}/keep`,
      { method: 'POST', body: { version: campaign.version }, suppressErrorToast: true });
    await afterQueueAction(res);
  }

  // Late-delivery proposal: promise the whole quantity on a day up to Giao đến + 3; the customer chooses within 24 hours.
  async function proposeOne(orderId) {
    const { campaign } = state.action;
    const preview = state.preview;
    const row = (preview.queue || []).find((r) => r.orderId === orderId);
    if (!row) return;
    const u = esc(preview.unit);
    const iso = (d) => d.toLocaleDateString('en-CA');
    const tomorrow = new Date(); tomorrow.setDate(tomorrow.getDate() + 1);
    const max = row.hardDeadline || iso(tomorrow);
    const kept = (row.kept || 0) + Math.min(preview.availableQuantity, row.need ?? row.quantity);
    const html = `<p style="margin-top:0;">Đơn <strong>${esc(row.orderCode)}</strong> (${esc(row.customerName)}) đã trễ khung giao. Đang có <strong>${qty(kept)}/${qty(row.quantity)} ${u}</strong> cho khách (phần này được giữ riêng); khi đủ hàng, cả ${qty(row.quantity)} ${u} giao một lần.</p>
      <label class="field" style="display:block; margin-bottom:10px;"><span>Ngày giao đủ (tối đa ${day(max)})</span>
        <input type="date" id="propose-date" value="${max}" min="${iso(tomorrow)}" max="${max}" style="display:block; margin-top:4px;"></label>
      <label class="field" style="display:block;"><span>Lý do gửi khách (không bắt buộc)</span>
        <textarea id="propose-note" maxlength="500" rows="2" style="width:100%; margin-top:4px;" placeholder="Ví dụ: Mưa lớn, dâu chín chậm"></textarea></label>
      <p class="acc-hint">Khách có 24 giờ để chọn: chờ đủ hàng / nhận ngay phần đã giữ (hoàn phần thiếu) / hủy đơn (hoàn 100%). Không trả lời, hoặc quá ngày hẹn mà chưa đủ: hệ thống giao phần đã giữ và hoàn phần thiếu (chưa giữ gì thì hủy hoàn 100%).</p>`;
    if (!(await askConfirm('Đề xuất giao muộn', html, 'Gửi đề xuất cho khách'))) return;
    const deliveryDate = document.getElementById('propose-date').value;
    const note = document.getElementById('propose-note').value.trim();
    if (!deliveryDate) { Utils.showToast('Hãy chọn ngày giao đủ.', 'error'); return; }
    const res = await API.request(`${BASE}/${campaign.id}/orders/${orderId}/propose`,
      { method: 'POST', body: { deliveryDate, note: note || null, version: campaign.version }, suppressErrorToast: true });
    await afterQueueAction(res);
  }

  // Last harvest for the whole campaign: what is left goes to the waiting pre-orders in payment order; shortfalls are
  // refunded, pre-orders that get nothing are cancelled and refunded 100%; the hold ends.
  async function lastHarvestAll() {
    const preview = state.preview;
    const u = esc(preview.unit);
    let left = preview.availableQuantity;
    const lines = (preview.queue || []).map((r) => {
      const need = r.need ?? r.quantity;
      const give = Math.max(0, Math.min(left, need));
      left -= give;
      const have = (r.kept || 0) + give;
      const result = have >= r.quantity ? 'đủ hàng'
        : have > 0 ? `giao ${qty(have)}/${qty(r.quantity)} ${u}, hoàn phần thiếu` : 'hủy, hoàn 100%';
      return `<li>#${r.position} ${esc(r.customerName)} (${esc(r.orderCode)}): <strong>${result}</strong></li>`;
    }).join('');
    const html = `<p style="margin-top:0;">Xác nhận đây là <strong>lô thu hoạch cuối</strong> của mùa vụ. Kho còn lại được chia theo thứ tự thanh toán:</p>
      <ul style="margin:0 0 10px 18px; padding:0;">${lines}</ul>
      <p class="acc-hint">Khách được thông báo kèm lời xin lỗi. Sau bước này không giữ hàng cho đặt trước nữa.</p>`;
    if (!(await askConfirm('Phân bổ lô cuối', html, 'Xác nhận lô cuối', true))) return;
    const { campaign } = state.action;
    const res = await API.request(`${BASE}/${campaign.id}/allocate`,
      { method: 'POST', body: { lastHarvest: true, version: campaign.version }, suppressErrorToast: true });
    await afterQueueAction(res);
  }

  async function afterQueueAction(res) {
    const { campaign } = state.action;
    if (!res.success) {
      Utils.showToast(clean(res.error), 'error');
      if (res.code === 'MSG122') { document.getElementById('action-dialog').close(); load(); }
      return;
    }
    Utils.showToast(clean(res.data.message), 'success');
    state.action.campaign = res.data.campaign;
    const refreshed = await API.request(`${BASE}/${campaign.id}/allocation`, { suppressErrorToast: true });
    if (refreshed.success) {
      state.preview = refreshed.data;
      renderAllocation(document.getElementById('action-body'));
      const any = (refreshed.data.queue || []).length > 0;
      document.getElementById('last-harvest-box').style.display = any ? 'inline-flex' : 'none';
      document.getElementById('last-harvest-check').checked = false;
      const submit = document.getElementById('action-submit');
      submit.style.display = any ? '' : 'none';
      submit.disabled = true;
    }
    load();
  }

  async function allocateOne(orderId, last) {
    const { campaign } = state.action;
    const preview = state.preview;
    const queue = preview.queue || [];
    const row = queue.find((r) => r.orderId === orderId);
    if (!row) return;
    const earlier = queue.filter((r) => r.position < row.position);
    if (earlier.length && !(await askConfirm('Bỏ qua đơn thanh toán trước?',
      `<p style="margin-top:0;">Đơn <strong>#${earlier[0].position}</strong> của <strong>${esc(earlier[0].customerName)}</strong> thanh toán trước vẫn chưa được phân bổ.</p><p>Vẫn phân bổ cho đơn <strong>#${row.position}</strong> (${esc(row.customerName)})?</p>`,
      `Phân bổ đơn #${row.position}`))) return;
    if (last) {
      const kept = row.kept || 0;
      const served = kept + Math.max(0, Math.min(preview.availableQuantity, row.need ?? row.quantity));
      const others = queue.length - 1;
      const u = esc(preview.unit);
      const html = (served > 0
        ? `<p style="margin-top:0;">Đây là <strong>lô cuối</strong> của mùa vụ. Đơn <strong>${esc(row.orderCode)}</strong> (${esc(row.customerName)}) sẽ nhận <strong>${qty(served)}/${qty(row.quantity)} ${u}</strong>.</p>
           <div class="po-capacity">Phần thiếu <strong>${qty(row.quantity - served)} ${u}</strong> được hoàn 100% cho khách, kèm thông báo xin lỗi. Đơn chuyển sang <strong>Sẵn sàng giao</strong>.</div>`
        : `<p style="margin-top:0;">Kho đã hết: đơn <strong>${esc(row.orderCode)}</strong> (${esc(row.customerName)}) sẽ bị <strong>hủy và hoàn 100%</strong>.</p>`)
        + (others > 0 ? `<p class="po-note">${others} đơn còn chờ khác: đơn đã được giữ một phần sẽ nhận phần đó (hoàn phần thiếu), đơn chưa có gì bị hủy và hoàn 100%.</p>` : '')
        + '<p class="acc-hint">Sau bước này không thể giữ hàng cho đặt trước nữa.</p>';
      if (!(await askConfirm('Phân bổ lô cuối', html, 'Xác nhận lô cuối', true))) return;
    }
    const res = await API.request(`${BASE}/${campaign.id}/orders/${orderId}/allocate`,
      { method: 'POST', body: { lastHarvest: !!last, version: campaign.version }, suppressErrorToast: true });
    if (!res.success) {
      Utils.showToast(clean(res.error), 'error');
      if (res.code === 'MSG122') { document.getElementById('action-dialog').close(); load(); }
      return;
    }
    Utils.showToast(clean(res.data.message), 'success');
    state.action.campaign = res.data.campaign;
    const refreshed = await API.request(`${BASE}/${campaign.id}/allocation`, { suppressErrorToast: true });
    if (refreshed.success) {
      state.preview = refreshed.data;
      renderAllocation(document.getElementById('action-body'));
      const any = (refreshed.data.queue || []).length > 0;
      document.getElementById('last-harvest-box').style.display = any ? 'inline-flex' : 'none';
      document.getElementById('last-harvest-check').checked = false;
      const submit = document.getElementById('action-submit');
      submit.style.display = any ? '' : 'none';
      submit.disabled = true;
    }
    load();
  }

  async function openAction(kind, campaign) {
    let preview = null;
    if (kind === 'allocate' || kind === 'releaseStock') {
      const res = await API.request(`${BASE}/${campaign.id}/allocation`, { suppressErrorToast: true });
      if (!res.success) { Utils.showToast(clean(res.error), 'error'); return; }
      preview = res.data;
    }
    state.preview = preview;
    state.action = { kind, campaign };
    const title = { close: 'Đóng sớm chiến dịch', reschedule: 'Dời lịch giao', cancel: 'Hủy chiến dịch', allocate: 'Phân bổ hàng thu hoạch', releaseStock: 'Mở bán thường' }[kind];
    document.getElementById('action-title').textContent = `${title}: ${campaign.campaignName}`;
    const body = document.getElementById('action-body');
    if (kind === 'close') {
      body.innerHTML = '<p>Chiến dịch sẽ ngừng nhận đặt trước mới. Các đơn đặt trước hiện có được giữ nguyên điều khoản.</p>';
    } else if (kind === 'allocate') {
      renderAllocation(body);
    } else if (kind === 'releaseStock') {
      const u = esc(preview.unit);
      const held = preview.batches.reduce((sum, b) => sum + (b.heldQuantity || 0), 0);
      body.innerHTML = preview.waitingOrders > 0
        ? `<p class="po-note" style="margin-top:0;">Còn <strong>${preview.waitingOrders}</strong> đơn đặt trước đang chờ hàng (${qty(preview.waitingQuantity)} ${u}). Hãy phân bổ hàng cho các đơn này, hoặc tích "Đây là lô thu hoạch cuối của mùa vụ" rồi bấm "Phân bổ lô cuối" trong Phân bổ hàng để hoàn tiền phần thiếu, rồi mới mở bán thường.</p>`
        : `<p style="margin-top:0;">Các đơn đặt trước đã được xử lý. Phần hàng còn lại sẽ hiện trên sàn để mọi khách hàng mua như hàng thường; các lô thu hoạch sau của mùa vụ cũng bán như hàng thường. Không thể giữ lại hàng cho đặt trước sau bước này.</p>
          <div class="po-capacity">Sẽ mở bán: <strong>${qty(held)} ${u}</strong></div>`;
    } else if (kind === 'reschedule') {
      body.innerHTML = `<p class="muted" style="margin-top:0;">Chỉ được dời lịch một lần, sang khung giao kết thúc muộn hơn ${day(campaign.deliveryTo)}. Khung giao tối đa ${WINDOW_DAYS} ngày, bắt đầu từ ngày dự kiến thu hoạch${campaign.estimatedHarvestDate ? ` (${day(campaign.estimatedHarvestDate)})` : ''}. Khách có đơn đang chờ sẽ được thông báo và có thể hủy để được hoàn 100%.</p>
        <div class="acc-grid"><label class="field"><span>Giao từ ngày *</span><input type="date" name="deliveryFrom" value="${esc(campaign.deliveryFrom || '')}"><small class="acc-err" data-error="deliveryFrom"></small></label>
        <label class="field"><span>Giao đến ngày *</span><input type="date" name="deliveryTo"><small class="acc-err" data-error="deliveryTo"></small></label></div>
        <label class="field"><span>Lý do (tối thiểu 20 ký tự) *</span><textarea name="reason" rows="3" maxlength="500"></textarea><small class="acc-err" data-error="reason"></small></label>`;
      const actionForm = document.getElementById('action-form');
      const minTo = campaign.deliveryTo ? addDays(campaign.deliveryTo, 1) : null;
      // The new window starts on or after the season's estimated harvest day and not in the past.
      const todayIso = new Date(Date.now() + 7 * 3600 * 1000).toISOString().slice(0, 10);
      const harvest = campaign.estimatedHarvestDate ? String(campaign.estimatedHarvestDate).slice(0, 10) : null;
      actionForm.deliveryFrom.min = harvest && harvest > todayIso ? harvest : todayIso;
      actionForm.deliveryFrom.addEventListener('change', () => limitWindow(actionForm, minTo));
      limitWindow(actionForm, minTo);
    } else {
      body.innerHTML = `<p>Mọi đơn đặt trước chưa thanh toán sẽ bị hủy; <strong>${Number(campaign.paidPreOrders || 0)}</strong> đơn đã thanh toán sẽ bị hủy và được tạo yêu cầu hoàn 100% (gồm phí giao) gửi bộ phận tài chính.</p>
        <label class="field"><span>Lý do (tối thiểu 20 ký tự) *</span><textarea name="reason" rows="3" maxlength="500"></textarea><small class="acc-err" data-error="reason"></small></label>`;
    }
    document.getElementById('action-submit').textContent = kind === 'cancel' ? 'Hủy chiến dịch' : kind === 'allocate' ? 'Phân bổ' : kind === 'releaseStock' ? 'Mở bán thường' : 'Xác nhận';
    document.getElementById('action-submit').disabled = kind === 'releaseStock' && preview.waitingOrders > 0;
    const lastBox = document.getElementById('last-harvest-box');
    const lastCheck = document.getElementById('last-harvest-check');
    const submit = document.getElementById('action-submit');
    lastBox.style.display = kind === 'allocate' && (preview?.queue || []).length ? 'inline-flex' : 'none';
    lastCheck.checked = false;
    lastCheck.onchange = null;
    submit.style.display = '';
    if (kind === 'allocate') {
      submit.textContent = 'Phân bổ lô cuối';
      submit.style.display = (preview?.queue || []).length ? '' : 'none';
      submit.disabled = true;
      lastCheck.onchange = () => { submit.disabled = !lastCheck.checked; };
    }
    document.getElementById('action-dialog').showModal();
  }

  async function submitAction(event) {
    event.preventDefault();
    const form = event.target;
    const { kind, campaign } = state.action;
    if (kind === 'allocate') { await lastHarvestAll(); return; }
    const body = { version: campaign.version };
    const e = {};
    if (kind === 'reschedule') {
      body.deliveryFrom = form.deliveryFrom.value; body.deliveryTo = form.deliveryTo.value;
      if (!body.deliveryFrom) e.deliveryFrom = 'Trường này là bắt buộc.';
      if (!body.deliveryTo) e.deliveryTo = 'Trường này là bắt buộc.';
      else if (campaign.deliveryTo && body.deliveryTo <= campaign.deliveryTo) e.deliveryTo = 'Phải muộn hơn ngày giao đến hiện tại.';
      else if (windowError(body.deliveryFrom, body.deliveryTo)) e.deliveryTo = windowError(body.deliveryFrom, body.deliveryTo);
    }
    if (kind === 'reschedule' || kind === 'cancel') {
      body.reason = form.reason.value.trim();
      if (body.reason.length < 20) e.reason = 'Lý do gồm ít nhất 20 ký tự.';
    }
    setErrors(form, e);
    if (Object.keys(e).length) return;
    const button = document.getElementById('action-submit');
    button.disabled = true;
    const path = kind === 'releaseStock' ? 'release-stock' : kind;
    const res = await API.request(`${BASE}/${campaign.id}/${path}`, { method: 'POST', body, suppressErrorToast: true });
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
    // Number by payment time among paid pre-orders; the number stays after earlier ones are served.
    const paidRank = new Map(rows.filter((r) => r.paidAt).slice()
      .sort((a, b) => String(a.paidAt).localeCompare(String(b.paidAt))).map((r, i) => [r, i + 1]));
    document.getElementById('detail-title').textContent = c.campaignName;
    document.getElementById('detail-body').innerHTML = `
      <p style="margin-top:0;">${badge(c.status)} · ${esc(c.productName)} · ${esc(c.seasonName)}</p>
      <p>Giá ${Utils.formatVND(c.preOrderPrice)} / ${esc(c.unit)} · Đã đặt ${qty(c.committedQuantity)} / ${qty(c.targetQuantity)} ${esc(c.unit)} · Còn nhận ${qty(c.remainingQuantity)} ${esc(c.unit)}</p>
      <p>Bán ${day(c.startDate)} – ${day(c.cutOffDate)} · Giao ${day(c.deliveryFrom)} – ${day(c.deliveryTo)}${c.rescheduled ? ` · <em>Đã dời lịch: ${esc(c.rescheduleReason)}</em>` : ''}</p>
      ${c.cancelReason ? `<p style="color:#ad6955;">Lý do hủy: ${esc(c.cancelReason)}</p>` : ''}
      ${c.stockReleasedAt ? `<p>Đã mở bán thường lúc ${esc(new Date(c.stockReleasedAt.endsWith('Z') ? c.stockReleasedAt : `${c.stockReleasedAt}Z`).toLocaleString('vi-VN'))}.</p>`
        : stockHint(c) ? '<p class="acc-hint">Hàng thu hoạch của mùa vụ đang được giữ cho đơn đặt trước (trên sàn hiển thị hết hàng) cho đến khi bạn bấm Mở bán thường.</p>' : ''}
      <h3 style="margin:18px 0 8px;">Đơn đặt trước (${rows.length})</h3>
      ${!rows.length ? '<p class="muted">Chưa có đơn đặt trước.</p>' : `<div class="table-wrap" style="min-height:0;"><table style="min-width:0;"><thead><tr><th>Thứ tự</th><th>Mã đơn</th><th>Khách hàng</th><th>Số lượng</th><th>Thành tiền</th><th>Thanh toán lúc</th><th>Trạng thái</th></tr></thead><tbody>
        ${rows.map((r) => `<tr><td>${paidRank.has(r) ? `#${paidRank.get(r)}` : '—'}</td><td>${esc(r.orderCode)}</td><td>${esc(r.customerName)}</td><td>${qty(r.quantity)} ${esc(c.unit)}</td><td>${Utils.formatVND(r.amount)}</td>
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
      state.productId = event.target.productId.value;
      state.page = 1;
      load();
    };
    document.getElementById('btn-new').onclick = () => openForm(null);
    const form = document.getElementById('campaign-form');
    form.onsubmit = submitForm;
    form.productId.onchange = () => {
      if (form.campaignName.value.startsWith('Đặt trước ')) form.campaignName.value = '';
      fillSeasons(form, null);
    };
    form.cropSeasonId.onchange = () => { suggestDates(form); showCapacity(form); };
    ['preOrderPrice', 'maxPerCustomer', 'cutOffDate', 'deliveryFrom', 'deliveryTo'].forEach((name) => {
      form[name].addEventListener('input', () => updatePreview(form));
    });
    form.deliveryFrom.addEventListener('change', () => { limitWindow(form); updatePreview(form); });
    form.preOrderPrice.addEventListener('input', () => priceHint(form));
    // After the first save attempt, re-check every field on each change so stale messages disappear.
    const recheck = (event) => {
      if (form.dataset.checked) setErrors(form, validate(form));
      else if (event.target.name) setErrors(form, Object.fromEntries([...form.querySelectorAll('[data-error]')]
        .filter((el) => el.dataset.error !== event.target.name && el.textContent).map((el) => [el.dataset.error, el.textContent])));
    };
    form.addEventListener('input', recheck);
    form.addEventListener('change', recheck);
    document.getElementById('action-form').onsubmit = submitAction;
    document.getElementById('action-body').addEventListener('click', (event) => {
      const keep = event.target.closest('button[data-keep]');
      if (keep) {
        keep.disabled = true;
        keepOne(Number(keep.dataset.keep)).finally(() => { keep.disabled = false; });
        return;
      }
      const propose = event.target.closest('button[data-propose]');
      if (propose) {
        propose.disabled = true;
        proposeOne(Number(propose.dataset.propose)).finally(() => { propose.disabled = false; });
        return;
      }
      const button = event.target.closest('button[data-alloc]');
      if (!button) return;
      button.disabled = true;
      allocateOne(Number(button.dataset.alloc), button.dataset.last === '1').finally(() => { button.disabled = false; });
    });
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
