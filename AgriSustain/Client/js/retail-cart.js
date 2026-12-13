// UC-RC-01 Manage Shopping Cart (RetailCustomer/cart.html).
// Every server value is escaped with esc(); image URLs go through safeUrl();
// events are bound here through data-action instead of inline handlers (Client §9, §10).
import { esc, safeUrl } from './page-ui.js';

const DEFAULT_UNIT = 'kg';
const MAX_QUANTITY = 999999999;
const PRICE_STORE_PREFIX = 'agrisustain:cart-prices:';
const NO_IMAGE = '<span>Chưa có<br>ảnh</span>';

let cart = null;
let busy = false;
let pendingRemoveIds = null;
const cartFields = new FieldFeedback(document);

const byId = (id) => document.getElementById(id);
const unitOf = (item) => item.unit || DEFAULT_UNIT;
const stepOf = (item) => item.quantityStep || 1;
const findItem = (id) => (cart?.items || []).find((x) => x.cartItemId === id);

// UC-RC-01 AF11: when the service does not answer or fails (no status or 5xx) the cart shows
// MSG126 while loading and MSG123 while saving; a refusal by the server (4xx, e.g. MSG121)
// keeps the server's own message.
const failureText = (res, fallback) =>
  res?.status >= 400 && res.status < 500 && res.error ? res.error : fallback;

document.addEventListener('DOMContentLoaded', async () => {
  Components.init();
  if (!Auth.isAuthenticated()) {
    Utils.showToast(Messages.common.loginRequiredCart, 'warning');
    setTimeout(() => {
      window.location.href = '../Guest/login.html';
    }, 800);
    return;
  }
  const role = Auth.getUserRole();
  if (role && role !== 'RetailCustomer') {
    Utils.showToast(Messages.common.retailOnlyCart, 'warning');
    setTimeout(() => {
      window.location.href = Auth.getLandingPageForRole(role);
    }, 1000);
    return;
  }
  bindEvents();
  await loadCart();
});

function bindEvents() {
  document.addEventListener('click', onClick);
  document.addEventListener('change', onChange);
  const groups = byId('cart-groups-container');
  groups.addEventListener('keydown', onQuantityKey);
  // A broken product image falls back to the "no image" placeholder.
  groups.addEventListener(
    'error',
    (event) => {
      if (event.target.tagName === 'IMG') {
        event.target.parentElement.innerHTML = NO_IMAGE;
      }
    },
    true,
  );
}

function onClick(event) {
  const target = event.target.closest('[data-action]');
  if (!target || target.disabled) return;
  const id = Number(target.dataset.id);
  switch (target.dataset.action) {
    case 'reload':
      loadCart();
      break;
    case 'remove-selected':
      promptRemoveSelected();
      break;
    case 'remove-one':
      promptRemoveSingle(id);
      break;
    case 'close-remove':
      closeConfirmModal();
      break;
    case 'confirm-remove':
      executeRemoval();
      break;
    case 'proceed':
      handleProceedCheckout();
      break;
    case 'quantity-step': {
      const item = findItem(id);
      if (item) {
        const next = item.quantity + Number(target.dataset.direction) * stepOf(item);
        handleAcceptQuantity(id, next);
      }
      break;
    }
    default:
      break;
  }
}

function onChange(event) {
  const target = event.target.closest('[data-action]');
  if (!target) return;
  switch (target.dataset.action) {
    case 'select-all':
      handleToggleSelectAll(target.checked);
      break;
    case 'select-farm':
      handleToggleFarmGroup(
        (target.dataset.ids || '').split(',').filter(Boolean).map(Number),
        target.checked,
      );
      break;
    case 'select-item':
      handleToggleItem(Number(target.dataset.id), target.checked);
      break;
    case 'quantity':
      handleAcceptQuantity(Number(target.dataset.id), target.value);
      break;
    default:
      break;
  }
}

function onQuantityKey(event) {
  const target = event.target;
  if (event.key !== 'Enter' || target.dataset?.action !== 'quantity') return;
  event.preventDefault();
  handleAcceptQuantity(Number(target.dataset.id), target.value);
}

async function loadCart() {
  setBusy(true);
  clearNotices();
  byId('cart-loading').hidden = false;
  byId('cart-empty').hidden = true;
  byId('cart-content').hidden = true;
  byId('cart-reload-wrap').hidden = true;

  try {
    const res = await API.refreshCart({ suppressErrorToast: true });
    if (res.success && res.data) {
      cart = res.data;
      handlePricePolicyCheck(cart);
      renderCart();
    } else {
      showError(failureText(res, CART_MESSAGES.loadFailed));
      byId('cart-reload-wrap').hidden = false;
    }
  } catch (err) {
    showError(CART_MESSAGES.loadFailed);
    byId('cart-reload-wrap').hidden = false;
  } finally {
    setBusy(false);
    byId('cart-loading').hidden = true;
  }
}

