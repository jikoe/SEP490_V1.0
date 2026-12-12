/* ==========================================================================
   AgriSustain - Universal API Service Wrapper (js/api.js)
   Features: Bearer Token Injection, Standardized Response Handling, Error Interceptor
   ========================================================================== */

const API = {
  /**
   * Helper to format query parameters like frontend client.js queryString:
   * Omits undefined, null, empty strings, and internal options.
   */
  toQueryString(params = {}) {
    if (!params) return '';
    const searchParams = new URLSearchParams();
    for (const [key, value] of Object.entries(params)) {
      if (value === undefined || value === null || value === '') continue;
      if (key === 'suppressErrorToast' || key === 'signal') continue;
      if (Array.isArray(value)) {
        value.forEach(item => {
          if (item !== undefined && item !== null && item !== '') {
            searchParams.append(key, item);
          }
        });
      } else {
        searchParams.append(key, value);
      }
    }
    return searchParams.toString();
  },

  /**
   * Core HTTP Request handler
   */
  async request(endpoint, options = {}) {
    let url = endpoint.startsWith('http') ? endpoint : `${CONFIG.API_BASE_URL}${endpoint}`;
    const token = Auth.getAccessToken();

    const headers = {
      'Accept': 'application/json',
      ...(options.headers || {})
    };

    if (!(options.body instanceof FormData)) {
      headers['Content-Type'] = 'application/json';
    }

    if (token) {
      headers['Authorization'] = `Bearer ${token}`;
    }

    const fetchConfig = {
      method: options.method || 'GET',
      headers,
      signal: options.signal,
      body: (options.body && !(options.body instanceof FormData))
        ? JSON.stringify(options.body)
        : options.body
    };

    try {
      let response;
      try {
        response = await fetch(url, fetchConfig);
      } catch (networkError) {
        if (networkError.name === 'AbortError') throw networkError;
        // Fallback to secondary base URL if primary localhost port fails
        if (CONFIG.API_BASE_URL_FALLBACK && url.includes(CONFIG.API_BASE_URL)) {
          url = url.replace(CONFIG.API_BASE_URL, CONFIG.API_BASE_URL_FALLBACK);
          response = await fetch(url, fetchConfig);
        } else {
          throw networkError;
        }
      }

      // 401 means "session expired" only when a token was sent. A failed login (wrong
      // password) also returns 401 and must show the server message instead.
      if (response.status === 401 && token) {
        if (!options._retry && !url.includes('/auth/refresh') && !url.includes('/auth/logout')) {
          const refreshToken = Auth.getRefreshToken();
          if (refreshToken) {
            try {
              const refreshRes = await this.post('/auth/refresh', { refreshToken }, { _retry: true, suppressErrorToast: true });
              if (refreshRes && (refreshRes.success || refreshRes.accessToken || refreshRes.data?.accessToken)) {
                const payload = refreshRes.data || refreshRes;
                const newAccess = payload.accessToken || payload.token;
                const newRefresh = payload.refreshToken;
                Auth.setTokens(newAccess, newRefresh);
                return await this.request(endpoint, { ...options, _retry: true });
              }
            } catch (refreshErr) {
              console.warn('Silent token refresh failed:', refreshErr);
            }
          }
        }

        Auth.clearAuth();
        if (!options.suppressErrorToast) {
          const msg = (typeof window !== 'undefined' && window.Messages?.common?.sessionExpired)
            || 'Phiên làm việc đã hết hạn. Vui lòng đăng nhập lại.';
          Utils.showToast(msg, 'warning');
        }
        setTimeout(() => {
          window.location.href = `${Utils.getRootPath()}Guest/login.html`;
        }, 1200);
        return { success: false, status: 401, error: 'Phiên làm việc đã hết hạn. Vui lòng đăng nhập lại.' };
      }

      const contentType = response.headers.get('content-type') || '';
      let data = null;
      if (/[/+]json/i.test(contentType)) {
        data = await response.json();
      } else {
        data = await response.text();
      }

      if (!response.ok) {
        const errorMsg = (data && (data.detail || data.title || data.message))
          || (typeof data === 'string' && data)
          || `Yêu cầu thất bại (Mã lỗi: ${response.status})`;
        const errorCode = (data && (data.code || data.title)) || '';
        if (!options.suppressErrorToast) {
          Utils.showToast(errorMsg, 'error');
        }
        return { success: false, status: response.status, error: errorMsg, code: errorCode, data };
      }

      // Smart unwrap for Result<T> / ApiResult envelope:
      // If the backend wraps payload in { success: true, data: ... }, unwrap it into payload
      // while keeping payload.data reference so both res.data.items and res.data.data.items succeed.
      let payload = data;
      if (data && typeof data === 'object' && !Array.isArray(data)) {
        if ('data' in data && (data.success !== undefined || data.isSuccess !== undefined)) {
          payload = data.data !== undefined ? data.data : data;
          if (payload && typeof payload === 'object' && !Array.isArray(payload) && !('data' in payload)) {
            payload.data = payload;
          }
        }
      }

      const spreadable = (typeof payload === 'object' && payload !== null && !Array.isArray(payload)) ? payload : {};
      return { success: true, status: response.status, data: payload, raw: data, ...spreadable };
    } catch (err) {
      if (err.name === 'AbortError') throw err;
      console.error('API Client Network Error:', err);
      if (!options.suppressErrorToast) {
        const msg = (typeof window !== 'undefined' && window.Messages?.common?.networkError)
          || 'Không thể kết nối đến máy chủ Backend AgriSustain. Hãy kiểm tra API đang chạy.';
        Utils.showToast(msg, 'error');
      }
      return { success: false, error: err.message };
    }
  },

  /* ---------------- CONVENIENCE HTTP METHODS ---------------- */
  async get(endpoint, options = {}) {
    return this.request(endpoint, { method: 'GET', ...options });
  },

  async post(endpoint, body = null, options = {}) {
    return this.request(endpoint, { method: 'POST', body, ...options });
  },

  async put(endpoint, body = null, options = {}) {
    return this.request(endpoint, { method: 'PUT', body, ...options });
  },

  async delete(endpoint, options = {}) {
    return this.request(endpoint, { method: 'DELETE', ...options });
  },

  async patch(endpoint, body = null, options = {}) {
    return this.request(endpoint, { method: 'PATCH', body, ...options });
  },

  /* ---------------- AUTHENTICATION MODULE ---------------- */
  async login(credentials) {
    const res = await this.request('/auth/login', {
      method: 'POST',
      body: credentials
    });
    if (res.success && res.data) {
      Auth.setTokens(res.data.accessToken || res.data.token, res.data.refreshToken);
      Auth.setUserInfo(res.data.user);
    }
    return res;
  },

  _confirmLogout() {
    return new Promise((resolve) => {
      const existing = document.getElementById('agrisustain-logout-confirm-overlay');
      if (existing) existing.remove();

      const overlay = document.createElement('div');
      overlay.id = 'agrisustain-logout-confirm-overlay';
      overlay.setAttribute('role', 'dialog');
      overlay.setAttribute('aria-modal', 'true');
      overlay.setAttribute('aria-labelledby', 'agrisustain-logout-confirm-title');
      overlay.style.cssText = [
        'position:fixed', 'inset:0', 'z-index:9999',
        'background:rgba(23,45,37,0.45)', 'backdrop-filter:blur(2px)',
        'display:flex', 'align-items:center', 'justify-content:center', 'padding:16px'
      ].join(';');

      overlay.innerHTML = `
        <div style="background:#fff;border:1px solid #dce5da;border-radius:12px;padding:24px;width:420px;max-width:100%;box-shadow:0 24px 60px rgba(19,44,57,0.28);color:#203628;font-family:inherit;">
          <h3 id="agrisustain-logout-confirm-title" style="margin:0 0 10px;font-size:18px;font-weight:700;color:#173524;">Xác nhận đăng xuất</h3>
          <p style="margin:0 0 20px;font-size:14px;line-height:1.5;color:#4a6353;">Bạn có chắc chắn muốn đăng xuất khỏi hệ thống? Phiên đăng nhập hiện tại sẽ kết thúc.</p>
          <div style="display:flex;justify-content:flex-end;gap:10px;">
            <button type="button" id="agrisustain-logout-cancel-btn" style="padding:9px 16px;border-radius:8px;border:1px solid #c9d8c7;background:#fff;color:#2b4736;font-size:14px;font-weight:600;cursor:pointer;">Quay lại hệ thống</button>
            <button type="button" id="agrisustain-logout-confirm-btn" style="padding:9px 16px;border-radius:8px;border:0;background:#b91c1c;color:#fff;font-size:14px;font-weight:600;cursor:pointer;">Đăng xuất</button>
          </div>
        </div>
      `;

      const close = (confirmed) => {
        document.removeEventListener('keydown', onKeyDown);
        overlay.remove();
        resolve(confirmed);
      };

      const onKeyDown = (e) => {
        if (e.key === 'Escape') close(false);
      };

      overlay.addEventListener('click', (e) => {
        if (e.target === overlay) close(false);
      });

      document.body.appendChild(overlay);
      document.addEventListener('keydown', onKeyDown);

      const cancelBtn = overlay.querySelector('#agrisustain-logout-cancel-btn');
      const confirmBtn = overlay.querySelector('#agrisustain-logout-confirm-btn');
      cancelBtn.addEventListener('click', () => close(false));
      confirmBtn.addEventListener('click', () => close(true));
      cancelBtn.focus();
    });
  },

  async logout(options = {}) {
    if (!options?.skipConfirm && typeof document !== 'undefined' && document.body) {
      const confirmed = await this._confirmLogout();
      if (!confirmed) {
        return { success: false, cancelled: true };
      }
    }

    try {
      const refreshToken = Auth.getRefreshToken();
      await this.request('/auth/logout', {
        method: 'POST',
        body: refreshToken ? { refreshToken } : null,
        suppressErrorToast: true
      });
    } finally {
      Auth.clearAuth();
      window.location.href = `${Utils.getRootPath()}Guest/login.html?loggedOut=1`;
    }
  },

  async register(data) {
    return this.request('/auth/register', { method: 'POST', body: data });
  },

  async verifyOtp(data) {
    return this.request('/auth/verify-otp', { method: 'POST', body: data });
  },

  async resendOtp(data) {
    return this.request('/auth/resend-otp', { method: 'POST', body: data });
  },

  async forgotPassword(data) {
    return this.request('/auth/forgot-password', { method: 'POST', body: data });
  },

  async verifyForgotPasswordOtp(data) {
    return this.request('/auth/forgot-password/verify-otp', { method: 'POST', body: data });
  },

  async resendForgotPasswordOtp(data) {
    return this.request('/auth/forgot-password/resend-otp', { method: 'POST', body: data });
  },

  async resetPassword(data) {
    return this.request('/auth/reset-password', {
      method: 'POST', body: data, skipAuthRedirect: true, suppressErrorToast: true
    });
  },

  async uploadImage(file, options = {}) {
    const formData = new FormData();
    formData.append('file', file);
    return this.request('/files/images', {
      ...options,
      method: 'POST',
      body: formData
    });
  },

  getMarketplaceProducts(params = {}) {
    return this.browseMarketplace(params);
  },

  /* ---------------- ADMINISTRATOR MODULE ---------------- */
  async getUsers(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/users${query ? `?${query}` : ''}`, options);
  },

  async getUserDetail(id) {
    return this.request(`/users/${id}`);
  },

  async changeUserStatus(id, actionData) {
    return this.request(`/users/${id}/status-actions`, {
      method: 'POST',
      body: actionData
    });
  },

  async getCategories(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/categories${query ? `?${query}` : ''}`, options);
  },

  async getCategoryDetail(id) {
    return this.request(`/categories/${id}`);
  },

  async createCategory(data) {
    return this.request('/categories', { method: 'POST', body: data });
  },

  async updateCategory(id, data) {
    return this.request(`/categories/${id}`, { method: 'PUT', body: data });
  },

  // version is the CategoryDto.version shown to the Administrator (MSG122).
  async changeCategoryStatus(id, operation, confirmed = true, version = null) {
    return this.request(`/categories/${id}/${operation}`, {
      method: 'POST',
      body: { confirmed, version }
    });
  },

  /* ---------------- FARMER MODULE ---------------- */
  async getFarmerProductOptions() {
    return this.request('/farmer/products/options');
  },

  async getFarmerProducts(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/farmer/products${query ? `?${query}` : ''}`, options);
  },

  async getFarmerProductDetail(id, options = {}) {
    return this.request(`/farmer/products/${id}`, options);
  },

  async createFarmerProduct(data, options = {}) {
    return this.request('/farmer/products', {
      ...options, method: 'POST', body: data });
  },

  async updateFarmerProduct(id, data, options = {}) {
    return this.request(`/farmer/products/${id}`, {
      ...options, method: 'PUT', body: data });
  },

  async setProductVisibility(id, isPublished, version = 1, options = {}) {
    return this.request(`/farmer/products/${id}/visibility`, {
      ...options,
      method: 'PUT',
      body: { isPublished, version }
    });
  },

  async getFarmerOrders(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/farmer/orders${query ? `?${query}` : ''}`, options);
  },

  async getFarmerOrderDetail(id, options = {}) {
    return this.request(`/farmer/orders/${id}`, options);
  },

  async confirmFarmerOrder(id, version = '1', options = {}) {
    return this.request(`/farmer/orders/${id}/confirm`, {
      ...options,
      method: 'POST',
      body: {
        version: String(version || '1'),
        requestKey: (typeof crypto !== 'undefined' && crypto.randomUUID) ? crypto.randomUUID() : 'req-' + Date.now()
      }
    });
  },

  async readyFarmerOrder(id, version = '1', options = {}) {
    return this.request(`/farmer/orders/${id}/ready`, {
      ...options,
      method: 'POST',
      body: {
        version: String(version || '1'),
        requestKey: (typeof crypto !== 'undefined' && crypto.randomUUID) ? crypto.randomUUID() : 'req-' + Date.now()
      }
    });
  },

  async dispatchFarmerOrder(id, version = '1', options = {}) {
    return this.request(`/farmer/orders/${id}/start-shipping`, {
      ...options,
      method: 'POST',
      body: {
        version: String(version || '1'),
        requestKey: (typeof crypto !== 'undefined' && crypto.randomUUID) ? crypto.randomUUID() : 'req-' + Date.now()
      }
    });
  },

  async rejectFarmerOrder(id, reason = '', version = '1', options = {}) {
    return this.request(`/farmer/orders/${id}/reject`, {
      ...options,
      method: 'POST',
      body: {
        version: String(version || '1'),
        requestKey: (typeof crypto !== 'undefined' && crypto.randomUUID) ? crypto.randomUUID() : 'req-' + Date.now(),
        reason: 'Quality',
        explanation: reason
      }
    });
  },

  async getPackingSlip(id, options = {}) {
    return this.request(`/farmer/orders/${id}/packing-slip`, options);
  },

  /* ---------------- MARKETPLACE & RETAIL CUSTOMER ---------------- */
  async browseMarketplace(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/marketplace/products${query ? `?${query}` : ''}`, options);
  },

  async getMarketplaceFilters(params = {}) {
    const query = this.toQueryString(params);
    return this.request(`/marketplace/filters${query ? `?${query}` : ''}`);
  },

  async getMarketplaceDetail(productId) {
    return this.request(`/marketplace/products/${productId}`);
  },

  async getCart(options = {}) {
    return this.request('/cart', options);
  },

  // UC-RC-01 step 2: opening the cart refreshes prices and stock and saves the result.
  async refreshCart(options = {}) {
    return this.request('/cart/refresh', { method: 'POST', ...options });
  },

  async addToCart(productId, quantity = 1, options = {}) {
    return this.request('/cart/items', {
      method: 'POST',
      body: { productId, quantity },
      ...options
    });
  },

  async updateCartItemQuantity(id, quantity, options = {}) {
    return this.request(`/cart/items/${id}/quantity`, {
      method: 'PUT',
      body: { quantity },
      ...options
    });
  },

  async selectCartItems(itemIds, isSelected, options = {}) {
    return this.request('/cart/selection', {
      method: 'PUT',
      body: { itemIds, isSelected },
      ...options
    });
  },

  async removeCartItems(itemIds, options = {}) {
    return this.request('/cart/remove-items', {
      method: 'POST',
      body: { itemIds },
      ...options
    });
  },

  async prepareCheckout(reviewToken, options = {}) {
    return this.request('/cart/prepare-checkout', {
      method: 'POST',
      body: { reviewToken },
      ...options
    });
  },

  async getCheckoutContext() {
    return this.request('/checkout');
  },

  async getProvinces() {
    return this.request('/checkout/provinces');
  },

  async getDistricts(provinceCode) {
    return this.request(`/checkout/provinces/${provinceCode}/districts`);
  },

  async getWards(districtCode) {
    return this.request(`/checkout/districts/${districtCode}/wards`);
  },

  async quoteCheckout(data, options = {}) {
    return this.request('/checkout/quotes', {
      method: 'POST',
      body: data,
      suppressErrorToast: true,
      ...options
    });
  },

  async placeOrder(data, options = {}) {
    return this.request('/checkout/orders', {
      method: 'POST',
      body: data,
      ...options
    });
  },

  /* ---------------- CONTENT MODERATOR MODULE ---------------- */
  async getModerationProducts(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/moderation/products${query ? `?${query}` : ''}`, options);
  },

  async getModerationDetail(productId) {
    return this.request(`/moderation/products/${productId}`);
  },

  async moderateProductAction(productId, action, reason = '') {
    return this.request(`/moderation/products/${productId}/${action}`, {
      method: 'POST',
      body: { reason }
    });
  },

  /* ---------------- RETAIL COMPLAINT RESPONSES ---------------- */
  async getMyComplaints(params = {}) {
    const query = this.toQueryString(params);
    return this.get('/customer/complaints' + (query ? '?' + query : ''), { suppressErrorToast: true });
  },

  async getMyComplaint(ticketId) {
    return this.get('/customer/complaints/' + encodeURIComponent(ticketId), { suppressErrorToast: true });
  },

  async uploadComplaintEvidence(file) {
    const body = new FormData();
    body.append('file', file);
    return this.post('/customer/complaints/evidence', body, { suppressErrorToast: true });
  },

  async respondComplaint(ticketId, input) {
    return this.post('/customer/complaints/' + encodeURIComponent(ticketId) + '/responses',
      input, { suppressErrorToast: true });
  },

  async openMyComplaintEvidence(ticketId, evidenceId) {
    const url = CONFIG.API_BASE_URL + '/customer/complaints/' + encodeURIComponent(ticketId)
      + '/evidence/' + encodeURIComponent(evidenceId);
    const response = await fetch(url, {
      headers: { Authorization: 'Bearer ' + Auth.getAccessToken() }
    });
    if (!response.ok) throw new Error('Không thể mở bằng chứng.');
    return response.blob();
  },

  /* ---------------- CUSTOMER SUPPORT MODULE ---------------- */
  async getComplaints(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/support/complaints${query ? `?${query}` : ''}`, options);
  },

  async getComplaintDetail(ticketId) {
    return this.request(`/support/complaints/${ticketId}`);
  },

  async resolveComplaint(ticketId, resolutionData) {
    return this.request(`/support/complaints/${ticketId}/resolve`, {
      method: 'POST',
      body: resolutionData,
      suppressErrorToast: true
    });
  },

  /** UC-CS-01: party is Buyer or Seller. */
  async requestComplaintInfo(ticketId, party, instructions) {
    return this.request(`/support/complaints/${ticketId}/request-info`, {
      method: 'POST',
      body: { party, instructions },
      suppressErrorToast: true
    });
  },

  /** Evidence is served only with the reviewer's token, so it is opened from a blob. */
  async openComplaintEvidence(ticketId, evidenceId) {
    const target = window.open('', '_blank');
    try {
      const response = await fetch(`${CONFIG.API_BASE_URL}/support/complaints/${ticketId}/evidence/${evidenceId}`, {
        headers: { Authorization: `Bearer ${Auth.getAccessToken()}` }
      });
      if (!response.ok) throw new Error(String(response.status));
      const url = URL.createObjectURL(await response.blob());
      if (target) target.location.href = url; else window.open(url, '_blank');
      return { success: true };
    } catch {
      if (target) target.close();
      Utils.showToast('Không thể mở bằng chứng. Vui lòng thử lại.', 'error');
      return { success: false };
    }
  },

  /* ---------------- FINANCE · PROCESS REFUND (UC-FIN-03) ---------------- */
  async getRefunds(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/finance/refunds${query ? `?${query}` : ''}`, options);
  },

  async getRefund(refundId) {
    return this.request(`/finance/refunds/${refundId}`);
  },

  /** Start Transfer (Pending) or Transfer Again (Failed); expectedStatus detects a stale screen. */
  async startRefundTransfer(refundId, expectedStatus) {
    return this.request(`/finance/refunds/${refundId}/start-transfer`, {
      method: 'POST', body: { expectedStatus }, suppressErrorToast: true
    });
  },

  /** UC-FIN-03 AF: remind the customer to provide or check the refund account (max once per 24h). */
  async remindRefundAccount(refundId) {
    return this.request(`/finance/refunds/${refundId}/remind-account`, {
      method: 'POST', body: {}, suppressErrorToast: true
    });
  },

  async cancelRefundTransfer(refundId, expectedStatus) {
    return this.request(`/finance/refunds/${refundId}/cancel-transfer`, {
      method: 'POST', body: { expectedStatus }, suppressErrorToast: true
    });
  },

  async completeRefund(refundId, transferReference, note) {
    return this.request(`/finance/refunds/${refundId}/complete`, {
      method: 'POST',
      body: { refundMethod: 'BankTransfer', transferReference, note: note || null },
      suppressErrorToast: true
    });
  },

  async failRefundTransfer(refundId, reason) {
    return this.request(`/finance/refunds/${refundId}/transfer-failed`, {
      method: 'POST', body: { reason }, suppressErrorToast: true
    });
  },

  async markRefundReconciliation(refundId, note) {
    return this.request(`/finance/refunds/${refundId}/needs-reconciliation`, {
      method: 'POST', body: { note }, suppressErrorToast: true
    });
  },

  /* ---------------- PROMOTION STAFF MODULE ---------------- */
  async getVouchers(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/promotions/vouchers${query ? `?${query}` : ''}`, options);
  },

  async createVoucher(data) {
    return this.request('/promotions/vouchers', {
      method: 'POST',
      body: data,
      suppressErrorToast: true
    });
  },

  async getVoucher(id) {
    return this.request(`/promotions/vouchers/${id}`);
  },

  async updateVoucher(id, data) {
    return this.request(`/promotions/vouchers/${id}`, {
      method: 'PUT',
      body: data,
      suppressErrorToast: true
    });
  },

  // UC-PS-01: activate | deactivate; version rejects a change made on stale data (MSG-PV-15).
  async setVoucherActive(id, active, version) {
    const query = this.toQueryString({ version });
    return this.request(`/promotions/vouchers/${id}/${active ? 'activate' : 'deactivate'}${query ? `?${query}` : ''}`, {
      method: 'POST',
      suppressErrorToast: true
    });
  },

  async deleteVoucher(id, version) {
    const query = this.toQueryString({ version });
    return this.request(`/promotions/vouchers/${id}${query ? `?${query}` : ''}`, {
      method: 'DELETE',
      suppressErrorToast: true
    });
  },

  /* ---------------- FINANCE STAFF MODULE ---------------- */
  async getFinanceDashboard(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/finance/dashboard${query ? `?${query}` : ''}`, options);
  },

  async getFinancePayments(params = {}, options = {}) {
    const query = this.toQueryString(params);
    return this.request(`/finance/payments${query ? `?${query}` : ''}`, options);
  },

  async reconcilePayment(id, data = {}) {
    return this.request(`/finance/payments/${id}/reconcile`, {
      method: 'POST',
      body: data
    });
  },

  async updateUserStatus(id, actionData) {
    return this.changeUserStatus(id, actionData);
  },

  async deleteCategory(id, version) {
    return this.changeCategoryStatus(id, 'delete', true, version);
  },

  async updateProductVisibility(id, isPublished) {
    return this.setProductVisibility(id, isPublished);
  },

  async updateFarmerOrderStatus(id, status) {
    if (status === 'Preparing') return this.confirmFarmerOrder(id);
    if (status === 'ReadyToShip') return this.readyFarmerOrder(id);
    if (status === 'Shipping') return this.dispatchFarmerOrder(id);
    return this.request(`/farmer/orders/${id}/status`, { method: 'PUT', body: { status } });
  },

  async approveProductListing(id) {
    return this.moderateProductAction(id, 'approve');
  },

  async rejectProductListing(id, reasonData = {}) {
    const reason = typeof reasonData === 'string' ? reasonData : (reasonData.reason || reasonData.note || 'Không đạt tiêu chuẩn');
    return this.moderateProductAction(id, 'reject', reason);
  },

  async getRetailOrders(params = {}, options = {}) {
    const reqOptions = { ...options };
    if (params && params.suppressErrorToast !== undefined) {
      reqOptions.suppressErrorToast = params.suppressErrorToast;
    }
    const query = this.toQueryString(params);
    return this.request(`/orders${query ? `?${query}` : ''}`, reqOptions);
  },

  async getOrderDetail(id) {
    return this.request(`/orders/${id}`);
  },

  async checkout(data) {
    return this.placeOrder(data);
  },

  async changePassword(data) {
    return this.request('/auth/change-password', { method: 'POST', body: data, suppressErrorToast: true });
  },

  /* ---------------- PROFILE MODULE ---------------- */
  async getProfile() {
    return this.request('/profile');
  },

  async updateConsumerProfile(data) {
    return this.request('/profile/consumer', { method: 'PUT', body: data });
  },

  async updateFarmerProfile(data) {
    return this.request('/profile/farmer', { method: 'PUT', body: data });
  },

  async submitFarmerKyc(data = { notes: 'Nông hộ gửi hồ sơ thẩm định giấy phép và quy chuẩn canh tác VietGAP.' }) {
    return this.request('/profile/farmer/submit-kyc', { method: 'POST', body: data });
  },

  async uploadAvatar(file) {
    const formData = new FormData();
    formData.append('file', file);
    return this.request('/profile/avatar', {
      method: 'POST',
      body: formData
    });
  },

  /* ---------------- B2B SUPPLIER CAPACITY MODULE ---------------- */
  async getSupplierCapacityProfile(farmerProfileId) {
    return this.request(`/b2b/suppliers/${farmerProfileId}/capacity-profile`);
  },

  async getSupplierCapacityProfileByUserId(userId) {
    return this.request(`/b2b/suppliers/by-user/${userId}/capacity-profile`);
  },

  async getSupplierDirectory(params = {}) {
    const query = this.toQueryString(params);
    return this.request(`/b2b/suppliers/directory${query ? `?${query}` : ''}`);
  },

  async getSupplierCertificateDossier(certificateId) {
    return this.request(`/b2b/suppliers/certificates/${certificateId}/dossier`);
  },

  async getSupplierSeasonLogs(cropSeasonId) {
    return this.request(`/b2b/suppliers/seasons/${cropSeasonId}/logs`);
  },

  /* ---------------- B2B WHOLESALE ORDER MODULE ---------------- */
  async getWholesaleProductInfo(productId) {
    return this.request(`/b2b/orders/product-info/${productId}`);
  },

  async calculateWholesalePrice(data) {
    return this.request('/b2b/orders/calculate-price', {
      method: 'POST',
      body: {
        ...data,
        productId: Number(data?.productId),
        quantity: Number(data?.quantity)
      },
      suppressErrorToast: true
    });
  },

  async calculateWholesalePricing(data) {
    return this.calculateWholesalePrice(data);
  },

  async createWholesaleOrder(data) {
    return this.request('/b2b/orders/create', {
      method: 'POST',
      body: {
        ...data,
        productId: Number(data?.productId),
        quantity: Number(data?.quantity)
      }
    });
  },

  async getMyWholesaleOrders(options = {}) {
    return this.request('/b2b/orders/my-orders', options);
  },

  async getWholesaleOrderDetail(orderCode, options = {}) {
    return this.request(`/b2b/orders/by-code/${encodeURIComponent(orderCode)}`, options);
  },

  async getWholesaleOrderByCode(orderCode, options = {}) {
    return this.getWholesaleOrderDetail(orderCode, options);
  },

  async confirmSePayWholesaleOrder(orderCode) {
    return this.request(`/b2b/orders/${encodeURIComponent(orderCode)}/confirm-sepay`, {
      method: 'POST'
    });
  },

  async confirmWholesaleOrderSePay(orderCode) {
    return this.confirmSePayWholesaleOrder(orderCode);
  },

  async cancelExpiredWholesaleOrder(orderCode) {
    return this.request(`/b2b/orders/${encodeURIComponent(orderCode)}/cancel-expired`, {
      method: 'POST',
      suppressErrorToast: true
    });
  }
};

if (typeof window !== 'undefined') {
  window.API = API;
  window.Api = API;
}


