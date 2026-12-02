import { esc, localTime, money, request, showNotice } from "./page-ui.js";
import { supportOfftakeMessages as msg } from "../messages/support-offtake.js";

const byId = id => document.getElementById(id);
const endpoint = "/support/offtake-termination";
const filters = byId("review-filters");
const form = byId("review-form");
const settlement = byId("review-settlement");
const dialog = byId("review-confirm");
const notice = byId("review-notice");
let page = 1;
let selected = null;
let draft = null;
let saving = false;

const requestLabel = value => msg.requestStatus[value] ?? "—";
const contractLabel = value => msg.contractStatus[value] ?? "—";
const fact = (label, value) => "<p><strong>" + esc(label) + "</strong> " + esc(value ?? "—") + "</p>";
const feedback = (error, fallback = msg.unavailable) => showNotice(notice, error?.message || fallback);
const clearNotice = () => showNotice(notice, "");

async function list(next = 1) {
    const params = new URLSearchParams(new FormData(filters));
    params.set("page", String(next));
    const rows = byId("review-rows");
    rows.innerHTML = '<tr><td colspan="6">' + esc(msg.loading) + '</td></tr>';
    byId("review-prev").disabled = true;
    byId("review-next").disabled = true;
    byId("review-count").textContent = "";
    try {
        const data = await request(endpoint + "?" + params);
        page = data.page;
        rows.innerHTML = data.items.map(item =>
            "<tr><td>TERM-" + esc(item.id) + "</td><td>" + esc(item.contractNumber)
            + "</td><td>" + esc(item.requester) + "</td><td>" + esc(localTime(item.requestedAt))
            + "</td><td>" + esc(requestLabel(item.requestStatus))
            + '</td><td><button class="cs-btn" type="button" data-case="' + esc(item.id)
            + '">Xem</button></td></tr>').join("")
            || '<tr><td colspan="6">' + esc(msg.empty) + '</td></tr>';
        const first = data.total ? (page - 1) * data.pageSize + 1 : 0;
        byId("review-count").textContent = data.total
            ? first + "–" + Math.min(page * data.pageSize, data.total) + " / " + data.total
            : msg.emptyCount;
        byId("review-prev").disabled = page <= 1;
        byId("review-next").disabled = page * data.pageSize >= data.total;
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
        byId("review-list").hidden = true;
        byId("review-detail").hidden = false;
        byId("review-summary").innerHTML = "<h2>TERM-" + esc(data.id) + " / " + esc(data.contractNumber) + "</h2>"
            + fact("Trạng thái yêu cầu", requestLabel(data.requestStatus))
            + fact("Trạng thái hợp đồng", contractLabel(data.contractStatus))
            + fact("Người gửi", data.requester)
            + fact("Các bên", [data.farmer, data.buyer].filter(Boolean).join(" / "))
            + fact("Điều khoản hiện hành", data.terms) + fact("Lý do đề nghị", data.reason);
        byId("review-evidence").innerHTML = "<h2>Bằng chứng</h2>"
            + (data.evidence.length ? data.evidence.map(item => "<div>"
                + fact(msg.parties[item.party], localTime(item.submittedAt))
                + fact("Nội dung", item.description)
                + (item.hasFile ? '<button class="cs-btn" type="button" data-evidence="' + esc(item.id)
                    + '">Xem tệp</button>' : "") + "</div>").join("")
                : "<p>" + esc(msg.noEvidence) + "</p>");
        byId("review-basis").innerHTML = "<h2>Giao hàng và căn cứ quyết toán</h2>"
            + fact("Đã giao / Đã nghiệm thu", data.delivered + " / " + data.accepted)
            + fact("Tiền đã xác minh", money(data.verifiedPayments))
            + fact("Tiền cọc đã xác minh", money(data.verifiedDeposit))
            + fact("Đã phân bổ cọc", money(data.allocatedDeposit))
            + fact("Đã hoàn / Đang chờ hoàn", money(data.refunded) + " / " + money(data.refundPending))
            + fact("Số dư có thể quyết toán", money(data.available));
        form.reset();
        clearErrors();
        form.hidden = !data.canDecide;
        form.elements.Amount.max = String(data.available);
        toggleSettlement();
        const result = byId("review-result");
        result.hidden = !data.resolvedAt;
        if (!result.hidden) {
            const decision = data.decision;
            result.innerHTML = "<h2>Kết quả xử lý</h2>"
                + fact("Trạng thái yêu cầu", requestLabel(data.requestStatus))
                + fact("Trạng thái hợp đồng", contractLabel(data.contractStatus))
                + fact("Người xử lý", data.reviewer)
                + fact("Thời điểm", localTime(data.resolvedAt))
                + fact("Lý do", data.decisionReason)
                + (decision?.faultParty ? fact("Bên vi phạm", msg.parties[decision.faultParty])
                    + fact("Căn cứ quyết toán", decision.settlementBasis)
                    + fact(msg.dispositions[decision.disposition], money(decision.amount)) : "")
                + (decision?.additionalAmount > 0
                    ? fact("Phải trả thêm cho " + msg.parties[decision.additionalBeneficiary], money(decision.additionalAmount)) : "")
                + fact("Yêu cầu tài chính", data.financePending ? msg.finance.Pending : "—");
        }
        byId("review-back").focus();
    } catch (error) {
        feedback(error);
    }
}