/** Check if item price or pricing policy changed since previous visit. */
function handlePricePolicyCheck(cartData) {
  if (!cartData || !cartData.items) return;
  if (cartData.messages && cartData.messages.length > 0) {
    showNotice(cartData.messages.join(' '));
  }
  try {
    const userId = Auth.getUserInfo()?.id || 'guest';
    const key = PRICE_STORE_PREFIX + userId;
    const previous = JSON.parse(sessionStorage.getItem(key) || '{}');
    const current = Object.fromEntries(
      cartData.items.map((item) => [
        item.cartItemId,
        {
          quantity: item.quantity,
          policy: [item.retailPrice, item.unitPrice, item.wholesalePrice, item.wholesaleMinQuantity],
        },
      ]),
    );
    const changed = cartData.items.some(
      (item) =>
        previous[item.cartItemId] &&
        previous[item.cartItemId].quantity === item.quantity &&
        JSON.stringify(previous[item.cartItemId].policy) !==
          JSON.stringify(current[item.cartItemId].policy),
    );
    if (changed && (!cartData.messages || !cartData.messages.length)) {
      showNotice(
        'Giá bán hoặc chính sách giá của một hoặc nhiều sản phẩm đã thay đổi. ' +
          'Vui lòng kiểm tra giá và tổng tiền đã cập nhật rồi tiếp tục.',
      );
    }
    sessionStorage.setItem(key, JSON.stringify(current));
  } catch (e) {
    // sessionStorage can be blocked or hold bad JSON; the price hint is optional, the server
    // still checks prices again at prepare-checkout.
  }
}

function setBusy(value) {
  busy = value;
  if (cart) renderCart();
  const btnProceed = byId('btn-proceed');
  if (btnProceed) {
    btnProceed.disabled = busy || !cart?.items?.length;
    btnProceed.textContent = busy ? 'Đang kiểm tra…' : 'Tiến hành thanh toán →';
  }
  const btnRemoveSel = byId('btn-remove-selected');
  if (btnRemoveSel) {
    btnRemoveSel.disabled = busy || !(cart?.items || []).some((x) => x.isSelected);
  }
}

function showNotice(msg) {
  const el = byId('cart-notice');
  el.textContent = msg;
  el.hidden = false;
}

function showError(err) {
  const el = byId('cart-errors');
  el.textContent = err;
  el.hidden = false;
}

function clearNotices() {
  for (const id of ['cart-notice', 'cart-errors']) {
    const el = byId(id);
    el.textContent = '';
    el.hidden = true;
  }
}

function renderCart() {
  cartFields.clearWithin();
  if (!cart || !cart.items || cart.items.length === 0) {
    byId('cart-empty').hidden = false;
    byId('cart-content').hidden = true;
    return;
  }

  byId('cart-empty').hidden = true;
  byId('cart-content').hidden = false;

  const items = cart.items;
  const available = items.filter((x) => x.isAvailable);
  const selected = items.filter((x) => x.isSelected);

  const checkAll = byId('check-all-available');
  checkAll.disabled = busy || available.length === 0;
  checkAll.checked = available.length > 0 && available.every((x) => x.isSelected);
  byId('btn-remove-selected').disabled = busy || selected.length === 0;

  byId('summary-selected-count').textContent = cart.selectedCount || 0;
  byId('summary-subtotal').textContent = Utils.formatVND(cart.selectedSubtotal || 0);

  const groups = Object.values(
    items.reduce((result, item) => {
      const key = item.farmerProfileId || item.farmName || 'default';
      result[key] = result[key] || {
        farmName: item.farmName || 'Nông trại liên kết',
        items: [],
      };
      result[key].items.push(item);
      return result;
    }, {}),
  );

  byId('cart-groups-container').innerHTML = groups.map(renderGroup).join('');
}

function renderGroup(group) {
  const eligible = group.items.filter((x) => x.isAvailable);
  const allFarmSelected = eligible.length > 0 && eligible.every((x) => x.isSelected);
  const farmEligibleIds = eligible.map((x) => Number(x.cartItemId)).join(',');
  return `
    <section class="commerce-cart-group">
      <div class="commerce-cart-farm">
        <label class="commerce-check cart-farm-check">
          <input
            type="checkbox"
            data-action="select-farm"
            data-ids="${esc(farmEligibleIds)}"
            ${allFarmSelected ? 'checked' : ''}
            ${busy || eligible.length === 0 ? 'disabled' : ''}
          />
          <span>${esc(group.farmName)}</span>
        </label>
        <small class="cart-farm-note">Thêm vào giỏ chưa giữ hàng</small>
      </div>
      ${group.items.map(renderLine).join('')}
    </section>`;
}

