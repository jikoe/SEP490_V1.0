import { esc, localTime, request, showNotice } from "./page-ui.js";
import { offtakeWorkflowMessages as workflow } from "../messages/offtake-workflows.js";
import { supportOfftakeDisputes as msg } from "../messages/support-offtake-disputes.js";

const byId = id => document.getElementById(id);
const endpoint = "/support/offtake-delivery-disputes";
const filters = byId("dsp-filters");
const evidenceForm = byId("dsp-request");
const decision = byId("dsp-decision");
const reviewForm = byId("dsp-review-note");
const findings = ["Farmer", "WholesaleBuyer"];
const dialog = byId("dsp-confirm");
const output = byId("dsp-notice");
let current, draft, pending;
let page = 1;
const label = value => workflow.caseStatus[value] ?? "—";
const party = value => workflow.party[value] ?? "—";
const qty = (value, unit = "") => value == null ? "—" : Number(value).toLocaleString("vi-VN") + (unit ? " " + unit : "");
const escaped = value => esc(value ?? "—");
const row = cells => "<tr>" + cells.map(cell => "<td>" + escaped(cell) + "</td>").join("") + "</tr>";
const fact = (name, value) => "<p><strong>" + esc(name) + "</strong> " + escaped(value) + "</p>";
const endpointFor = id => endpoint + "/" + id;
const field = (name, value, cap, unit) =>
  "<label>" + esc(name === "received" ? msg.verified : msg.accepted) + " (" + esc(unit) + ") " +
  "<input name=\"" + name + "\" type=\"number\" min=\"0\" step=\"0.001\" max=\"" + esc(cap) +
  "\" value=\"" + esc(value ?? "") + "\" required></label>";

byId("dsp-status").add(new Option(msg.all, ""));
for (const key of ["PendingReview", "UnderReview", "WaitingEvidence", "Resolved"]) {
  byId("dsp-status").add(new Option(label(key), key));
}
const partyField = evidenceForm.elements.party;
partyField.add(new Option(msg.select, ""));
for (const key of ["Farmer", "WholesaleBuyer", "Both"]) partyField.add(new Option(party(key), key));
decision.elements.finding.add(new Option(msg.select, ""));
for (const key of findings) decision.elements.finding.add(new Option(workflow.deliveryFinding[key], key));
byId("dsp-review-title").textContent = msg.furtherReview;
byId("dsp-review-label").textContent = msg.furtherReviewReason;
byId("dsp-review-save").textContent = msg.saveFurtherReview;

async function list(next = 1) {
  pending?.abort();
  const controller = pending = new AbortController();
  const query = new URLSearchParams(new FormData(filters));
  query.set("page", next);
  try {
    const found = await request(endpoint + "?" + query, { signal: controller.signal });
    if (controller.signal.aborted) return;
    current = null;
    page = found.page;
    byId("dsp-list").hidden = false;
    byId("dsp-detail").hidden = true;
    const rows = byId("dsp-rows");
    rows.innerHTML = found.rows.map(item => "<tr>" +
      ["DSP-" + item.id, item.contractNumber, item.shipmentId ? "SH-" + item.shipmentId : "—",
        party(item.party), label(item.status) + (item.isDecisionSlaOverdue ? " · " + msg.slaOverdue : "")]
        .map(cell => "<td>" + esc(cell) + "</td>").join("") +
      '<td><button class="cs-btn" type="button" data-case="' + esc(item.id) + '">' + esc(msg.view) + "</button></td></tr>").join("");
    byId("dsp-range").textContent = found.total ? (found.page - 1) * found.pageSize + 1 + "–" +
      Math.min(found.page * found.pageSize, found.total) + " / " + found.total : msg.empty;
    byId("dsp-prev").disabled = page <= 1;
    byId("dsp-next").disabled = page * found.pageSize >= found.total;
    showNotice(output, "");
  } catch (error) {
    if (!controller.signal.aborted) showNotice(output, error.message);
  }
}

async function detail(id, retainInput = false) {
  pending?.abort();
  const controller = pending = new AbortController();
  try {
    const data = await request(endpointFor(id), { signal: controller.signal });
    if (controller.signal.aborted) return;
    current = data;
    render(data, retainInput);
    showNotice(output, "");
  } catch (error) {
    if (!controller.signal.aborted) showNotice(output, error.message);
  }
}