function toggleSettlement() {
    const approve = form.elements.Decision.value === "Approve";
    settlement.hidden = !approve;
    settlement.disabled = !approve;
    byId("review-beneficiary").hidden = !approve || !(form.elements.AdditionalAmount.valueAsNumber > 0);
    form.elements.AdditionalBeneficiary.required = !byId("review-beneficiary").hidden;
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
    item.id = "review-error-" + item.dataset.error;
    form.elements[item.dataset.error].setAttribute("aria-invalid", "true");
    form.elements[item.dataset.error].setAttribute("aria-describedby", item.id);
    return true;
}

filters.addEventListener("submit", event => { event.preventDefault(); clearNotice(); void list(); });
byId("review-prev").onclick = () => list(page - 1);
byId("review-next").onclick = () => list(page + 1);
byId("review-rows").addEventListener("click", event => {
    const btn = event.target.closest("[data-case]");
    if (btn) void detail(btn.dataset.case);
});
byId("review-back").onclick = () => {
    clearNotice();
    selected = null;
    byId("review-detail").hidden = true;
    byId("review-list").hidden = false;
    void list(page);
    filters.elements.keyword.focus();
};
byId("review-evidence").addEventListener("click", async event => {
    const btn = event.target.closest("[data-evidence]");
    if (!btn || !selected) return;
    const tab = window.open("", "_blank");
    try {
        const response = await fetch(CONFIG.API_BASE_URL + endpoint + "/" + selected.id + "/evidence/" + btn.dataset.evidence,
            { headers: { Authorization: "Bearer " + Auth.getAccessToken() }, cache: "no-store" });
        if (!response.ok || !tab) throw new Error(msg.missingEvidence);
        const url = URL.createObjectURL(await response.blob());
        tab.opener = null;
        tab.location.href = url;
        setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch {
        tab?.close();
        feedback(null, msg.missingEvidence);
    }
});
form.elements.Decision.onchange = toggleSettlement;
form.elements.AdditionalAmount.oninput = toggleSettlement;
form.elements.FaultParty.onchange = () => {
    form.elements.Disposition.value = form.elements.FaultParty.value === "WholesaleBuyer" ? "Farmer" : "Refund";
};
form.addEventListener("submit", event => {
    event.preventDefault();
    if (!selected || saving) return;
    clearErrors();
    clearNotice();
    for (const control of form.elements) {
        if (control.willValidate && !control.validity.valid)
            fieldError(control.name, control.name === "Amount" ? msg.amount : msg.invalid);
    }
    const invalid = form.querySelector("[aria-invalid]");
    if (invalid) { invalid.focus(); return; }
    const data = new FormData(form);
    const approve = data.get("Decision") === "Approve";
    draft = {
        decision: data.get("Decision"), reason: data.get("Reason"),
        faultParty: data.get("FaultParty"), settlementBasis: data.get("SettlementBasis"),
        disposition: data.get("Disposition"), amount: Number(data.get("Amount")),
        additionalAmount: Number(data.get("AdditionalAmount")), additionalBeneficiary: data.get("AdditionalBeneficiary")
    };
    byId("review-confirm-summary").textContent = requestLabel(approve ? "Approved" : "Rejected")
        + " TERM-" + selected.id + ". " + draft.reason
        + (approve ? " " + msg.dispositions[draft.disposition] + " " + money(draft.amount) + "." : "")
        + (draft.additionalAmount > 0 ? " Phải trả thêm cho " + msg.parties[draft.additionalBeneficiary]
            + " " + money(draft.additionalAmount) + "." : "");
    dialog.returnValue = "cancel";
    dialog.showModal();
});
dialog.addEventListener("close", async () => {
    if (dialog.returnValue !== "save" || !draft || !selected || saving) return;
    const id = selected.id;
    saving = true;
    form.querySelector('button[type="submit"]').disabled = true;
    byId("review-back").disabled = true;
    try {
        const result = await request(endpoint + "/" + id + "/decision", { method: "POST", body: draft });
        showNotice(notice, result.message || msg.saved, false);
        await detail(id, true);
    } catch (error) {
        const errors = Object.entries(error.fields ?? {});
        for (const [key, values] of errors) fieldError(key, values[0]);
        const invalid = form.querySelector("[aria-invalid]");
        if (invalid) invalid.focus();
        else feedback(error);
        if (error.status === 409) await detail(id, true);
    } finally {
        saving = false;
        form.querySelector('button[type="submit"]').disabled = false;
        byId("review-back").disabled = false;
        draft = null;
    }
});

void list();
