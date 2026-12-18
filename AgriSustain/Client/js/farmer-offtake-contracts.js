import { statusName } from "./offtake-ui.js";
import { esc } from "./page-ui.js";
import { showCaseEvidence, showFarmerDepositPayouts } from "./offtake-workflow-panels.js";
import { offtakeWorkflowMessages as workflow } from "../messages/offtake-workflows.js";

document.addEventListener("DOMContentLoaded", async () => {
  if (!Auth.requireAuth("Farmer")) return;
  const ui = new FarmerBusinessUI();
  const $ = ui.$;
  const base = "/farmer/offtake-contracts";
  let current = null;
  let page = 1;
  let total = 0;
  let busy = false;
  let loadSequence = 0;
  const requests = new Map();
  const value = (id) => $(id).value.trim();
  const statusLabel = (status) =>
    status ? statusName(status, workflow.status[status] || ui.m.status[status] || "Chưa xác định") : "—";
  const text = (id, content) => {
    $(id).textContent = content ?? "";
  };
  const money = (value) => ui.money(value);
  const requestKind = $("#deliveryRequestKind");
  for (const [kind, label] of Object.entries(workflow.deliveryRequestType))
    requestKind.add(new Option(label, kind));
  for (const id of ["#contractFeedback", "#deposit-change-reason", "#delayReason", "#terminationReason"])
    $(id).placeholder = workflow.enterReason;
  const requestIsShortage = () => requestKind.value === "Shortage";
  const requestMilestone = () => current?.milestones.find(item => item.id === Number(value("#delayMilestone")));
  const reasonError = reason => !reason || reason.length > 500 ? ui.m.reason : "";
  const vietnamDateTime = new Intl.DateTimeFormat("vi-VN", {
    timeZone: "Asia/Ho_Chi_Minh", dateStyle: "short", timeStyle: "short",
  });
  function deadlineText(value, deposit = false) {
    if (!value) return "";
    const date = new Date(value);
    if (deposit) return ui.m.depositDeadline(vietnamDateTime.format(date.getTime() - 1000));
    const remaining = Math.max(0, Math.floor((date.getTime() - Date.now()) / 60000));
    return ui.m.responseDeadline(vietnamDateTime.format(date)) + " " +
      ui.m.responseRemaining(Math.floor(remaining / 1440), Math.floor(remaining / 60) % 24, remaining % 60);
  }
  const respondsBy = (row) => row && (!row.responseDueAtUtc || Date.parse(row.responseDueAtUtc) > Date.now());
  const canPropose = (row) => Boolean(row?.canConfirmTerms && respondsBy(row));
  const canRespondToTerms = (row) => Boolean(row?.canRespondToTerms && respondsBy(row));

  function updateSeasonCapacity() {
    const season = current?.seasons.find((item) => item.id === Number(value("#contractSeason")));
    text("#seasonCapacity", season ? [
      ui.m.capacityText(ui.number(season.availableYield), season.yieldUnit),
      season.wholesaleMinimum > 0
        ? ui.m.minimumText(ui.number(season.wholesaleMinimum), season.productUnit) : "",
    ].filter(Boolean).join(" · ") : "");
  }
  const milestoneUnit = (item, lines = current?.lines || []) =>
    lines.find((line) => line.id === item.contractLineId)?.unitSnapshot || "";

  async function load() {
    const sequence = ++loadSequence;
    const query = new URLSearchParams({ page });
    [
      ["keyword", "#contractSearch"],
      ["status", "#contractStatus"],
      ["from", "#contractFrom"],
      ["to", "#contractTo"],
    ].forEach(([key, selector]) => {
      if (value(selector)) query.set(key, value(selector));
    });
    try {
      const result = await ui.request(base + "?" + query);
      if (sequence !== loadSequence) return;
      total = result.total;
      $("#contractRows").innerHTML = result.items
        .map(
          (row) =>
            /* HTML */ `<tr>
              <td><strong>${ui.escape(row.code)}</strong><small>${ui.escape(row.buyer)}</small></td>
              <td>
                ${ui.escape(
                  (row.products || [])
                    .map(
                      (item) =>
                        `${item.productName}: ${ui.number(item.committedQuantity)} ${item.unitSnapshot}`,
                    )
                    .join(" · "),
                ) || ui.number(row.quantity)}
              </td>
              <td>${ui.date(row.validFrom)} – ${ui.date(row.validUntil)}</td>
              <td><span class="badge">${ui.escape(statusLabel(row.status))}</span></td>
              <td>
                <button type="button" class="btn" data-contract="${row.id}">Xem và xử lý</button>
              </td>
            </tr>`,
        )
        .join("");
      $("#contractEmpty").hidden = total !== 0;
      text("#contractCount", `${total} hợp đồng · 10 bản ghi/trang`);
      text("#contractPage", page);
      $("#contractPrev").disabled = page <= 1;
      $("#contractNext").disabled = page * 10 >= total;
      if (result.message) ui.notice(result.message);
    } catch (error) {
      ui.notice(error.message, true);
    }
  }

  function selectedCase() {
    const shipment = current?.shipments.find(row => row.id === Number(value("#caseShipment")));
    const ticket = shipment && current.disputes.find(row => row.disputeReason === "ContractDeliveryDiscrepancy"
      && (row.shipmentId === shipment.id || row.shipmentId == null && row.sellerOrderId === shipment.sellerOrderId
        && current.shipments.filter(item => item.sellerOrderId === shipment.sellerOrderId).length === 1));
    return { shipment, ticket };
  }

  const caseDate = (date) => date ? vietnamDateTime.format(new Date(date)) : "—";

  function renderCaseReview(ticket) {
    const requests = ticket?.evidenceRequests ?? [];
    $("#case-evidence-requests").hidden = !requests.length;
    $("#case-evidence-request-list").innerHTML = requests.map(item =>
      '<dl class="kv">' + [
        [workflow.waitingParty, workflow.party[item.party]],
        [workflow.caseRequestInstructions, item.instructions],
        [workflow.caseRequestSentAt, caseDate(item.requestedAt)],
        [workflow.caseDeadline, caseDate(item.dueAt)],
        [workflow.caseRequestStatus, workflow.requestStatus[item.status]],
      ].map(([label, value]) => "<dt>" + esc(label) + "</dt><dd>" + esc(value ?? "—") + "</dd>").join("")
      + "</dl>").join("");

    const decision = ticket?.decision;
    $("#case-decision-result").hidden = !decision;
    ui.kv("#case-decision-detail", decision ? [
      [workflow.caseFinding, workflow.deliveryFinding[decision.finding] ?? decision.finding],
      [workflow.caseDecisionReason, decision.reason],
      [workflow.caseDecidedAt, caseDate(decision.decidedAt)],
    ] : []);
    $("#case-decision-lots").innerHTML = (decision?.lots ?? []).map(lot =>
      "<tr>" + [
        lot.batch || "#" + lot.itemId,
        [ui.number(lot.received), lot.unit].filter(Boolean).join(" "),
        [ui.number(lot.accepted), lot.unit].filter(Boolean).join(" "),
      ].map(value => "<td>" + esc(value) + "</td>").join("") + "</tr>").join("");
  }

  function inspection() {
    const { shipment, ticket } = selectedCase();
    const items = shipment?.items || [];
    const previous = value("#disputeShipment");
    ui.options("#disputeShipment", items, item =>
      "#" + item.id + " · " + ui.number(item.shippedQuantity) + " " + item.unit, workflow.deliveryLot);
    $("#disputeShipment").value = items.some(i => String(i.id) === previous) ? previous : items[0]?.id ?? "";
    const item = items.find(i => i.id === Number(value("#disputeShipment")));
    const closed = ticket && ["Resolved", "Closed", "Rejected"].includes(ticket.ticketStatus);
    const referred = Boolean(ticket?.referred);
    const action = $("#case-action");
    action.options[0].disabled = !ticket;
    if (!ticket) action.value = "refer";
    const referral = !referred && action.value === "refer";
    $("#case-action-field").hidden = referred;
    $("#discrepancyForm").hidden = !shipment || closed;
    renderCaseReview(ticket);
    $("#case-conversation-empty").hidden = Boolean(ticket?.messages?.length);
    text("#case-conversation-empty", workflow.noCaseMessages);
    const files = ticket?.evidence?.filter(file => file.hasFile) ?? [];
    const ownEvidence = files.filter(file => file.isOwn);
    const existing = $("#case-existing");
    const previouslySelected = new Set([...existing.selectedOptions].map(x => x.value));
    existing.replaceChildren(...ownEvidence.map((file, i) =>
      new Option(workflow.evidence + " " + (i + 1), file.disputeEvidenceId, false, previouslySelected.has(String(file.disputeEvidenceId)))));
    $("#case-existing-field").hidden = !referral || !ownEvidence.length;
    const proof = (file, label) => '<button type="button" class="btn" data-proof="' + file + '">' + esc(label) + '</button>';
    $("#case-conversation").innerHTML = (ticket?.messages ?? []).map(message =>
      '<li><strong>' + esc(workflow.party[message.party]) + ' · ' + esc(ui.date(message.at)) +
      '</strong><p>' + esc(message.note) + (message.quantity == null ? '' : ' ' + esc(workflow.acceptanceProposal(ui.number(message.quantity)))) +
      '</p>' + message.evidenceIds.map((id, i) => proof(id, workflow.evidenceFile + ' ' + (i + 1))).join(' ') + '</li>').join("");
    text("#caseCode", ticket ? "DSP-" + ticket.id : "");
    text("#discrepancyStatus", ticket ? workflow.caseStatus[ticket.displayStatus] || workflow.caseWaiting : workflow.caseNone);
    ui.kv("#inspectionDetail", [
      [workflow.caseDescription, ticket?.description],
      [workflow.shipped, item ? ui.number(item.shippedQuantity) + " " + item.unit : "—"],
      [workflow.accepted, item?.acceptedQuantity == null ? "—" : ui.number(item.acceptedQuantity) + " " + item.unit],
      ...(shipment && !shipment.receivedAt && shipment.inspectionDueAt
        ? [[workflow.inspectionDeadline, caseDate(shipment.inspectionDueAt)]] : []),
      [workflow.waitingParty, ticket?.waitingForParty ? workflow.party[ticket.waitingForParty] : "—"],
      [workflow.caseDeadline, caseDate(ticket?.evidenceDueAt)],
    ]);
    $("#proposedQuantity").max = item?.shippedQuantity ?? "";
    $("#proposedQuantity").disabled = item?.receivedQuantity == null || !ticket || referral || referred;
    $("#proposed-quantity-field").hidden = $("#proposedQuantity").disabled;
    $("#discrepancyEvidence").required = Boolean(ticket?.evidenceRequired) || referral && !existing.selectedOptions.length;
    text("#case-file-label", workflow.evidence + ($("#discrepancyEvidence").required ? " *" : ""));
    const outcomeText = ticket?.decision ? ""
      : ticket?.resolutionNotes
        ? [workflow.deliveryFinding[ticket.finding], ticket.resolutionNotes].filter(Boolean).join(" · ")
        : ticket && !referred && ticket.bilateralResponseExpired
          ? workflow.bilateralExpiredNote
          : !ticket && shipment && !shipment.receivedAt
            ? (shipment.canReferUninspected ? workflow.inspectionOverdue : workflow.inspectionWait48h)
            : ui.m.noAgreement;
    text("#discrepancyOutcome", outcomeText);
    $("#receivedEvidence").innerHTML = files.map((file, index) =>
      proof(file.disputeEvidenceId, workflow.evidenceFile + ' ' + (index + 1))).join(" ");
    $("#submitDiscrepancy").textContent = referred ? workflow.addCaseEvidence : referral ? workflow.referToSupport : workflow.replyCase;
    $("#accept-case").hidden = !ticket || closed || referred || referral || ticket.ticketStatus !== "Open"
      || !items.some(i => i.reconciliationStatus === "Disputed" && i.acceptedQuantity != null);
  }

  function render() {
    const row = current;
    text("#contractCode", row.code);
    text("#contractBadge", statusLabel(row.status));
    ui.kv("#contractTerms", [
      ["Doanh nghiệp", row.buyer],
      ["Thời hạn", `${ui.date(row.validFrom)} – ${ui.date(row.validUntil)}`],
      ["Phiên bản", row.currentVersionNo],
      ["Điều khoản", row.termsAndConditions],
      ...(row.feedbackReason
        ? [[row.status === "Rejected" ? "Lý do từ chối" : "Lý do đề nghị sửa", row.feedbackReason]]
        : []),
      ...(row.proposedChanges ? [["Nội dung đề nghị thay đổi", row.proposedChanges]] : []),
      [
        "Hàng hóa",
        row.lines
          .map(
            (line) =>
              `${line.productName}: ${ui.number(line.committedQuantity)} ${line.unitSnapshot}`,
          )
          .join("\n"),
      ],
    ]);
    ui.kv("#priceTerms", [
      [
        "Giá theo thỏa thuận",
        row.lines
          .map(
            (line) =>
              `${line.productName}: ${line.agreedPrice == null ? line.priceFormula || "Theo kiểm nhận và thỏa thuận" : money(line.agreedPrice)} / ${line.unitSnapshot}`,
          )
          .join("\n"),
      ],
      ["Chất lượng", row.lines.map((line) => line.qualitySpecification || "—").join("\n")],
      ["Thanh toán", row.paymentTerms],
      ["Tiền cọc", row.depositAmount == null
        ? ui.m.farmerDepositNotProposed : money(row.depositAmount)],
    ]);
    const turn = canPropose(row) ? ui.m.farmerResponseTurn
      : respondsBy(row) && ["Negotiating", "UnderNegotiation"].includes(row.status)
        ? ui.m.buyerResponseTurn : "";
    const confirmations = row.signatures
      .map((item) => `${ui.label(item.partyRole)}: ${statusLabel(item.confirmationStatus)}`).join(" · ");
    text("#confirmationState", [turn, confirmations].filter(Boolean).join(" ") || ui.m.noRecords);
    text("#depositState", row.depositAmount == null ? "" : money(row.depositPaid) + " / " + money(row.depositAmount));
    text("#depositWindow", ui.m.depositWindow(row.depositWindowDays));
    const responseDue = row.pendingAmendment?.responseDueAtUtc ??
      (["PendingApproval", "Proposed", "Pending", "PendingConfirmation", "Negotiating",
        "UnderNegotiation", "Expired"].includes(row.status) ? row.responseDueAtUtc : null);
    text("#responseDeadline", deadlineText(responseDue));
    text("#depositDeadline", deadlineText(row.depositDueAtUtc, true));
    text("#proposalOutcome", row.cancellationReason === "DepositOverdue" ? ui.m.depositOverdue
      : row.status === "Expired" ? ui.m.proposalExpired : "");
    $("#farmerDeposit").value = row.depositRatePercent ?? "";
    $("#deposit-change-reason").value = "";
    const returned = row.pendingAmendment?.depositReturnReason ? row.pendingAmendment
      : row.depositReturnReason ? { versionNo: row.currentVersionNo, depositReturnReason: row.depositReturnReason } : null;
    $("#depositReturnReason").hidden = !returned;
    text("#depositReturnTitle", workflow.buyerDepositReturnTitle);
    text("#depositReturnText", returned ? workflow.buyerDepositReturnText(returned.versionNo, returned.depositReturnReason) : "");
    updateDepositPreview();
    const seasons = row.seasons.filter((season) =>
      row.lines.every((line) => line.productId === season.productId));
    const seasonSelect = $("#contractSeason");
    seasonSelect.replaceChildren(new Option(ui.m.seasonPrompt, ""));
    for (const season of seasons) {
      const label = ui.m.linkedSeason(season.seasonName, season.orchardName, season.cycleYear);
      const quantity = ui.m.capacityText(ui.number(season.availableYield), season.yieldUnit);
      const reason = canPropose(row) && season.eligibilityMessage
        ? ui.m.seasonUnavailable(season.eligibilityMessage) : "";
      const option = new Option([label, quantity, ui.date(season.estimatedHarvestDate), reason]
        .filter(Boolean).join(" · "), season.id);
      option.disabled = Boolean(season.eligibilityMessage);
      seasonSelect.add(option);
    }
    const linkedSeason = row.lines[0]?.cropSeasonId;
    const linkedOption = [...seasonSelect.options].find((option) => option.value === String(linkedSeason));
    if (linkedOption && (!linkedOption.disabled || !canPropose(row))) linkedOption.selected = true;
    updateSeasonCapacity();
    ui.options(
      "#shipmentMilestone",
      row.milestones.filter((item) => item.dispatchableQuantity > 0),
      (item) =>
        `${item.milestoneTitle} · ${ui.date(item.dueDate)} · còn có thể giao ${ui.number(item.dispatchableQuantity)} ${milestoneUnit(item, row.lines)}`,
      "Chọn đợt giao",
    );
    renderRequestMilestones();
    $("#milestoneRows").innerHTML = row.milestones.filter(item => item.deliveryQuantity > 0)
      .map(
        (item) =>
          /* HTML */ `<tr>
            <td>${ui.escape(item.milestoneTitle)}</td>
            <td>${ui.date(item.dueDate)}</td>
            <td>
              ${ui.number(item.deliveryQuantity)} ${ui.escape(milestoneUnit(item, row.lines))}
            </td>
            <td>
              ${ui.number(item.deliveredQuantity)} / ${ui.number(item.acceptedQuantity)}
              ${ui.escape(milestoneUnit(item, row.lines))}
            </td>
            <td>
              ${ui.number(item.dispatchableQuantity)} ${ui.escape(milestoneUnit(item, row.lines))}
            </td>
            <td>${ui.escape(statusLabel(item.fulfillmentStatus))}
            </td>
          </tr>`,
      )
      .join("");
    const previousShipment = value("#caseShipment");
    const shipped = row.shipments.filter(item => item.shippedAt);
    ui.options("#caseShipment", shipped, item => workflow.shipment + " #" + item.id, workflow.shipment);
    $("#caseShipment").value = shipped.some(s => String(s.id) === previousShipment)
      ? previousShipment : shipped[0]?.id ?? "";
    inspection();
    const termination = row.termination;
    text(
      "#terminationResult",
      termination ? [
        termination.requestKind === "Unilateral" ? workflow.terminated : ui.m.terminationKinds[termination.requestKind],
        statusLabel(termination.requestStatus),
        termination.reason,
        termination.settlementProposal,
        termination.settlementAmount > 0
          ? [ui.m.terminationDisposition[termination.disposition], money(termination.settlementAmount)].filter(Boolean).join(": ")
          : "",
        termination.additionalAmount > 0
          ? [ui.m.terminationAdditionalBeneficiary[termination.additionalBeneficiary], money(termination.additionalAmount)].filter(Boolean).join(": ")
          : "",
        termination.decisionReason,
        termination.settlementStatus ? workflow.settlementStatus[termination.settlementStatus]
          : row.terminationFinancePending ? ui.m.terminationPendingFinance : "",
      ].filter(Boolean).join(" · ") : ui.m.noTermination,
    );
    text("#contractCompletionStatus", statusLabel(row.status));
    text("#completionState", row.completionMessage);
    text("#contractCompletedAt", row.completedAt ? ui.date(row.completedAt) : "");
    ui.kv("#financialProgress", [
      [
        "Thanh toán của bên mua",
        row.payments
          .map(
            (item) =>
              `${item.transactionCode} · ${money(item.amount)} · ${statusLabel(item.paymentStatus)} · ${item.providerTransactionReference || "—"}`,
          )
          .join("\n") || ui.m.noRecords,
      ],
      [
        "Hóa đơn",
        row.invoices
          .map(
            (item) => [
              `${item.invoiceNumber}: ${money(item.totalAmount)}`,
              statusLabel(item.invoiceStatus),
              item.isOverdue ? workflow.invoiceOverdueBadge : "",
              item.supportRequested ? workflow.invoiceSupportRequested : "",
            ].filter(Boolean).join(" · "),
          )
          .join("\n") || ui.m.noRecords,
      ],
      [
        "Chi trả cho nông dân",
        row.payouts
          .map(
            (item) =>
              `${item.payoutCode}: ${money(item.netAmount)} · ${statusLabel(item.payoutStatus)} · ${item.bankTransferRef || "—"}`,
          )
          .join("\n") || ui.m.noContractPayout,
      ],
    ]);
    const overdueInvoices = (row.invoices || []).filter((item) => item.isOverdue);
    $("#farmerInvoiceAlerts").innerHTML = overdueInvoices.length
      ? overdueInvoices.map((item) =>
        `<div class="summary"><strong>${esc(item.invoiceNumber)} · ${esc(workflow.invoiceOverdueBadge)}</strong>`
        + `<p>Còn phải thanh toán: ${esc(money(item.outstandingAmount ?? item.totalAmount))}`
        + (item.overdueReminderElapsed ? ` · ${esc(workflow.invoiceOverdue24hNote)}` : "")
        + `</p>`
        + (item.canRequestSupport
          ? `<div class="actions"><button type="button" class="btn primary" data-invoice-support="${esc(item.id)}">${esc(workflow.requestInvoiceSupport)}</button></div>`
          : item.supportRequested
            ? `<p class="muted">${esc(workflow.invoiceSupportRequested)}</p>`
            : "")
        + `</div>`).join("")
      : "";
    if (["Active", "Completed", "Terminated", "Cancelled"].includes(row.status)) {
      void showFarmerDepositPayouts($("#farmerDepositPayouts"), row.id);
    } else {
      $("#farmerDepositPayouts").replaceChildren();
    }
    const history = [...row.history];
    const depositHistory = $("#deposit-return-history");
    depositHistory.replaceChildren();
    for (const returned of row.depositHistory ?? []) {
      const summary = document.createElement("li");
      summary.textContent = workflow.buyerDepositReturnText(returned.versionNo, returned.depositReturnReason);
      depositHistory.append(summary);
    }
    if (row.completedAt && !history.some((item) => item.action === "Completed")) {
      history.unshift({ action: "Completed", occurredAt: row.completedAt });
    }
    $("#contractHistory").innerHTML =
      history
        .map((item) => {
          let input = null;
          try {
            input = JSON.parse(item.newValue || "{}").Input;
          } catch {
            /* Historical notes may be plain text. */
          }
          const validDate = input?.ProposedDate && !String(input.ProposedDate).startsWith("0001-")
            && input?.Kind !== "Shortage" ? ui.date(input.ProposedDate) : "";
          const description = [
            item.reason,
            input?.ProposedChanges,
            input?.SettlementProposal,
            input?.ProposedResolution,
            input?.Quantity ? [ui.number(input.Quantity), validDate].filter(Boolean).join(" · ") : null,
          ]
            .filter(Boolean)
            .join(" · ");
          const completed = item.action === "Completed";
          const title = completed ? ui.m.contractCompleted
            : workflow.deliveryCaseHistory[item.action] ?? ui.label(item.action);
          const occurredAt = completed ? (row.completedAt ?? item.occurredAt) : item.occurredAt;
          return `<li>${ui.date(occurredAt)} · ${ui.escape(title)}<p>${ui.escape(description)}</p></li>`;
        })
        .join("") || `<li>${ui.escape(ui.m.noRecords)}</li>`;
    syncButtons();
    batches();
    renderDeliveryRequestHistory(row);
    if (row.notificationFailed) ui.notice(ui.m.noticeFailed, true);
  }

  function batches() {
    const milestone = current?.milestones.find(
      (row) => row.id === Number(value("#shipmentMilestone")),
    );
    const line = current?.lines.find((row) => row.id === milestone?.contractLineId);
    ui.options(
      "#shipmentBatch",
      (current?.batches || []).filter(
        (batch) =>
          batch.productId === line?.productId &&
          batch.cropSeasonId === line?.cropSeasonId &&
          batch.hasQr &&
          batch.stockEnteredAt &&
          batch.actualHarvestDate &&
          batch.actualHarvestDate <= current.today &&
          batch.expirationDate > current.today &&
          ["Available", "InStock", "Harvested", "In Stock"].includes(batch.status) &&
          batch.availableQuantity > 0 &&
          batch.availableContractQuantity > 0,
      ),
      (batch) =>
        ui.m.batchAvailable(
          batch.batchCode,
          ui.number(batch.availableQuantity),
          batch.unit,
          ui.number(batch.availableContractQuantity),
          batch.contractUnit,
        ),
      "Chọn lô hàng thực tế",
    );
    quantityLimits();
  }

  function renderRequestMilestones() {
    const shortage = requestIsShortage();
    const pending = new Set((current.deliveryRequests || []).filter(item => item.status === "Pending")
      .map(item => item.milestoneId));
    const milestones = current.milestones.filter(item => item.deliveryQuantity > 0 &&
      item.fulfillmentStatus !== "Delivered" && !pending.has(item.id) &&
      (shortage ? item.acceptedQuantity < item.deliveryQuantity : item.deliveredQuantity < item.deliveryQuantity));
    const previous = value("#delayMilestone");
    ui.options("#delayMilestone", milestones, item => item.milestoneTitle, workflow.selectDeliveryMilestone);
    if (milestones.some(item => String(item.id) === previous)) $("#delayMilestone").value = previous;
    $("#rescheduleQuantityField").hidden = shortage;
    $("#rescheduleDateField").hidden = shortage;
    $("#shortageQuantityField").hidden = !shortage;
    $("#delayDate").disabled = shortage;
    $("#shortageQuantity").disabled = !shortage;
    $("#delayDate").min = current.today ?? "";
    $("#delayDate").max = current.validUntil ?? "";
    $("#delayButton").textContent = shortage ? workflow.sendShortage : workflow.sendReschedule;
    $("#delayButton").disabled = busy || current.status !== "Active" || !milestones.length;
    delayUnit();
  }

  function delayUnit() {
    const milestone = requestMilestone();
    const unit = milestoneUnit(milestone ?? {});
    $("#delayQuantity").value = milestone
      ? ui.number(milestone.deliveryQuantity - milestone.deliveredQuantity) + " " + unit : "";
    text("#shortageCommittedQuantity", milestone ? [
      workflow.deliveryCommitment + " " + ui.number(milestone.deliveryQuantity) + " " + unit,
      workflow.accepted + " " + ui.number(milestone.acceptedQuantity) + " " + unit,
    ].join(" · ") : "");
  }

  function renderDeliveryRequestHistory(row) {
    const items = row.deliveryRequests || [];
    $("#scheduleProposals").innerHTML = items.length ? "<ul>" + items.map(item => {
      const milestone = row.milestones.find(m => m.id === item.milestoneId);
      const details = [
        workflow.deliveryRequestType[item.kind],
        item.autoRejected ? workflow.proposalAutoRejected : workflow.scheduleStatus[item.status],
        ui.number(item.quantity) + " " + milestoneUnit(milestone ?? {}),
        item.date ? ui.date(item.date) : "",
        item.status === "Pending" && item.responseDeadlineAt
          ? workflow.proposalDeadline + " · " + caseDate(item.responseDeadlineAt) : "",
        item.reason ? workflow.reasonLabel + " · " + item.reason : "",
        item.decision ? workflow.decideDeliveryReason + " · " + item.decision.reason : "",
        item.decision && item.kind === "Reschedule"
          ? workflow.deliveryEffectiveDate + " · " + ui.date(item.decision.effectiveDate) : "",
      ];
      return "<li>" + esc(details.filter(Boolean).join(" · ")) + "</li>";
    }).join("") + "</ul>" : "";
  }

  function quantityLimits() {
    const milestone = current?.milestones.find(
      (row) => row.id === Number(value("#shipmentMilestone")),
    );
    const batch = current?.batches.find((row) => row.id === Number(value("#shipmentBatch")));
    const hint = $("#shipmentStockHint");
    hint.hidden = !batch;
    hint.textContent = batch
      ? ui.m.batchStockSummary(
          ui.number(batch.availableQuantity),
          batch.unit,
          ui.number(batch.availableContractQuantity),
          batch.contractUnit,
        )
      : "";
    const input = $("#shipmentQuantity");
    $("label[for=shipmentQuantity]").textContent = ui.m.contractQuantityLabel(
      milestone ? milestoneUnit(milestone) : "",
    );
    input.step = String(batch?.contractQuantityStep || 0.001);
    input.min = input.step;
    if (batch && milestone) {
      input.max = String(
        Math.min(
          Math.floor(batch.availableContractQuantity * 1000) / 1000,
          milestone.dispatchableQuantity,
          999999999999,
        ),
      );
    } else {
      input.removeAttribute("max");
    }
  }

  function syncButtons() {
    const propose = canPropose(current);
    const respond = canRespondToTerms(current);
    $("#confirmContract").hidden = !propose;
    $("#confirmContract").disabled = !propose || busy;
    $("#farmerDepositField").hidden = !propose;
    $("#farmerDeposit").disabled = !propose || busy;
    $("#contractSeason").disabled = !propose || busy;
    $("#terms-response-panel").hidden = !respond;
    $("#rejectContract").disabled = !respond || busy;
    $("#amendContract").disabled = !respond || busy;
    $("#dispatchButton").disabled =
      busy ||
      current?.status !== "Active" ||
      !current.milestones.some((item) => item.dispatchableQuantity > 0);
    $("#delayButton").disabled = busy || current?.status !== "Active" || $("#delayMilestone").options.length < 2;
    const termination = current?.termination;
    const canTerminate = current?.status === "Active";
    $("#terminationButton").disabled = busy || !canTerminate ||
      ["Pending", "PendingReview", "WaitingEvidence"].includes(termination?.requestStatus);
    $("#terminationDecision").hidden = !canTerminate || !termination?.waitingForFarmer;
    $("#acceptTermination").disabled = busy;
    $("#rejectTermination").disabled = busy;
    $("#terminationForm").hidden = !canTerminate || ["PendingReview", "WaitingEvidence"].includes(termination?.requestStatus);
    $("#deposit-reason-field").hidden = $("#farmerDepositField").hidden || !current?.depositReturnReason;
    const { shipment, ticket } = selectedCase();
    const canRespond = ticket ? ["Active", "Terminated"].includes(current?.status)
      && !["Resolved", "Closed", "Rejected"].includes(ticket.ticketStatus) : current?.status === "Active";
    const blockedEarlyReferral = !ticket && shipment && !shipment.receivedAt && !shipment.canReferUninspected;
    $("#submitDiscrepancy").disabled = busy || !shipment || !canRespond || blockedEarlyReferral;
    $("#accept-case").disabled = busy || !canRespond;
  }

  async function detail(id, screen = "terms", shouldDisplay = () => true) {
    const row = await ui.request(`${base}/${id}`);
    if (!shouldDisplay()) return;
    current = row;
    render();
    $("#terminationCaseEvidence").replaceChildren();
    if (row.termination?.requestKind === "Violation") {
      void showCaseEvidence($("#terminationCaseEvidence"), row.termination.id, base + "/evidence");
    }

    ui.go(screen);
  }

  async function command(action, payload, form = null) {
    if (!current || busy) return;
    if (form && !ui.fields.validateForm(form, contractFieldMessage)) {
      ui.notice("");
      return;
    }
    const confirmation = action === "termination" ? workflow.confirmTermination : action === "dispatch" ? ui.m.dispatchConfirm
      : action === "confirm" ? ui.m.depositConfirm : ui.m.confirm;
    if (!(await ui.confirm(confirmation))) return;
    busy = true;
    syncButtons();
    try {
      if (payload.files) {
        try {
          payload.evidence = await ui.upload(payload.files);
        } catch (error) {
          if (error.status && error.status !== 400 && error.status !== 413) throw error;
          if (!error.status && error.message !== ui.m.fileInvalid) throw error;
          ui.fields.show([[$(payload.files), ui.m.fileInvalid]]);
          return;
        }
        delete payload.files;
      }
      const identity = action + JSON.stringify(payload) + current.version;
      if (!requests.has(identity)) requests.set(identity, crypto.randomUUID());
      const result = await ui.request(`${base}/${current.id}/${action}`, {
        method: "POST",
        body: {
          ...payload,
          expectedVersion: current.version,
          requestKey: requests.get(identity),
        },
      });
      requests.delete(identity);
      const screen = ui.$$("[data-screen]").find((node) => !node.hidden).dataset.screen;
      if (form) form.reset();
      await detail(current.id, screen);
      ui.notice(result.message);
    } catch (error) {
      const fields = {
        dispatch: {
          milestoneid: "#shipmentMilestone",
          harvestbatchid: "#shipmentBatch",
          quantity: "#shipmentQuantity",
          batchquantities: "#shipmentQuantity",
        },
        delay: {
          milestoneid: "#delayMilestone",
          quantity: requestIsShortage() ? "#shortageQuantity" : "#delayMilestone",
          proposeddate: "#delayDate",
          reason: "#delayReason",
        },
        discrepancy: {
          ticketid: "#disputeTicket",
          shipmentitemid: "#disputeShipment",
          proposedquantity: "#proposedQuantity",

          reason: "#discrepancyExplanation",
          evidence: "#discrepancyEvidence",
        },
        termination: {
          reason: "#terminationReason",



        },
        confirm: { cropseasonid: "#contractSeason", depositratepercent: "#farmerDeposit", reason: "#deposit-change-reason" },
        "termination/decision": { reason: "#terminationDecisionReason" },
        reject: { reason: "#contractFeedback" },
        amend: { reason: "#contractFeedback", proposedchanges: "#amendmentChanges" },
      };
      if (!ui.fields.applyServerErrors(error, fields[action] || {})) ui.notice(error.message, true);
    } finally {
      busy = false;
      syncButtons();
    }
  }

  ui.navigate = async (screen) => {
    if (screen === "list") {
      ui.go(screen);
      await load();
      return;
    }
    if (!current) {
      ui.notice(ui.m.selectContract, true);
      return;
    }
    ui.go(screen);
    if (screen === "discrepancy" && !busy) {
      const id = current.id;
      const viewingCase = () => current?.id === id && !$("#screen-discrepancy").hidden;
      try {
        await detail(id, screen, viewingCase);
      } catch (error) {
        if (viewingCase()) ui.notice(error.message, true);
      }
    }
    if (screen === "history" && !busy) {
      const id = current.id;
      const viewingHistory = () => current?.id === id && !$("#screen-history").hidden;
      try {
        const result = await ui.request(`${base}/${current.id}/progress`, {
          method: "POST",
        });
        if (!viewingHistory()) return;
        await detail(id, screen, viewingHistory);
        if (viewingHistory() && result.status === "Completed") ui.notice(result.message);
      } catch (error) {
        if (viewingHistory()) ui.notice(error.message, true);
      }
    }
  };
  $("#contractRows").onclick = (event) => {
    const button = event.target.closest("[data-contract]");
    if (button)
      detail(Number(button.dataset.contract)).catch((error) => ui.notice(error.message, true));
  };
  $("#filterContracts").onclick = () => {
    if (
      !ui.fields.validateDates($("#contractFrom"), $("#contractTo"), {
        rangeMessage: ui.m.invalidDates,
      })
    ) {
      ui.notice("");
      return;
    }
    page = 1;
    load();
  };
  $("#resetContracts").onclick = () => {
    ui.fields.clear($("#contractFrom"));
    ui.fields.clear($("#contractTo"));
    ["#contractSearch", "#contractStatus", "#contractFrom", "#contractTo"].forEach((id) => {
      $(id).value = "";
    });
    page = 1;
    load();
  };
  $("#contractPrev").onclick = () => {
    if (page > 1) {
      page--;
      load();
    }
  };
  $("#contractNext").onclick = () => {
    if (page * 10 < total) {
      page++;
      load();
    }
  };
  $("#contractSeason").onchange = updateSeasonCapacity;
  function updateDepositPreview() {
    const rate = Number(value("#farmerDeposit"));
    text("#calculatedDeposit", Number.isInteger(rate) && rate >= 10 && rate <= 80
      ? money(Math.round((current?.maxDeposit || 0) * rate / 100)) : "—");
  }
  $("#farmerDeposit").oninput = updateDepositPreview;
  function updateTermAction() {
    const amend = value("#term-action") === "amend";
    $("#amendmentChanges").closest(".field").hidden = !amend;
    $("#amendContract").hidden = !amend;
    $("#rejectContract").hidden = amend;
  }
  $("#term-action").onchange = updateTermAction;
  updateTermAction();
  $("#confirmContract").onclick = () => {
    if (!canPropose(current)) return;
    const season = $("#contractSeason").selectedOptions[0];
    const rate = Number(value("#farmerDeposit"));
    const reason = value("#deposit-change-reason");
    if (ui.fields.show([
      [$("#contractSeason"), season?.value && !season.disabled ? "" : ui.m.seasonRequired],
      [$("#farmerDeposit"), !Number.isInteger(rate) || rate < 10 || rate > 80 ? workflow.invalidDepositRate : ""],
      [$("#deposit-change-reason"), current.depositReturnReason ? reasonError(reason) : ""],
    ])) return;
    command("confirm", {versionNo: current.currentVersionNo, cropSeasonId: Number(value("#contractSeason")),
      depositRatePercent: rate, reason: reason || null});
  };
  $("#rejectContract").onclick = () => {
    if (!canRespondToTerms(current)) return;
    const reason = value("#contractFeedback");
    if (reasonError(reason)) {
      ui.notice("");
      ui.fields.show([[$("#contractFeedback"), ui.m.reason]]);
      return;
    }
    command("reject", { reason });
  };
  $("#amendContract").onclick = () => {
    if (!canRespondToTerms(current)) return;
    const reason = value("#contractFeedback");
    if (
      ui.fields.show([
        [$("#contractFeedback"), reasonError(reason)],
        [
          $("#amendmentChanges"),
          !value("#amendmentChanges") ? ui.m.amendmentRequired : "",
        ],
      ])
    ) {
      ui.notice("");
      return;
    }
    command("amend", {
      reason,
      proposedChanges: value("#amendmentChanges"),
    });
  };
  $("#clearTerms").onclick = () => {
    ui.fields.clear($("#contractFeedback"));
    ui.fields.clear($("#amendmentChanges"));
    $("#contractFeedback").value = "";
    $("#amendmentChanges").value = "";
  };
  $("#shipmentMilestone").onchange = batches;
  $("#shipmentBatch").onchange = quantityLimits;
  $("#delayMilestone").onchange = delayUnit;
  requestKind.onchange = () => {
    for (const id of ["#delayDate", "#shortageQuantity", "#delayMilestone"])
      ui.fields.clear($(id));
    if (current) renderRequestMilestones();
  };
  $("#delayForm").addEventListener("reset", () => queueMicrotask(() => {
    if (current) renderRequestMilestones();
  }));
  function contractFieldMessage(control) {
    const label = (control.labels?.[0]?.textContent || "").replace(/\s*\*\s*$/, "").trim();
    if (["delayReason", "terminationReason"].includes(control.id))
      return reasonError(control.value.trim());
    if (control.validity.badInput) return ui.m.validInput;
    if (control.required && !control.value.trim()) return ui.m.requiredField(label);
    if (
      control.type === "file" &&
      (control.files.length > 5 ||
        [...control.files].some(
          (file) =>
            !/\.(pdf|jpe?g|png)$/i.test(file.name) || file.size <= 0 || file.size > 5 * 1024 * 1024,
        ))
    )
      return ui.m.fileInvalid;
    if (control.id === "shipmentQuantity" && control.validity.rangeOverflow)
      return ui.m.contractQuantityLimit(ui.number(Number(control.max)));
    if (control.validity.rangeOverflow) return ui.m.maxField(control.max);
    if (control.validity.rangeUnderflow) return ui.m.minField(control.min);
    if (control.validity.stepMismatch)
      return ui.m.quantityPrecision;
    if (control.id === "delayDate" && !control.validity.valid)
      return workflow.invalidRescheduleDate;
    if (control.id === "shortageQuantity") {
      const milestone = requestMilestone();
      const quantity = control.valueAsNumber;
      if (!milestone || !Number.isFinite(quantity) || quantity >= milestone.deliveryQuantity ||
          quantity < milestone.acceptedQuantity)
        return workflow.invalidShortageQuantity;
    }
    if (!control.validity.valid) return ui.m.validInput;
    return "";
  }
  ["dispatchForm", "delayForm", "discrepancyForm", "terminationForm"].forEach((id) => {
    $("#" + id).noValidate = true;
  });
  $("#dispatchForm").onsubmit = (event) => {
    event.preventDefault();
    command(
      "dispatch",
      {
        milestoneId: Number(value("#shipmentMilestone")),
        batchQuantities: [
          {
            harvestBatchId: Number(value("#shipmentBatch")),
            quantity: Number(value("#shipmentQuantity")),
          },
        ],
      },
      event.currentTarget,
    );
  };
  $("#delayForm").onsubmit = (event) => {
    event.preventDefault();
    if ($("#delayButton").disabled) return;
    const milestone = requestMilestone();
    const shortage = requestIsShortage();
    command("delay", {
      kind: requestKind.value,
      milestoneId: Number(value("#delayMilestone")),
      quantity: shortage ? Number(value("#shortageQuantity"))
        : milestone ? milestone.deliveryQuantity - milestone.deliveredQuantity : 0,
      ...(shortage ? {} : { proposedDate: value("#delayDate") }),
      reason: value("#delayReason"),
    }, event.currentTarget);
  };
  text("#case-evidence-requests-title", workflow.caseRequests);
  text("#case-decision-title", workflow.caseDecision);
  text("#case-lot-title", workflow.deliveryLot);
  text("#case-verified-title", workflow.verifiedReceived);
  text("#case-final-title", workflow.finalAccepted);
  const caseAction = $("#case-action");
  caseAction.add(new Option(workflow.replyToBuyer, "reply"));
  caseAction.add(new Option(workflow.referToSupport, "refer"));
  $("#caseShipment").onchange = () => {
    $("#discrepancyForm").reset();
    $("#case-existing").replaceChildren();
    inspection();
    syncButtons();
  };
  caseAction.onchange = inspection;
  $("#case-existing").onchange = inspection;
  $("#disputeShipment").onchange = inspection;
  $("#accept-case").onclick = () => {
    const { ticket } = selectedCase();
    if (ticket && !ticket.referred) command("delivery-case/accept", { ticketId: ticket.id });
  };
  $("#discrepancyForm").onsubmit = async (event) => {
    event.preventDefault();
    const form = event.currentTarget;
    const { shipment, ticket } = selectedCase();
    if (!shipment || busy) return;
    const reason = value("#discrepancyExplanation");
    const referral = !ticket?.referred && (caseAction.value === "refer" || !ticket);
    const upload = $("#discrepancyEvidence").files.length > 0;
    const requestId = ticket?.evidenceRequests?.find(item =>
      item.party === "Farmer" && item.status === "Pending")?.id;
    if (!referral && ticket && !ticket.referred && !$("#proposedQuantity").disabled) {
      await command("discrepancy", {
        reason, ticketId: ticket.id, shipmentItemId: Number(value("#disputeShipment")),
        proposedQuantity: value("#proposedQuantity") === "" ? null : Number(value("#proposedQuantity")),
        ...(upload ? { files: "#discrepancyEvidence" } : {}),
      }, form);
      return;
    }
    if (!ui.fields.validateForm(form, contractFieldMessage)) return;
    if (referral && !await ui.confirm(workflow.confirmReferral)) return;
    const contractId = current.id;
    busy = true;
    syncButtons();
    try {
      const evidence = upload ? await ui.upload("#discrepancyEvidence") : [];
      const response = await ui.request(referral ? "/offtake/disputes/referrals" : "/offtake/disputes/" + ticket.id + "/evidence", {
        method:"POST", body:referral
          ? { contractId, shipmentId:shipment.id, note:reason, evidence,
            existingEvidenceIds:[...$("#case-existing").selectedOptions].map(x=>Number(x.value)) }
          : { note:reason, evidence, requestId },
      });
      form.reset();
      await detail(contractId, "discrepancy");
      ui.notice(response.message);
    } catch (error) {
      if (error.status === 409 && current?.id === contractId && !$("#screen-discrepancy").hidden)
        await detail(contractId, "discrepancy").catch(() => {});
      if (!ui.fields.applyServerErrors(error, { note:"#discrepancyExplanation", evidence:"#discrepancyEvidence" }))
        ui.notice(error.message, true);
    } finally {
      busy = false;
      syncButtons();
    }
  };
  $("#terminationForm").onsubmit = (event) => {
    event.preventDefault();
    command("termination", { reason: value("#terminationReason") }, event.currentTarget);
  };
  function decideTermination(accept) {
    const reason = value("#terminationDecisionReason");
    if (!accept && !reason) {
      ui.fields.show([[$("#terminationDecisionReason"), ui.m.terminationDecisionReason]]);
      return;
    }
    command("termination/decision", {
      terminationRequestId: current.termination.id,
      accept,
      reason,
    });
  }
  $("#acceptTermination").onclick = () => decideTermination(true);
  $("#rejectTermination").onclick = () => decideTermination(false);
  async function viewCaseEvidence(event) {
    const button = event.target.closest("[data-proof]");
    if (!button) return;
    try {
      const response = await fetch(
        `${CONFIG.API_BASE_URL}${base}/${current.id}/evidence/${button.dataset.proof}`,
        { headers: { Authorization: "Bearer " + Auth.getAccessToken() } },
      );
      if (!response.ok) throw new Error(ui.m.loadFailed);
      const url = URL.createObjectURL(await response.blob());
      window.open(url, "_blank", "noopener");
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (error) {
      ui.notice(error.message, true);
    }
  };
  $("#receivedEvidence").onclick = viewCaseEvidence;
  $("#case-conversation").onclick = viewCaseEvidence;
  $("#farmerInvoiceAlerts").onclick = async (event) => {
    const button = event.target.closest("[data-invoice-support]");
    if (!button || !current || busy) return;
    const note = window.prompt(workflow.invoiceSupportPrompt);
    if (note === null) return;
    if (note.trim().length > 500) {
      ui.notice(ui.m.reason, true);
      return;
    }
    const contractId = current.id;
    busy = true;
    button.disabled = true;
    try {
      const result = await ui.request(
        `${base}/${contractId}/invoices/${button.dataset.invoiceSupport}/support-request`,
        { method: "POST", body: { note: note.trim() || null } },
      );
      await detail(contractId, "history");
      ui.notice(result.message);
    } catch (error) {
      ui.notice(error.message, true);
    } finally {
      busy = false;
      syncButtons();
    }
  };
  for (const option of $("#contractStatus").options) {
    if (option.value) option.textContent = statusLabel(option.value);
  }
  ui.go("list");
  syncButtons();
  await load();
  const requested = Number(new URLSearchParams(location.search).get("id"));
  if (requested > 0) detail(requested).catch((error) => ui.notice(error.message, true));
});