function render(data, retainInput) {
  const previous = retainInput ? new Map([...byId("dsp-lots").querySelectorAll("[data-item]")].map(group =>
    [group.dataset.item, [...group.querySelectorAll("input")].map(input => input.value)])) : new Map();
  if (!retainInput) decision.reset();
  evidenceForm.reset();
  evidenceForm.elements.deadline.value = msg.requestWindow;
  reviewForm.hidden = !data.canDecide;
  reviewForm.elements.reason.value = data.reviewNote?.reason ?? "";
  byId("dsp-review-status").hidden = !data.reviewNote;
  byId("dsp-review-status").textContent = data.reviewNote
    ? label(data.status) + " · " + localTime(data.reviewNote.at) : "";
  byId("dsp-list").hidden = true;
  byId("dsp-detail").hidden = false;
  byId("dsp-take").hidden = !data.canTake;
  evidenceForm.hidden = !data.canRequest;
  decision.hidden = !data.canRequest;
  decision.querySelector("button").disabled = !data.canDecide;
  byId("dsp-summary").innerHTML = fact("Mã DSP", "DSP-" + data.id) + fact("Hợp đồng", data.contractNumber)
    + fact("Chuyến giao", "SH-" + data.shipmentId) + fact("Bên gửi", party(data.party))
    + fact("Trạng thái", label(data.status)) + fact("Nội dung đề nghị", data.reason)
    + (data.waitingForParty ? fact(workflow.waitingParty, party(data.waitingForParty)) + fact(workflow.caseDeadline, localTime(data.dueAt)) : "")
    + (data.decisionReadyAt ? fact(msg.decisionReadyAt, localTime(data.decisionReadyAt)) + fact(msg.slaDueAt, localTime(data.slaDueAt)) : "")
    + (data.isDecisionSlaOverdue ? '<p class="termination-error" role="alert">' + esc(msg.slaOverdueAlert) + "</p>" : "");
  byId("dsp-messages").innerHTML = data.messages.length ? data.messages.map(entry =>
    fact(party(entry.party) + " · " + localTime(entry.at), (entry.note ?? "") +
      (entry.quantity == null ? "" : " " + workflow.acceptanceProposal(qty(entry.quantity))))).join("") : "<p>" + esc(msg.noMessages) + "</p>";
  byId("dsp-files").innerHTML = data.evidence.map((item, index) =>
    '<p><button class="cs-btn" type="button" data-evidence="' + esc(item.id) + '">' + esc(workflow.evidenceFile) +
    " " + (index + 1) + "</button> " + esc(party(item.party) + " · " + localTime(item.at)) + "</p>").join("");
  byId("dsp-requests").innerHTML = data.requests.map(r =>
    fact(party(r.party), workflow.requestStatus[r.status] ?? label(r.status))
      + fact(workflow.caseRequestInstructions, r.instructions)
      + fact(workflow.caseRequestSentAt, localTime(r.requestedAt))
      + fact(workflow.caseDeadline, localTime(r.dueAt))).join("");
  byId("dsp-original").innerHTML = data.lots.map(i => row([i.batch, qty(i.shipped, i.unit),
    qty(i.received, i.unit), qty(i.accepted, i.unit)])).join("");
  byId("dsp-lots").innerHTML = data.lots.map(i => {
    const values = previous.get(String(i.itemId)) ?? [i.received, i.accepted];
    return '<fieldset class="termination-grid" data-item="' + esc(i.itemId) + '"><legend>' + esc(i.batch) + '</legend>'
      + field("received", values[0], i.shipped, i.unit) + field("accepted", values[1], i.shipped, i.unit) + "</fieldset>";
  }).join("");
  showDecisionError(data.canRequest && !data.canDecide ? msg.waiting : "");
  byId("dsp-result").hidden = !data.result;
  byId("dsp-result-text").innerHTML = !data.result ? "" :
    fact(workflow.caseFinding, workflow.deliveryFinding[data.result.finding]) + fact(workflow.caseDecisionReason, data.result.reason)
    + data.lots.map(i => fact(i.batch, msg.verified + " " + qty(i.finalReceived,i.unit)
      + " · " + msg.accepted + " " + qty(i.finalAccepted,i.unit))).join("")
    + fact(msg.reviewer, data.result.reviewer) + fact(workflow.caseDecidedAt, localTime(data.result.decidedAt))
    + fact(msg.remaining, qty(data.result.remaining, data.lots[0]?.unit));
}