function renderLine(item) {
  const id = Number(item.cartItemId);
  const unit = esc(unitOf(item));
  const step = stepOf(item);
  const name = esc(item.productName);
  const locked = busy || !item.isAvailable;
  const image = safeUrl(item.imageUrl);
  const thumbnail = image ? `<img src="${esc(image)}" alt="${name}">` : NO_IMAGE;
  const wholesale =
    item.wholesalePrice != null
      ? `<small class="cart-line-wholesale">Giá sỉ ${Utils.formatVND(item.wholesalePrice)}` +
        ` từ ${esc(item.wholesaleMinQuantity)} ${unit}</small>`
      : '';
  const discounted =
    item.unitPrice < item.retailPrice
      ? '<small class="cart-line-discount">Giá lẻ: ' +
        `<del>${Utils.formatVND(item.retailPrice)}</del> · Đang áp dụng giá sỉ</small>`
      : '';
  const unavailable = !item.isAvailable
    ? `<div class="notice error cart-line-unavailable">${esc(
        item.unavailableReason || 'Sản phẩm tạm thời không khả dụng',
      )}</div>`
    : '';
  return `
    <div class="commerce-cart-line ${item.isAvailable ? '' : 'unavailable'}" id="line-${id}">
      <input
        type="checkbox"
        aria-label="Chọn ${name} lô ${esc(item.batchCode || '')}"
        data-action="select-item"
        data-id="${id}"
        ${item.isSelected ? 'checked' : ''}
        ${locked ? 'disabled' : ''}
      />
      <div class="product-thumbnail">${thumbnail}</div>
      <div>
        <strong>${name}</strong>
        <small>Đơn vị: ${unit} · Lô: ${esc(item.batchCode || 'N/A')}</small>
        <div class="cart-line-price">${Utils.formatVND(item.unitPrice)}/${unit}</div>
        ${wholesale}
        ${discounted}
        <small class="cart-line-stock">Còn ${esc(item.availableQuantity)} ${unit}</small>
        ${unavailable}
      </div>
      <div class="commerce-quantity">
        <button
          type="button"
          aria-label="Giảm ${name}"
          data-action="quantity-step"
          data-direction="-1"
          data-id="${id}"
          ${locked || item.quantity <= step ? 'disabled' : ''}
        >−</button>
        <input
          type="number"
          id="cart-quantity-${id}"
          aria-label="Số lượng ${name}"
          data-action="quantity"
          data-id="${id}"
          min="${esc(step)}"
          step="${esc(step)}"
          value="${esc(item.quantity)}"
          ${locked ? 'disabled' : ''}
        />
        <button
          type="button"
          aria-label="Tăng ${name}"
          data-action="quantity-step"
          data-direction="1"
          data-id="${id}"
          ${locked ? 'disabled' : ''}
        >+</button>
      </div>
      <div class="commerce-line-price">
        <strong>${Utils.formatVND(item.subtotal)}</strong><br />
        <button
          type="button"
          class="cart-btn cart-danger cart-line-remove"
          data-action="remove-one"
          data-id="${id}"
          ${busy ? 'disabled' : ''}
        >Xóa</button>
      </div>
    </div>`;
}

/* ---------------- MUTATIONS ---------------- */

async function handleToggleSelectAll(checked) {
  if (!cart || busy) return;
  const itemIds = (cart.items || []).filter((x) => x.isAvailable).map((x) => x.cartItemId);
  if (!itemIds.length) return;
  await mutateSelection(itemIds, checked);
}

async function handleToggleFarmGroup(itemIds, checked) {
  if (busy || !itemIds || !itemIds.length) return;
  await mutateSelection(itemIds, checked);
}

async function handleToggleItem(cartItemId, checked) {
  if (busy) return;
  await mutateSelection([cartItemId], checked);
}

async function mutateSelection(itemIds, isSelected) {
  setBusy(true);
  clearNotices();
  try {
    const res = await API.selectCartItems(itemIds, isSelected, { suppressErrorToast: true });
    if (res.success && res.data) {
      cart = res.data;
      if (res.data.messages && res.data.messages.length > 0) {
        showNotice(res.data.messages.join(' '));
      }
      renderCart();
    } else {
      showError(failureText(res, CART_MESSAGES.saveFailed));
    }
  } catch (err) {
    showError(CART_MESSAGES.saveFailed);
  } finally {
    setBusy(false);
  }
}

