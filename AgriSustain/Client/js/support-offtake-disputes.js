// UC-CS-03 Resolve Offtake Delivery Dispute (Customer Support).
import { esc, localTime, request, showNotice } from "./page-ui.js";

const byId = id => document.getElementById(id);
const endpoint = "/support/offtake-disputes";
const filters = byId("dispute-filters");
const form = byId("dispute-form");
const evidenceForm = byId("dispute-evidence-form");
const dialog = byId("dispute-confirm");
const notice = byId("dispute-notice");
let page = 1;
let selected = null;
let draft = null;
let saving = false;

const labels = {
    status: {
        Open: "Chờ nông dân phản hồi", UnderReview: "Đang xem xét", WaitingEvidence: "Chờ bổ sung bằng chứng",
        Resolved: "Đã có quyết định",
    },
    party: { Farmer: "Nông dân", WholesaleBuyer: "Doanh nghiệp mua hàng", Support: "Customer Support" },
    fault: { Farmer: "Nông dân", WholesaleBuyer: "Doanh nghiệp mua hàng", None: "Chưa đủ căn cứ quy lỗi" },
    request: { Pending: "Đang chờ phản hồi", Answered: "Đã phản hồi", Expired: "Đã quá hạn", Closed: "Đã đóng" },
    lot: { Disputed: "Đang tranh chấp", Resolved: "Đã chốt", Accepted: "Đã nghiệm thu", Pending: "Chờ kiểm nhận" },
};
const loading = "Đang tải…";
const empty = "Không có hồ sơ tranh chấp phù hợp với bộ lọc.";
const missingEvidence = "Không tìm thấy tệp bằng chứng.";
const unavailable = "Chưa tải được dữ liệu. Vui lòng thử lại.";

const label = (group, value) => labels[group][value] ?? value ?? "—";
const number = value => value == null ? "—" : Number(value).toLocaleString("vi-VN", { maximumFractionDigits: 3 });
const fact = (name, value) => "<p><strong>" + esc(name) + "</strong> " + esc(value ?? "—") + "</p>";
const feedback = (error, fallback = unavailable) => showNotice(notice, error?.message || fallback);
const clearNotice = () => showNotice(notice, "");

async function list(next = 1) {
    const params = new URLSearchParams(new FormData(filters));
    params.set("page", String(next));
    const rows = byId("dispute-rows");
    rows.innerHTML = '<tr><td colspan="7">' + esc(loading) + "</td></tr>";
    byId("dispute-prev").disabled = true;
    byId("dispute-next").disabled = true;
    byId("dispute-count").textContent = "";
    try {
        const data = await request(endpoint + "?" + params);
        page = data.page;
        rows.innerHTML = data.items.map(item => "<tr><td>" + esc(item.code) + "</td><td>" + esc(item.contractNumber)
            + "</td><td>" + esc(item.farmer) + " / " + esc(item.buyer) + "</td><td>" + esc(item.requester)
            + "</td><td>" + esc(localTime(item.createdAt)) + "</td><td>" + esc(label("status", item.status))
            + '</td><td><button class="cs-btn" type="button" data-case="' + esc(item.id) + '">Xem</button></td></tr>').join("")
            || '<tr><td colspan="7">' + esc(empty) + "</td></tr>";
        const first = data.total ? (page - 1) * data.pageSize + 1 : 0;
        byId("dispute-count").textContent = data.total
            ? first + "–" + Math.min(page * data.pageSize, data.total) + " / " + data.total : "0 hồ sơ";
        byId("dispute-prev").disabled = page <= 1;
        byId("dispute-next").disabled = page * data.pageSize >= data.total;
    } catch (error) {
        rows.replaceChildren();
        feedback(error);
    }
}