function showDecisionError(message) {
  const el = byId("dsp-decision-error");
  el.textContent = message;
  el.hidden = !message;
}

async function submitAction(path, body, button, retainInput = false) {
  const id = current?.id;
  if (!id || button.disabled) return;
  button.disabled = true;
  try {
    const result = await request(endpointFor(id) + path, { method:"POST", body });
    if (current?.id !== id) return;
    await detail(id, retainInput);
    if (current?.id === id) showNotice(output, result.message, false);
  } catch (error) {
    if (current?.id !== id) return;
    if (error.status === 409) await detail(id, true);
    if (path === "/decision") showDecisionError(error.message);
    else showNotice(output, error.message);
  } finally {
    button.disabled = (button.form === decision || button.form === reviewForm) && !current?.canDecide;
  }
}

filters.onsubmit = event => { event.preventDefault(); void list(); };
byId("dsp-prev").onclick = () => list(page - 1);
byId("dsp-next").onclick = () => list(page + 1);
byId("dsp-back").onclick = () => list(page);
byId("dsp-rows").onclick = e => { const button = e.target.closest("[data-case]"); if (button) void detail(Number(button.dataset.case)); };
byId("dsp-take").onclick = event => submitAction("/take", undefined, event.currentTarget);
evidenceForm.onsubmit = event => {
  event.preventDefault();
  const data = new FormData(evidenceForm);
  void submitAction("/evidence-requests", {
    party: data.get("party"), note: data.get("note"),
  }, event.submitter, true);
};
reviewForm.onsubmit = event => {
  event.preventDefault();
  const reason = reviewForm.elements.reason.value.trim();
  if (!reason) {
    showNotice(output, msg.invalidReviewNote);
    return;
  }
  void submitAction("/review-note", { reason, version: current.version }, event.submitter, true);
};
decision.onsubmit = event => {
  event.preventDefault();
  const data = new FormData(decision);
  const finding = data.get("finding"), reason = String(data.get("reason") ?? "").trim();
  if (!findings.includes(finding) || !reason) { showDecisionError(msg.invalidDecision); return; }
  const rows = [...byId("dsp-lots").querySelectorAll("[data-item]")];
  const lots = rows.map(group => {
    const [received, accepted] = group.querySelectorAll("input");
    return { itemId:Number(group.dataset.item), received:received.valueAsNumber, accepted:accepted.valueAsNumber,
      valid:received.validity.valid && accepted.validity.valid };
  });
  if (!lots.length || lots.some(item => !item.valid || item.accepted > item.received)) { showDecisionError(msg.invalidQuantity); return; }
  draft = { finding, reason, version:current.version, lots:lots.map(({valid,...lot}) => lot) };
  byId("dsp-confirm-text").textContent = workflow.deliveryFinding[finding] + " · DSP-" + current.id + ". " + lots
    .map((lot,i) => current.lots[i].batch + " · " + msg.verified + " " + qty(lot.received, current.lots[i].unit)
      + " · " + msg.accepted + " " + qty(lot.accepted, current.lots[i].unit)).join(". ");
  dialog.returnValue = "cancel";
  dialog.showModal();
};
dialog.onclose = () => {
  if (dialog.returnValue === "save" && draft) void submitAction("/decision", draft, decision.querySelector("button"), true);
  draft = null;
};
byId("dsp-files").onclick = async event => {
  const button = event.target.closest("[data-evidence]");
  if (!button || !current) return;
  const viewer = window.open("", "_blank");
  if (viewer) viewer.opener = null;
  try {
    const result = await fetch(CONFIG.API_BASE_URL + endpointFor(current.id) + "/evidence/" + button.dataset.evidence, {
      headers:{ Authorization:"Bearer " + Auth.getAccessToken() }, cache:"no-store",
    });
    if (!result.ok) throw new Error(msg.unavailableEvidence);
    const url = URL.createObjectURL(await result.blob());
    if (viewer) viewer.location.href = url;
    else window.open(url, "_blank", "noopener");
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  } catch (error) {
    viewer?.close();
    showNotice(output, error.message);
  }
};
if (Auth.requireAuth("CustomerSupport")) {
  const requested = Number(new URLSearchParams(location.search).get("id"));
  if (requested > 0) void detail(requested);
  else void list();
}
