import { esc, icon, productImage, money, cleanMessage } from './page-ui.js';
export { esc, icon, productImage, money };
export const rating = product => `<span class="mkt-rating"><span aria-hidden="true">★</span> <strong>${product.rating == null ? 'Chưa đánh giá' : Number(product.rating).toFixed(1)}</strong> <small>(${product.reviewCount || 0} đánh giá)</small></span>`;
export const price = product => `<span class="mkt-price">${money(product.price)} <small>/ ${esc(product.unit)}</small></span>`;
export function account() {
  const container = document.getElementById('mkt-account-container');
  const user = Auth.getUserInfo();
  if (Auth.isAuthenticated() && user) {
    const root = Utils.getRootPath();
    const marketplacePath = `${root}RetailCustomer/`;
    container.innerHTML = `<details class="mkt-account"><summary>${icon('user')}<span>${esc(user.fullName || user.username)}</span><span>⌄</span></summary><div>
      <a href="${Auth.getLandingPageForRole(user.role)}">Khu vực làm việc</a><a href="${marketplacePath}orders.html">Đơn hàng của tôi</a>${user.role === 'RetailCustomer' ? `<a href="${marketplacePath}my-preorders.html">Đơn đặt trước</a>` : ''}<a href="${marketplacePath}profile.html">Hồ sơ cá nhân</a>
      <a href="${root}Guest/change-password.html">Đổi mật khẩu</a><button id="mkt-logout" type="button">Đăng xuất</button></div></details>`;
    document.getElementById('mkt-logout').addEventListener('click', () => API.logout());
  }
}
export async function updateCartBadge() {
  if (!Auth.isAuthenticated() || Auth.getUserRole() !== 'RetailCustomer') return;
  const result = await API.getCart({ suppressErrorToast: true });
  if (result.success) {
    const quantity = (result.data.items || []).reduce((sum, item) => sum + item.quantity, 0);
    const badge = document.getElementById('mkt-cart-badge');
    badge.textContent = quantity;
    badge.style.display = quantity ? 'inline-block' : 'none';
  }
}
export function isWholesaleBuyer() {
  try {
    if (typeof Auth !== 'undefined' && Auth.isAuthenticated && Auth.isAuthenticated()) {
      const role = String(Auth.getUserRole() || '').toLowerCase();
      if (role.includes('wholesale') || role.includes('buyer')) return true;
    }
    if (sessionStorage.getItem('agrisustain:demo-fixture') === 'wholesale_buyer') return true;
  } catch (e) {
    // ignore
  }
  return false;
}

export function productCard(product) {
  const isB2B = isWholesaleBuyer();
  const root = typeof Utils !== 'undefined' && Utils.getRootPath ? Utils.getRootPath() : '../';
  const soldOut = product.availableQuantity <= 0;
  const action = soldOut ? `disabled data-preorder-product="${product.id}"` : `data-add-product="${product.id}"`;
  const buttonHtml = isB2B
    ? `<button type="button" class="mkt-primary mkt-list-add" onclick="window.location.href='${root}WholesaleBuyer/wholesale-order.html?productId=${product.id}'" ${product.availableQuantity <= 0 ? 'disabled' : ''}>${icon('cart')}${product.availableQuantity <= 0 ? 'Hết hàng' : 'Mua sỉ'}</button>`
    : `<button type="button" class="mkt-primary mkt-list-add" ${action}>${icon('cart')}${soldOut ? 'Hết hàng' : 'Thêm vào giỏ hàng'}</button>`;

  return `<article class="mkt-product-card"><a class="mkt-card-photo" href="product-detail.html?id=${product.id}">${productImage(product.imageUrl, product.name)}
    ${product.certifications?.length ? `<span class="mkt-cert-badge">${icon('shield')}${esc(product.certifications[0])}</span>` : ''}</a>
    <div class="mkt-card-content"><h3><a href="product-detail.html?id=${product.id}">${esc(product.name)}</a></h3><p class="mkt-supplier">${esc(product.supplier)}</p>
    ${rating(product)}${product.region ? `<p class="mkt-region">⌖ ${esc(product.region)}</p>` : ''}${price(product)}
    ${buttonHtml}</div></article>`;
}
export function bindImageFallback(container) {
  container.querySelectorAll('img').forEach(img => img.addEventListener('error', () => {
    const fallback = document.createElement('div');
    fallback.className = 'mkt-image-fallback';
    fallback.setAttribute('role', 'img');
    fallback.setAttribute('aria-label', img.alt);
    fallback.innerHTML = `${icon()}<span>Chưa có ảnh sản phẩm</span>`;
    img.replaceWith(fallback);
  }, { once: true }));
}
export async function addProduct(button, productId, quantity = 1) {
  if (!Auth.isAuthenticated()) { Utils.showToast('Vui lòng đăng nhập để thêm sản phẩm vào giỏ hàng.', 'warning'); return; }
  if (Auth.getUserRole() !== 'RetailCustomer') { Utils.showToast('Chỉ tài khoản khách lẻ có thể thêm sản phẩm vào giỏ hàng.', 'warning'); return; }
  button.disabled = true;
  try {
    const result = await API.addToCart(productId, quantity, { suppressErrorToast: true });
    if (result.success) {
      const messages = result.data.messages || [];
      const message = messages.join(' ') || 'Đã thêm sản phẩm vào giỏ hàng.';
      // MSG81 is a success; any other answer (MSG86: quantity lowered to the stock) is a warning.
      const plainAdd = messages.every(text => text === CART_MESSAGES.addSuccess);
      Utils.showToast(cleanMessage(message), plainAdd ? 'success' : 'warning', document.querySelector('.mkt-header'));
      await updateCartBadge();
      return { messages: plainAdd ? [] : messages, items: result.data.items || [] };
    } else {
      Utils.showToast(cleanMessage(result.error || 'Không thể thêm sản phẩm vào giỏ hàng.'), 'error');
    }
  } finally { button.disabled = false; }
  return false;
}
