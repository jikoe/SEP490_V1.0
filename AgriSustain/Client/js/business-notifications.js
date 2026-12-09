document.addEventListener("DOMContentLoaded", async () => {
  if (!Auth.requireAuth()) return;
  const $ = (id) => document.getElementById(id);
  let page = 1;
  let total = 0;
  async function load() {
    const result = await API.get("/business-notifications?page=" + page, {
      suppressErrorToast: true,
    });
    if (!result.success) {
      $("notification-feedback").textContent = result.status
        ? result.error
        : FarmerBusinessMessages.loadFailed;
      return;
    }
    total = result.data.total;
    $("notification-feedback").textContent = total
      ? `${result.data.unread} thông báo chưa đọc`
      : FarmerBusinessMessages.noRecords;
    $("notification-list").replaceChildren();
    result.data.items.forEach((item) => {
      const card = document.createElement("article");
      card.classList.toggle("unread", !item.isRead);
      const title = document.createElement("h2");
      title.textContent = item.title;
      const content = document.createElement("p");
      content.textContent = item.content;
      const time = document.createElement("small");
      time.textContent = new Date(item.sentAt).toLocaleString("vi-VN", {
        timeZone: "Asia/Ho_Chi_Minh",
      });
      card.append(title, content, time);
      if (item.relatedRecordType === "CustomerComplaintRequest" && item.relatedRecordId > 0) {
        const link = document.createElement("a");
        link.href = "../RetailCustomer/complaints.html?id=" + encodeURIComponent(item.relatedRecordId);
        link.textContent = "Xem yêu cầu bổ sung";
        card.append(" ", link);
      } else if (item.deliveryDisputeId > 0 && item.relatedRecordId > 0) {
        const link = document.createElement("a");
        link.href = "../WholesaleBuyer/contracts.html?" + new URLSearchParams({
          record: item.relatedRecordId, dispute: item.deliveryDisputeId,
        });
        link.textContent = "Xem hồ sơ DSP-" + item.deliveryDisputeId;
        card.append(" ", link);
      }
      // UC-RC-09: pre-order notices (e.g. a "deliver later" proposal) open the order in "Đơn đặt trước".
      if (item.relatedRecordType === "PreOrder" && item.relatedRecordId > 0) {
        // A button like "Đánh dấu đã đọc" beside it, same style and spacing.
        const open = document.createElement("button");
        open.type = "button";
        open.textContent = "Xem đơn";
        open.style.marginRight = "8px";
        open.onclick = () => {
          window.location.href = "../RetailCustomer/my-preorders.html?orderId=" + encodeURIComponent(item.relatedRecordId);
        };
        card.append(open);
      }
      if (!item.isRead) {
        const button = document.createElement("button");
        button.textContent = "Đánh dấu đã đọc";
        button.onclick = async () => {
          const saved = await API.post(
            `/business-notifications/${item.id}/read`,
            null,
            { suppressErrorToast: true },
          );
          if (saved.success) load();
        };
        card.append(button);
      }
      $("notification-list").append(card);
    });
    $("notification-page").textContent = page;
    $("notification-prev").disabled = page <= 1;
    $("notification-next").disabled = page * 20 >= total;
  }
  $("notification-prev").onclick = () => {
    if (page > 1) {
      page--;
      load();
    }
  };
  $("notification-next").onclick = () => {
    if (page * 20 < total) {
      page++;
      load();
    }
  };
  $("notification-reload").onclick = load;
  await load();
});
