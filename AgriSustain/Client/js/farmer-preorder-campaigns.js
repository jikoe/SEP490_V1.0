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
        + (season.maxTarget != null ? `<span class="po-chip">📦 Có thể bán trước tối đa ${qty(season.maxTarget)} ${esc(unit)}</span>` : '');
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
      : '<p class="po-note">Chưa có lô thu hoạch nào của mùa vụ này trong kho. Ghi lô ở <a href="harvest-batches.html">Quản lý lô thu hoạch</a> (chọn đúng sản phẩm và mùa vụ của chiến dịch), rồi quay lại phân bổ ngay.</p>';
  }

  // Step 3: suggest dates around the harvest for a new campaign (only fills empty fields).
  function suggestDates(form) {
    const season = currentSeason(form);
    if (state.editing || !season) return;
    const harvest = season.estimatedHarvestDate;
    const today = new Date(Date.now() + 7 * 3600 * 1000).toISOString().slice(0, 10);
    if (!form.startDate.value) form.startDate.value = today;
    if (!form.cutOffDate.value) form.cutOffDate.value = addDays(harvest, -3) >= today ? addDays(harvest, -3) : today;
    if (!form.deliveryFrom.value) form.deliveryFrom.value = addDays(harvest, 2);
    if (!form.deliveryTo.value) form.deliveryTo.value = addDays(harvest, 9);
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

  // ---------- close / reschedule / cancel ----------

  async function openAction(kind, campaign) {
    let preview = null;
    if (kind === 'allocate') {
      const res = await API.request(`${BASE}/${campaign.id}/allocation`, { suppressErrorToast: true });
      if (!res.success) { Utils.showToast(clean(res.error), 'error'); return; }
      preview = res.data;
    }
    state.preview = preview;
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
        ${preview.batches.length ? `<p class="acc-hint">Lô: ${preview.batches.map((b) => `${esc(b.batchCode)} (${qty(b.availableQuantity)} ${u})`).join(', ')}</p>` : noStockHint(preview)}
        <label style="display:flex; gap:8px; align-items:flex-start;"><input type="checkbox" name="lastHarvest" style="margin-top:4px;">
        <span>Đây là lần thu hoạch cuối của mùa vụ: đơn kế tiếp được giao phần còn lại, mọi phần thiếu được hoàn 100% cho khách.</span></label>
        <p class="po-note" id="last-warning" style="display:none; margin-top:8px;"></p>`;
      const tick = body.querySelector('[name="lastHarvest"]');
      tick.onchange = () => {
        const warn = document.getElementById('last-warning');
        const refunded = preview.waitingQuantity - Math.min(preview.availableQuantity, preview.waitingQuantity);
        warn.style.display = tick.checked && refunded > 0 ? 'block' : 'none';
        warn.innerHTML = preview.availableQuantity <= 0
          ? `<strong>Kho đang trống:</strong> cả ${preview.waitingOrders} đơn (${qty(preview.waitingQuantity)} ${u}) sẽ bị hủy và hoàn 100% tiền cho khách. Chỉ chọn khi mùa vụ thật sự mất mùa.`
          : `Phần thiếu ${qty(refunded)} ${u} sẽ được hoàn 100% cho khách.`;
      };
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
    if (kind === 'allocate') {
      body.lastHarvest = form.lastHarvest.checked;
      if (body.lastHarvest && state.preview && state.preview.availableQuantity <= 0
        && !window.confirm('Kho đang trống. Xác nhận hủy tất cả đơn đặt trước đang chờ và hoàn 100% tiền cho khách?')) return;
    }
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
    form.productId.onchange = () => {
      if (form.campaignName.value.startsWith('Đặt trước ')) form.campaignName.value = '';
      fillSeasons(form, null);
    };
    form.cropSeasonId.onchange = () => { suggestDates(form); showCapacity(form); };
    ['preOrderPrice', 'maxPerCustomer', 'cutOffDate', 'deliveryFrom', 'deliveryTo'].forEach((name) => {
      form[name].addEventListener('input', () => updatePreview(form));
    });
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
