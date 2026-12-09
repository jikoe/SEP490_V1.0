// GBR-37 case D: Finance Staff link a bank credit that names no order to a retail order.
document.addEventListener("DOMContentLoaded", async () => {
  if (!Auth.requireAuth("Finance")) return;
  const ui = new FarmerBusinessUI();
  ui.m = { loadFailed: "Không tải được danh sách giao dịch chưa khớp. Vui lòng thử lại." };
  const $ = ui.$;
  const base = "/finance/unmatched-transfers";
  let page = 1;
  let total = 0;
  let pageSize = 20;
  let current = null;
  let busy = false;
  const money = (v) => `${Number(v || 0).toLocaleString("vi-VN")} ₫`;
  const vnTime = (v) => (v ? new Date(v).toLocaleString("vi-VN", { timeZone: "Asia/Ho_Chi_Minh" }) : "—");
  const cell = (value) => {
    const td = document.createElement("td");
    td.textContent = value ?? "—";
    return td;
  };

  async function load() {
    try {
      const data = await ui.request(`${base}?page=${page}`);
      total = data.total;
      pageSize = data.pageSize;
      const body = $("#rows");
      body.replaceChildren();
      if (!data.items.length) {
        const tr = document.createElement("tr");
        const td = cell("Không có giao dịch chưa khớp.");
        td.colSpan = 5;
        tr.append(td);
        body.append(tr);
      }
      data.items.forEach((item) => {
        const tr = document.createElement("tr");
        const action = document.createElement("td");
        const button = document.createElement("button");
        button.type = "button";
        button.className = "btn primary";
        button.textContent = "Gắn với đơn hàng";
        button.addEventListener("click", () => open(item));
        action.append(button);
        tr.append(cell(item.transactionCode), cell(vnTime(item.paidAt)), cell(money(item.amount)),
          cell(item.content), action);
        body.append(tr);
      });
      const pages = Math.max(1, Math.ceil(total / pageSize));
      $("#pageInfo").textContent = `Trang ${page}/${pages} · ${total} giao dịch`;
      $("#prev").disabled = page <= 1;
      $("#next").disabled = page >= pages;
    } catch (error) {
      ui.notice(error.message || ui.m.loadFailed, true);
    }
  }

  function open(item) {
    current = item;
    $("#assignText").textContent =
      `Giao dịch ${item.transactionCode}: ${money(item.amount)} nhận lúc ${vnTime(item.paidAt)}.`;
    $("#orderCode").value = "";
    $("#note").value = "";
    $("#assignDialog").showModal();
    $("#orderCode").focus();
  }

  $("#assignCancel").addEventListener("click", () => $("#assignDialog").close());
  $("#assignOk").addEventListener("click", async () => {
    if (busy || !current) return;
    const orderCode = $("#orderCode").value.trim();
    if (!orderCode) {
      $("#orderCode").focus();
      return;
    }
    busy = true;
    $("#assignOk").disabled = true;
    try {
      const result = await ui.request(`${base}/${current.id}/assign`, {
        method: "POST",
        body: { orderCode, note: $("#note").value.trim() || null },
      });
      $("#assignDialog").close();
      ui.notice(result.message);
      await load();
    } catch (error) {
      $("#assignDialog").close();
      ui.notice(error.message || ui.m.loadFailed, true);
      await load();
    } finally {
      busy = false;
      $("#assignOk").disabled = false;
    }
  });
  $("#prev").addEventListener("click", () => { page--; load(); });
  $("#next").addEventListener("click", () => { page++; load(); });
  await load();
});