async function detail(id, keepNotice = false) {
    if (!keepNotice) clearNotice();
    try {
        const data = await request(endpoint + "/" + id);
        selected = data;
        byId("dispute-list").hidden = true;
        byId("dispute-detail").hidden = false;
        const first = data.firstResponse;
        byId("dispute-summary").innerHTML = "<h2>" + esc(data.code) + " / " + esc(data.contractNumber) + "</h2>"
            + fact("Trạng thái hồ sơ", label("status", data.status))
            + fact("Trạng thái hợp đồng", data.contractStatus)
            + fact("Đơn giao", data.sellerOrderCode)
            + fact("Các bên", data.farmer + " / " + data.buyer)
            + fact("Bên gửi", label("party", data.requesterParty) + " · " + data.requester + " · " + localTime(data.createdAt))
            + fact("Nội dung khiếu nại", data.description)
            + (data.escalationNote ? fact("Lý do chuyển Customer Support", data.escalationNote) : "")
            + (first ? fact("Hạn phản hồi đầu tiên của " + label("party", first.party),
                localTime(first.dueAt) + " · " + (first.answered ? "Đã phản hồi" : first.overdue ? "Quá hạn, chưa phản hồi" : "Đang chờ")) : "");
        byId("dispute-lots").innerHTML = "<h2>Giao nhận theo lô</h2>" + (data.lots.length ? data.lots.map(lot => "<div>"
            + fact("Lô #" + lot.id, lot.product)
            + fact("Đã giao / Thực nhận / Bên mua chấp nhận", number(lot.shipped) + " / " + number(lot.received) + " / " + number(lot.accepted))
            + fact("Phẩm cấp", lot.grade)
            + (lot.farmerProposal != null || lot.farmerResolution
                ? fact("Nông dân đề xuất", number(lot.farmerProposal) + " · " + (lot.farmerResolution ?? "")) : "")
            + fact("Trạng thái lô", label("lot", lot.status)) + "</div>").join("")
            : "<p>" + esc(data.pendingInspection
                ? "Doanh nghiệp chưa kiểm nhận lô giao. Có thể yêu cầu doanh nghiệp ghi nhận số lượng nhận trước khi quyết định."
                : "Không còn lô đang tranh chấp.") + "</p>");
        byId("dispute-evidence").innerHTML = "<h2>Giải trình và bằng chứng</h2>" + (data.evidence.length
            ? data.evidence.map(item => "<div>" + fact(label("party", item.party), (item.submittedBy ?? "") + " · " + localTime(item.submittedAt))
                + fact("Nội dung", item.description)
                + (item.hasFile ? '<button class="cs-btn" type="button" data-evidence="' + esc(item.id) + '">Xem tệp</button>' : "")
                + "</div>").join("")
            : "<p>Chưa có bằng chứng.</p>");
        byId("dispute-requests").innerHTML = data.evidenceRequests.map(item => fact(label("party", item.party),
            (item.note ?? "") + " · Hạn " + localTime(item.dueAt) + " · " + label("request", item.status))).join("");

        evidenceForm.reset();
        evidenceForm.hidden = !data.canRequestEvidence;
        showNotice(byId("dispute-evidence-notice"), "");
        form.reset();
        clearErrors();
        form.hidden = !data.canDecide;
        byId("dispute-quantities").innerHTML = data.lots.filter(lot => lot.status === "Disputed").map(lot =>
            "<label>Lô #" + esc(lot.id) + " · " + esc(lot.product) + " (tối đa " + esc(number(lot.received)) + ")"
            + ' <input type="number" name="lot-' + esc(lot.id) + '" data-lot="' + esc(lot.id) + '" min="0" step="0.001" max="'
            + esc(lot.received ?? 0) + '" value="' + esc(lot.farmerProposal ?? lot.accepted ?? 0) + '" required></label>').join("");

        const result = byId("dispute-result");
        result.hidden = !data.decision;
        if (data.decision) {
            result.innerHTML = "<h2>Kết quả xử lý</h2>"
                + fact("Bên có lỗi", label("fault", data.decision.faultParty))
                + fact("Căn cứ", data.decision.reason)
                + fact("Người xử lý", data.decision.reviewer)
                + fact("Thời điểm", localTime(data.decision.decidedAt))
                + fact("Số nghiệm thu cuối", data.lots.map(lot => "Lô #" + lot.id + ": " + number(lot.accepted)).join("; ") || "—");
        }
        byId("dispute-back").focus();
    } catch (error) {
        feedback(error);
    }
}

function clearErrors() {
    for (const item of form.querySelectorAll("[data-error]")) item.textContent = "";
    for (const item of form.querySelectorAll("[aria-invalid]")) item.removeAttribute("aria-invalid");
}

function fieldError(name, message) {
    const item = Array.from(form.querySelectorAll("[data-error]"))
        .find(element => element.dataset.error.toLowerCase() === name.toLowerCase());
    if (!item) return false;
    item.textContent = message;
    const control = form.elements[item.dataset.error] ?? form.querySelector("[data-lot]");
    control?.setAttribute("aria-invalid", "true");
    return true;
}

