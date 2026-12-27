using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Validators.Checkout;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// UC-RC-09 Place and Manage Pre-Order: show a product's campaign (MSG205 / MSG207), quote a
/// pre-order with the Goship delivery fee, place it as a separate PreOrder order paid in full
/// through SePay (BR-PRE-06), list the customer's pre-orders and cancel one under BR-PRE-05.
/// </summary>
public sealed class RetailPreOrderService(
    IPreOrderRepository repository,
    IUseCaseUnitOfWork unitOfWork,
    IActorContext actor,
    TimeProvider clock,
    CheckoutPolicy policy,
    IAddressCatalog addressCatalog,
    IShippingRateProvider shippingRates,
    IOrderFeeService? fees = null) : IRetailPreOrderService
{
    public const string QuoteKind = "PreOrder";

    private const string CancellationPolicy =
        "Hoàn 100% nếu hủy trước hết ngày chốt đặt; "
        + "hoàn 90% nếu hủy sau ngày chốt (10% bồi hoàn cho nông trại); "
        + "hoàn 100% nếu nông trại dời lịch giao hoặc đơn đã trễ khung giao; "
        + "không hủy được sau khi đơn đã được phân bổ hàng thu hoạch. "
        + "Phí giao hàng luôn được hoàn đủ khi hàng chưa gửi đi.";

    /// <summary>
    /// UC-MKT-02 Step 7 / UC-RC-09 Step 2: the product's current campaign, whether it can be
    /// pre-ordered now and the MSG205 badge; null when the product has no Upcoming, Active or
    /// Closed campaign.
    /// </summary>
    public async Task<UseCaseResult<PublicPreOrderCampaign?>> ForProductAsync(
        long productId,
        CancellationToken cancellationToken)
    {
        var campaign = await repository.LatestCampaignForProductAsync(productId, cancellationToken);
        if (campaign is null
            || !MarketplaceRules.IsPublicProduct(campaign.Product)
            || await repository.IsCategoryArchivedAsync(
                campaign.Product.CategoryId,
                cancellationToken))
        {
            return UseCaseResult<PublicPreOrderCampaign?>.Success(null);
        }
        var view = await ViewAsync(campaign, cancellationToken);
        return UseCaseResult<PublicPreOrderCampaign?>.Success(view);
    }

    /// <summary>The pre-order screen: same view, looked up by campaign; 404 when it is not shown to customers.</summary>
    public async Task<UseCaseResult<PublicPreOrderCampaign>> CampaignAsync(long campaignId,
        CancellationToken cancellationToken)
    {
        var campaign = await repository.CampaignForSaleAsync(campaignId, cancellationToken);
        if (campaign is null || campaign.Status is PreOrderRules.Draft || !MarketplaceRules.IsPublicProduct(campaign.Product))
        {
            return UseCaseResult<PublicPreOrderCampaign>.Failure("NOT_FOUND",
                "Không tìm thấy chiến dịch đặt trước.", "NotFound");
        }
        return UseCaseResult<PublicPreOrderCampaign>.Success(await ViewAsync(campaign, cancellationToken));
    }

    /// <summary>
    /// Step 3–7 (POST api/preorders/quotes): validates the address form, the campaign and the quantity (MSG206),
    /// asks Goship for the delivery fee (MSG117 / MSG-CO-02 / MSG-CO-05) and stores the summary for 5 minutes.
    /// Vouchers and reward points do not apply (BR-PRE-06).
    /// </summary>
    public async Task<UseCaseResult<PreOrderQuoteDto>> QuoteAsync(PreOrderQuoteRequest request,
        CancellationToken cancellationToken)
    {
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<PreOrderQuoteDto>();
        }
        var calculated = await CalculateAsync(request, null, cancellationToken);
        if (!calculated.IsSuccess)
        {
            return calculated;
        }
        var quote = calculated.Value!;
        var json = JsonSerializer.Serialize(quote);
        repository.AddQuote(new RetailCheckoutQuote
        {
            QuoteId = quote.Id, BuyerUserId = actor.UserId, AcceptedSnapshotJson = json,
            Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
            CreatedAt = clock.GetUtcNow().UtcDateTime, ExpiresAt = quote.ExpiresAt.UtcDateTime
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return calculated;
    }

    /// <summary>
    /// Step 8–9 (POST api/preorders): asks Goship again outside the transaction, then in a Serializable transaction
    /// returns the existing order for a repeated request (MSG119), refuses an expired quote (MSG-CO-04) or changed terms
    /// (MSG118), and creates the PreOrder order (PendingPayment, held until the payment deadline, GBR-16) with one
    /// seller order, one item and its campaign reservation.
    /// </summary>
    public async Task<UseCaseResult<OrderDto>> PlaceAsync(PlaceOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.Confirmed || request.QuoteId == Guid.Empty || !Guid.TryParseExact(request.RequestKey, "D", out _))
        {
            return UseCaseResult<OrderDto>.Failure("VALIDATION", "Cần xác nhận bản tóm tắt đặt trước hợp lệ.");
        }
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<OrderDto>();
        }
        // Goship is asked before the transaction so the external call never holds database locks.
        decimal? currentFee = null;
        if (await repository.ExistingOrderAsync(actor.UserId, request.RequestKey, request.QuoteId,
                cancellationToken) is null)
        {
            var stored = await repository.QuoteAsync(request.QuoteId, actor.UserId, cancellationToken);
            var accepted = stored is null ? null : Read(stored);
            if (accepted is not null && stored!.ExpiresAt > clock.GetUtcNow().UtcDateTime)
            {
                var requoted = await CalculateAsync(accepted.Input, null, cancellationToken);
                if (!requoted.IsSuccess)
                {
                    return Fail<OrderDto>(requoted.Error!);
                }
                if (requoted.Value!.DeliveryFee != accepted.DeliveryFee)
                {
                    return UseCaseResult<OrderDto>.Failure("MSG118",
                        "Phí giao hàng đã thay đổi. Hãy xem lại tổng tiền mới rồi xác nhận lại.", "Conflict");
                }
                currentFee = requoted.Value.DeliveryFee;
            }
        }
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        var existing = await repository.ExistingOrderAsync(actor.UserId, request.RequestKey, request.QuoteId,
            cancellationToken);
        if (existing is not null)
        {
            if (existing.RetailQuoteId != request.QuoteId)
            {
                return UseCaseResult<OrderDto>.Failure("IDEMPOTENCY_CONFLICT",
                    "Mã yêu cầu đã được dùng cho bản tóm tắt khác.", "Conflict");
            }
            return UseCaseResult<OrderDto>.Success(ToOrderDto(existing, true));
        }
        var quote = await repository.QuoteAsync(request.QuoteId, actor.UserId, cancellationToken);
        var acceptedQuote = quote is null ? null : Read(quote);
        if (acceptedQuote is null)
        {
            return UseCaseResult<OrderDto>.Failure("NOT_FOUND", "Không tìm thấy bản tóm tắt đặt trước.", "NotFound");
        }
        if (quote!.ExpiresAt <= clock.GetUtcNow().UtcDateTime || currentFee is null)
        {
            return UseCaseResult<OrderDto>.Failure("QUOTE_EXPIRED",
                "Bản tóm tắt đã hết hạn và đã được tính lại. Vui lòng xem lại trước khi đặt trước.", "Conflict");
        }
        // BR-CAP-01: hold the season until commit so two orders cannot take the same remaining quantity.
        await repository.LockCampaignSeasonAsync(acceptedQuote.Input.CampaignId, cancellationToken);
        var recalculated = await CalculateAsync(acceptedQuote.Input, currentFee, cancellationToken);
        if (!recalculated.IsSuccess)
        {
            return Fail<OrderDto>(recalculated.Error!);
        }
        var current = recalculated.Value!;
        if (current.UnitPrice != acceptedQuote.UnitPrice || current.Subtotal != acceptedQuote.Subtotal
            || current.Total != acceptedQuote.Total || current.DeliveryFrom != acceptedQuote.DeliveryFrom
            || current.DeliveryTo != acceptedQuote.DeliveryTo || current.FarmerId != acceptedQuote.FarmerId)
        {
            return UseCaseResult<OrderDto>.Failure("MSG118",
                "Giá, khung giao hoặc chính sách đã thay đổi. Hãy tính lại và xác nhận.", "Conflict");
        }
        var campaign = (await repository.CampaignForSaleAsync(acceptedQuote.Input.CampaignId, cancellationToken))!;
        var order = BuildOrder(campaign, current, request);
        repository.AddOrder(order);
        if (fees is not null)
        {
            await fees.ApplyAsync(order, clock.GetUtcNow().UtcDateTime, cancellationToken);
        }
        repository.AddAudit(new AuditLog
        {
            EntityType = "Order", Action = "RetailPreOrder", PerformedByUserId = actor.UserId,
            NewValue = JsonSerializer.Serialize(new
            {
                order.OrderCode, order.FinalAmount, campaign.PreOrderCampaignId, acceptedQuote.Input.Quantity
            }),
            OccurredAt = clock.GetUtcNow().UtcDateTime, TraceId = actor.TraceId
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return UseCaseResult<OrderDto>.Success(ToOrderDto(order));
    }

    /// <summary>The customer's pre-orders with the refund the Cancel action would give now (UC-RC-04 AF).</summary>
    public async Task<UseCaseResult<IReadOnlyList<MyPreOrderDto>>> MineAsync(CancellationToken cancellationToken)
    {
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<IReadOnlyList<MyPreOrderDto>>();
        }
        var orders = await repository.BuyerPreOrdersAsync(actor.UserId, cancellationToken);
        return UseCaseResult<IReadOnlyList<MyPreOrderDto>>.Success(orders.Select(ToMine).ToList());
    }

    /// <summary>
    /// Cancel Pre-order (MSG209 / MSG210): only while Awaiting Harvest and not allocated. Refund under BR-PRE-05 plus
    /// the whole delivery fee; the quantity goes back to the campaign; any 10% kept is the Farmer's compensation.
    /// ExpectedRefund (the amount shown in MSG209) must still be right, so a cut-off passing in between is noticed.
    /// </summary>
    public async Task<UseCaseResult<PreOrderCancelResult>> CancelAsync(long orderId, CancelPreOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.Confirmed)
        {
            return UseCaseResult<PreOrderCancelResult>.Failure("VALIDATION", "Cần xác nhận hủy đơn đặt trước.");
        }
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<PreOrderCancelResult>();
        }
        var order = await repository.BuyerPreOrderAsync(actor.UserId, orderId, cancellationToken);
        if (order is null)
        {
            return UseCaseResult<PreOrderCancelResult>.Failure("NOT_FOUND", "Không tìm thấy đơn đặt trước.",
                "NotFound");
        }
        var item = order.SellerOrders.SelectMany(x => x.OrderItems).FirstOrDefault(x => x.PreOrderReservation is not null);
        if (item?.PreOrderReservation is not { ReservationStatus: PreOrderRules.Confirmed } reservation
            || order.OrderStatus != PreOrderRules.AwaitingHarvest)
        {
            return UseCaseResult<PreOrderCancelResult>.Failure("CANCEL_NOT_ALLOWED",
                "Đơn đặt trước này không còn hủy được (chưa thanh toán, đã hủy hoặc đã được phân bổ hàng).", "Conflict");
        }
        var now = clock.GetUtcNow().UtcDateTime;
        var percent = PreOrderRules.RefundPercent(reservation.PreOrderCampaign, order.OrderDate,
            PreOrderRules.VietnamToday(clock.GetUtcNow()));
        var (refund, compensation) = PreOrderRules.RefundAmounts(order, percent);
        if (request.ExpectedRefund is decimal expected && expected != refund)
        {
            return UseCaseResult<PreOrderCancelResult>.Failure("REFUND_CHANGED",
                $"Số tiền hoàn đã thay đổi thành {PreOrderRules.Vnd(refund)} ({percent}%). Vui lòng xem lại trước khi hủy.", "Conflict");
        }
        var account = await repository.RefundAccountAsync(actor.UserId, cancellationToken);
        // A part kept for this pre-order goes back to the campaign's hold.
        PreOrderAllocation.Unreserve(item, reservation.PreOrderCampaign, now);
        PreOrderCancellation.Cancel(order, refund, $"Khách hủy đơn đặt trước, hoàn {percent}% tiền hàng và phí giao",
            "preorder-cancel", actor.UserId, account, now);
        if (fees is not null)
        {
            foreach (var seller in order.SellerOrders)
            {
                await fees.ReverseCancelledAsync(seller.SellerOrderId, cancellationToken);
            }
        }
        var campaign = reservation.PreOrderCampaign;
        // UC-FIN-04: the compensation kept is recorded for the Farmer's proceeds of this campaign.
        repository.AddAudit(new AuditLog
        {
            EntityType = "Order", EntityId = order.OrderId, Action = "PreOrderCancel",
            OldValue = PreOrderRules.AwaitingHarvest, NewValue = JsonSerializer.Serialize(new
            {
                order.OrderCode, Percent = percent, Refund = refund, Compensation = compensation,
                campaign.PreOrderCampaignId, FarmerProfileId = campaign.Product.FarmerProfileId
            }),
            PerformedByUserId = actor.UserId, OccurredAt = now, TraceId = actor.TraceId
        });
        var content = $"MSG210: Đã hủy đơn đặt trước {order.OrderCode}. Yêu cầu hoàn {PreOrderRules.Vnd(refund)} đã được gửi tới tài khoản nhận hoàn của bạn.";
        foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đơn đặt trước đã hủy", content, "Order",
                     order.OrderId, now, $"preorder-cancel:{order.OrderId}"))
        {
            repository.AddNotification(notice);
        }
        repository.AddNotification(new Notification
        {
            UserId = campaign.Product.FarmerProfile.UserId, Title = "Khách hủy đơn đặt trước",
            Content = $"Khách hàng đã hủy đơn đặt trước {order.OrderCode} ({reservation.Quantity:0.###} {item.UnitSnapshot}) "
                + $"của chiến dịch {campaign.CampaignName}. Bồi hoàn cho nông trại: {PreOrderRules.Vnd(compensation)}.",
            NotificationType = PreOrderCancellation.InAppType, DeliveryChannel = "InApp", DeliveryStatus = "Sent",
            SentAt = now, RelatedRecordType = "PreOrderCampaign", RelatedRecordId = campaign.PreOrderCampaignId,
            PayloadJson = $"preorder-cancel-farmer:{order.OrderId}"
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return UseCaseResult<PreOrderCancelResult>.Success(new PreOrderCancelResult(
            account is null ? content + " Bạn chưa có tài khoản nhận hoàn mặc định, vui lòng cập nhật để nhận tiền."
                : content, order.OrderId, refund, percent, compensation));
    }

    /// <summary>
    /// The customer's choice on a late pre-order (from the day after Giao đến) or on the farm's late-delivery proposal
    /// (within 24 hours): Wait (proposal only: the whole quantity ships once, by the promised day), Partial (the part
    /// kept ships now, shortfall refunded 100%) or Cancel (100% refund including delivery fee). The Farmer is notified.
    /// </summary>
    public async Task<UseCaseResult<PreOrderCancelResult>> ReplyProposalAsync(long orderId,
        PreOrderProposalReplyRequest request, CancellationToken cancellationToken)
    {
        var choice = request.Choice?.Trim();
        if (choice is not (PreOrderRules.ProposalWait or PreOrderRules.ProposalPartial or PreOrderRules.ProposalCancel))
        {
            return UseCaseResult<PreOrderCancelResult>.Failure("VALIDATION",
                "Hãy chọn chờ đủ hàng, nhận phần đã có hoặc hủy đơn.");
        }
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<PreOrderCancelResult>();
        }
        var order = await repository.BuyerPreOrderAsync(actor.UserId, orderId, cancellationToken);
        if (order is null)
        {
            return UseCaseResult<PreOrderCancelResult>.Failure("NOT_FOUND", "Không tìm thấy đơn đặt trước.", "NotFound");
        }
        var item = PreOrderProposal.Item(order);
        var reservation = item.PreOrderReservation!;
        var now = clock.GetUtcNow().UtcDateTime;
        var campaign = reservation.PreOrderCampaign;
        var today = PreOrderRules.VietnamToday(clock.GetUtcNow());
        var proposalOpen = reservation.ProposalDecision == PreOrderRules.ProposalPending
            && now <= PreOrderProposal.ReplyBy(reservation);
        var kept = PreOrderAllocation.Allocated(item);
        if (order.OrderStatus != PreOrderRules.AwaitingHarvest
            || !proposalOpen && !PreOrderRules.IsLate(campaign, today)
            || choice == PreOrderRules.ProposalWait && !proposalOpen
            || choice == PreOrderRules.ProposalPartial && kept <= 0)
        {
            return UseCaseResult<PreOrderCancelResult>.Failure("PROPOSAL_CLOSED",
                "Lựa chọn này không còn áp dụng cho đơn (đơn chưa trễ, đã được xử lý, chưa có hàng giữ hoặc đề xuất đã hết hạn). Vui lòng tải lại trang.",
                "Conflict");
        }
        var unit = item.UnitSnapshot;
        var ordered = item.Quantity;
        decimal refund = 0;
        string content;
        string farmerContent;
        var old = reservation.ProposalDecision ?? "Late";
        reservation.ProposalDecision = choice;
        reservation.ProposalDecidedAt = now;
        if (choice == PreOrderRules.ProposalWait)
        {
            content = $"Bạn đã chọn chờ: đơn đặt trước {order.OrderCode} sẽ được giao đủ {ordered:0.###} {unit} một lần, "
                + $"dự kiến trước ngày {reservation.ProposedDeliveryDate:dd/MM/yyyy}. Nếu đến ngày đó vẫn chưa đủ hàng, "
                + (kept > 0 ? $"bạn sẽ nhận {kept:0.###} {unit} đã giữ và được hoàn tiền phần thiếu." : "đơn sẽ được hủy và hoàn 100%.");
            farmerContent = $"Khách đồng ý chờ đơn {order.OrderCode}: giao đủ {ordered:0.###} {unit} trước ngày {reservation.ProposedDeliveryDate:dd/MM/yyyy}.";
        }
        else
        {
            var account = await repository.RefundAccountAsync(order.BuyerUserId, cancellationToken);
            if (choice == PreOrderRules.ProposalPartial)
            {
                refund = PreOrderProposal.ServeKept(order, item, account, actor.UserId, now,
                    "Khách nhận phần đã thu hoạch của đơn đặt trước, hoàn tiền phần thiếu");
                content = $"Đơn đặt trước {order.OrderCode} sẽ được giao {kept:0.###} {unit} ngay. Phần thiếu được hoàn {PreOrderRules.Vnd(refund)}.";
                farmerContent = $"Khách nhận {kept:0.###}/{ordered:0.###} {unit} của đơn {order.OrderCode}; đơn đã sang Xử lý đơn hàng (Sẵn sàng giao).";
            }
            else
            {
                PreOrderAllocation.Unreserve(item, campaign, now);
                refund = order.FinalAmount;
                PreOrderCancellation.Cancel(order, refund, "Khách hủy đơn đặt trước vì nông trại giao trễ, hoàn 100%",
                    "preorder-cancel", actor.UserId, account, now);
                if (fees is not null)
                {
                    foreach (var seller in order.SellerOrders)
                    {
                        await fees.ReverseCancelledAsync(seller.SellerOrderId, cancellationToken);
                    }
                }
                content = $"Đã hủy đơn đặt trước {order.OrderCode} và hoàn {PreOrderRules.Vnd(refund)} (100%, gồm phí giao).";
                farmerContent = $"Khách hủy đơn {order.OrderCode} vì giao trễ; {kept:0.###} {unit} đã giữ được trả lại kho đặt trước.";
            }
            if (account is null)
            {
                content += " Bạn chưa có tài khoản nhận hoàn mặc định, vui lòng cập nhật để nhận tiền.";
            }
        }
        foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đã ghi nhận lựa chọn đơn đặt trước",
                     content, "PreOrder", order.OrderId, now, $"preorder-proposal-reply:{order.OrderId}"))
        {
            repository.AddNotification(notice);
        }
        repository.AddNotification(new Notification
        {
            UserId = campaign.Product.FarmerProfile.UserId, Title = "Khách đã chọn cách xử lý đơn đặt trước trễ",
            Content = farmerContent, NotificationType = PreOrderCancellation.InAppType, DeliveryChannel = "InApp",
            DeliveryStatus = "Sent", SentAt = now, RelatedRecordType = "PreOrderCampaign",
            RelatedRecordId = campaign.PreOrderCampaignId, PayloadJson = $"preorder-proposal-farmer:{order.OrderId}"
        });
        repository.AddAudit(new AuditLog
        {
            EntityType = "Order", EntityId = order.OrderId, Action = "PreOrderProposalReply",
            OldValue = old, NewValue = choice, PerformedByUserId = actor.UserId,
            OccurredAt = now, TraceId = actor.TraceId
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return UseCaseResult<PreOrderCancelResult>.Success(new PreOrderCancelResult(content, order.OrderId, refund,
            choice == PreOrderRules.ProposalCancel ? 100 : 0, 0));
    }

    // ---------- calculation ----------

    /// <summary>
    /// Validation and price of a pre-order. Order of checks: address form (CheckoutValidator), campaign sellable and
    /// Active today (MSG207), product out of stock, quantity within the remaining quantity, the season capacity and
    /// the per-customer maximum (MSG206), address catalogue, Goship fee (or the fee accepted before the transaction).
    /// </summary>
    private async Task<UseCaseResult<PreOrderQuoteDto>> CalculateAsync(PreOrderQuoteRequest request,
        decimal? fixedFee, CancellationToken cancellationToken)
    {
        var form = new CheckoutRequest(request.Address, request.DeliveryMethod, "SePay", null, 0, request.Notes);
        var validation = await new CheckoutValidator().ValidateAsync(form, cancellationToken);
        var fields = validation.Errors.GroupBy(x => x.PropertyName)
            .ToDictionary(x => x.Key, x => x.Select(error => error.ErrorMessage).ToArray());
        if (request.Quantity < 1 || request.Quantity != decimal.Truncate(request.Quantity))
        {
            fields["Quantity"] = ["Số lượng phải là số nguyên từ 1 trở lên."];
        }
        if (fields.Count > 0)
        {
            return UseCaseResult<PreOrderQuoteDto>.Validation(fields);
        }
        var campaign = await repository.CampaignForSaleAsync(request.CampaignId, cancellationToken);
        if (campaign is null || campaign.Status == PreOrderRules.Draft)
        {
            return UseCaseResult<PreOrderQuoteDto>.Failure("NOT_FOUND", "Không tìm thấy chiến dịch đặt trước.",
                "NotFound");
        }
        var now = clock.GetUtcNow();
        var today = PreOrderRules.VietnamToday(now);
        var product = campaign.Product;
        if (PreOrderRules.EffectiveStatus(campaign, today) != PreOrderRules.Active || !MarketplaceRules.IsPublicProduct(product)
            || await repository.IsCategoryArchivedAsync(product.CategoryId, cancellationToken))
        {
            return Msg207<PreOrderQuoteDto>();
        }
        if (await repository.AvailableStockAsync(product.ProductId, today, cancellationToken) > 0)
        {
            return UseCaseResult<PreOrderQuoteDto>.Failure("PRODUCT_IN_STOCK",
                "Sản phẩm đang có hàng sẵn. Vui lòng thêm vào giỏ hàng để mua ngay.", "Conflict");
        }
        var allowed = await AllowedQuantityAsync(campaign, cancellationToken);
        if (allowed <= 0)
        {
            return Msg207<PreOrderQuoteDto>();
        }
        if (request.Quantity > allowed)
        {
            var message = $"MSG206: Bạn chỉ có thể đặt trước tối đa {allowed:0.###} {product.Unit} sản phẩm này.";
            return new UseCaseResult<PreOrderQuoteDto>(default, new Error("MSG206", message, "Validation",
                new Dictionary<string, string[]> { ["Quantity"] = [message] }));
        }
        var address = await addressCatalog.NormalizeAsync(request.Address, cancellationToken);
        if (address is null)
        {
            return UseCaseResult<PreOrderQuoteDto>.Failure("ADDRESS_INVALID",
                "Tỉnh/thành, quận/huyện hoặc phường/xã không hợp lệ. Vui lòng chọn lại địa chỉ.");
        }
        var input = request with { Address = address, Notes = string.IsNullOrWhiteSpace(request.Notes) ? null
            : request.Notes.Trim() };
        var subtotal = RetailPricing.Money(campaign.PreOrderPrice * request.Quantity);
        var farm = product.FarmerProfile;
        var fee = fixedFee;
        if (fee is null)
        {
            var pickup = farm.HasPickupAddress
                ? new ShippingPickup(farm.PickupProvinceCode!, farm.PickupDistrictCode!, farm.PickupWardCode) : null;
            if (!shippingRates.HasPickupAddress(farm.FarmerProfileId, pickup))
            {
                return UseCaseResult<PreOrderQuoteDto>.Failure("PICKUP_ADDRESS_MISSING",
                    $"Nông trại {farm.FarmName} chưa cài đặt địa chỉ lấy hàng nên chưa tính được phí giao hàng. Vui lòng quay lại sau.");
            }
            var rate = await shippingRates.GetRateAsync(new ShippingRateRequest(farm.FarmerProfileId, address,
                [new ShippingPackageLine(product.Unit, request.Quantity)], subtotal, input.DeliveryMethod, pickup),
                cancellationToken);
            if (rate is null)
            {
                return UseCaseResult<PreOrderQuoteDto>.Failure("SHIPPING_RATE_UNAVAILABLE",
                    "Hiện chưa tính được phí giao hàng. Vui lòng thử lại."); // MSG-CO-02
            }
            if (!rate.IsSupported || rate.Fee is null)
            {
                return UseCaseResult<PreOrderQuoteDto>.Failure("MSG117",
                    "Địa chỉ giao hàng này chưa có dịch vụ vận chuyển. Vui lòng chọn hoặc nhập địa chỉ khác.");
            }
            fee = rate.Fee.Value;
        }
        return UseCaseResult<PreOrderQuoteDto>.Success(new PreOrderQuoteDto(Guid.NewGuid(), QuoteKind, input,
            farm.FarmerProfileId, farm.FarmName, product.ProductName, product.Unit, campaign.PreOrderPrice, subtotal,
            fee.Value, subtotal + fee.Value, campaign.DeliveryFrom, campaign.DeliveryTo,
            PreOrderRules.CutOffDay(campaign), now.AddMinutes(policy.QuoteMinutes), CancellationPolicy));
    }

    /// <summary>
    /// BR-PRE-02: the most the customer may still pre-order — the campaign's remaining quantity, the season capacity
    /// left for this campaign's sales and the per-customer maximum minus what the customer already holds.
    /// </summary>
    private async Task<decimal> AllowedQuantityAsync(PreOrderCampaign campaign, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var allowed = PreOrderRules.Remaining(campaign, now);
        var season = campaign.CropSeason;
        // BR-CAP-01: the part of the season reserved for this campaign belongs to it.
        var seasonLeft = SeasonCapacity.CampaignAvailable(season,
            await repository.OfftakeCommitmentsAsync(season.CropSeasonId, cancellationToken),
            await repository.SeasonCampaignsAsync(season.CropSeasonId, cancellationToken), campaign, now);
        if (seasonLeft is null
            || !OfftakeContractRules.TryConvertQuantity(seasonLeft.Value, season.YieldUnit, campaign.Product.Unit,
                out var seasonLeftInUnit))
        {
            return 0;
        }
        allowed = Math.Min(allowed, decimal.Round(seasonLeftInUnit, 3, MidpointRounding.ToZero));
        if (campaign.MaxPerCustomer is decimal max)
        {
            var mine = await repository.CustomerOpenQuantityAsync(actor.UserId, campaign.PreOrderCampaignId, now,
                cancellationToken);
            allowed = Math.Min(allowed, max - mine);
        }
        return Math.Max(0, allowed);
    }

    private Order BuildOrder(PreOrderCampaign campaign, PreOrderQuoteDto quote, PlaceOrderRequest request)
    {
        var now = clock.GetUtcNow();
        var address = quote.Input.Address;
        var product = campaign.Product;
        var order = new Order
        {
            BuyerUserId = actor.UserId, OrderCode = $"RC-{Guid.NewGuid():N}", OrderType = PreOrderRules.OrderType,
            IsPreOrder = true, OrderDate = now.UtcDateTime,
            ExpectedDeliveryDate = campaign.DeliveryTo is DateOnly to ? PreOrderRules.AsDateTime(to) : null,
            ShippingAddress = $"{address.Detail}, {address.Ward}, {address.District}, {address.Province}",
            RecipientNameSnapshot = address.RecipientName, RecipientPhoneSnapshot = address.Phone,
            ProvinceCodeSnapshot = address.ProvinceCode, ProvinceNameSnapshot = address.Province,
            DistrictCodeSnapshot = address.DistrictCode, DistrictNameSnapshot = address.District,
            WardCodeSnapshot = address.WardCode, WardNameSnapshot = address.Ward, AddressDetailSnapshot = address.Detail,
            AddressCatalogVersionSnapshot = address.CatalogVersion,
            TotalAmount = quote.Subtotal, DeliveryFee = quote.DeliveryFee, DiscountAmount = 0,
            FinalAmount = quote.Total, VoucherDiscount = 0, PointDiscount = 0, RedeemedPoints = 0,
            OrderStatus = "PendingPayment",
            ReservationExpiresAt = now.AddMinutes(policy.ReservationMinutes).UtcDateTime,
            RetailQuoteId = request.QuoteId, CheckoutRequestKey = request.RequestKey,
            CheckoutCommittedAt = now.UtcDateTime, DeliveryMethod = quote.Input.DeliveryMethod,
            PaymentMethod = "SePay", OrderNotes = quote.Input.Notes
        };
        FinancePaymentRules.AddSePayRequest(order);
        var seller = new SellerOrder
        {
            FarmerProfileId = quote.FarmerId, SellerNameSnapshot = quote.FarmName,
            SellerOrderCode = $"{order.OrderCode}-1", Subtotal = quote.Subtotal, DiscountShare = 0,
            DeliveryFee = quote.DeliveryFee, FinalAmount = quote.Total, Status = "PendingPayment"
        };
        order.SellerOrders.Add(seller);
        var item = new OrderItem
        {
            ProductId = product.ProductId, PreOrderCampaignId = campaign.PreOrderCampaignId,
            ProductNameSnapshot = product.ProductName, Quantity = quote.Input.Quantity,
            UnitPriceSnapshot = quote.UnitPrice, UnitSnapshot = product.Unit, SubTotal = quote.Subtotal,
            ItemStatus = PreOrderRules.ItemPreOrdered
        };
        seller.OrderItems.Add(item);
        item.PreOrderReservation = new PreOrderReservation
        {
            PreOrderCampaign = campaign, Quantity = quote.Input.Quantity, ReservationStatus = PreOrderRules.Reserved,
            ExpiresAt = order.ReservationExpiresAt!.Value, CreatedAt = now.UtcDateTime,
            PriceSnapshot = quote.UnitPrice, DepositPercentageSnapshot = 100, UnitSnapshot = product.Unit,
            EstimatedHarvestDateSnapshot = campaign.CropSeason.EstimatedHarvestDate,
            RequestKey = $"preorder:{request.RequestKey}"
        };
        return order;
    }

    // ---------- mapping ----------

    private async Task<PublicPreOrderCampaign> ViewAsync(
        PreOrderCampaign campaign,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = PreOrderRules.VietnamToday(now);
        var status = PreOrderRules.EffectiveStatus(campaign, today);
        var remaining = PreOrderRules.Remaining(campaign, now.UtcDateTime);
        var stock = await repository.AvailableStockAsync(
            campaign.ProductId,
            today,
            cancellationToken);
        var inStock = stock > 0;
        var canPreOrder = status == PreOrderRules.Active && remaining > 0 && !inStock;
        var cutOffDay = PreOrderRules.CutOffDay(campaign);
        var badge = "MSG205: Đặt trước"
            + $" · Dự kiến giao {campaign.DeliveryFrom:dd/MM/yyyy}"
            + $" - {campaign.DeliveryTo:dd/MM/yyyy}"
            + $" · Đặt trước hạn {cutOffDay:dd/MM/yyyy}";
        string? message = status switch
        {
            PreOrderRules.Upcoming =>
                $"Chiến dịch mở nhận đặt trước từ {PreOrderRules.StartDay(campaign):dd/MM/yyyy}.",
            PreOrderRules.Active when remaining <= 0 =>
                "MSG207: Chiến dịch đã đủ số lượng, tạm ngừng nhận đặt trước mới.",
            PreOrderRules.Active => null,
            _ => "MSG207: Chiến dịch đã đóng nhận đặt trước mới. "
                + "Các đơn đặt trước hiện có được giữ nguyên."
        };
        var product = campaign.Product;
        var imageUrl = product.ProductImages
            .OrderByDescending(x => x.IsPrimary)
            .FirstOrDefault()?.ImageUrl;
        return new PublicPreOrderCampaign(
            campaign.PreOrderCampaignId,
            campaign.CampaignName,
            campaign.ProductId,
            product.ProductName,
            product.Unit,
            product.FarmerProfile.FarmName,
            imageUrl,
            campaign.CropSeason.SeasonName,
            status,
            canPreOrder,
            inStock,
            campaign.PreOrderPrice,
            remaining,
            campaign.MaxPerCustomer,
            cutOffDay,
            campaign.DeliveryFrom,
            campaign.DeliveryTo,
            campaign.RescheduledAt.HasValue,
            badge,
            message);
    }

    private MyPreOrderDto ToMine(Order order)
    {
        var item = order.SellerOrders.SelectMany(x => x.OrderItems).First(x => x.PreOrderReservation is not null);
        var reservation = item.PreOrderReservation!;
        var campaign = reservation.PreOrderCampaign;
        var today = PreOrderRules.VietnamToday(clock.GetUtcNow());
        var waiting = order.OrderStatus == PreOrderRules.AwaitingHarvest
            && reservation.ReservationStatus == PreOrderRules.Confirmed;
        var lateChoice = waiting && PreOrderRules.IsLate(campaign, today);
        var proposalOpen = waiting && reservation.ProposalDecision == PreOrderRules.ProposalPending
            && reservation.ProposedAt is not null
            && clock.GetUtcNow().UtcDateTime <= PreOrderProposal.ReplyBy(reservation);
        // Late or with an open proposal the customer uses the late choices instead of the ordinary Cancel button.
        var canCancel = waiting && !lateChoice && !proposalOpen;
        var percent = PreOrderRules.RefundPercent(campaign, order.OrderDate, today);
        var refund = canCancel ? PreOrderRules.RefundAmounts(order, percent).Refund : 0;
        return new MyPreOrderDto(order.OrderId, order.OrderCode, order.OrderStatus, campaign.PreOrderCampaignId,
            campaign.CampaignName, item.ProductNameSnapshot ?? campaign.Product.ProductName, item.UnitSnapshot,
            item.Quantity, item.UnitPriceSnapshot, order.DeliveryFee, order.FinalAmount,
            DateTime.SpecifyKind(order.OrderDate, DateTimeKind.Utc), PreOrderRules.CutOffDay(campaign),
            campaign.DeliveryFrom, campaign.DeliveryTo,
            campaign.RescheduledAt.HasValue && campaign.RescheduledAt > order.OrderDate, campaign.RescheduleReason,
            order.OrderStatus == PreOrderRules.AwaitingHarvest && campaign.DeliveryTo is DateOnly to && today > to,
            canCancel, canCancel ? percent : 0, refund,
            order.OrderStatus == "PendingPayment" && order.ReservationExpiresAt is DateTime expires
                ? new DateTimeOffset(DateTime.SpecifyKind(expires, DateTimeKind.Utc)) : null,
            reservation.ProposalDecision is null || reservation.ProposedDeliveryDate is null || reservation.ProposedAt is null
                ? null
                : new MyPreOrderProposal(reservation.ProposedQuantity ?? PreOrderAllocation.Allocated(item),
                    reservation.Quantity,
                    reservation.ProposedDeliveryDate.Value, reservation.ProposalNote, reservation.ProposalDecision,
                    DateTime.SpecifyKind(PreOrderProposal.ReplyBy(reservation), DateTimeKind.Utc),
                    order.OrderStatus == PreOrderRules.AwaitingHarvest ? PreOrderProposal.PartialRefund(item) : 0),
            waiting ? PreOrderAllocation.Allocated(item) : 0, lateChoice || proposalOpen, PreOrderRules.HardDeadline(campaign),
            waiting ? PreOrderProposal.PartialRefund(item) : 0,
            order.SellerOrders.Select(x => x.CancelRequestStatus).FirstOrDefault(x => x is not null));
    }

    private static OrderDto ToOrderDto(Order order, bool duplicate = false) =>
        new(order.OrderId, order.OrderCode, order.OrderStatus, order.FinalAmount,
            new DateTimeOffset(DateTime.SpecifyKind(order.ReservationExpiresAt!.Value, DateTimeKind.Utc)),
            order.PaymentMethod!, null, duplicate,
            duplicate ? "MSG119: Yêu cầu đã được xử lý. Không tạo thêm đơn hoặc giữ hàng lần nữa."
                : "Đã tạo đơn đặt trước. Vui lòng chuyển khoản đúng tổng tiền trước hạn thanh toán.");

    private static PreOrderQuoteDto? Read(RetailCheckoutQuote stored)
    {
        try
        {
            var quote = JsonSerializer.Deserialize<PreOrderQuoteDto>(stored.AcceptedSnapshotJson);
            return quote is { Kind: QuoteKind, Input: not null } && quote.Input.CampaignId > 0 ? quote : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<bool> IsRetailCustomerAsync(CancellationToken cancellationToken)
    {
        var user = await repository.UserAsync(actor.UserId, cancellationToken);
        return user is not null && user.Role == "RetailCustomer" && user.Status == "Active"
            && !user.IsTemporarilyLocked(clock.GetUtcNow());
    }

    private static UseCaseResult<T> Msg207<T>() => UseCaseResult<T>.Failure("MSG207",
        "MSG207: Chiến dịch đã đóng nhận đặt trước mới. Các đơn đặt trước hiện có được giữ nguyên.", "Conflict");

    private static UseCaseResult<T> Fail<T>(Error error) => new(default, error);

    private static UseCaseResult<T> Denied<T>() => UseCaseResult<T>.Failure("FORBIDDEN",
        "Chỉ khách hàng bán lẻ có tài khoản hoạt động được đặt trước.", "Forbidden");
}
