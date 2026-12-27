let currentView = "list";
let ordersList = [];
let selectedOrder = null;
let totalRecords = 0;
let currentPage = 1;
let actionBusy = false;

const statusMap = {
  Pending: "Chờ xác nhận",
  PendingConfirmation: "Chờ xác nhận",
  PendingPayment: "Chờ thanh toán",
  AwaitingHarvest: "Đặt trước · Chờ thu hoạch",
  AwaitingPayment: "Chờ thanh toán",
  Paid: "Đã thanh toán",
  Processing: "Đang xử lý",
  Confirmed: "Đang chuẩn bị",
  Preparing: "Đang chuẩn bị",
  ReadyToShip: "Sẵn sàng giao",
  ReadyForPickup: "Sẵn sàng giao",
  Ready: "Sẵn sàng giao",
  Shipping: "Đang giao",
  InTransit: "Đang giao",
  Delivered: "Đã giao",
  Received: "Đã nhận hàng",
  Completed: "Hoàn tất",
  Cancelled: "Đã hủy",
  Rejected: "Đã hủy",
  DeliveryFailed: "Giao thất bại",
  DeliveryFailure: "Giao thất bại",
  Returned: "Đã trả hàng",
  Return: "Đã trả hàng",
  RefundPending: "Chờ hoàn tiền",
  PartiallyRefunded: "Đã hoàn một phần",
  Refunded: "Đã hoàn tiền",
  Disputed: "Đang khiếu nại",
  Expired: "Đã hết hạn",
  Closed: "Đã đóng",
  Draft: "Bản nháp",
};

const normalizedStatusMap = Object.fromEntries(
  Object.entries(statusMap).map(([key, value]) => [key.toLowerCase(), value]),
);

function normalizeStatusKey(status) {
  return String(status || "")
    .trim()
    .replace(/[\s_-]+/g, "")
    .toLowerCase();
}

function displayStatus(s) {
  if (!s) return "Chờ xác nhận";
  const raw = String(s).trim();
  return statusMap[raw] || normalizedStatusMap[normalizeStatusKey(raw)] || raw;
}

function statusPillClass(status) {
  const key = normalizeStatusKey(status);
  if (
    ["cancelled", "rejected", "deliveryfailed", "deliveryfailure", "returned", "return", "expired", "đãhủy", "giaothấtbại", "đãtrảhàng"].includes(key)
  ) {
    return "red";
  }
  if (["pendingpayment", "awaitingpayment", "refundpending", "disputed"].includes(key)) {
    return "amber";
  }
  return "";
}

function isBeforeShipping(status) {
  return [
    "Pending",
    "Confirmed",
    "Preparing",
    "ReadyToShip",
    "Ready",
    "Chờ xác nhận",
    "Đang chuẩn bị",
    "Sẵn sàng giao",
  ].includes(status);
}

const orderFields = new FieldFeedback(document);
document.addEventListener("DOMContentLoaded", async () => {
  await loadOrders();
});

function setFeedback(msg, bad = false) {
  const fb = document.getElementById("orders-feedback");
  if (msg) {
    fb.textContent = msg;
    fb.className = `feedback ${bad ? "bad" : ""}`;
    fb.style.display = "block";
    document.getElementById("orders-feedback-section").style.display = "block";

    fb.setAttribute("role", bad ? "alert" : "status");
  } else {
    fb.style.display = "none";
    document.getElementById("orders-feedback-section").style.display = "none";
  }
}

function switchView(viewName) {
  if (viewName !== "list" && !selectedOrder) return;
  if (viewName !== currentView) {
    orderFields.clearWithin();
    setFeedback("");
  }
  currentView = viewName;
  ["list", "detail", "reject"].forEach((v) => {
    document.getElementById(`view-${v}`).style.display = v === viewName ? "block" : "none";
    const indicator = document.getElementById(`view-label-${v}`);
    if (v === viewName) indicator.setAttribute("aria-current", "step");
    else indicator.removeAttribute("aria-current");
  });

  if ((viewName === "detail" || viewName === "reject") && selectedOrder) {
    populateDetailView(selectedOrder);
  }
}

function backToOrders() {
  if (actionBusy) return;
  switchView("list");
  loadOrders(currentPage);
}

let orderListGeneration = 0;

