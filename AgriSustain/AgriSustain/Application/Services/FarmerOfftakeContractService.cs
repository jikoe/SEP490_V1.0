using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class FarmerOfftakeContractService(
    IFarmerOfftakeContractRepository repository,
    OfftakeContractRules rules,
    IFarmerComplaintFiles files
)
{
    private static FeatureResult<T> Fail<T>(string code, string? field = null)
    {
        var error = code switch { "MSG121" => "FORBIDDEN", "MSG122" or "MSG163" => "CONFLICT", _ => code };
        var text = FarmerBusinessMessages.Text(code);
        return new FeatureResult<T>(default, new FeatureError(error, text, field is null
            ? null : new Dictionary<string, string[]> { [field] = [text] }));
    }

    public async Task<FeatureResult<object>> GetContractsAsync(
        long actor,
        ContractQuery query,
        CancellationToken ct
    )
    {
        if (!await Authorized(actor, ct))
            return Fail<object>("MSG121");
        if (
            query.Page < 1
            || query.Page > 100000
            || query.Keyword?.Length > 150
            || query.Status?.Length > 50
        )
            return Fail<object>("MSG120");
        if (query.From > query.To)
            return Fail<object>("MSG111");
        if (query.To == DateOnly.MaxValue)
            return Fail<object>("MSG120");
        return FeatureResult<object>.Ok(await repository.SearchOwnedAsync(actor, query, ct));
    }

    public async Task<FeatureResult<object>> GetContextAsync(
        long actor,
        long id,
        CancellationToken ct
    )
    {
        if (!await Authorized(actor, ct))
            return Fail<object>("MSG121");
        var context = await repository.LoadContextAsync(actor, id, false, ct);
        if (context is null)
            return Fail<object>("MSG121");
        return FeatureResult<object>.Ok(Details(context));
    }

    public Task<FeatureResult<ContractActionResult>> ConfirmTermsAsync(
        long actor,
        long id,
        ContractTermsResponseRequest input,
        CancellationToken ct
    ) =>
        Execute(
            actor,
            id,
            "Confirm",
            input,
            context =>
            {
                var old = OfftakeContractRules.Current(context);
                if (OfftakeContractRules.Expired(old, DateTime.UtcNow))
                    return "MSG-OC-09";
                var error = rules.ValidateConfirmation(
                    context,
                    input.CropSeasonId,
                    input.VersionNo
                );
                if (error != null)
                    return error;
                var contract = context.Contract;
                if (input.DepositRatePercent is not (>= 10 and <= 80)
                    || decimal.Truncate(input.DepositRatePercent.Value) != input.DepositRatePercent)
                    return "MSG-OC-26";
                if (old.DepositReturnReason is not null && !OfftakeContractRules.Feedback(input.Reason))
                    return "OfftakeDepositRevision";
                var deposit = decimal.Round(OfftakeContractRules.GoodsValue(old)
                    * input.DepositRatePercent.Value / 100m, 0, MidpointRounding.AwayFromZero);
                if (deposit <= 0 || !OfftakeContractRules.ValidDeposit(old, deposit))
                    return "MSG-OC-26";
                var now = DateTime.UtcNow;
                var proposal = OfftakeService.ReadSnapshot(old);
                if (OfftakeContractRules.DepositDeadline(old, now, proposal?.DepositDays ?? 3) is null)
                    return "OfftakeDepositWindow";
                if (old.DepositReturnReason is null && old.ContractSignatures.Any(x =>
                        x.PartyRole == "Farmer" && OfftakeContractRules.Confirmed(x)))
                {
                    return "MSG122";
                }
                var version = CopyProposal(context, actor, now);
                version.FarmerProposedDeposit = deposit;
                version.DepositRatePercent = (int)input.DepositRatePercent.Value;
                version.DepositRevisionReason = old.DepositReturnReason is null ? null : input.Reason!.Trim();
                foreach (var line in version.ContractLines)
                {
                    line.CropSeasonId = input.CropSeasonId;
                }
                var signature = new ContractSignature
                {
                    SignedByUserId = actor, PartyRole = "Farmer", ConfirmationMethod = "InSystem",
                };
                signature.RecordConfirmation(now);
                SealProposal(version);
                version.ContractSignatures.Add(signature);
                old.VersionStatus = old.DepositReturnReason is null ? "Withdrawn" : "Rejected";
                contract.Status = "Negotiating";
                contract.CurrentVersionNo = version.VersionNo;
                contract.DepositAmount = deposit;
                contract.DigitalSignatureStatus = "PartiallySigned";
                return "MSG-OC-08";
            },
            ct
        );

    public Task<FeatureResult<ContractActionResult>> RejectProposalAsync(
        long actor,
        long id,
        ContractActionRequest input,
        CancellationToken ct
    ) =>
        Execute(
            actor,
            id,
            "Reject",
            input,
            context =>
            {
                if (!OfftakeContractRules.Feedback(input.Reason))
                    return "MSG109";
                var version = OfftakeContractRules.Current(context);
                if (OfftakeContractRules.Expired(version, DateTime.UtcNow))
                    return "MSG-OC-09";
                if (!OfftakeContractRules.AwaitingResponse(context.Contract.Status)
                    || !OfftakeContractRules.CanRespondToTerms(version, actor))
                    return "MSG131";

                context.Contract.RejectProposal(input.Reason!.Trim());
                return "MSG105";
            },
            ct
        );

    public Task<FeatureResult<ContractActionResult>> RequestAmendmentAsync(
        long actor,
        long id,
        AmendContractRequest input,
        CancellationToken ct
    ) =>
        Execute(
            actor,
            id,
            "Amend",
            input,
            context =>
            {
                if (!OfftakeContractRules.Feedback(input.Reason))
                    return "MSG109";
                if (!OfftakeContractRules.Text(input.ProposedChanges, 10000))
                    return "MSG02";
                var contract = context.Contract;
                var old = OfftakeContractRules.Current(context);
                var now = DateTime.UtcNow;
                if (OfftakeContractRules.Expired(old, now))
                    return "MSG-OC-09";
                if (!OfftakeContractRules.AwaitingResponse(contract.Status)
                    || !OfftakeContractRules.CanRespondToTerms(old, actor))
                    return "MSG131";
                if (!rules.PreserveAcceptedCommitments(context))
                {
                    return "MSG130";
                }
                if (input.DepositAmount.HasValue && input.DepositAmount != old.FarmerProposedDeposit)
                {
                    return "MSG-OC-12";
                }
                var revision = CopyProposal(context, actor, now);
                revision.FeedbackReason = input.Reason!.Trim();
                revision.TermsAndConditions =
                    OfftakeContractRules.SplitAmendment(old.TermsAndConditions).Terms
                    + OfftakeContractRules.AmendmentHeading + input.ProposedChanges.Trim();
                old.VersionStatus = "Withdrawn";
                contract.CurrentVersionNo = revision.VersionNo;
                contract.Status = "Negotiating";
                contract.DigitalSignatureStatus = "Pending";
                contract.DepositAmount = 0;

                return "MSG154";
            },
            ct
        );

    private static ContractVersion CopyProposal(OfftakeContext context, long actor, DateTime now)
    {
        var contract = context.Contract;
        var old = OfftakeContractRules.Current(context);
        var revision = new ContractVersion
        {
            VersionNo = checked(contract.ContractVersions.Max(x => x.VersionNo) + 1),
            ProposedByUserId = actor,
            CreatedAt = now,
            ResponseDueAtUtc = now.AddDays(OfftakeContractRules.ResponseDays(OfftakeService.ReadSnapshot(old))),
            VersionStatus = "Pending",
            TermsAndConditions = old.TermsAndConditions,
            LineSnapshotJson = old.LineSnapshotJson,
        };
        foreach (var line in old.ContractLines)
        {
            var copy = new ContractLine
            {
                B2bcontractId = contract.B2bcontractId,
                ProductId = line.ProductId,
                CropSeasonId = line.CropSeasonId,
                CommittedQuantity = line.CommittedQuantity,
                UnitSnapshot = line.UnitSnapshot,
                QualitySpecification = line.QualitySpecification,
                PriceType = line.PriceType,
                AgreedPrice = line.AgreedPrice,
                MinPrice = line.MinPrice,
                MaxPrice = line.MaxPrice,
                PriceFormula = line.PriceFormula,
            };
            revision.ContractLines.Add(copy);
            foreach (var milestone in old.ContractMilestones.Where(x => x.ContractLineId == line.ContractLineId))
            {
                var proposalMilestone = CopyMilestone(milestone, contract.B2bcontractId, copy);
                if (milestone.DeliveryQuantity > 0 && line is { PriceType: "Fixed", AgreedPrice: > 0 })
                {
                    proposalMilestone.Amount = milestone.DeliveryQuantity.Value * line.AgreedPrice.Value;
                }
                revision.ContractMilestones.Add(proposalMilestone);
            }
        }
        foreach (var milestone in old.ContractMilestones.Where(x => x.ContractLineId == null
                     && x.MilestoneType != "Deposit"))
        {
            revision.ContractMilestones.Add(CopyMilestone(milestone, contract.B2bcontractId, null));
        }
        contract.ContractVersions.Add(revision);
        return revision;
    }

    private static void SealProposal(ContractVersion version)
    {
        var snapshot = JsonSerializer.Serialize(new
        {
            version.TermsAndConditions,
            version.FarmerProposedDeposit,
            version.DepositRatePercent,
            version.DepositRevisionReason,
            Lines = version.ContractLines.Select(x => new
            {
                x.ProductId, x.CropSeasonId, x.CommittedQuantity, x.UnitSnapshot, x.AgreedPrice,
            }),
            Milestones = version.ContractMilestones.Select(x => new
            {
                x.MilestoneType, x.DueDate, x.Amount, x.DeliveryQuantity,
            }),
        });
        version.LineSnapshotJson ??= snapshot;
        version.DocumentHash = Hash(snapshot);
    }

    private static ContractMilestone CopyMilestone(
        ContractMilestone source,
        long id,
        ContractLine? line
    ) =>
        new()
        {
            B2bcontractId = id,
            ContractLine = line,
            MilestoneTitle = source.MilestoneTitle,
            MilestoneType = source.MilestoneType,
            DueDate = source.DueDate,
            Amount = source.Amount,
            DeliveryQuantity = source.DeliveryQuantity,
            PaymentStatus = "Unpaid",
            FulfillmentStatus = "Pending",
        };

    public Task<FeatureResult<ContractActionResult>> DispatchDeliveryAsync(
        long actor,
        long id,
        DispatchContractDeliveryRequest input,
        CancellationToken ct
    ) =>
        Execute(
            actor,
            id,
            "Dispatch",
            input,
            context =>
            {
                if (rules.ValidateDispatch(context, input) is { } error)
                    return error;
                var milestone = OfftakeContractRules
                    .Milestones(context)
                    .Single(x => x.ContractMilestoneId == input.MilestoneId);
                var line = OfftakeContractRules
                    .Lines(context)
                    .Single(x => x.ContractLineId == milestone.ContractLineId);
                decimal quantity = input.BatchQuantities.Sum(x => x.Quantity);
                var buyer = context.Contract.WholesaleBuyerProfile;
                string key = Guid.NewGuid().ToString("N");
                var order = new Order
                {
                    BuyerUserId = buyer.UserId,
                    OrderCode = "CT-" + key,
                    OrderType = "Wholesale",
                    OrderDate = DateTime.UtcNow,
                    ShippingAddress = buyer.BusinessAddress,
                    RecipientNameSnapshot = buyer.RepresentativeName,
                    RecipientPhoneSnapshot = buyer.User.PhoneNumber ?? "",
                    OrderStatus = "Shipping",
                    CheckoutRequestKey = "contract:" + key,
                    PaymentMethod = "Contract",
                    DeliveryMethod = "Contract",
                };
                var seller = new SellerOrder
                {
                    Order = order,
                    FarmerProfileId = context.Contract.FarmerProfileId,
                    B2bcontractId = id,
                    SellerOrderCode = "CTF-" + key,
                    SellerNameSnapshot = context.Contract.FarmerProfile.FarmName,
                    Status = "Shipping",
                };
                // Formula/quality prices are finalized by recorded acceptance, never invented from retail prices.
                decimal price = line.AgreedPrice ?? 0;
                var item = new OrderItem
                {
                    ProductId = line.ProductId,
                    ContractLineId = line.ContractLineId,
                    ProductNameSnapshot = line.Product.ProductName,
                    Quantity = quantity,
                    UnitSnapshot = line.UnitSnapshot,
                    UnitPriceSnapshot = price,
                    SubTotal = quantity * price,
                    ItemStatus = "Shipping",
                };
                seller.OrderItems.Add(item);
                var shipment = new Shipment
                {
                    ContractMilestoneId = milestone.ContractMilestoneId,
                    ShipmentStatus = "Pending",
                };
                shipment.MarkDispatchedOnce(DateTime.UtcNow);
                int sequence = 0;
                foreach (var selected in input.BatchQuantities)
                {
                    var batch = context.Batches.Single(x =>
                        x.HarvestBatchId == selected.HarvestBatchId
                    );
                    // Commercial allocations and shipment quantities stay in the contract's unit.
                    // The inventory ledger and AvailableQuantity use the product/batch unit.
                    if (
                        !OfftakeContractRules.TryStockQuantity(
                            selected.Quantity,
                            line.UnitSnapshot,
                            line.Product.Unit,
                            out var stockQuantity
                        )
                    )
                        return "MSG120";
                    var allocation = new OrderItemBatchAllocation
                    {
                        OrderItem = item,
                        HarvestBatchId = batch.HarvestBatchId,
                        AllocatedQuantity = selected.Quantity,
                        AllocationSequence = ++sequence,
                        AllocationStatus = "Shipped",
                        ReservedAt = DateTime.UtcNow,
                    };
                    shipment.ShipmentItems.Add(
                        new ShipmentItem
                        {
                            OrderItemBatchAllocation = allocation,
                            ShippedQuantity = selected.Quantity,
                            ReconciliationStatus = "Pending",
                        }
                    );
                    batch.AvailableQuantity -= stockQuantity;
                    batch.InventoryMovements.Add(
                        new InventoryMovement
                        {
                            OrderItemBatchAllocation = allocation,
                            RecordedByUserId = actor,
                            MovementType = "StockOut",
                            QuantityChange = -stockQuantity,
                            Reason = "Giao theo hợp đồng " + context.Contract.ContractNumber,
                            OccurredAt = DateTime.UtcNow,
                            RequestKey = "oc:" + input.RequestKey + ":" + batch.HarvestBatchId,
                        }
                    );
                }
                seller.Subtotal =
                    seller.FinalAmount =
                    order.TotalAmount =
                    order.FinalAmount =
                        item.SubTotal;
                seller.Shipments.Add(shipment);
                context.Contract.SellerOrders.Add(seller);
                milestone.DeliveredQuantity += quantity;
                milestone.FulfillmentStatus =
                    milestone.DeliveredQuantity >= milestone.DeliveryQuantity
                        ? "Shipped"
                        : "PartiallyShipped";
                return "MSG155";
            },
            ct
        );

    public Task<FeatureResult<ContractActionResult>> ReportDelayAsync(
        long actor,
        long id,
        ContractDelayRequest input,
        CancellationToken ct
    ) =>
        Execute(
            actor,
            id,
            "Delay",
            input,
            context =>
            {
                var milestone = OfftakeContractRules
                    .Milestones(context)
                    .SingleOrDefault(x => x.ContractMilestoneId == input.MilestoneId);
                if (context.Contract.Status != "Active")
                    return "MSG131";
                if (!OfftakeContractRules.Feedback(input.Reason))
                    return "MSG109";
                if (milestone?.DeliveryQuantity is not > 0 || milestone.FulfillmentStatus == "Delivered")
                    return "MSG120";
                if (OfftakeScheduleService.ReadSchedule(context.History)
                    .Any(x => x.MilestoneId == input.MilestoneId && x.Status == "Pending" && x.ResponseDeadlineAt > DateTime.UtcNow))
                    return "OfftakeRequestPending";

                if (input.Kind == OfftakeScheduleService.Shortage)
                    return OfftakeScheduleService.ValidShortage(milestone, input.Quantity)
                        ? "MSG-OC-32" : "OfftakeShortageQuantity";
                if (input.Kind is not (null or OfftakeScheduleService.Reschedule))
                    return "MSG120";
                if (input.Quantity <= 0 || input.Quantity != milestone.DeliveryQuantity.Value - milestone.DeliveredQuantity)
                    return "OfftakeWholeRemainder";
                if (input.ProposedDate is not DateOnly proposedDate
                    || proposedDate < DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7))
                    || proposedDate < context.Contract.ValidFrom || proposedDate > context.Contract.ValidUntil)
                    return "OfftakeRescheduleDate";
                return "MSG145";
            },
            ct
        );

    public async Task<FeatureResult<ContractActionResult>> SubmitDiscrepancyResponseAsync(
        long actor,
        long id,
        ContractDiscrepancyResponseRequest input,
        CancellationToken ct
    )
    {
        if (input.Evidence is { Count: > 0 } && !await ValidFiles(actor, input.Evidence, ct))
            return Fail<ContractActionResult>("MSG120");
        return await Execute(
            actor,
            id,
            "Discrepancy",
            input,
            context =>
            {
                var ticket = context.Disputes.SingleOrDefault(x =>
                    x.DisputeTicketId == input.TicketId
                );
                var item = context
                    .Contract.SellerOrders.SelectMany(x => x.Shipments)
                    .SelectMany(x => x.ShipmentItems)
                    .SingleOrDefault(x => x.ShipmentItemId == input.ShipmentItemId);
                if (
                    ticket == null
                    || ticket.DisputeReason != "ContractDeliveryDiscrepancy"
                    || ticket.SupportReferredAt.HasValue
                    || !OfftakeContractRules.OpenDispute(ticket)
                    || item?.ReceivedQuantity == null
                    || (
                        ticket.SellerOrderId.HasValue
                        && !MatchesShipment(ticket, item.Shipment)
                    )
                    || (
                        ticket.DisputeReason == "ContractDeliveryDiscrepancy"
                        && item.ReconciliationStatus != "Disputed"
                    )
                )
                    return "MSG131";
                if (
                    !OfftakeContractRules.Text(input.Reason, 500)
                    || input.ProposedResolution?.Trim().Length > 500
                    || input.ProposedQuantity < 0
                    || input.ProposedQuantity > item.ShippedQuantity
                    || (
                        input.ProposedQuantity is decimal proposed
                        && decimal.Round(proposed, 3) != proposed
                    )
                    || item.ReceivedQuantity > item.ShippedQuantity
                )
                    return "MSG120";
                var now = DateTime.UtcNow;
                var requested = ticket.DisputeEvidenceRequests.Where(x => x.IsOpenFor(actor)
                    && (!x.DueAt.HasValue || x.DueAt > now)).ToList();
                if (requested.Count > 0 && input.Evidence is not { Count: > 0 })
                    return "MSG-OC-29";
                ticket.LastPartyReplyAt = now;
                ticket.LastPartyReplyByUserId = actor;
                foreach (var evidenceRequest in requested)
                    evidenceRequest.MarkAnswered(now);
                foreach (string url in input.Evidence ?? [])
                    ticket.DisputeEvidences.Add(
                        new DisputeEvidence
                        {
                            SubmittedByUserId = actor,
                            FileUrl = url,
                            Description = input.Reason!.Trim(),
                            SubmittedAt = DateTime.UtcNow,
                        }
                    );
                return "MSG-OC-27";
            },
            ct
        );
    }

    private static bool MatchesShipment(DisputeTicket ticket, Shipment shipment) =>
        ticket.ShipmentId == shipment.ShipmentId || (ticket.ShipmentId is null
            && ticket.SellerOrderId == shipment.SellerOrderId && shipment.SellerOrder.Shipments.Count == 1);

    public async Task<FeatureResult<ContractActionResult>> OpenDeliveryDisputeAsync(
        long actor, long id, OpenDeliveryDisputeRequest input, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input.Reason, 500) || input.Evidence is not { Count: > 0 }
            || !await ValidFiles(actor, input.Evidence, ct))
        {
            return Fail<ContractActionResult>("MSG120");
        }

        return await Execute(actor, id, "OpenDeliveryCase", input, context =>
        {
            var shipment = context.Contract.SellerOrders.SelectMany(x => x.Shipments)
                .FirstOrDefault(x => x.ShipmentId == input.ShipmentId);
            if (context.Contract.Status != "Active" || shipment?.ShippedAt == null
                || shipment.ContractMilestone?.ContractVersion?.VersionNo
                    != context.Contract.CurrentVersionNo
                || shipment.ContractMilestone.PaymentStatus == "Paid"
                || shipment.ContractMilestone.FulfillmentStatus == "Delivered")
            {
                return "MSG131";
            }

            var ticket = context.Disputes.FirstOrDefault(x =>
                MatchesShipment(x, shipment)
                && x.DisputeReason == "ContractDeliveryDiscrepancy");
            if (ticket is null)
            {
                ticket = new DisputeTicket
                {
                    B2bcontractId = id,
                    ShipmentId = shipment.ShipmentId,
                    SubmittedByUserId = actor,
                    CreatedAt = DateTime.UtcNow,
                    DisputeReason = "ContractDeliveryDiscrepancy",
                    Description = input.Reason!.Trim(),
                };
                shipment.SellerOrder.DisputeTickets.Add(ticket);
            }

            if (ticket.SupportReferredAt.HasValue || !OfftakeContractRules.OpenDispute(ticket) && !string.IsNullOrEmpty(ticket.TicketStatus))
                return "MSG131";
            if (string.IsNullOrEmpty(ticket.TicketStatus)) ticket.TicketStatus = "Open";
            ticket.ShipmentId = shipment.ShipmentId;
            foreach (var file in input.Evidence)
            {
                ticket.DisputeEvidences.Add(new DisputeEvidence
                {
                    SubmittedByUserId = actor,
                    FileUrl = file,
                    Description = input.Reason!.Trim(),
                    SubmittedAt = DateTime.UtcNow,
                });
            }

            return "MSG-OC-27";
        }, ct);
    }

    public Task<FeatureResult<ContractActionResult>> RequestReviewAsync(
        long actor, long id, ContractDiscrepancyResponseRequest input, CancellationToken ct) =>
        Task.FromResult(FeatureResult<ContractActionResult>.Fail("CONFLICT", OfftakeWorkflowMessages.SharedDeliveryOnly));

    public Task<FeatureResult<ContractActionResult>> AcceptInspectionAsync(
        long actor, long id, ContractDiscrepancyResponseRequest input, CancellationToken ct) =>
        Execute(actor, id, "AcceptInspection", input, context =>
        {
            var contract = context.Contract;
            var ticket = context.Disputes.SingleOrDefault(t => t.DisputeTicketId == input.TicketId
                && t.DisputeReason == "ContractDeliveryDiscrepancy" && t.TicketStatus == "Open" && t.SupportReferredAt == null);
            var shipment = contract.SellerOrders.SelectMany(s => s.Shipments)
                .SingleOrDefault(s => ticket != null && MatchesShipment(ticket, s));
            var milestone = shipment?.ContractMilestone;
            if (ticket is null || shipment is null || milestone is null
                || contract.Status is not ("Active" or "Terminated")
                || milestone.ContractVersion.VersionNo != contract.CurrentVersionNo)
                return "MSG131";

            var disputed = shipment.ShipmentItems.Where(i => i.ReconciliationStatus == "Disputed").ToList();
            if (disputed.Count == 0 || disputed.Any(i => i.ReceivedQuantity == null || i.AcceptedQuantity == null))
                return "MSG131";
            var now = DateTime.UtcNow;
            foreach (var item in disputed)
            {
                item.ReconciliationStatus = "Resolved";
                item.ReconciledAt = now;
            }
            ticket.TicketStatus = "Resolved";
            ticket.ResolvedAt = now;
            ticket.DecisionAt = now;
            ticket.ResolutionNotes = OfftakeWorkflowMessages.DeliveryAgreement;
            OfftakeService.FinalizeInspection(milestone, disputed.Sum(i => i.AcceptedQuantity!.Value), now,
                input.SettleWithinTolerance && !OfftakeScheduleService.HasNegotiatedShortage(context.History,
                    milestone.ContractMilestoneId));
            return "MSG-OC-27";
        }, ct);

    public Task<FeatureResult<ContractActionResult>> RequestTerminationAsync(
        long actor, long id, TerminateContractRequest input, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input.Reason, 500))
            return Task.FromResult(Fail<ContractActionResult>("OfftakeTerminationReason", "reason"));

        return Execute(actor, id, "UnilateralTermination", input, context =>
        {
            var contract = context.Contract;
            if (contract.Status != "Active")
                return "OfftakeTerminationActiveOnly";
            if (OfftakeTermination.IsOpen(contract.ContractTerminationRequest))
                return "MSG131";

            var now = DateTime.UtcNow;
            var request = OfftakeTermination.EndUnilaterally(contract, actor, input.Reason!.Trim(), now);
            foreach (var milestone in OfftakeContractRules.Milestones(context)
                .Where(m => m.AcceptedQuantity > 0))
                OfftakeService.FinalizeInspection(milestone, 0, now, false);
            var refunds = OfftakeTermination.QueueUnilateralFarmerRefunds(contract, request, now);
            if (refunds > 0)
            {
                repository.Queue(OfftakeContractNotices.Create(contract, context.FinanceUsers,
                    "MSG-OC-14", $"unilateral-refund:{id}", now));
                repository.Queue(OfftakeContractNotices.Create(contract,
                    [contract.WholesaleBuyerProfile.UserId], "MSG-OC-19", $"unilateral-account:{id}", now));
            }

            return "MSG-OC-28";
        }, ct);
    }

    public Task<FeatureResult<ContractActionResult>> RespondToTerminationAsync(
        long actor, long id, RespondToTerminationRequest input, CancellationToken ct) =>
        Execute(actor, id, "TerminationDecision", input, context =>
        {
            var contract = context.Contract;
            var request = contract.ContractTerminationRequest;
            if (!OfftakeTermination.Eligible(contract)
                || request is not { RequestKind: "Agreement" or "Mutual", RequestStatus: "Pending" }
                || request.ContractTerminationRequestId != input.TerminationRequestId
                || request.RequestedByUserId != contract.WholesaleBuyerProfile.UserId)
            {
                return "MSG131";
            }
            if ((!input.Accept && !OfftakeContractRules.Text(input.Reason, 500)) || input.Reason?.Length > 500)
            {
                return "MSG02";
            }
            if (!OfftakeTermination.Decide(contract, request, actor, input.Accept,
                    input.Reason, DateTime.UtcNow))
            {
                return "MSG122";
            }
            if (input.Accept && request.SettlementAmount > 0)
            {
                repository.Queue(OfftakeContractNotices.Create(contract, context.FinanceUsers,
                    "MSG-OC-14", $"finance-termination:{request.ContractTerminationRequestId}",
                    DateTime.UtcNow));
                repository.Queue(OfftakeContractNotices.Create(contract,
                    [contract.WholesaleBuyerProfile.UserId], "MSG-OC-19",
                    $"termination-refund-account:{request.ContractTerminationRequestId}", DateTime.UtcNow));
            }
            return input.Accept ? "MSG160" : "MSG161";
        }, ct);

    public Task<FeatureResult<ContractActionResult>> GetFulfillmentProgressAsync(
        long actor,
        long id,
        CancellationToken ct
    ) => CompleteIfEligibleAsync(actor, id, ct);

    public async Task<FeatureResult<ContractActionResult>> CompleteIfEligibleAsync(
        long actor,
        long id,
        CancellationToken ct
    )
    {
        if (!await Authorized(actor, ct))
            return Fail<ContractActionResult>("MSG121");
        return await repository.SaveAtomicAsync(
            actor,
            id,
            context =>
            {
                ApplyCompletion(context, actor, DateTime.UtcNow);
                string code = CompletionMessageCode(context);
                return Task.FromResult(
                    FeatureResult<ContractActionResult>.Ok(
                        new(
                            id,
                            context.Contract.Status,
                            FarmerBusinessMessages.Text(code),
                            OfftakeContractRules.Version(context)
                        )
                    )
                );
            },
            ct
        );
    }

    internal async Task CompleteAfterPaymentAsync(long farmerUserId, long id, long? actor,
        DateTime now, CancellationToken ct)
    {
        var context = await repository.LoadContextAsync(farmerUserId, id, false, ct);
        if (context is null) return;
        ApplyCompletion(context, actor, now);
        if (context.Contract.Status == "Terminated" && context.Contract.ContractTerminationRequest is { } terminated
            && OfftakeTermination.QueueUnilateralFarmerRefunds(context.Contract, terminated, now) > 0)
        {
            repository.Queue(OfftakeContractNotices.Create(context.Contract, context.FinanceUsers,
                "MSG-OC-14", $"unilateral-refund:{id}", now));
            repository.Queue(OfftakeContractNotices.Create(context.Contract,
                [context.Contract.WholesaleBuyerProfile.UserId], "MSG-OC-19", $"unilateral-account:{id}", now));
        }
    }

    private void ApplyCompletion(OfftakeContext context, long? actor, DateTime now)
    {
        if (!rules.CanComplete(context)) return;

        var contract = context.Contract;
        contract.MarkCompleted(now);
        var milestones = OfftakeContractRules.Milestones(context).ToList();
        decimal shipped = milestones.Sum(x => x.DeliveredQuantity);
        decimal accepted = milestones.Sum(x => x.AcceptedQuantity);
        decimal outcomeScore = shipped > 0 ? decimal.Round(5 * Math.Min(accepted / shipped, 1), 2) : 0;
        decimal previousScore = contract.FarmerProfile.ReputationScore;
        contract.FarmerProfile.ReputationScore = Math.Clamp(
            (previousScore * context.CompletedContractCount + outcomeScore) / (context.CompletedContractCount + 1),
            0, 5);
        repository.Record(new AuditLog
        {
            PerformedByUserId = actor,
            EntityType = "FarmerOfftakeContract",
            EntityId = contract.B2bcontractId,
            Action = "Completed",
            NewValue = JsonSerializer.Serialize(new { shipped, accepted, delta = outcomeScore - previousScore }),
            OccurredAt = now
        });
        Queue(context, "Completed", "MSG159", "complete:" + contract.B2bcontractId, true);
    }

    private async Task<FeatureResult<ContractActionResult>> Execute<T>(
        long actor,
        long id,
        string action,
        T input,
        Func<OfftakeContext, string> apply,
        CancellationToken ct
    )
        where T : ContractActionRequest
    {
        if (!Guid.TryParse(input.RequestKey, out _) || input.ExpectedVersion?.Length != 64)
            return Fail<ContractActionResult>("MSG120");
        if (!await Authorized(actor, ct))
            return Fail<ContractActionResult>("MSG121");
        string payload = JsonSerializer.Serialize(input);
        string fingerprint = Hash(payload);
        string trace = Hash(actor + ":" + Guid.Parse(input.RequestKey).ToString("N"));
        return await repository.SaveAtomicAsync(
            actor,
            id,
            context =>
            {
                var previous = context.History.SingleOrDefault(x => x.TraceId == trace);
                if (previous != null)
                {
                    var saved = JsonSerializer.Deserialize<SavedAction>(previous.NewValue!);
                    return Task.FromResult(
                        saved?.Fingerprint == fingerprint && previous.Action == action
                            ? FeatureResult<ContractActionResult>.Ok(
                                new(
                                    id,
                                    context.Contract.Status,
                                    FarmerBusinessMessages.Text(saved.Code),
                                    OfftakeContractRules.Version(context)
                                )
                            )
                            : Fail<ContractActionResult>("MSG122")
                    );
                }
                if (OfftakeContractRules.Version(context) != input.ExpectedVersion)
                    return Task.FromResult(Fail<ContractActionResult>("MSG163"));
                string code = apply(context);
                if (
                    code
                    is not (
                        "MSG105"
                        or "MSG107"
                        or "MSG145"
                        or "MSG-OC-32"
                        or "MSG151"
                        or "MSG152"
                        or "MSG153"
                        or "MSG154"
                        or "MSG155"
                        or "MSG158"
                        or "MSG-OC-01"
                        or "MSG-OC-08"
                        or "MSG-OC-27"
                        or "MSG-OC-28"
                        or "MSG160"
                        or "MSG161"
                    )
                )
                {
                    var field = (action, code) switch
                    {
                        ("Confirm" or "Amend", "MSG-OC-12") => "depositAmount",
                        ("Confirm", "MSG-OC-26" or "OfftakeDepositWindow") => "depositRatePercent",
                        ("Confirm", "OfftakeDepositRevision") => "reason",
                        ("Delay", "OfftakeWholeRemainder" or "OfftakeShortageQuantity") => "quantity",
                        ("Delay", "OfftakeRescheduleDate") => "proposedDate",
                        ("Delay", "MSG109") => "reason",
                        ("Confirm", "MSG-OC-11" or "MSG-OC-13" or "MSG02" or "MSG120")
                            => "cropSeasonId",
                        ("Reject" or "Amend", "MSG109") => "reason",
                        ("Termination", "MSG120") => "refundAmount",
                        _ => null,
                    };
                    return Task.FromResult(Fail<ContractActionResult>(code, field));
                }
                var audit = new AuditLog
                {
                    EntityType = "FarmerOfftakeContract",
                    EntityId = id,
                    Action = action,
                    PerformedByUserId = actor,
                    NewValue = JsonSerializer.Serialize(
                        new SavedAction(fingerprint, code, JsonSerializer.SerializeToElement(input))
                    ),
                    Reason = input.Reason?.Trim() is { } reason
                        ? reason[..Math.Min(reason.Length, 500)]
                        : null,
                    TraceId = trace,
                    OccurredAt = DateTime.UtcNow,
                };
                repository.Record(audit);
                var noticeDetail = input.Reason;
                if (code == "MSG-OC-32" && input is ContractDelayRequest proposal)
                {
                    var milestone = OfftakeContractRules.Milestones(context)
                        .Single(x => x.ContractMilestoneId == proposal.MilestoneId);
                    var unit = OfftakeContractRules.Lines(context)
                        .FirstOrDefault(x => x.ContractLineId == milestone.ContractLineId)?.UnitSnapshot;
                    noticeDetail = OfftakeWorkflowMessages.ProposalQuantity(proposal.Quantity, unit)
                        + $" Lý do: {input.Reason?.Trim()}";
                }
                Queue(context, action, code, input.RequestKey, false, noticeDetail);
                return Task.FromResult(
                    FeatureResult<ContractActionResult>.Ok(
                        new(
                            id,
                            context.Contract.Status,
                            (
                                action == "Confirm" && code is "MSG152" or "MSG153"
                                    ? FarmerBusinessMessages.Text("MSG104") + " "
                                    : ""
                            ) + FarmerBusinessMessages.Text(code),
                            OfftakeContractRules.Version(context)
                        )
                    )
                );
            },
            ct
        );
    }

    private sealed record SavedAction(string Fingerprint, string Code, JsonElement Input);

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public async Task<FeatureResult<ContractActionResult>> RequestOverdueInvoiceSupportAsync(
        long actor, long id, long invoiceId, string? note, CancellationToken ct)
    {
        if (!await Authorized(actor, ct))
            return Fail<ContractActionResult>("MSG121");
        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmed is { Length: > 500 })
            return Fail<ContractActionResult>("MSG109", "note");

        return await repository.SaveAtomicAsync(actor, id, context =>
        {
            var contract = context.Contract;
            if (contract.Status is not ("Active" or "Terminated"))
                return Task.FromResult(Fail<ContractActionResult>("MSG131"));
            var match = OfftakeContractRules.Milestones(context)
                .SelectMany(m => m.Invoices.Select(inv => (Milestone: m, Invoice: inv)))
                .SingleOrDefault(x => x.Invoice.InvoiceId == invoiceId);
            if (match.Invoice is null || !OfftakeContractRules.IsUnpaidFinalInvoice(match.Invoice)
                || match.Milestone.PaidAmount >= match.Milestone.Amount)
                return Task.FromResult(Fail<ContractActionResult>("OfftakeInvoiceSupportNotEligible"));

            var now = DateTime.UtcNow;
            var reminderDueAt = OfftakeContractRules.EffectiveInvoiceDeadline(match.Invoice, match.Milestone.DueDate).Add(OfftakeContractRules.InvoiceOverdueReminderWindow);
            if (reminderDueAt > now)
                return Task.FromResult(Fail<ContractActionResult>("OfftakeInvoiceSupportNotEligible"));

            if (context.History.Any(a => a.Action == OfftakeContractRules.OverdueInvoiceSupportAction
                && OfftakeContractRules.ReadInvoiceId(a.NewValue) == invoiceId))
                return Task.FromResult(Fail<ContractActionResult>("OfftakeInvoiceSupportAlreadyRequested"));

            var outstanding = match.Milestone.Amount - match.Milestone.PaidAmount;
            repository.Record(new AuditLog
            {
                EntityType = "FarmerOfftakeContract",
                EntityId = id,
                PerformedByUserId = actor,
                Action = OfftakeContractRules.OverdueInvoiceSupportAction,
                Reason = trimmed,
                NewValue = JsonSerializer.Serialize(new
                {
                    invoiceId,
                    invoiceNumber = match.Invoice.InvoiceNumber,
                    milestoneId = match.Milestone.ContractMilestoneId,
                    outstanding,
                }),
                OccurredAt = now,
            });
            var recipients = context.Reviewers.Select(r => r.UserId)
                .Append(contract.WholesaleBuyerProfile.UserId);
            var detail = $"Nông dân gửi yêu cầu hỗ trợ công nợ cho hóa đơn quá hạn {match.Invoice.InvoiceNumber} "
                + $"(còn phải thanh toán {outstanding:N0} đ)."
                + OfftakeWorkflowMessages.InvoiceFollowUpScope
                + (trimmed is null ? "" : $" Ghi chú: {trimmed}");
            repository.Queue(OfftakeContractNotices.Create(contract, recipients, "MSG-OC-38",
                $"invoice-support:{invoiceId}", now, detail));
            return Task.FromResult(FeatureResult<ContractActionResult>.Ok(new ContractActionResult(
                id, contract.Status, OfftakeWorkflowMessages.InvoiceSupportRequested, OfftakeContractRules.Version(context))));
        }, ct);
    }

    public Task<bool> CanUploadAsync(long actor, CancellationToken ct) => Authorized(actor, ct);

    public async Task<string?> GetEvidencePathAsync(
        long actor,
        long id,
        long evidenceId,
        CancellationToken ct
    )
    {
        if (!await Authorized(actor, ct))
            return null;
        var context = await repository.LoadContextAsync(actor, id, false, ct);
        var evidence = context
            ?.Disputes.SelectMany(x => x.DisputeEvidences)
            .SingleOrDefault(x => x.DisputeEvidenceId == evidenceId);
        return evidence == null
            ? null
            : files.Resolve(evidence.SubmittedByUserId, evidence.FileUrl);
    }

    private async Task<bool> Authorized(long actor, CancellationToken ct)
    {
        var farmer = await repository.FarmerAsync(actor, ct);
        return farmer?.User is { Role: "Farmer", Status: "Active" }
            && farmer.VerificationStatus == "Approved";
    }

    private async Task<bool> ValidFiles(long actor, List<string> evidence, CancellationToken ct)
    {
        if (
            evidence == null
            || evidence.Count is < 1 or > 5
            || evidence.Distinct().Count() != evidence.Count
        )
            return false;
        foreach (string url in evidence)
            if (!await files.IsValidOwnedAsync(actor, url, ct))
                return false;
        return true;
    }

    private void Queue(
        OfftakeContext context,
        string action,
        string code,
        string eventKey,
        bool includeFarmer,
        string? reason = null
    )
    {
        var contract = context.Contract;
        var recipients = new List<long> { contract.WholesaleBuyerProfile.UserId };
        if (includeFarmer)
            recipients.Add(contract.FarmerProfile.UserId);
        if (action is "TerminationDecision" or "UnilateralTermination" or "AcceptInspection")
        {
            recipients.Add(contract.FarmerProfile.UserId);
        }
        repository.Queue(OfftakeContractNotices.Create(contract, recipients,
            action == "Termination" ? "MSG106" : code, eventKey, DateTime.UtcNow, reason));
    }

    private static string CompletionMessageCode(OfftakeContext context) =>
        context.Contract.Status == "Completed"
            ? "MSG159"
            : OfftakeContractRules.CompletionBlocker(context) ?? "MSG-OC-07";

    private static DateTime? Utc(DateTime? date) =>
        date.HasValue ? DateTime.SpecifyKind(date.Value, DateTimeKind.Utc) : null;

    private static object Details(OfftakeContext context)
    {
        var contract = context.Contract;
        var version = OfftakeContractRules.Current(context);
        var (terms, proposedChanges) = OfftakeContractRules.SplitAmendment(
            version.TermsAndConditions
        );
        var now = DateTime.UtcNow;
        var shipmentItems = contract.SellerOrders.SelectMany(order => order.Shipments)
            .SelectMany(shipment => shipment.ShipmentItems).ToDictionary(item => item.ShipmentItemId);
        return new
        {
            today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)),
            notificationFailed = context.NotificationFailed,
            id = contract.B2bcontractId,
            code = contract.ContractNumber,
            contract.Status,
            contract.CurrentVersionNo,
            completedAt = contract.CompletedAt is DateTime completedAt
                ? (DateTime?)DateTime.SpecifyKind(completedAt, DateTimeKind.Utc)
                : null,
            completionMessage = FarmerBusinessMessages.Text(CompletionMessageCode(context)),
            contract.ValidFrom,
            contract.ValidUntil,
            depositAmount = version.FarmerProposedDeposit
                ?? (version.VersionStatus == "Signed" ? contract.DepositAmount : (decimal?)null),
            depositWindowDays = OfftakeService.ReadSnapshot(version)?.DepositDays ?? 3,
            deliveryRequests = OfftakeScheduleService.ReadSchedule(context.History),
            depositDueAtUtc = Utc(contract.DepositDueAtUtc),
            responseDueAtUtc = Utc(version.ResponseDueAtUtc),
            contract.CancellationReason,
            maxDeposit = OfftakeContractRules.GoodsValue(version),
            pendingAmendment = contract.ContractVersions.Where(v => v.VersionNo > contract.CurrentVersionNo
                && v.VersionStatus == "Pending").OrderByDescending(v => v.VersionNo)
                .Select(v => new { v.VersionNo, v.DepositReturnReason,
                    responseDueAtUtc = Utc(v.ResponseDueAtUtc) }).FirstOrDefault(),
            depositPaid = OfftakeContractRules.DepositPaid(context),
            buyer = contract.WholesaleBuyerProfile.CompanyName,
            contract.PaymentTerms,
            termsAndConditions = terms,
            version.FeedbackReason,
            version.DepositReturnReason,
            version.DepositRatePercent,
            version.DepositRevisionReason,
            proposedChanges = contract.Status == "Rejected" ? null : proposedChanges,
            versionHasFarmerDeposit = version.FarmerProposedDeposit.HasValue
                && version.DepositReturnReason is null,
            canConfirmTerms = OfftakeContractRules.AwaitingResponse(contract.Status)
                && !OfftakeContractRules.Expired(version, now)
                && OfftakeContractRules.CanConfirmProposal(version, contract.FarmerProfile.UserId),
            canRespondToTerms = OfftakeContractRules.AwaitingResponse(contract.Status)
                && !OfftakeContractRules.Expired(version, now)
                && OfftakeContractRules.CanRespondToTerms(version, contract.FarmerProfile.UserId),
            version = OfftakeContractRules.Version(context),
            signatures = version.ContractSignatures.Select(x => new
            {
                x.PartyRole,
                x.ConfirmationStatus,
                x.ConfirmedAt,
            }),
            lines = version.ContractLines.Select(x => new
            {
                id = x.ContractLineId,
                x.ProductId,
                x.Product.ProductName,
                x.CropSeasonId,
                x.CommittedQuantity,
                x.UnitSnapshot,
                x.PriceType,
                x.AgreedPrice,
                x.MinPrice,
                x.MaxPrice,
                x.PriceFormula,
                x.QualitySpecification,
            }),
            seasons = context.Seasons.Select(x => new
            {
                id = x.CropSeasonId,
                x.SeasonName,
                x.ProductId,
                x.EstimatedYield,
                availableYield = OfftakeContractRules.RemainingSeasonCapacity(context, x),
                eligibilityMessage = OfftakeContractRules.SeasonEligibilityError(context, x) is { } code
                    ? FarmerBusinessMessages.Text(code) : null,
                x.YieldUnit,
                wholesaleMinimum = x.Product?.WholesaleMinQuantity,
                productUnit = x.Product?.Unit,
                orchardName = x.FarmOrchard?.Name,
                x.CycleYear,
                x.EstimatedHarvestDate,
                x.Status,
            }),
            batches = context.Batches.Select(x =>
            {
                var line = version.ContractLines.FirstOrDefault(l =>
                    l.ProductId == x.ProductId && l.CropSeasonId == x.CropSeasonId
                );
                decimal? contractQuantity =
                    line is not null
                    && OfftakeContractRules.TryConvertQuantity(
                        x.AvailableQuantity,
                        x.Product.Unit,
                        line.UnitSnapshot,
                        out var converted
                    )
                        ? converted
                        : null;
                return new
                {
                    id = x.HarvestBatchId,
                    x.BatchCode,
                    x.ProductId,
                    x.CropSeasonId,
                    x.ActualHarvestDate,
                    x.StockEnteredAt,
                    x.AvailableQuantity,
                    x.ReservedQuantity,
                    unit = x.Product.Unit,
                    contractUnit = line?.UnitSnapshot,
                    availableContractQuantity = contractQuantity,
                    contractQuantityStep = line is not null
                    && OfftakeContractRules.TryConvertQuantity(
                        .001m,
                        x.Product.Unit,
                        line.UnitSnapshot,
                        out var convertedStep
                    )
                        ? Math.Max(.001m, convertedStep)
                        : .001m,
                    x.Status,
                    x.ExpirationDate,
                    hasQr = x.TraceabilityQrcode is { IsRevoked: false },
                };
            }),
            milestones = version.ContractMilestones.Select(x => new
            {
                id = x.ContractMilestoneId,
                x.MilestoneTitle,
                x.ContractLineId,
                x.DueDate,
                x.DeliveryQuantity,
                x.DeliveredQuantity,
                x.AcceptedQuantity,
                dispatchableQuantity = OfftakeContractRules.RemainingToDispatch(context, x),
                x.Amount,
                x.PaidAmount,
                x.PaymentStatus,
                x.FulfillmentStatus,
            }),
            shipments = contract
                .SellerOrders.SelectMany(x => x.Shipments)
                .Select(x =>
                {
                    var due = x.ShippedAt is DateTime shipped
                        ? (DateTime?)OfftakeContractRules.InspectionDeadline(shipped) : null;
                    var inspectionOverdue = OfftakeContractRules.CanInspect(x) && due is DateTime d && d <= now;
                    var hasTicket = context.Disputes.Any(d =>
                        d.DisputeReason == "ContractDeliveryDiscrepancy" && MatchesShipment(d, x));
                    return new
                    {
                        id = x.ShipmentId,
                        x.SellerOrderId,
                        x.ContractMilestoneId,
                        x.ShipmentStatus,
                        x.ShippedAt,
                        x.ReceivedAt,
                        inspectionDueAt = due,
                        inspectionOverdue,
                        canReferUninspected = contract.Status is "Active" or "Terminated"
                            && inspectionOverdue && !hasTicket,
                        items = x.ShipmentItems.Select(i => new
                        {
                            id = i.ShipmentItemId,
                            unit = i.OrderItemBatchAllocation.OrderItem.UnitSnapshot,
                            i.ShippedQuantity,
                            i.ReceivedQuantity,
                            i.AcceptedQuantity,
                            i.QualityResult,
                            i.ReconciliationStatus,
                        }),
                    };
                }),
            depositHistory = contract.ContractVersions.Where(v => v.DepositReturnReason != null)
                .OrderByDescending(v => v.VersionNo).Select(v => new { v.VersionNo, v.DepositReturnReason }),
            disputes = context.Disputes.Where(x => x.DisputeReason == "ContractDeliveryDiscrepancy").Select(x => new
            {
                id = x.DisputeTicketId,
                x.SellerOrderId,
                x.ShipmentId,
                referred = x.SupportReferredAt.HasValue,
                evidenceRequests = x.DisputeEvidenceRequests.OrderBy(e => e.RequestedAt).Select(e => new
                {
                    id = e.EvidenceRequestId,
                    party = e.RequestedPartyUserId == contract.FarmerProfile.UserId ? "Farmer" : "WholesaleBuyer",
                    requestedAt = Utc(e.RequestedAt),
                    dueAt = e.ResponseDeadline,
                    e.Instructions,
                    respondedAt = Utc(e.RespondedAt),
                    status = OfftakeDisputeConversation.RequestStatus(e, now),
                }),
                decision = x.SupportReferredAt.HasValue
                    && OfftakeDisputeConversation.Decision(context.History, x) is { } decision
                        ? new
                        {
                            decision.Finding,
                            decision.Reason,
                            decidedAt = decision.ResolvedAt,
                            lots = decision.Lots.Select(lot =>
                            {
                                shipmentItems.TryGetValue(lot.ItemId, out var item);
                                return new
                                {
                                    lot.ItemId,
                                    batch = item?.OrderItemBatchAllocation?.HarvestBatch?.BatchCode,
                                    unit = item?.OrderItemBatchAllocation?.OrderItem?.UnitSnapshot,
                                    lot.Received,
                                    lot.Accepted,
                                };
                            }).ToList(),
                        } : null,
                messages = OfftakeDisputeConversation.Entries(context.History, x,
                    contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId),
                x.DisputeReason,
                x.SubmittedByUserId,
                openedAt = Utc(x.CreatedAt),
                displayStatus = OfftakeDisputeService.PartyDisplayStatus(x, now),
                waitingForParty = OfftakeDisputeService.WaitingParty(x, contract.FarmerProfile.UserId, now),
                evidenceDueAt = Utc(OfftakeDisputeService.PartyReplyDeadline(x, now)),
                bilateralResponseExpired = OfftakeDisputeService.BilateralResponseExpired(x, now),
                evidenceRequired = OfftakeDisputeService.PendingEvidence(x, now)
                    .Any(e => e.RequestedPartyUserId == contract.FarmerProfile.UserId),
                x.Description,
                x.TicketStatus,
                x.ResolutionNotes,
                finding = x.SupportReferredAt.HasValue ? x.FaultParty : null,
                x.RefundAmount,
                x.ResolvedAt,
                evidence = x.DisputeEvidences.Select(e => new
                {
                    e.DisputeEvidenceId,
                    e.SubmittedByUserId,
                    e.Description,
                    e.SubmittedAt,
                    hasFile = !string.IsNullOrWhiteSpace(e.FileUrl),
                    isOwn = e.SubmittedByUserId == contract.FarmerProfile.UserId,
                }),
            }),
            refundableDeposit = OfftakeTermination.Refundable(contract),
            terminationFinancePending = context.SupportReview?.FinanceStatus == "Pending" || context.Refunds.Any(r => r.ContractTerminationRequestId != null
                && r.RefundStatus is not ("Completed" or "Success" or "Succeeded" or "Rejected" or "Cancelled")),
            termination = contract.ContractTerminationRequest is not { } t
                ? null
                : new
                {
                    id = t.ContractTerminationRequestId,
                    requestStatus = context.WaitingForTerminationEvidence ? "WaitingEvidence"
                        : t.RequestKind == "Breach" && t.RequestStatus == "Pending"
                            ? "PendingReview" : t.RequestStatus,
                    requestKind = t.RequestKind switch { "Mutual" => "Agreement", "Breach" => "Violation", _ => t.RequestKind },
                    settlementProposal = context.SupportReview?.SettlementBasis ?? t.SettlementProposal ?? t.SettlementTerms,
                    t.DecisionReason,
                    t.Reason,
                    waitingForFarmer = (t.RequestKind is "Agreement" or "Mutual") && t.RequestStatus == "Pending"
                        && t.RequestedByUserId == contract.WholesaleBuyerProfile.UserId,
                    settlementAmount = context.SupportReview?.Amount ?? t.SettlementAmount,
                    settlementStatus = OfftakeTermination.SettlementStatus(contract, t, context.Refunds),
                    disposition = context.SupportReview?.Disposition,
                    additionalAmount = context.SupportReview?.AdditionalAmount,
                    additionalBeneficiary = context.SupportReview?.AdditionalBeneficiary,
                    t.ResolvedAt,
                },
            payments = contract.PaymentTransactions.Select(x => new
            {
                x.TransactionCode,
                x.PaymentPurpose,
                x.PaymentStatus,
                x.Amount,
                x.PaidAt,
                x.ProviderTransactionReference,
            }),
            invoices = version
                .ContractMilestones.SelectMany(m => m.Invoices.Select(x => (Milestone: m, Invoice: x)))
                .Select(pair =>
                {
                    var x = pair.Invoice;
                    var unpaidFinal = OfftakeContractRules.IsUnpaidFinalInvoice(x)
                        && pair.Milestone.Amount > pair.Milestone.PaidAmount;
                    DateTime? overdueAt = x.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal)
                    ? OfftakeContractRules.EffectiveInvoiceDeadline(x, pair.Milestone.DueDate)
                    : OfftakeContractRules.InvoiceOverdueAtUtc(x.DueAt, pair.Milestone.DueDate);
                    var isOverdue = unpaidFinal && overdueAt is DateTime od && od <= now;
                    var reminderElapsed = unpaidFinal && overdueAt is DateTime od2
                        && od2.Add(OfftakeContractRules.InvoiceOverdueReminderWindow) <= now;
                    var supportRequested = context.History.Any(a =>
                        a.Action == OfftakeContractRules.OverdueInvoiceSupportAction
                        && OfftakeContractRules.ReadInvoiceId(a.NewValue) == x.InvoiceId);
                    return new
                    {
                        id = x.InvoiceId,
                        milestoneId = x.ContractMilestoneId,
                        x.InvoiceNumber,
                        x.InvoiceStatus,
                        x.TotalAmount,
                        outstandingAmount = Math.Max(0, pair.Milestone.Amount - pair.Milestone.PaidAmount),
                        x.IssuedAt,
                        dueAt = x.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal) ? overdueAt : Utc(x.DueAt),
                        overdueAtUtc = overdueAt,
                        isOverdue,
                        overdueReminderElapsed = reminderElapsed,
                        supportRequested,
                        canRequestSupport = contract.Status is "Active" or "Terminated"
                            && reminderElapsed && !supportRequested,
                    };
                }),
            payouts = context.Payouts.Select(x => new
            {
                x.PayoutCode,
                x.PayoutStatus,
                x.NetAmount,
                x.ProcessedAt,
                x.BankTransferRef,
            }),
            history = context.History.Select(x => new
            {
                x.Action,
                x.Reason,
                x.OccurredAt,
                x.NewValue,
            }),
        };
    }
}
