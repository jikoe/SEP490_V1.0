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
                if (!input.DepositAmount.HasValue)
                {
                    return "MSG-OC-12";
                }
                if (!OfftakeContractRules.ValidDeposit(old, input.DepositAmount))
                {
                    return "MSG-OC-12";
                }
                var now = DateTime.UtcNow;
                if (input.DepositAmount > 0 && OfftakeContractRules.DepositDeadline(old, now) is null)
                {
                    return "MSG-OC-13";
                }
                if (old.DepositReturnReason is null && old.ContractSignatures.Any(x =>
                        x.PartyRole == "Farmer" && OfftakeContractRules.Confirmed(x)))
                {
                    return "MSG122";
                }
                var version = CopyProposal(context, actor, now);
                version.FarmerProposedDeposit = input.DepositAmount;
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
                contract.DepositAmount = input.DepositAmount.Value;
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
                if (
                    context.Contract.Status
                    is not (
                        "PendingApproval"
                        or "Proposed"
                        or "Pending"
                        or "PendingConfirmation"
                        or "Negotiating"
                    )
                )
                    return "MSG131";
                if (OfftakeContractRules.Expired(OfftakeContractRules.Current(context), DateTime.UtcNow))
                {
                    return "MSG-OC-09";
                }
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
                if ((!OfftakeContractRules.AwaitingResponse(contract.Status)
                     && contract.Status != "Active") || OfftakeContractRules.Expired(old, now))
                {
                    return OfftakeContractRules.Expired(old, now) ? "MSG-OC-09" : "MSG131";
                }
                if (!rules.PreserveAcceptedCommitments(context) || (contract.Status == "Active"
                    && contract.ContractVersions.Any(v => v.VersionNo > contract.CurrentVersionNo
                        && v.VersionStatus == "Pending" && v.DepositReturnReason == null)))
                {
                    return "MSG130";
                }
                if (input.DepositAmount.HasValue && !OfftakeContractRules.ValidDeposit(old, input.DepositAmount))
                {
                    return "MSG-OC-12";
                }
                var revision = CopyProposal(context, actor, now);
                revision.FeedbackReason = input.Reason!.Trim();
                revision.TermsAndConditions =
                    OfftakeContractRules.SplitAmendment(old.TermsAndConditions).Terms
                    + OfftakeContractRules.AmendmentHeading + input.ProposedChanges.Trim();
                if (revision.ContractLines.All(line => line.CropSeasonId.HasValue))
                {
                    revision.FarmerProposedDeposit = input.DepositAmount ?? contract.DepositAmount;
                    if (!OfftakeContractRules.ValidDeposit(revision, revision.FarmerProposedDeposit))
                    {
                        return "MSG-OC-12";
                    }
                    var signature = new ContractSignature
                    {
                        SignedByUserId = actor, PartyRole = "Farmer", ConfirmationMethod = "InSystem",
                    };
                    signature.RecordConfirmation(now);
                    SealProposal(revision);
                    revision.ContractSignatures.Add(signature);
                }
                if (contract.Status == "Active")
                {
                    foreach (var returned in contract.ContractVersions.Where(v =>
                        v.VersionNo > contract.CurrentVersionNo && v.VersionStatus == "Pending"
                        && v.DepositReturnReason != null))
                    {
                        returned.VersionStatus = "Rejected";
                    }
                }
                else
                {
                    old.VersionStatus = old.DepositReturnReason is null ? "Withdrawn" : "Rejected";
                    contract.CurrentVersionNo = revision.VersionNo;
                    contract.Status = "Negotiating";
                    contract.DigitalSignatureStatus = revision.ContractSignatures.Count == 0
                        ? "Pending" : "PartiallySigned";
                    if (revision.FarmerProposedDeposit.HasValue)
                    {
                        contract.DepositAmount = revision.FarmerProposedDeposit.Value;
                    }
                }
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
            ResponseDueAtUtc = now.AddDays(7),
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
                if (
                    milestone == null
                    || input.Quantity <= 0
                    || input.Quantity
                        > (milestone.DeliveryQuantity ?? 0) - milestone.DeliveredQuantity
                    || input.ProposedDate < DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7))
                    || input.ProposedDate < context.Contract.ValidFrom
                    || input.ProposedDate > context.Contract.ValidUntil
                    || OfftakeScheduleService.ReadSchedule(context.History)
                        .Any(x => x.MilestoneId == input.MilestoneId && x.Status == "Pending")
                    || !OfftakeContractRules.Text(input.Reason)
                )
                    return "MSG120";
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
        if (input.Evidence == null || input.Evidence.Count == 0)
            return Fail<ContractActionResult>("MSG02");
        if (!await ValidFiles(actor, input.Evidence, ct))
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
                    || !OfftakeContractRules.OpenDispute(ticket)
                    || item?.ReceivedQuantity == null
                    || (
                        ticket.SellerOrderId.HasValue
                        && item.Shipment.SellerOrderId != ticket.SellerOrderId
                    )
                    || (
                        ticket.DisputeReason == "ContractDeliveryDiscrepancy"
                        && item.ReconciliationStatus != "Disputed"
                    )
                )
                    return "MSG131";
                if (
                    !OfftakeContractRules.Text(input.Reason)
                    || !OfftakeContractRules.Text(input.ProposedResolution, 500)
                    || input.ProposedQuantity < 0
                    || input.ProposedQuantity > item.ReceivedQuantity
                    || (
                        input.ProposedQuantity is decimal proposed
                        && decimal.Round(proposed, 3) != proposed
                    )
                    || item.ReceivedQuantity > item.ShippedQuantity
                )
                    return "MSG120";
                foreach (string url in input.Evidence)
                    ticket.DisputeEvidences.Add(
                        new DisputeEvidence
                        {
                            SubmittedByUserId = actor,
                            FileUrl = url,
                            Description = input.ProposedResolution.Trim(),
                            SubmittedAt = DateTime.UtcNow,
                        }
                    );
                return "MSG-OC-01";
            },
            ct
        );
    }

    public async Task<FeatureResult<ContractActionResult>> OpenDeliveryDisputeAsync(
        long actor, long id, OpenDeliveryDisputeRequest input, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input.Reason, 500) || input.Evidence is not { Count: > 0 }
            || !await ValidFiles(actor, input.Evidence, ct))
        {
            return Fail<ContractActionResult>("MSG120");
        }

        return await Execute(actor, id, "Review", input, context =>
        {
            var shipment = context.Contract.SellerOrders.SelectMany(x => x.Shipments)
                .FirstOrDefault(x => x.ShipmentId == input.ShipmentId);
            if (context.Contract.Status != "Active" || shipment?.ShippedAt == null
                || shipment.ContractMilestone?.ContractVersion?.VersionNo
                    != context.Contract.CurrentVersionNo
                || shipment.ContractMilestone.PaymentStatus == "Paid"
                || shipment.ContractMilestone.FulfillmentStatus == "Delivered"
                || context.Reviewers.Count == 0)
            {
                return "MSG131";
            }

            var ticket = context.Disputes.FirstOrDefault(x =>
                x.SellerOrderId == shipment.SellerOrderId
                && x.DisputeReason == "ContractDeliveryDiscrepancy" && OfftakeContractRules.OpenDispute(x));
            if (ticket is null)
            {
                ticket = new DisputeTicket
                {
                    B2bcontractId = id,
                    SubmittedByUserId = actor,
                    CreatedAt = DateTime.UtcNow,
                    DisputeReason = "ContractDeliveryDiscrepancy",
                    Description = input.Reason!.Trim(),
                };
                shipment.SellerOrder.DisputeTickets.Add(ticket);
            }

            ticket.TicketStatus = "UnderReview";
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

            return "MSG158";
        }, ct);
    }

    public Task<FeatureResult<ContractActionResult>> RequestReviewAsync(
        long actor,
        long id,
        ContractDiscrepancyResponseRequest input,
        CancellationToken ct
    ) =>
        Execute(
            actor,
            id,
            "Review",
            input,
            context =>
            {
                var ticket = context.Disputes.SingleOrDefault(x =>
                    x.DisputeTicketId == input.TicketId
                );
                if (
                    ticket == null
                    || !OfftakeContractRules.OpenDispute(ticket)
                    || context.Reviewers.Count == 0
                )
                    return "MSG131";
                if (
                    !context.History.Any(x =>
                        x.Action == "Discrepancy"
                        && x.NewValue != null
                        && x.NewValue.Contains(
                            "\"TicketId\":" + input.TicketId + ",",
                            StringComparison.Ordinal
                        )
                    )
                )
                    return "MSG131";
                ticket.TicketStatus = "UnderReview";
                return "MSG158";
            },
            ct
        );

    public async Task<FeatureResult<ContractActionResult>> RequestTerminationAsync(
        long actor, long id, TerminateContractRequest input, CancellationToken ct)
    {
        var kind = input.RequestKind ?? "Violation";
        if (kind is not ("Agreement" or "Violation")
            || !OfftakeContractRules.Text(input.Reason, 500)
            || (kind == "Agreement" && !OfftakeContractRules.Text(input.SettlementProposal, 2000))
            || (kind == "Violation" && input.Evidence?.Count != 1))
        {
            return Fail<ContractActionResult>("MSG02");
        }
        if (input.Evidence is { Count: > 0 } && !await ValidFiles(actor, input.Evidence, ct))
        {
            return Fail<ContractActionResult>("MSG120");
        }
        return await Execute(actor, id, "Termination", input, context =>
        {
            var contract = context.Contract;
            var current = contract.ContractTerminationRequest;
            if (!OfftakeTermination.Eligible(contract) || OfftakeTermination.IsOpen(current)
                || (kind == "Violation" && context.Reviewers.Count == 0))
            {
                return "MSG131";
            }
            var proposedRefund = input.RefundAmount ?? 0;
            if (proposedRefund < 0 || decimal.Truncate(proposedRefund) != proposedRefund
                || (kind == "Violation" && proposedRefund > 0)
                || proposedRefund > OfftakeTermination.Refundable(contract))
            {
                return "MSG120";
            }
            var request = new ContractTerminationRequest();
            request.RequestedByUserId = actor;
            request.Reason = input.Reason!.Trim();
            request.RequestKind = kind;
            request.SettlementProposal = input.SettlementProposal?.Trim();
            request.EvidenceUrl = input.Evidence?.FirstOrDefault();
            request.RequestedAt = DateTime.UtcNow;
            request.RequestStatus = kind == "Violation" ? "PendingReview" : "Pending";
            request.SettlementAmount = kind == "Agreement" ? proposedRefund : null;
            request.ResolvedAt = null;
            request.DecisionReason = null;
            contract.ContractTerminationRequest = request;
            return "MSG107";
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
        if (context is not null) ApplyCompletion(context, actor, now);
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
                        or "MSG151"
                        or "MSG152"
                        or "MSG153"
                        or "MSG154"
                        or "MSG155"
                        or "MSG158"
                        or "MSG-OC-01"
                        or "MSG-OC-08"
                        or "MSG160"
                        or "MSG161"
                    )
                )
                {
                    var field = (action, code) switch
                    {
                        ("Confirm" or "Amend", "MSG-OC-12") => "depositAmount",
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
                Queue(context, action, code, input.RequestKey, false, input.Reason);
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
        if (action == "Review" || (action == "Termination"
            && contract.ContractTerminationRequest?.RequestKind == "Violation"))
        {
            recipients.AddRange(context.Reviewers.Select(x => x.UserId));
        }
        if (action == "TerminationDecision")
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
            contract.DepositAmount,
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
            proposedChanges = contract.Status == "Rejected" ? null : proposedChanges,
            versionHasFarmerDeposit = version.FarmerProposedDeposit.HasValue
                && version.DepositReturnReason is null,
            canConfirmTerms = !OfftakeContractRules.Expired(version, DateTime.UtcNow)
                && OfftakeContractRules.CanConfirmProposal(
                version,
                contract.FarmerProfile.UserId
            ),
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
                .Select(x => new
                {
                    id = x.ShipmentId,
                    x.SellerOrderId,
                    x.ContractMilestoneId,
                    x.ShipmentStatus,
                    x.ShippedAt,
                    x.ReceivedAt,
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
                }),
            disputes = context.Disputes.Select(x => new
            {
                id = x.DisputeTicketId,
                x.SellerOrderId,
                x.DisputeReason,
                x.Description,
                x.TicketStatus,
                x.ResolutionNotes,
                x.RefundAmount,
                x.ResolvedAt,
                evidence = x.DisputeEvidences.Select(e => new
                {
                    e.DisputeEvidenceId,
                    e.SubmittedByUserId,
                    e.Description,
                    e.FileUrl,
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
                .ContractMilestones.SelectMany(x => x.Invoices)
                .Select(x => new
                {
                    x.InvoiceNumber,
                    x.InvoiceStatus,
                    x.TotalAmount,
                    x.IssuedAt,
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