async function loadOrders(page = 1) {
  const generation = ++orderListGeneration;
  currentPage = page;
  const keyword = document.getElementById("orderKeyword").value.trim();
  const statusFilter = document.getElementById("orderStatus").value;
  const fromDate = document.getElementById("fromDate").value;
  const toDate = document.getElementById("toDate").value;

  let apiStatus = statusFilter;
  if (statusFilter === "Chờ xác nhận") apiStatus = "Pending";
  else if (statusFilter === "Đang chuẩn bị") apiStatus = "Confirmed";
  else if (statusFilter === "Sẵn sàng giao") apiStatus = "ReadyToShip";
  else if (statusFilter === "Đang giao") apiStatus = "Shipping";
  else if (statusFilter === "Đã hủy") apiStatus = "Cancelled";

  const from = document.getElementById("fromDate");
  const to = document.getElementById("toDate");
  if (!orderFields.validateDates(from, to, { rangeMessage: Messages.order.invalidDates })) {
    setFeedback("");
    return;
  }
  const tbody = document.getElementById("orders-tbody");
  tbody.innerHTML = '<tr><td colspan="5">Đang tải dữ liệu đơn hàng…</td></tr>';
  const params = { page: currentPage, pageSize: 10 };
  if (keyword) params.keyword = keyword;
  if (apiStatus) params.status = apiStatus;
  if (fromDate) params.from = `${fromDate}T00:00:00+07:00`;
  if (toDate) {
    const exclusiveTo = new Date(`${toDate}T00:00:00+07:00`);
    exclusiveTo.setTime(exclusiveTo.getTime() + 86400000);
    params.to = exclusiveTo.toISOString();
  }

  try {
    const res = await API.getFarmerOrders(params, { suppressErrorToast: true });
    if (generation !== orderListGeneration) return;

    if (res.success && res.data) {
      const payload = res.data.data || res.data;
      const items = payload.items || (Array.isArray(payload) ? payload : []);
      ordersList = items;
      totalRecords = payload.total || items.length;
      setFeedback("");
      renderOrdersTable(items);
    } else {
      ordersList = [];
      totalRecords = 0;
      renderOrdersTable([]);
      if (!orderFields.applyServerErrors({ fields: res.data?.errors, message: res.error }, { to: "#toDate" })) {
        setFeedback(res.error || Messages.order.loadFailed, true);
      }
    }
  } catch (err) {
    ordersList = [];
    totalRecords = 0;
    renderOrdersTable([]);
    setFeedback(Messages.order.connectionFailed, true);
  }
}

// The nearest system deadline of the order, if any:
// BR-CN-02 answer a cancellation request, GBR-38 confirm a paid order, GBR-39 ship a confirmed order.
function activeDeadline(order) {
  if (order.cancelResponseDeadline) {
    return { at: order.cancelResponseDeadline, before: "Phản hồi yêu cầu hủy trước", late: "Đã quá hạn phản hồi, hệ thống sắp tự đồng ý hủy" };
  }
  if (order.confirmDeadline) {
    return { at: order.confirmDeadline, before: "Xác nhận hoặc từ chối trước", late: "Đã quá hạn xác nhận, hệ thống sắp tự hủy đơn" };
  }
  if (order.dispatchDeadline) {
    return { at: order.dispatchDeadline, before: "Bắt đầu giao trước", late: "Đã quá hạn giao, hệ thống sắp tự hủy đơn" };
  }
  return null;
}

function confirmDeadlineText(order) {
  const deadline = activeDeadline(order);
  if (!deadline) return "";
  const at = new Date(deadline.at);
  if (isNaN(at.getTime())) return "";
  return at <= new Date() ? deadline.late : `${deadline.before} ${Utils.formatDateTime(deadline.at)}`;
}

function confirmDeadlineUrgent(order) {
  const deadline = activeDeadline(order);
  if (!deadline) return false;
  return new Date(deadline.at).getTime() - Date.now() <= 12 * 60 * 60 * 1000;
}

