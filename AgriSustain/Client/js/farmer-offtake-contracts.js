import { statusName } from "./offtake-ui.js";
import { esc } from "./page-ui.js";
import { showCaseEvidence } from "./offtake-workflow-panels.js";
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

  function inspection() {
    const ticket = current?.disputes.find((row) => row.id === Number(value("#disputeTicket")));
    const items = (current?.shipments ?? [])
      .filter(
        (shipment) => !ticket?.sellerOrderId || shipment.sellerOrderId === ticket.sellerOrderId,
      )
      .flatMap((shipment) => shipment.items)
      .filter(
        (item) =>
          item.receivedQuantity != null &&
          (ticket?.disputeReason !== "ContractDeliveryDiscrepancy" ||
            item.reconciliationStatus === "Disputed"),
      );
    const previousItem = value("#disputeShipment");
    ui.options(
      "#disputeShipment",
      items,
      (item) =>
        `#${item.id} · đã giao ${ui.number(item.shippedQuantity)} · đã nhận ${ui.number(item.receivedQuantity)}`,
      "Chọn hàng đã kiểm nhận",
    );
    $("#disputeShipment").value = items.some((item) => String(item.id) === previousItem)
      ? previousItem
      : (items[0]?.id ?? "");
    const item = items.find((row) => row.id === Number(value("#disputeShipment")));
    text("#discrepancyStatus", ticket ? statusLabel(ticket.ticketStatus) : ui.m.noRecords);
    ui.kv("#inspectionDetail", [
      ["Nội dung", ticket?.description || ticket?.disputeReason],
      ["Đã giao", `${ui.number(item?.shippedQuantity)} ${item?.unit || ""}`],
      ["Đã nhận", `${ui.number(item?.receivedQuantity)} ${item?.unit || ""}`],
      ["Đã chấp nhận", `${ui.number(item?.acceptedQuantity)} ${item?.unit || ""}`],
      ["Kiểm nhận", item?.qualityResult],
      ["Trạng thái", statusLabel(item?.reconciliationStatus)],
    ]);
    $("#proposedQuantity").max = item?.receivedQuantity ?? "";
    $("label[for=proposedQuantity]").textContent = ui.m.contractProposedLabel(item?.unit || "");
    text("#discrepancyOutcome", ticket?.resolutionNotes || ui.m.noAgreement);
    $("#receivedEvidence").innerHTML = (ticket?.evidence || [])
      .map(
        (file) =>
          `<button type="button" class="btn" data-proof="${file.disputeEvidenceId}">${ui.escape(file.description || "Bằng chứng")}</button>`,
      )
      .join("");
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
      ["Tiền cọc", !row.versionHasFarmerDeposit && row.status === "PendingApproval"
        ? ui.m.farmerDepositNotProposed : money(row.depositAmount)],
    ]);
    text(
      "#confirmationState",
      row.signatures
        .map((item) => `${ui.label(item.partyRole)}: ${statusLabel(item.confirmationStatus)}`)
        .join(" · ") || ui.m.noRecords,
    );
    text("#depositState", money(row.depositPaid) + " / " + money(row.depositAmount));
    const responseDue = row.pendingAmendment?.responseDueAtUtc ??
      (["PendingApproval", "Proposed", "Pending", "PendingConfirmation", "Negotiating",
        "UnderNegotiation", "Expired"].includes(row.status) ? row.responseDueAtUtc : null);
    text("#responseDeadline", deadlineText(responseDue));
    text("#depositDeadline", deadlineText(row.depositDueAtUtc, true));
    text("#proposalOutcome", row.cancellationReason === "DepositOverdue" ? ui.m.depositOverdue
      : row.status === "Expired" ? ui.m.proposalExpired : "");
    $("#farmerDeposit").value = "";
    $("#farmerDeposit").max = Math.floor(row.maxDeposit || 0);
    $("#amendmentDeposit").max = Math.floor(row.maxDeposit || 0);
    $("#amendmentDeposit").value = "";
    $("#terminationRefund").max = Math.floor(row.refundableDeposit || 0);
    ui.options(
      "#contractSeason",
      row.seasons.filter((season) =>
        row.lines.every((line) => line.productId === season.productId),
      ),
      (season) =>
        `${ui.m.linkedSeason(season.seasonName, season.orchardName, season.cycleYear)}
          · ${ui.number(season.availableYield)} ${season.yieldUnit || ""} · ${ui.date(season.estimatedHarvestDate)}`,
      "Chọn mùa vụ",
    );
    if (row.lines.length) $("#contractSeason").value = row.lines[0].cropSeasonId || "";
    updateSeasonCapacity();
    ui.options(
      "#shipmentMilestone",
      row.milestones.filter((item) => item.dispatchableQuantity > 0),
      (item) =>
        `${item.milestoneTitle} · ${ui.date(item.dueDate)} · còn có thể giao ${ui.number(item.dispatchableQuantity)} ${milestoneUnit(item, row.lines)}`,
      "Chọn đợt giao",
    );
    ui.options(
      "#delayMilestone",
      row.milestones.filter((item) => item.deliveryQuantity > item.deliveredQuantity),
      (item) => item.milestoneTitle,
      "Chọn nghĩa vụ",
    );
    $("#milestoneRows").innerHTML = row.milestones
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
              ${ui.escape(statusLabel(item.fulfillmentStatus))} ·
              ${ui.escape(statusLabel(item.paymentStatus))}
            </td>
          </tr>`,
      )
      .join("");
    ui.options(
      "#disputeTicket",
      row.disputes,
      (item) => `#${item.id} · ${item.disputeReason}`,
      "Chọn chênh lệch",
    );
    const returnReason = row.depositReturnReason || row.pendingAmendment?.depositReturnReason;
    $("#depositReturnReason").hidden = !returnReason;
    text("#depositReturnReason", returnReason
      ? workflow.returnDeposit + " · " + returnReason : "");
    ui.options("#newDisputeShipment", row.shipments,
      (item) => "#" + item.id, "Chọn chuyến giao");
    $("#openDisputeButton").disabled = row.status !== "Active" || !row.shipments.length;
    const firstTicket = row.disputes[0];
    if (firstTicket) $("#disputeTicket").value = firstTicket.id;
    inspection();
    const termination = row.termination;
    text(
      "#terminationResult",
      termination ? [
        ui.m.terminationKinds[termination.requestKind],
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
        row.terminationFinancePending ? ui.m.terminationPendingFinance : "",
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
            (item) =>
              `${item.invoiceNumber}: ${money(item.totalAmount)} · ${statusLabel(item.invoiceStatus)}`,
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
    const history = [...row.history];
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
          const description = [
            item.reason,
            input?.ProposedChanges,
            input?.SettlementProposal,
            input?.ProposedResolution,
            input?.Quantity ? `${ui.number(input.Quantity)} · ${input.ProposedDate || ""}` : null,
          ]
            .filter(Boolean)
            .join(" · ");
          const completed = item.action === "Completed";
          const title = completed ? ui.m.contractCompleted : ui.label(item.action);
          const occurredAt = completed ? (row.completedAt ?? item.occurredAt) : item.occurredAt;
          return `<li>${ui.date(occurredAt)} · ${ui.escape(title)}<p>${ui.escape(description)}</p></li>`;
        })
        .join("") || `<li>${ui.escape(ui.m.noRecords)}</li>`;
    syncButtons();
    batches();
    delayUnit();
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

  function delayUnit() {
    const milestone = current?.milestones.find(
      (item) => item.id === Number(value("#delayMilestone")),
    );
    $("label[for=delayQuantity]").textContent = ui.m.contractAffectedLabel(
      milestone ? milestoneUnit(milestone) : "",
    );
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
    const proposal =
      current &&
      [
        "PendingApproval",
        "Proposed",
        "Pending",
        "PendingConfirmation",
        "Negotiating",
        "UnderNegotiation",
      ].includes(current.status);
    $("#confirmContract").disabled =
      busy ||
      !proposal ||
      current.canConfirmTerms === false ||
      (!current.depositReturnReason && current.signatures.some(
        (item) => item.partyRole === "Farmer" && item.confirmationStatus === "Confirmed",
      ));
    const open = proposal && (!current.responseDueAtUtc || Date.parse(current.responseDueAtUtc) > Date.now());
    $("#confirmContract").disabled ||= !open;
    $("#farmerDepositField").hidden = !open || current.canConfirmTerms === false
      || (!current.depositReturnReason && current.signatures.some(
        (item) => item.partyRole === "Farmer" && item.confirmationStatus === "Confirmed"));
    $("#farmerDeposit").disabled = $("#farmerDepositField").hidden || busy;
    $("#contractSeason").disabled = !open || current.canConfirmTerms === false;
    $("#rejectContract").disabled = busy || !open;
    $("#amendContract").disabled =
      busy ||
      !current ||
      (!open && current.status !== "Active")
      || Boolean(current.pendingAmendment && !current.pendingAmendment.depositReturnReason);
    const canAmendDeposit = !$("#amendContract").disabled && current?.lines.length
      && current.lines.every((line) => line.cropSeasonId > 0);
    $("#amendmentDepositField").hidden = !canAmendDeposit;
    $("#amendmentDeposit").disabled = !canAmendDeposit;
    $("#dispatchButton").disabled =
      busy ||
      current?.status !== "Active" ||
      !current.milestones.some((item) => item.dispatchableQuantity > 0);
    $("#delayButton").disabled = busy || current?.status !== "Active";
    const termination = current?.termination;
    const canTerminate = ["Active", "AwaitingDeposit"].includes(current?.status);
    $("#terminationButton").disabled = busy || !canTerminate ||
      ["Pending", "PendingReview", "WaitingEvidence"].includes(termination?.requestStatus);
    $("#terminationDecision").hidden = !canTerminate || !termination?.waitingForFarmer;
    $("#acceptTermination").disabled = busy;
    $("#rejectTermination").disabled = busy;
    updateTerminationFields();
    const ticket = current?.disputes.find((item) => item.id === Number(value("#disputeTicket")));
    const closed = !ticket || ["Resolved", "Closed", "Rejected"].includes(ticket.ticketStatus);
    $("#submitDiscrepancy").disabled = busy || closed;
    $("#escalateDiscrepancy").disabled = busy || closed;
  }

  async function detail(id, screen = "terms") {
    const row = await ui.request(`${base}/${id}`);
    current = row;
    render();
    $("#terminationCaseEvidence").replaceChildren();
    if (row.termination?.requestKind === "Violation") {
      void showCaseEvidence($("#terminationCaseEvidence"), row.termination.id, base + "/evidence");
    }
    $("#scheduleProposals").replaceChildren();
    void ui.request(`${base}/${id}/schedule-proposals`).then(items => {
      if (current !== row || !items.length) return;
      $("#scheduleProposals").innerHTML = "<ul>" + items.map(item => "<li>"
        + esc(ui.date(item.date)) + " · " + esc(workflow.scheduleStatus[item.status])
        + (item.decision ? " · " + esc(item.decision.reason)
          + " · " + esc(ui.date(item.decision.effectiveDate)) : "") + "</li>").join("") + "</ul>";
    }).catch(() => {
      if (current === row) text("#scheduleProposals", workflow.unavailable);
    });
    ui.go(screen);
  }

  async function command(action, payload, form = null) {
    if (!current || busy) return;
    if (form && !ui.fields.validateForm(form, contractFieldMessage)) {
      ui.notice("");
      return;
    }
    const confirmation = action === "dispatch" ? ui.m.dispatchConfirm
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
          quantity: "#delayQuantity",
          proposeddate: "#delayDate",
          reason: "#delayReason",
        },
        discrepancy: {
          ticketid: "#disputeTicket",
          shipmentitemid: "#disputeShipment",
          proposedquantity: "#proposedQuantity",
          proposedresolution: "#proposedGrade",
          reason: "#discrepancyExplanation",
          evidence: "#discrepancyEvidence",
        },
        termination: {
          reason: "#terminationReason",
          settlementproposal: "#terminationPlan",
          refundamount: "#terminationRefund",
          evidence: "#terminationEvidence",
        },
        confirm: { cropseasonid: "#contractSeason", depositamount: "#farmerDeposit" },
        "termination/decision": { reason: "#terminationDecisionReason" },
        reject: { reason: "#contractFeedback" },
        amend: { reason: "#contractFeedback", proposedchanges: "#amendmentChanges", depositamount: "#amendmentDeposit" },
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
    if (screen === "history" && !busy) {
      try {
        const result = await ui.request(`${base}/${current.id}/progress`, {
          method: "POST",
        });
        await detail(current.id, screen);
        if (result.status === "Completed") ui.notice(result.message);
      } catch (error) {
        ui.notice(error.message, true);
      }
    } else ui.go(screen);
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
  $("#confirmContract").onclick = () => {
    const deposit = value("#farmerDeposit");
    if (ui.fields.show([
      [$("#contractSeason"), value("#contractSeason") ? "" : ui.m.seasonRequired],
      [$("#farmerDeposit"), !deposit ? ui.m.depositRequired
        : !Number.isSafeInteger(Number(deposit)) || Number(deposit) < 0
          || Number(deposit) > current.maxDeposit ? ui.m.depositInvalid(money(current.maxDeposit)) : ""],
    ])) {
      ui.notice("");
      return;
    }
    command("confirm", {
      versionNo: current.currentVersionNo,
      cropSeasonId: Number(value("#contractSeason")),
      depositAmount: Number(deposit),
    });
  };
  $("#rejectContract").onclick = () => {
    if (value("#contractFeedback").length < 20) {
      ui.notice("");
      ui.fields.show([[$("#contractFeedback"), ui.m.reason]]);
      return;
    }
    command("reject", { reason: value("#contractFeedback") });
  };
  $("#amendContract").onclick = () => {
    const deposit = $("#amendmentDeposit").disabled ? "" : value("#amendmentDeposit");
    if (deposit && (!Number.isSafeInteger(Number(deposit)) || Number(deposit) < 0
        || Number(deposit) > current.maxDeposit)) {
      ui.fields.show([[$("#amendmentDeposit"), ui.m.depositInvalid(money(current.maxDeposit))]]);
      return;
    }
    if (
      ui.fields.show([
        [$("#contractFeedback"), value("#contractFeedback").length < 20 ? ui.m.reason : ""],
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
      reason: value("#contractFeedback"),
      proposedChanges: value("#amendmentChanges"),
      depositAmount: deposit ? Number(deposit) : null,
    });
  };
  $("#clearTerms").onclick = () => {
    ui.fields.clear($("#contractFeedback"));
    ui.fields.clear($("#amendmentChanges"));
    ui.fields.clear($("#amendmentDeposit"));
    $("#amendmentDeposit").value = "";
    $("#contractFeedback").value = "";
    $("#amendmentChanges").value = "";
  };
  $("#shipmentMilestone").onchange = batches;
  $("#shipmentBatch").onchange = quantityLimits;
  $("#delayMilestone").onchange = delayUnit;
  function contractFieldMessage(control) {
    const label = (control.labels?.[0]?.textContent || "").replace(/\s*\*\s*$/, "").trim();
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
    if (
      control.id === "delayDate" &&
      control.value <
        new Date().toLocaleDateString("sv-SE", {
          timeZone: "Asia/Ho_Chi_Minh",
        })
    )
      return ui.m.futureDeliveryDate;
    if (control.id === "delayQuantity") {
      const milestone = current?.milestones.find(
        (item) => item.id === Number(value("#delayMilestone")),
      );
      if (
        milestone &&
        Number(control.value) > milestone.deliveryQuantity - milestone.deliveredQuantity
      )
        return ui.m.delayLimit;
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
    command(
      "delay",
      {
        milestoneId: Number(value("#delayMilestone")),
        quantity: Number(value("#delayQuantity")),
        proposedDate: value("#delayDate"),
        reason: value("#delayReason"),
      },
      event.currentTarget,
    );
  };
  $("#disputeTicket").onchange = () => {
    inspection();
    syncButtons();
  };
  $("#disputeShipment").onchange = inspection;
  $("#openDeliveryDisputeForm").onsubmit = event => {
    event.preventDefault();
    void command("delivery-disputes", {
      shipmentId: Number(value("#newDisputeShipment")),
      reason: value("#newDisputeReason"),
      files: "#newDisputeFiles",
    }, event.currentTarget);
  };
  $("#discrepancyForm").onsubmit = (event) => {
    event.preventDefault();
    command(
      "discrepancy",
      {
        ticketId: Number(value("#disputeTicket")),
        shipmentItemId: Number(value("#disputeShipment")),
        proposedQuantity:
          value("#proposedQuantity") === "" ? null : Number(value("#proposedQuantity")),
        proposedResolution: value("#proposedGrade"),
        reason: value("#discrepancyExplanation"),
        files: "#discrepancyEvidence",
      },
      event.currentTarget,
    );
  };
  $("#escalateDiscrepancy").onclick = () =>
    command("review", { ticketId: Number(value("#disputeTicket")) });
  function updateTerminationFields() {
    const violation = value("#terminationKind") === "Violation";
    const plan = $("#terminationPlan");
    const evidence = $("#terminationEvidence");
    plan.required = !violation;
    plan.disabled = violation;
    plan.closest(".field").hidden = violation;
    evidence.required = violation;
    evidence.disabled = !violation;
    evidence.closest(".field").hidden = !violation;
    $("#terminationRefundField").hidden = violation;
    $("#terminationRefund").disabled = violation;
  }
  $("#terminationKind").onchange = updateTerminationFields;
  $("#terminationForm").onsubmit = (event) => {
    event.preventDefault();
    const requestKind = value("#terminationKind");
    const violation = requestKind === "Violation";
    command("termination", {
      requestKind,
      reason: value("#terminationReason"),
      settlementProposal: violation ? null : value("#terminationPlan"),
      refundAmount: violation ? null : Number(value("#terminationRefund")),
      ...(violation ? { files: "#terminationEvidence" } : {}),
    }, event.currentTarget);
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
  $("#receivedEvidence").onclick = async (event) => {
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
  for (const option of $("#contractStatus").options) {
    if (option.value) option.textContent = statusLabel(option.value);
  }
  ui.go("list");
  syncButtons();
  await load();
  const requested = Number(new URLSearchParams(location.search).get("id"));
  if (requested > 0) detail(requested).catch((error) => ui.notice(error.message, true));
});