filters.addEventListener("submit", event => { event.preventDefault(); clearNotice(); void list(); });
byId("dispute-prev").onclick = () => list(page - 1);
byId("dispute-next").onclick = () => list(page + 1);
byId("dispute-rows").addEventListener("click", event => {
    const btn = event.target.closest("[data-case]");
    if (btn) void detail(btn.dataset.case);
});
byId("dispute-back").onclick = () => {
    clearNotice();
    selected = null;
    byId("dispute-detail").hidden = true;
    byId("dispute-list").hidden = false;
    void list(page);
};
byId("dispute-evidence").addEventListener("click", async event => {
    const btn = event.target.closest("[data-evidence]");
    if (!btn || !selected) return;
    const tab = window.open("", "_blank");
    try {
        const response = await fetch(CONFIG.API_BASE_URL + endpoint + "/" + selected.id + "/evidence/" + btn.dataset.evidence,
            { headers: { Authorization: "Bearer " + Auth.getAccessToken() }, cache: "no-store" });
        if (!response.ok || !tab) throw new Error(missingEvidence);
        const url = URL.createObjectURL(await response.blob());
        tab.opener = null;
        tab.location.href = url;
        setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch {
        tab?.close();
        feedback(null, missingEvidence);
    }
});
evidenceForm.addEventListener("submit", async event => {
    event.preventDefault();
    if (!selected || saving) return;
    const id = selected.id;
    const data = new FormData(evidenceForm);
    const button = evidenceForm.querySelector('button[type="submit"]');
    button.disabled = true;
    try {
        const result = await request(endpoint + "/" + id + "/evidence-requests", {
            method: "POST",
            body: { party: data.get("party"), note: data.get("note") },
        });
        if (selected?.id === id) {
            showNotice(notice, result.message, false);
            await detail(id, true);
        }
    } catch (error) {
        showNotice(byId("dispute-evidence-notice"), error.message || unavailable);
    } finally {
        button.disabled = false;
    }
});
form.addEventListener("submit", event => {
    event.preventDefault();
    if (!selected || saving) return;
    clearErrors();
    clearNotice();
    const values = new FormData(form);
    const items = Array.from(form.querySelectorAll("[data-lot]")).map(input => ({
        itemId: Number(input.dataset.lot), accepted: Number(input.value),
    }));
    if (!values.get("FaultParty")) fieldError("FaultParty", "Chọn bên có lỗi hoặc chưa đủ căn cứ.");
    if (String(values.get("Reason") ?? "").trim().length < 20) fieldError("Reason", "Căn cứ quyết định phải từ 20 ký tự.");
    if (form.querySelectorAll("[data-lot]:invalid").length || items.length === 0)
        fieldError("Items", "Nhập số nghiệm thu cuối cho từng lô, không vượt số đã nhận.");
    const invalid = form.querySelector("[aria-invalid]");
    if (invalid) { invalid.focus(); return; }
    draft = {
        faultParty: values.get("FaultParty"), reason: String(values.get("Reason")).trim(), items,
        settleWithinTolerance: values.has("SettleWithinTolerance"),
    };
    byId("dispute-confirm-summary").textContent = selected.code + ". Bên có lỗi: " + label("fault", draft.faultParty)
        + ". " + items.map(item => "Lô #" + item.itemId + ": " + number(item.accepted)).join("; ") + ". " + draft.reason;
    dialog.returnValue = "cancel";
    dialog.showModal();
});
dialog.addEventListener("close", async () => {
    if (dialog.returnValue !== "save" || !draft || !selected || saving) return;
    const id = selected.id;
    saving = true;
    form.querySelector('button[type="submit"]').disabled = true;
    try {
        const result = await request(endpoint + "/" + id + "/decision", { method: "POST", body: draft });
        showNotice(notice, result.message, false);
        await detail(id, true);
    } catch (error) {
        const errors = Object.entries(error.fields ?? {});
        for (const [key, messages] of errors) fieldError(key, messages[0]);
        if (!form.querySelector("[aria-invalid]")) feedback(error);
        if (error.status === 409) await detail(id, true);
    } finally {
        saving = false;
        form.querySelector('button[type="submit"]').disabled = false;
        draft = null;
    }
});

void list();