function renderOrdersTable(items) {
  const tbody = document.getElementById("orders-tbody");
  if (!items || items.length === 0) {
    tbody.innerHTML =
      '<tr><td colspan="5" style="text-align: center; padding: 24px; color: #718276;">Không có đơn hàng phù hợp với điều kiện đã chọn.</td></tr>';
    renderOrderPager();
    return;
  }

  tbody.innerHTML = items
    .map((ord) => {
      const st = displayStatus(ord.status);
      const pillTone = statusPillClass(ord.status);
      const itemsDesc = (ord.items || [])
        .map((it) => `${it.productName} · ${it.quantity} ${it.unit}`)
        .join(", ");

      return /* HTML */ `
        <tr>
          <td>
            <strong>${Utils.escapeHtml(ord.sellerOrderCode)}</strong>
            <br />
            <span style="color: #718276;">${Utils.escapeHtml(ord.orderCode)}</span>
          </td>
          <td>
            <strong>${Utils.escapeHtml(ord.recipientName)}</strong>
            <br />
            <small style="color: #718276;">${Utils.formatDateTime(ord.orderDate)}</small>
          </td>
          <td>
            ${Utils.escapeHtml(itemsDesc || "Hàng nông sản")}
            ${ord.orderType ? `<br /><small>${Utils.escapeHtml(Messages.order.orderTypes[ord.orderType] || ord.orderType)}</small>` : ""}
            <br />
            <span style="color: #1a7545; font-weight: 600;">
              ${orderPaymentDisplay.label(ord, "Đã xác minh thanh toán", "Chưa có thanh toán")}
            </span>
            <br />
            <strong>${Utils.formatVND(ord.finalAmount)}</strong>
          </td>
          <td>
            <span class="pill ${pillTone}">${Utils.escapeHtml(st)}</span>
            ${ord.isRefunded
              ? '<br><span class="pill" style="margin-top: 4px;">Đã hoàn tiền</span>'
              : ""}
            ${ord.cancelRequestStatus === "Requested"
              ? '<br><span class="pill" style="margin-top: 4px; background:#fbf3dc; color:#8b6b26;">Khách yêu cầu hủy</span>'
              : ""}
            ${confirmDeadlineText(ord)
              ? `<br><small style="color: ${confirmDeadlineUrgent(ord) ? "#b42318" : "#718276"};">${Utils.escapeHtml(confirmDeadlineText(ord))}</small>`
              : ""}
          </td>
          <td>
            <button
              type="button"
              class="btn"
              onclick="openOrder(${ord.sellerOrderId || ord.id}, 'detail')"
            >
              Xem và xử lý
            </button>
          </td>
        </tr>
      `;
    })
    .join("");

  renderOrderPager();
}

function renderOrderPager() {
  const pages = Math.max(1, Math.ceil(totalRecords / 10));
  const first = totalRecords ? (currentPage - 1) * 10 + 1 : 0;
  document.getElementById("pagination-info").textContent =
    `Hiển thị ${first}–${Math.min(currentPage * 10, totalRecords)} trong ${totalRecords} bản ghi · 10 bản ghi/trang`;
  document.getElementById("pagination-controls").innerHTML = /* HTML */ ` <button
      type="button"
      ${currentPage <= 1 ? "disabled" : ""}
      onclick="loadOrders(${currentPage - 1})"
    >
      ‹
    </button>
    <button type="button" class="active">${currentPage} / ${pages}</button>
    <button
      type="button"
      ${currentPage >= pages ? "disabled" : ""}
      onclick="loadOrders(${currentPage + 1})"
    >
      ›
    </button>`;
}

async function openOrder(orderId, targetView = "detail") {
  const res = await API.getFarmerOrderDetail(orderId, { suppressErrorToast: true });
  if (!res.success || !res.data) {
    setFeedback(res.error || Messages.order.loadFailed, true);
    return;
  }
  selectedOrder = res.data;
  switchView(targetView);
}

function populateDetailView(o) {
  if (!o) return;
  const st = displayStatus(o.status);
  const pillTone = statusPillClass(o.status);

  // Detail headers
  document.getElementById("detail-order-code").textContent = `Chi tiết đơn ${o.sellerOrderCode}`;
  const detailPill = document.getElementById("detail-order-pill");
  detailPill.textContent = st;
  detailPill.className = `pill ${pillTone}`.trim();

  // Reject headers
  document.getElementById("reject-order-code").textContent = `Từ chối đơn ${o.sellerOrderCode}`;
  const rejectPill = document.getElementById("reject-order-pill");
  rejectPill.textContent = st;
  rejectPill.className = `pill ${pillTone}`.trim();

  // dl keyvalue
  document.getElementById("dt-recipient-name").textContent = o.recipientName || "---";
  document.getElementById("dt-recipient-phone").textContent = o.recipientPhone || "—";
  document.getElementById("dt-shipping-address").textContent = o.shippingAddress || "---";
  document.getElementById("dt-order-notes").textContent = o.notes || "Không có ghi chú";
  document.getElementById("dt-tracking-number").textContent = trackingNumberOf(o) || "—";
  const journey = document.getElementById("dt-journey");
  if (trackingNumberOf(o)) {
    ShipmentJourney.load(journey, o.sellerOrderId || o.id);
  } else {
    journey.dataset.sellerOrderId = "";
    journey.innerHTML = "";
  }

  // Items
  const itemsContainer = document.getElementById("dt-items-list");
  itemsContainer.innerHTML = (o.items || [])
    .map(
      (it) => /* HTML */ `
        <div style="margin-bottom: 8px;">
          <strong>${Utils.escapeHtml(it.productName)}</strong> · ${it.quantity} ${it.unit}
          <br />
          Đơn giá: ${Utils.formatVND(it.unitPrice)}/${it.unit} · Tiền hàng:
          ${Utils.formatVND(it.lineAmount ?? it.subtotal ?? it.quantity * it.unitPrice)}
          <br />
          ${(it.allocations || [])
            .map(
              (a) =>
                `Lô: ${Utils.escapeHtml(a.batchCode || "—")} · Hạn sử dụng: ${a.expirationDate ? Utils.escapeHtml(Utils.formatDate(a.expirationDate)) : "—"}`,
            )
            .join("<br>") || "Chưa có lô hàng được phân bổ"}
        </div>
      `,
    )
    .join("");

  document.getElementById("dt-delivery-fee").textContent = Utils.formatVND(o.deliveryFee || 0);
  document.getElementById("dt-discount").textContent = Utils.formatVND(o.discountShare || 0);
  document.getElementById("dt-final-amount").textContent = Utils.formatVND(o.finalAmount || 0);

  const statusDesc = ["Cancelled", "Rejected"].includes(o.status)
    ? "Đã giải phóng hàng giữ chỗ"
    : ["Shipping", "InTransit"].includes(o.status)
      ? "Đã xuất giao hàng"
      : o.canConfirm || o.canMarkReady || o.canDispatch
        ? "Đã có phân bổ hàng hợp lệ"
        : "Cần kiểm tra thanh toán và phân bổ hàng";
  const deadlineText = confirmDeadlineText(o);
  document.getElementById("dt-payment-status").textContent =
    `${orderPaymentDisplay.label(o, "Đã xác minh thanh toán", "Chưa có thanh toán")} · ${statusDesc}` +
    (deadlineText ? ` · ${deadlineText}` : "");

  // Buttons active/disabled states
  document.getElementById("btn-confirm-order").disabled = actionBusy || !o.canConfirm;
  document.getElementById("btn-ready-order").disabled = actionBusy || !o.canMarkReady;
  document.getElementById("btn-dispatch-order").disabled = actionBusy || !o.canDispatch;
  document.getElementById("btn-goto-reject").disabled = actionBusy || !o.canReject;

  // Timeline
  const timelineContainer = document.getElementById("dt-timeline");
  if (o.timeline && o.timeline.length > 0) {
    timelineContainer.innerHTML = o.timeline
      .map(
        (e) => /* HTML */ `
          <div class="event">
            <strong>${displayStatus(e.newStatus)}</strong>
            <p>
              ${Utils.formatDateTime(e.occurredAt)} ·
              ${Utils.escapeHtml(e.reason || "Cập nhật trạng thái đơn hàng.")}
            </p>
          </div>
        `,
      )
      .join("");
  } else {
    timelineContainer.innerHTML = `
      <div class="event">
        <strong>${displayStatus(o.status)}</strong>
        <p>${Utils.formatDateTime(o.orderDate)} · Đơn hàng đã được tạo.</p>
      </div>
    `;
  }

  // Populate Reject view data
  document.getElementById("btn-submit-reject").disabled = actionBusy || !o.canReject;
  renderCancelRequest(o);
}

// UC-RC-09: "Xử lý yêu cầu hủy" on the Farmer pre-order list opens that order here (orders.html?sellerOrderId=).
document.addEventListener("DOMContentLoaded", () => {
  const id = Number(new URLSearchParams(window.location.search).get("sellerOrderId"));
  if (id > 0) openOrder(id, "detail");
});

// UC-RC-04: a customer asked to cancel after the farm confirmed; the farm approves (refund) or declines.
function renderCancelRequest(o) {
  let box = document.getElementById("dt-cancel-request");
  if (!box) {
    box = document.createElement("div");
    box.id = "dt-cancel-request";
    // Above the Confirm / Ready / Ship buttons.
    const grid = document.getElementById("btn-confirm-order")?.closest(".grid");
    if (!grid) return;
    grid.parentElement.insertBefore(box, grid);
  }
  if (o.cancelRequestStatus !== "Requested" || !["Confirmed", "Preparing", "ReadyToShip", "Ready"].includes(o.status)) {
    box.innerHTML = "";
    return;
  }
  box.innerHTML = /* HTML */ `
    <div style="border:1px solid #f1c27d; background:#fff8ec; border-radius:10px; padding:12px 14px; margin-bottom:14px;">
      <div id="cancel-request-error" role="alert" style="display:none; background:#fdecea; color:#b3261e; border-radius:8px; padding:8px 12px; margin-bottom:10px; font-size:13px;"></div>
      <strong style="color:#8b6b26;">Khách hàng yêu cầu hủy đơn này</strong>
      <p style="margin:6px 0;">Lý do: ${Utils.escapeHtml(o.cancelRequestReason || "—")}</p>
      <p style="margin:0 0 8px; font-size:12px; color:#6b5a32;">${o.orderType === "PreOrder"
        ? "Đơn đặt trước. Đồng ý: đơn bị hủy, hàng đã phân bổ trả về kho đặt trước để phân bổ cho đơn khác; khách được hoàn 90% tiền hàng và phí giao (100% nếu đơn đã trễ khung giao hoặc chiến dịch đã dời lịch), phần còn lại bồi hoàn cho bạn."
        : "Đồng ý: đơn bị hủy, hàng trả lại kho và khách được hoàn 100%."} Từ chối: đơn tiếp tục giao. Nếu bạn bắt đầu giao hàng, yêu cầu tự bị từ chối.${o.cancelResponseDeadline
        ? ` <strong>Nếu bạn không phản hồi trước ${Utils.escapeHtml(Utils.formatDateTime(o.cancelResponseDeadline))}, hệ thống sẽ tự đồng ý hủy.</strong>`
        : ""}</p>
      <textarea id="cancel-request-note" rows="2" maxlength="500" placeholder="Lý do từ chối (bắt buộc khi từ chối)" style="width:100%; margin-bottom:8px;"></textarea>
      <div style="display:flex; gap:8px; flex-wrap:wrap;">
        <button type="button" class="btn danger" onclick="answerCancelRequest(true)">Đồng ý hủy và hoàn tiền</button>
        <button type="button" class="btn" onclick="answerCancelRequest(false)">Từ chối yêu cầu</button>
      </div>
    </div>`;
}

function confirmCancelApproval(order) {
  return new Promise((resolve) => {
    const dialog = document.createElement("dialog");
    dialog.style.cssText = "border:none; border-radius:14px; padding:0; width:min(440px, 92vw); box-shadow:0 18px 50px rgba(0,0,0,.25);";
    const amount = Number(order.finalAmount || 0);
    dialog.innerHTML = /* HTML */ `
      <div style="padding:20px 22px;">
        <h3 style="margin:0 0 10px; color:#b3261e; font-size:18px;">Đồng ý hủy đơn hàng?</h3>
        <p style="margin:0 0 8px;">Đơn <strong>${Utils.escapeHtml(order.sellerOrderCode || "")}</strong> sẽ bị hủy.</p>
        <ul style="margin:0 0 16px; padding-left:18px; font-size:13.5px; color:#444; line-height:1.6;">
          ${order.orderType === "PreOrder"
            ? `<li>Hàng đã phân bổ trả về kho đặt trước, phân bổ lại cho đơn khác ở trang Đặt trước.</li>
          <li>Khách được hoàn 90% tiền hàng và phí giao (100% nếu đơn đã trễ khung giao hoặc chiến dịch đã dời lịch) qua bộ phận Tài chính; phần còn lại bồi hoàn cho bạn.</li>`
            : `<li>Hàng được trả lại lô thu hoạch.</li>
          <li>Khách được hoàn 100%${amount > 0 ? ` (${Utils.formatVND(amount)})` : ""} qua bộ phận Tài chính.</li>`}
          <li>Không thể hoàn tác sau khi xác nhận.</li>
        </ul>
        <div style="display:flex; justify-content:flex-end; gap:8px;">
          <button type="button" class="btn" data-answer="no">Quay lại</button>
          <button type="button" class="btn" data-answer="yes" style="background:#b3261e; color:#fff; border:1px solid #b3261e;">Đồng ý hủy</button>
        </div>
      </div>`;
    const finish = (value) => {
      dialog.close();
      dialog.remove();
      resolve(value);
    };
    dialog.addEventListener("click", (event) => {
      const answer = event.target.closest("[data-answer]")?.dataset.answer;
      if (answer) finish(answer === "yes");
      else if (event.target === dialog) finish(false);
    });
    dialog.addEventListener("cancel", (event) => {
      event.preventDefault();
      finish(false);
    });
    document.body.appendChild(dialog);
    dialog.showModal();
  });
}

async function answerCancelRequest(approve) {
  if (!selectedOrder || actionBusy) return;
  const note = document.getElementById("cancel-request-note")?.value.trim() || "";
  const showError = (message) => {
    const box = document.getElementById("cancel-request-error");
    if (!box) return setFeedback(message, true);
    box.textContent = message;
    box.style.display = message ? "block" : "none";
    if (message) box.scrollIntoView({ behavior: "smooth", block: "center" });
  };
  showError("");
  if (!approve && !note) {
    showError("Vui lòng nhập lý do từ chối yêu cầu hủy.");
    document.getElementById("cancel-request-note")?.focus();
    return;
  }
  if (approve && !(await confirmCancelApproval(selectedOrder))) return;
  actionBusy = true;
  try {
    const res = await API.request(`/farmer/orders/${selectedOrder.sellerOrderId}/cancel-request`, {
      method: "POST",
      body: { approve, note: note || null, requestKey: crypto.randomUUID() },
      suppressErrorToast: true,
    });
    if (!res.success) {
      showError(res.error || "Không xử lý được yêu cầu hủy.");
      return;
    }
    selectedOrder = res.data;
    ordersList = ordersList.map((x) => ((x.sellerOrderId || x.id) === selectedOrder.sellerOrderId ? selectedOrder : x));
    populateDetailView(selectedOrder);
    showActionFeedback(approve ? "Đã đồng ý hủy. Khoản hoàn cho khách đang chờ bộ phận Tài chính." : "Đã từ chối yêu cầu hủy. Khách đã được thông báo.", selectedOrder);
  } finally {
    actionBusy = false;
    // Re-enable the action buttons that were drawn while the answer was being sent.
    if (selectedOrder) populateDetailView(selectedOrder);
  }
}

function showActionFeedback(message, order) {
  renderOrdersTable(ordersList);
  setFeedback(message + (order.notificationPending ? Messages.order.notificationPending : ""));
}

async function confirmCurrentOrder() {
  if (!selectedOrder || actionBusy) return;
  if (!confirm(Messages.order.confirmPacking)) return;
  actionBusy = true;
  populateDetailView(selectedOrder);
  try {
    const res = await API.confirmFarmerOrder(
      selectedOrder.sellerOrderId || selectedOrder.id,
      selectedOrder.version || "1",
      { suppressErrorToast: true },
    );
    if (res.success && res.data) {
      selectedOrder = res.data;
      ordersList = ordersList.map((o) =>
        (o.sellerOrderId || o.id) === (res.data.sellerOrderId || res.data.id) ? res.data : o,
      );
      populateDetailView(selectedOrder);
      showActionFeedback(Messages.order.confirmed, selectedOrder);
    } else {
      setFeedback(res.error || Messages.order.confirmFailed, true);
    }
  } catch (err) {
    setFeedback(err.message || Messages.order.confirmApiFailed, true);
  } finally {
    actionBusy = false;
    populateDetailView(selectedOrder);
  }
}

async function readyCurrentOrder() {
  if (!selectedOrder || actionBusy) return;
  if (!confirm(Messages.order.readyToShip)) return;
  actionBusy = true;
  populateDetailView(selectedOrder);
  try {
    const res = await API.readyFarmerOrder(
      selectedOrder.sellerOrderId || selectedOrder.id,
      selectedOrder.version || "1",
      { suppressErrorToast: true },
    );
    if (res.success && res.data) {
      selectedOrder = res.data;
      ordersList = ordersList.map((o) =>
        (o.sellerOrderId || o.id) === (res.data.sellerOrderId || res.data.id) ? res.data : o,
      );
      populateDetailView(selectedOrder);
      showActionFeedback(Messages.order.readySuccess, selectedOrder);
    } else {
      setFeedback(res.error || Messages.order.actionFailed, true);
    }
  } catch (err) {
    setFeedback(err.message || Messages.order.readyFailed, true);
  } finally {
    actionBusy = false;
    populateDetailView(selectedOrder);
  }
}

/** Carrier tracking number of the latest shipment (set when Goship created the waybill). */
function trackingNumberOf(order) {
  const shipments = (order && order.shipments) || [];
  for (let i = shipments.length - 1; i >= 0; i--) {
    if (shipments[i].trackingNumber) return shipments[i].trackingNumber;
  }
  return null;
}

async function dispatchCurrentOrder() {
  if (!selectedOrder || actionBusy) return;
  if (!confirm(Messages.order.startShipping)) return;
  actionBusy = true;
  populateDetailView(selectedOrder);
  try {
    const res = await API.dispatchFarmerOrder(
      selectedOrder.sellerOrderId || selectedOrder.id,
      selectedOrder.version || "1",
      { suppressErrorToast: true },
    );
    if (res.success && res.data) {
      selectedOrder = res.data;
      ordersList = ordersList.map((o) =>
        (o.sellerOrderId || o.id) === (res.data.sellerOrderId || res.data.id) ? res.data : o,
      );
      populateDetailView(selectedOrder);
      const tracking = trackingNumberOf(selectedOrder);
      showActionFeedback(
        tracking ? Messages.order.shippingBooked(tracking) : Messages.order.shippingSuccess,
        selectedOrder,
      );
    } else {
      setFeedback(res.error || Messages.order.shippingFailed, true);
    }
  } catch (err) {
    setFeedback(err.message || Messages.order.shippingApiFailed, true);
  } finally {
    actionBusy = false;
    populateDetailView(selectedOrder);
  }
}

async function handleRejectSubmit(e) {
  e.preventDefault();
  if (!selectedOrder || actionBusy) return;
  const field = document.getElementById("rejectionReasonInput");
  const reason = field.value.trim();
  orderFields.clear(field);
  if (!reason || reason.length > 500) {
    setFeedback("");
    orderFields.show([[field, !reason ? Messages.order.rejectReasonRequired : "Lý do từ chối tối đa 500 ký tự."]]);
    return;
  }

  if (!confirm(Messages.order.rejectConfirm(selectedOrder.sellerOrderCode))) return;

  const btn = document.getElementById("btn-submit-reject");
  btn.disabled = true;
  btn.textContent = "Đang xử lý…";
  actionBusy = true;
  populateDetailView(selectedOrder);

  try {
    const res = await API.rejectFarmerOrder(
      selectedOrder.sellerOrderId || selectedOrder.id,
      reason,
      selectedOrder.version || "1",
      { suppressErrorToast: true },
    );
    if (res.success && res.data) {
      selectedOrder = res.data;
      ordersList = ordersList.map((o) =>
        (o.sellerOrderId || o.id) === (res.data.sellerOrderId || res.data.id) ? res.data : o,
      );
      switchView("detail");
      showActionFeedback(Messages.order.rejectedPending, selectedOrder);
    } else {
      if (!orderFields.applyServerErrors(
        { fields: res.data?.errors, message: res.error }, { explanation: "#rejectionReasonInput" }
      )) setFeedback(res.error || Messages.order.rejectFailed, true);
    }
  } catch (err) {
    setFeedback(err.message || Messages.order.rejectApiFailed, true);
  } finally {
    actionBusy = false;
    populateDetailView(selectedOrder);
    btn.textContent = "Xác nhận từ chối";
  }
}

async function printOrderSlip() {
  if (!selectedOrder) return;
  const popup = window.open("", "_blank", "width=1000,height=760");
  if (!popup) {
    setFeedback(Messages.order.popupBlockedNotice, true);
    return;
  }

  const res = await API.getPackingSlip(selectedOrder.sellerOrderId, { suppressErrorToast: true });
  if (!res.success || !res.data) {
    popup.close();
    setFeedback(res.error || Messages.order.printFailed, true);
    return;
  }
  const o = res.data;
  const itemRows = (o.items || [])
    .map(
      (it) => /* HTML */ `
        <tr>
          <td>${Utils.escapeHtml(it.productName)}</td>
          <td>${Utils.escapeHtml(it.unit)}</td>
          <td>${it.quantity}</td>
          <td>${Utils.formatVND(it.unitPrice)}</td>
          <td>${Utils.formatVND(it.lineAmount ?? it.subtotal ?? it.quantity * it.unitPrice)}</td>
          <td>${Utils.escapeHtml(it.batchCode || "—")}</td>
          <td>${it.expirationDate ? Utils.escapeHtml(Utils.formatDate(it.expirationDate)) : "—"}</td>
        </tr>
      `,
    )
    .join("");

  const html = /* HTML */ `<!doctype html>
    <html lang="vi">
      <head>
        <meta charset="utf-8" />
        <title>Phiếu đóng gói ${Utils.escapeHtml(o.sellerOrderCode)}</title>
        <style>
          body {
            font:
              14px "Segoe UI",
              Arial,
              sans-serif;
            padding: 30px;
            color: #183b2a;
          }
          h1 {
            margin-top: 0;
            color: #0b573b;
            font-size: 22px;
          }
          h2 {
            font-size: 18px;
            color: #284735;
          }
          table {
            border-collapse: collapse;
            width: 100%;
            margin: 15px 0;
          }
          td,
          th {
            padding: 9px 12px;
            border: 1px solid #cfdcd3;
            text-align: left;
          }
          th {
            background: #f4f7f4;
            font-weight: 650;
          }
          .right {
            text-align: right;
            margin-top: 15px;
          }
          .sign {
            margin-top: 40px;
            display: flex;
            justify-content: space-between;
          }
          @media print {
            button {
              display: none;
            }
          }
        </style>
      </head>
      <body>
        <h1>AgriSustain · Phiếu đóng gói / Giao nhận hàng</h1>
        <h2>${Utils.escapeHtml(o.sellerOrderCode)}</h2>
        <p>
          <strong>Đơn tổng:</strong> ${Utils.escapeHtml(o.masterOrderCode)} ·
          <strong>Ngày đặt:</strong> ${Utils.formatDateTime(o.orderDate)}
        </p>
        <p>
          <strong>Người nhận:</strong> ${Utils.escapeHtml(o.recipientName)} ·
          <strong>Điện thoại:</strong> ${Utils.escapeHtml(o.recipientPhone)}
        </p>
        <p><strong>Địa chỉ giao:</strong> ${Utils.escapeHtml(o.shippingAddress)}</p>
        <table>
          <thead>
            <tr>
              <th>Sản phẩm</th>
              <th>Đơn vị</th>
              <th>Số lượng</th>
              <th>Đơn giá</th>
              <th>Thành tiền</th>
              <th>Mã lô</th>
              <th>Hạn sử dụng</th>
            </tr>
          </thead>
          <tbody>
            ${itemRows || '<tr><td colspan="7">Không có dữ liệu hàng hóa</td></tr>'}
          </tbody>
        </table>
        <div class="right">
          <p>Tiền hàng: ${Utils.formatVND(o.subtotal || 0)}</p>
          <p>Phí giao hàng: ${Utils.formatVND(o.deliveryFee || 0)}</p>
          <p>Mã giảm giá: ${Utils.escapeHtml(o.voucherCode || "Không áp dụng")}</p>
          <p>Giảm giá phân bổ: −${Utils.formatVND(o.discountShare || 0)}</p>
          <h3>Tổng thanh toán: ${Utils.formatVND(o.finalAmount || 0)}</h3>
        </div>
        <p><strong>Ghi chú:</strong> ${Utils.escapeHtml(o.notes || "Không có ghi chú")}</p>
        <div class="sign">
          <div>Người đóng gói<br /><br /><br />____________________</div>
          <div>Người giao hàng<br /><br /><br />____________________</div>
          <div>Người nhận hàng<br /><br /><br />____________________</div>
        </div>
        <br /><br />
        <button
          onclick="window.print()"
          style="padding: 8px 16px; background: #15814f; color: white; border: none; border-radius: 4px; cursor: pointer;"
        >
          In phiếu ngay
        </button>
      </body>
    </html>`;

  popup.document.write(html);
  popup.document.close();
  popup.focus();
  popup.print();
  setFeedback(Messages.order.printReady);
}

function handleApplyFilters(e) {
  e.preventDefault();
  loadOrders();
}

function handleClearFilters() {
  document.getElementById("orderKeyword").value = "";
  document.getElementById("orderStatus").value = "";
  document.getElementById("fromDate").value = "";
  document.getElementById("toDate").value = "";
  loadOrders();
}