async function handleAcceptQuantity(cartItemId, val) {
  const item = findItem(cartItemId);
  if (!item) return;
  const unit = unitOf(item);
  const step = stepOf(item);
  const number = Number(val);
  const ratio = number / step;
  const input = () => byId(`cart-quantity-${cartItemId}`);
  cartFields.clear(input());

  if (
    !String(val).trim() ||
    !Number.isFinite(number) ||
    number <= 0 ||
    number > MAX_QUANTITY ||
    Math.abs(ratio - Math.round(ratio)) > 1e-7
  ) {
    clearNotices();
    renderCart();
    cartFields.show([[input(), CART_MESSAGES.invalidQuantity(unit)]]);
    return;
  }

  if (item.quantity === number) return;

  setBusy(true);
  clearNotices();
  let quantityError = null;

  try {
    const res = await API.updateCartItemQuantity(cartItemId, number, {
      suppressErrorToast: true,
    });
    if (res.success && res.data) {
      cart = res.data;
      if (res.data.messages && res.data.messages.length > 0) {
        showNotice(res.data.messages.join(' '));
      }
      renderCart();
      if (!res.data.messages?.length) showNotice('Đã cập nhật số lượng.');
    } else {
      const fields = res.data?.errors || {};
      const quantityKey = Object.keys(fields).find((key) => /(?:^|\.)quantity$/i.test(key));
      if (quantityKey) {
        quantityError = fields[quantityKey][0] || res.error;
      } else {
        renderCart();
        showError(failureText(res, CART_MESSAGES.saveFailed));
      }
    }
  } catch (err) {
    renderCart();
    showError(CART_MESSAGES.saveFailed);
  } finally {
    setBusy(false);
    if (quantityError) cartFields.show([[input(), quantityError]]);
  }
}

/* ---------------- REMOVE ITEMS MODAL ---------------- */

function promptRemoveSingle(cartItemId) {
  pendingRemoveIds = [cartItemId];
  byId('remove-confirm-text').textContent = 'Xóa 1 sản phẩm này khỏi giỏ hàng của bạn?';
  byId('modal-confirm-remove').showModal();
}

function promptRemoveSelected() {
  const selected = (cart?.items || []).filter((x) => x.isSelected);
  if (!selected.length) return;
  pendingRemoveIds = selected.map((x) => x.cartItemId);
  byId('remove-confirm-text').textContent = CART_MESSAGES.confirmRemoval(pendingRemoveIds.length);
  byId('modal-confirm-remove').showModal();
}

function closeConfirmModal() {
  pendingRemoveIds = null;
  byId('modal-confirm-remove').close();
}

async function executeRemoval() {
  if (!pendingRemoveIds || !pendingRemoveIds.length) return;
  const ids = [...pendingRemoveIds];
  closeConfirmModal();

  setBusy(true);
  clearNotices();

  try {
    const res = await API.removeCartItems(ids, { suppressErrorToast: true });
    if (res.success && res.data) {
      cart = res.data;
      if (res.data.messages && res.data.messages.length > 0) {
        showNotice(res.data.messages.join(' '));
      }
      renderCart();
      showNotice(`Đã xóa ${ids.length} sản phẩm khỏi giỏ hàng.`);
    } else {
      showError(failureText(res, CART_MESSAGES.saveFailed));
    }
  } catch (err) {
    showError(CART_MESSAGES.saveFailed);
  } finally {
    setBusy(false);
  }
}

/* ---------------- PROCEED TO CHECKOUT ---------------- */

async function handleProceedCheckout() {
  if (!cart || !cart.selectedCount) {
    showError(CART_MESSAGES.noSelection);
    return;
  }

  setBusy(true);
  clearNotices();

  try {
    const res = await API.prepareCheckout(cart.reviewToken, { suppressErrorToast: true });
    if (res.success && res.data) {
      if (res.data.canProceedToCheckout) {
        window.location.href = 'checkout.html';
      } else {
        // Cart state refreshed or policy changed.
        cart = res.data;
        if (res.data.messages && res.data.messages.length > 0) {
          showNotice(res.data.messages.join(' '));
        } else {
          showError('Chưa thể tiến hành thanh toán. Vui lòng kiểm tra lại giỏ hàng.');
        }
        renderCart();
      }
    } else {
      showError(res.error || 'Không thể chuẩn bị thanh toán.');
    }
  } catch (err) {
    showError(err.message || 'Lỗi khi chuẩn bị thanh toán.');
  } finally {
    setBusy(false);
  }
}
