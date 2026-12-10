using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// UC-FAR-05 Manage Pre-Order Campaign: list, create (Draft / open), edit, close early, reschedule the delivery once
/// and cancel a campaign with full refunds (BR-PRE-01, BR-PRE-02, BR-PRE-03, BR-PRE-05).
/// </summary>
public sealed class FarmerPreOrderCampaignService(
    IPreOrderRepository repository,
    IUseCaseUnitOfWork unitOfWork,
    IActorContext actor,
    TimeProvider clock,
    IOrderFeeService? fees = null)
{
    /// <summary>Filter of the Farmer list: allocated pre-orders whose customer asked to cancel.</summary>
    public const string CancelRequestedGroup = "CancelRequested";

    private const string Msg122 = "MSG122: Chiến dịch đã được thay đổi ở phiên khác. Vui lòng tải lại.";

    /// <summary>Step 3–6: products and crop seasons that can open a campaign, with the target each season still accepts.</summary>
    public async Task<UseCaseResult<PreOrderCampaignOptions>> OptionsAsync(CancellationToken cancellationToken)
    {
        var farm = await FarmerAsync(cancellationToken);
        if (farm is null)
        {
            return Denied<PreOrderCampaignOptions>();
        }
        var today = PreOrderRules.VietnamToday(clock.GetUtcNow());
        var products = await repository.FarmerProductsAsync(farm.FarmerProfileId, cancellationToken);
        var seasons = new List<PreOrderSeasonOption>();
        foreach (var season in (await repository.FarmerSeasonsAsync(farm.FarmerProfileId, cancellationToken))
                     .Where(x => PreOrderRules.EligibleSeasonStatus(x.Status) && x.EstimatedHarvestDate > today
                         && products.Any(p => p.ProductId == x.ProductId)))
        {
            var product = products.First(p => p.ProductId == season.ProductId);
            var capacity = await CapacityAsync(season, product.Unit, null, cancellationToken);
            if (capacity is not null)
            {
                seasons.Add(Option(season, capacity));
            }
        }
        var openProducts = new HashSet<long>();
        foreach (var product in products)
        {
            if (await repository.ProductHasOpenCampaignAsync(product.ProductId, null, cancellationToken))
            {
                openProducts.Add(product.ProductId);
            }
        }
        var productOptions = products.Where(p => seasons.Any(s => s.ProductId == p.ProductId))
            .Select(p => new PreOrderProductOption(p.ProductId, p.ProductName, p.Unit, p.BaseRetailPrice,
                openProducts.Contains(p.ProductId))).ToList();
        return UseCaseResult<PreOrderCampaignOptions>.Success(new PreOrderCampaignOptions(productOptions, seasons,
            productOptions.Count == 0 ? Msg200 : null));
    }

    /// <summary>Step 1–2: the farm's campaigns, newest first, 10 per page.</summary>
    public async Task<UseCaseResult<PreOrderCampaignPage>> ListAsync(PreOrderCampaignQuery query,
        CancellationToken cancellationToken)
    {
        var farm = await FarmerAsync(cancellationToken);
        if (farm is null)
        {
            return Denied<PreOrderCampaignPage>();
        }
        if (query.Page < 1 || query.PageSize is < 1 or > 50 || (query.Keyword?.Length ?? 0) > 255
            || PreOrderRules.FilterStatuses(query.Status) is null)
        {
            return UseCaseResult<PreOrderCampaignPage>.Failure("MSG120", "MSG120: Bộ lọc không hợp lệ.");
        }
        var (items, total) = await repository.SearchCampaignsAsync(farm.FarmerProfileId, query, cancellationToken);
        var paid = await repository.PaidPreOrderCountsAsync(items.Select(x => x.PreOrderCampaignId).ToList(),
            cancellationToken);
        return UseCaseResult<PreOrderCampaignPage>.Success(new PreOrderCampaignPage(
            items.Select(x => ToDto(x, paid.GetValueOrDefault(x.PreOrderCampaignId))).ToList(), total, query.Page,
            query.PageSize));
    }

    /// <summary>Farmer "Pre-orders" list: every pre-order of the farm across campaigns, filtered by status group,
    /// campaign and keyword (order code, customer, product), with a count per group.</summary>
    public async Task<UseCaseResult<FarmerPreOrderPage>> ListPreOrdersAsync(FarmerPreOrderQuery query,
        CancellationToken cancellationToken)
    {
        var farm = await FarmerAsync(cancellationToken);
        if (farm is null)
        {
            return Denied<FarmerPreOrderPage>();
        }
        if (query.Page < 1 || query.PageSize is < 1 or > 50 || (query.Keyword?.Length ?? 0) > 255
            || !string.IsNullOrEmpty(query.Group) && query.Group != CancelRequestedGroup
                && !PreOrderRules.OrderGroups.Contains(query.Group))
        {
            return UseCaseResult<FarmerPreOrderPage>.Failure("MSG120", "MSG120: Bộ lọc không hợp lệ.");
        }
        var orders = await repository.FarmerPreOrdersAsync(farm.FarmerProfileId, cancellationToken);
        var rows = new List<FarmerPreOrderRow>();
        foreach (var order in orders)
        {
            var seller = order.SellerOrders.FirstOrDefault(x => x.FarmerProfileId == farm.FarmerProfileId);
            var item = seller?.OrderItems.FirstOrDefault(x => x.PreOrderCampaignId != null);
            var campaign = item?.PreOrderReservation?.PreOrderCampaign ?? item?.PreOrderCampaign;
            if (seller is null || item is null || campaign is null)
            {
                continue;
            }
            var paidAt = order.PaymentTransactions.Where(FinancePaymentRules.IsCaptured).Select(x => x.PaidAt).Min();
            rows.Add(new FarmerPreOrderRow(order.OrderId, order.OrderCode, seller.SellerOrderId,
                seller.SellerOrderCode, campaign.PreOrderCampaignId, campaign.CampaignName,
                campaign.Product?.ProductName ?? item.ProductNameSnapshot ?? "", item.UnitSnapshot,
                order.BuyerUser?.FullName ?? "", item.Quantity, seller.FinalAmount, order.OrderDate, paidAt,
                seller.Status, PreOrderRules.OrderGroup(seller.Status), campaign.DeliveryFrom, campaign.DeliveryTo,
                CancelRequestStatus: seller.CancelRequestStatus));
        }
        // Earliest payment first (the order allocation serves them in), unpaid pre-orders after them by order time.
        rows = rows.OrderBy(x => x.PaidAt is null).ThenBy(x => x.PaidAt ?? x.OrderDate).ThenBy(x => x.OrderId).ToList();
        // Position by payment time among all paid pre-orders of the campaign, kept after earlier ones are served.
        var positions = rows.Where(x => x.PaidAt is not null).GroupBy(x => x.CampaignId)
            .SelectMany(g => g.Select((row, index) => (row.OrderId, Position: index + 1)))
            .ToDictionary(x => x.OrderId, x => x.Position);
        rows = rows.Select(x => x with
            {
                QueuePosition = x.Group == "AwaitingHarvest" && positions.TryGetValue(x.OrderId, out var p) ? p : null
            })
            .ToList();
        var keyword = query.Keyword?.Trim();
        var scoped = rows.Where(x => query.CampaignId is null || x.CampaignId == query.CampaignId)
            .Where(x => string.IsNullOrEmpty(keyword)
                || x.OrderCode.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || x.SellerOrderCode.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || x.CustomerName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || x.ProductName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || x.CampaignName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var counts = PreOrderRules.OrderGroups.ToDictionary(g => g, g => scoped.Count(x => x.Group == g));
        // Customer cancel requests waiting for the Farmer (allocated pre-orders): own tab, listed first.
        static bool Asked(FarmerPreOrderRow x) =>
            x.CancelRequestStatus == SellerOrder.CancelRequested && x.Group == "Processing";
        counts[CancelRequestedGroup] = scoped.Count(Asked);
        var filtered = scoped.Where(x => string.IsNullOrEmpty(query.Group)
                || (query.Group == CancelRequestedGroup ? Asked(x) : x.Group == query.Group))
            .OrderByDescending(Asked).ToList();
        var page = filtered.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList();
        return UseCaseResult<FarmerPreOrderPage>.Success(
            new FarmerPreOrderPage(page, filtered.Count, query.Page, query.PageSize, counts));
    }

    /// <summary>Campaign with its pre-orders (screen item 13).</summary>
    public async Task<UseCaseResult<PreOrderCampaignDetail>> GetAsync(long id, CancellationToken cancellationToken)
    {
        var farm = await FarmerAsync(cancellationToken);
        if (farm is null)
        {
            return Denied<PreOrderCampaignDetail>();
        }
        var campaign = await repository.FarmerCampaignAsync(farm.FarmerProfileId, id, cancellationToken);
        if (campaign is null)
        {
            return NotFound<PreOrderCampaignDetail>();
        }
        var orders = await repository.CampaignOrdersAsync(id, cancellationToken);
        var rows = orders.Select(order =>
        {
            var item = order.SellerOrders.SelectMany(x => x.OrderItems).First(x => x.PreOrderCampaignId == id);
            var paidAt = order.PaymentTransactions.Where(FinancePaymentRules.IsCaptured)
                .Select(x => x.PaidAt).Min();
            return new CampaignPreOrderRow(order.OrderId, order.OrderCode, order.BuyerUser.FullName, item.Quantity,
                order.FinalAmount, order.OrderDate, paidAt, order.OrderStatus,
                item.PreOrderReservation?.ReservationStatus ?? "");
        }).OrderBy(x => x.PaidAt is null).ThenBy(x => x.PaidAt ?? x.OrderDate).ThenBy(x => x.OrderId).ToList();
        return UseCaseResult<PreOrderCampaignDetail>.Success(new PreOrderCampaignDetail(
            ToDto(campaign, rows.Count(x => x.ReservationStatus == PreOrderRules.Confirmed)), rows));
    }

    /// <summary>
    /// Step 5–9 and the Edit alternative: validates BR-PRE-01 and BR-PRE-02 and saves the campaign as Draft (MSG196),
    /// Upcoming or Active (MSG197). An Active campaign can only change its name, raise its target within the season
    /// capacity (never below the committed quantity) and change the per-customer maximum (BR-PRE-03).
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> SaveAsync(long? id, PreOrderCampaignSaveRequest request,
        CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        var farm = await FarmerAsync(cancellationToken);
        if (farm is null)
        {
            return Denied<PreOrderActionResult>();
        }
        // BR-CAP-01: hold the season until commit while the target is checked against its capacity.
        await repository.LockSeasonAsync(request.CropSeasonId, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = PreOrderRules.VietnamToday(clock.GetUtcNow());
        PreOrderCampaign? campaign = null;
        if (id.HasValue)
        {
            campaign = await repository.FarmerCampaignAsync(farm.FarmerProfileId, id.Value, cancellationToken);
            if (campaign is null)
            {
                return NotFound<PreOrderActionResult>();
            }
            if (request.Version is not null && request.Version != Version(campaign))
            {
                return UseCaseResult<PreOrderActionResult>.Failure("MSG122", Msg122, "Conflict");
            }
            Sync(campaign, today, now);
            if (campaign.Status is not (PreOrderRules.Draft or PreOrderRules.Upcoming or PreOrderRules.Active))
            {
                return UseCaseResult<PreOrderActionResult>.Failure("CAMPAIGN_LOCKED",
                    "Chiến dịch ở trạng thái này không thể chỉnh sửa.", "Conflict");
            }
        }
        var selling = campaign?.Status == PreOrderRules.Active;
        if (selling && (request.ProductId != campaign!.ProductId || request.CropSeasonId != campaign.CropSeasonId
            || request.PreOrderPrice != campaign.PreOrderPrice
            || request.StartDate != PreOrderRules.StartDay(campaign)
            || request.CutOffDate != PreOrderRules.CutOffDay(campaign)
            || request.DeliveryFrom != campaign.DeliveryFrom || request.DeliveryTo != campaign.DeliveryTo))
        {
            return UseCaseResult<PreOrderActionResult>.Failure("CAMPAIGN_TERMS_LOCKED",
                "Chiến dịch đang nhận đặt trước: chỉ được đổi tên, tăng sản lượng mục tiêu và số lượng tối đa mỗi khách (BR-PRE-03).",
                "Conflict");
        }
        var products = await repository.FarmerProductsAsync(farm.FarmerProfileId, cancellationToken);
        var product = products.FirstOrDefault(x => x.ProductId == request.ProductId);
        var season = (await repository.FarmerSeasonsAsync(farm.FarmerProfileId, cancellationToken))
            .FirstOrDefault(x => x.CropSeasonId == request.CropSeasonId);
        if (product is null || season is null || season.ProductId != product.ProductId
            || !selling && (!PreOrderRules.EligibleSeasonStatus(season.Status) || season.EstimatedHarvestDate <= today))
        {
            return Field<PreOrderActionResult>("cropSeasonId", Msg200);
        }
        var errors = PreOrderRules.ValidateTerms(request.CampaignName, request.PreOrderPrice, request.TargetQuantity,
            request.MaxPerCustomer, request.StartDate, request.CutOffDate, season.EstimatedHarvestDate,
            request.DeliveryFrom, request.DeliveryTo, today, startLocked: selling);
        if (errors.Count > 0)
        {
            return UseCaseResult<PreOrderActionResult>.Validation(errors);
        }
        // BR-PRE-01: the customer pays in advance and carries the waiting and crop risk, so the pre-order price is never
        // above the product's current retail price (MSG212). A locked (Active) price is not checked again.
        if (!selling && PreOrderRules.PriceAboveRetail(request.PreOrderPrice, product.BaseRetailPrice))
        {
            return Field<PreOrderActionResult>("preOrderPrice",
                $"MSG212: Giá đặt trước không được cao hơn giá bán lẻ hiện tại ({PreOrderRules.Vnd(product.BaseRetailPrice)}/{product.Unit}).");
        }
        if (await repository.ProductHasOpenCampaignAsync(product.ProductId, campaign?.PreOrderCampaignId,
                cancellationToken)
            && (request.Open || campaign?.Status is PreOrderRules.Upcoming or PreOrderRules.Active))
        {
            return Field<PreOrderActionResult>("productId", Msg200);
        }
        var capacity = await CapacityAsync(season, product.Unit, campaign?.PreOrderCampaignId, cancellationToken);
        if (capacity is null)
        {
            return Field<PreOrderActionResult>("cropSeasonId", Msg200);
        }
        if (request.TargetQuantity > capacity.MaxTarget)
        {
            return Field<PreOrderActionResult>("targetQuantity",
                $"MSG198: Sản lượng mục tiêu vượt mức mùa vụ còn nhận được. Tối đa: {capacity.MaxTarget:0.###} {product.Unit}.");
        }
        if (campaign is not null)
        {
            var used = campaign.CommittedYield + PreOrderRules.Held(campaign, now);
            if (request.TargetQuantity < used || selling && request.TargetQuantity < campaign.TargetYield)
            {
                return Field<PreOrderActionResult>("targetQuantity",
                    $"Chiến dịch đang nhận đặt trước chỉ được tăng sản lượng mục tiêu và không thấp hơn {Math.Max(used, selling ? campaign.TargetYield : 0):0.###} {product.Unit} (BR-PRE-03).");
            }
        }
        var isNew = campaign is null;
        var before = campaign is null ? null : Snapshot(campaign);
        campaign ??= new PreOrderCampaign { CommittedYield = 0, Status = PreOrderRules.Draft, CreatedAt = now };
        campaign.CampaignName = request.CampaignName!.Trim();
        campaign.TargetYield = request.TargetQuantity;
        campaign.MaxPerCustomer = request.MaxPerCustomer;
        if (!selling)
        {
            campaign.ProductId = product.ProductId;
            campaign.CropSeasonId = season.CropSeasonId;
            campaign.PreOrderPrice = request.PreOrderPrice;
            campaign.DepositPercentage = 100;   // BR-PRE-06: paid in full.
            campaign.StartDate = PreOrderRules.AsDateTime(request.StartDate);
            campaign.EndDate = PreOrderRules.AsDateTime(request.CutOffDate);
            campaign.DeliveryFrom = request.DeliveryFrom;
            campaign.DeliveryTo = request.DeliveryTo;
            if (request.Open || campaign.Status != PreOrderRules.Draft)
            {
                campaign.Status = request.StartDate > today ? PreOrderRules.Upcoming : PreOrderRules.Active;
            }
        }
        campaign.UpdatedAt = now;
        if (isNew)
        {
            repository.AddCampaign(campaign);
            // Saved first so the audit row carries the new campaign id.
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        repository.AddAudit(Audit(campaign, isNew ? "PreOrderCampaignCreate" : "PreOrderCampaignUpdate", before,
            null, now));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (campaign.Product?.ProductId != product.ProductId)
        {
            campaign.Product = product;
        }
        if (campaign.CropSeason?.CropSeasonId != season.CropSeasonId)
        {
            campaign.CropSeason = season;
        }
        var message = campaign.Status == PreOrderRules.Draft
            ? "MSG196: Đã lưu bản nháp chiến dịch đặt trước. Chiến dịch chưa nhận đặt trước."
            : $"MSG197: Chiến dịch {campaign.CampaignName} mở nhận đặt trước từ {request.StartDate:dd/MM/yyyy} đến {request.CutOffDate:dd/MM/yyyy}.";
        return UseCaseResult<PreOrderActionResult>.Success(new PreOrderActionResult(message, ToDto(campaign, 0)));
    }

    /// <summary>Close early (MSG207): an Active campaign accepts no new pre-orders; existing ones keep their terms.</summary>
    public async Task<UseCaseResult<PreOrderActionResult>> CloseAsync(long id, PreOrderCampaignCloseRequest request,
        CancellationToken cancellationToken)
    {
        return await ChangeAsync(id, request.Version, (campaign, now, _) =>
        {
            if (campaign.Status != PreOrderRules.Active)
            {
                return Task.FromResult(ChangeOutcome.Fail("CAMPAIGN_NOT_ACTIVE",
                    "Chỉ đóng sớm được chiến dịch đang nhận đặt trước."));
            }
            campaign.Status = PreOrderRules.Closed;
            return Task.FromResult(new ChangeOutcome(
                "MSG207: Chiến dịch đã đóng nhận đặt trước. Các đơn đặt trước hiện có được giữ nguyên.", 0,
                "PreOrderCampaignClose", null));
        }, cancellationToken);
    }

    /// <summary>
    /// Reschedule the delivery once (MSG201 / MSG202): a later delivery-to day and a reason of at least 20 characters.
    /// Customers with a pending pre-order are notified and may then cancel with a full refund (BR-PRE-05).
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> RescheduleAsync(long id, PreOrderRescheduleRequest request,
        CancellationToken cancellationToken)
    {
        return await ChangeAsync(id, request.Version, async (campaign, now, today) =>
        {
            if (campaign.Status is not (PreOrderRules.Upcoming or PreOrderRules.Active or PreOrderRules.Closed))
            {
                return ChangeOutcome.Fail("CAMPAIGN_LOCKED", "Chiến dịch ở trạng thái này không thể đổi lịch giao.");
            }
            if (campaign.RescheduledAt.HasValue)
            {
                return ChangeOutcome.Fail("MSG202", "MSG202: Chiến dịch này đã đổi lịch giao một lần.");
            }
            var reason = request.Reason?.Trim() ?? "";
            if (reason.Length is < 20 or > 500)
            {
                return ChangeOutcome.Fail("VALIDATION", "Lý do đổi lịch gồm 20–500 ký tự.", "reason");
            }
            if (campaign.DeliveryTo is not DateOnly currentTo || request.DeliveryTo <= currentTo
                || request.DeliveryFrom > request.DeliveryTo
                || request.DeliveryFrom < campaign.CropSeason.EstimatedHarvestDate || request.DeliveryFrom < today)
            {
                return ChangeOutcome.Fail("MSG199",
                    "MSG199: Khung giao mới phải kết thúc sau khung hiện tại, bắt đầu từ ngày dự kiến thu hoạch và không ở quá khứ.",
                    "deliveryTo");
            }
            if (PreOrderRules.WindowDays(request.DeliveryFrom, request.DeliveryTo) > PreOrderRules.DeliveryWindowMaxDays)
            {
                return ChangeOutcome.Fail("VALIDATION",
                    $"Khung giao tối đa {PreOrderRules.DeliveryWindowMaxDays} ngày (ví dụ 08/12 – 10/12).", "deliveryTo");
            }
            campaign.DeliveryFrom = request.DeliveryFrom;
            campaign.DeliveryTo = request.DeliveryTo;
            campaign.RescheduledAt = now;
            campaign.RescheduleReason = reason;
            var orders = await repository.CampaignOrdersAsync(campaign.PreOrderCampaignId, cancellationToken);
            var notified = 0;
            foreach (var order in orders.Where(x => x.OrderStatus is PreOrderRules.AwaitingHarvest or "PendingPayment"))
            {
                // Order detail (UC-RC-04) shows the expected delivery date: keep it on the new window.
                order.ExpectedDeliveryDate = PreOrderRules.AsDateTime(request.DeliveryTo);
                notified++;
                var content = $"Đơn đặt trước {order.OrderCode} được dời lịch giao sang {request.DeliveryFrom:dd/MM/yyyy} - "
                    + $"{request.DeliveryTo:dd/MM/yyyy}. Lý do: {reason}. Bạn có thể tiếp tục chờ hoặc hủy đơn để được hoàn 100%.";
                foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đơn đặt trước được dời lịch giao",
                             content, "PreOrder", order.OrderId, now,
                             $"preorder-reschedule:{campaign.PreOrderCampaignId}:{order.OrderId}"))
                {
                    repository.AddNotification(notice);
                }
            }
            return new ChangeOutcome(
                $"MSG201: Đã dời lịch giao sang {request.DeliveryFrom:dd/MM/yyyy} - {request.DeliveryTo:dd/MM/yyyy}. "
                + "Khách hàng đã được thông báo và có thể hủy để được hoàn 100%.", notified, "PreOrderCampaignReschedule",
                reason);
        }, cancellationToken);
    }

    /// <summary>
    /// Cancel the campaign (MSG204): every unpaid pre-order is cancelled and released; every paid one is cancelled with
    /// a full refund request (goods and delivery fee) for Finance Staff, and the customers are notified (BR-PRE-05).
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> CancelAsync(long id, PreOrderCampaignCancelRequest request,
        CancellationToken cancellationToken)
    {
        return await ChangeAsync(id, request.Version, async (campaign, now, _) =>
        {
            if (campaign.Status is PreOrderRules.Fulfilling or PreOrderRules.Completed or PreOrderRules.Cancelled)
            {
                return ChangeOutcome.Fail("CAMPAIGN_LOCKED", "Chiến dịch đã giao hàng hoặc đã hủy, không thể hủy.");
            }
            var reason = request.Reason?.Trim() ?? "";
            if (reason.Length is < 20 or > 500)
            {
                return ChangeOutcome.Fail("VALIDATION", "Lý do hủy gồm 20–500 ký tự.", "reason");
            }
            var orders = await repository.CampaignOrdersAsync(campaign.PreOrderCampaignId, cancellationToken);
            if (orders.Any(x => x.OrderStatus is not (PreOrderRules.AwaitingHarvest or "PendingPayment" or "Cancelled")))
            {
                return ChangeOutcome.Fail("CAMPAIGN_LOCKED", "Đã có đơn đặt trước được phân bổ hàng, không thể hủy chiến dịch.");
            }
            campaign.Status = PreOrderRules.Cancelled;
            campaign.CancelReason = reason;
            var cancelled = 0;
            foreach (var order in orders.Where(x => x.OrderStatus is PreOrderRules.AwaitingHarvest or "PendingPayment"))
            {
                var paid = order.OrderStatus == PreOrderRules.AwaitingHarvest;
                foreach (var kept in order.SellerOrders.SelectMany(x => x.OrderItems))
                {
                    PreOrderAllocation.Unreserve(kept, campaign, now);
                }
                var account = paid ? await repository.RefundAccountAsync(order.BuyerUserId, cancellationToken) : null;
                PreOrderCancellation.Cancel(order, paid ? order.FinalAmount : 0,
                    $"Nông trại hủy chiến dịch đặt trước: {reason}", "preorder-campaign", actor.UserId, account, now);
                await ReverseFeesAsync(order, cancellationToken);
                if (!paid)
                {
                    continue;
                }
                cancelled++;
                var content = $"Đơn đặt trước {order.OrderCode} đã bị hủy vì nông trại hủy chiến dịch. Lý do: {reason}. "
                    + $"Yêu cầu hoàn {PreOrderRules.Vnd(order.FinalAmount)} (100%) đã được gửi tới bộ phận tài chính.";
                foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đơn đặt trước đã bị hủy", content,
                             "PreOrder", order.OrderId, now, $"preorder-campaign-cancel:{order.OrderId}"))
                {
                    repository.AddNotification(notice);
                }
            }
            // The harvest kept for this campaign goes back on sale.
            await PreOrderStockHold.ReleaseAsync(repository, campaign, now, cancellationToken);
            return new ChangeOutcome(
                $"MSG204: Đã hủy chiến dịch. {cancelled} đơn đặt trước đã bị hủy và yêu cầu hoàn tiền đã được gửi tới bộ phận tài chính.",
                cancelled, "PreOrderCampaignCancel", reason);
        }, cancellationToken);
    }

    /// <summary>BR-PRE-04 preview: stock of the season's batches, pre-orders waiting and what an allocation serves now.</summary>
    public async Task<UseCaseResult<PreOrderAllocationPreview>> AllocationPreviewAsync(long id,
        CancellationToken cancellationToken)
    {
        var farm = await FarmerAsync(cancellationToken);
        if (farm is null)
        {
            return Denied<PreOrderAllocationPreview>();
        }
        var campaign = await repository.FarmerCampaignAsync(farm.FarmerProfileId, id, cancellationToken);
        if (campaign is null)
        {
            return NotFound<PreOrderAllocationPreview>();
        }
        var today = PreOrderRules.VietnamToday(clock.GetUtcNow());
        var batches = await FreshBatchesAsync(campaign, today, today, cancellationToken);
        var campaignOrders = await repository.CampaignOrdersAsync(id, cancellationToken);
        var queue = PreOrderAllocation.Queue(campaignOrders);
        var ranks = PreOrderAllocation.PaymentRanks(campaignOrders);
        var available = batches.Sum(x => PreOrderAllocation.Usable(x, id));
        var plan = PreOrderAllocation.Plan(queue, available, false)
            .Where(x => x.Outcome == PreOrderAllocation.Outcome.Full).ToList();
        return UseCaseResult<PreOrderAllocationPreview>.Success(new PreOrderAllocationPreview(available,
            queue.Sum(x => x.Item.Quantity), queue.Count, plan.Sum(x => x.Allocated), plan.Count,
            campaign.Product.Unit,
            batches.Select(x => new PreOrderBatchRow(x.HarvestBatchId, x.BatchCode, x.ActualHarvestDate,
                PreOrderAllocation.Usable(x, id),
                x.PreOrderCampaignId == id ? x.PreOrderHeldQuantity : 0)).ToList(),
            campaign.CropSeason?.Status, campaign.CropSeasonId,
            queue.Select((x, index) => new PreOrderQueueRow(x.Order.OrderId, x.Order.OrderCode,
                x.Order.BuyerUser?.FullName ?? "", x.Item.Quantity,
                x.Order.PaymentTransactions.Where(FinancePaymentRules.IsCaptured).Select(p => p.PaidAt).Min(),
                ranks.TryGetValue(x.Order.OrderId, out var rank) ? rank : index + 1,
                PreOrderAllocation.Allocated(x.Item), PreOrderAllocation.Need(x.Item),
                x.Item.PreOrderReservation!.ProposalDecision, x.Item.PreOrderReservation.ProposedDeliveryDate,
                x.Item.PreOrderReservation.ProposedAt is null ? null
                    : DateTime.SpecifyKind(PreOrderProposal.ReplyBy(x.Item.PreOrderReservation), DateTimeKind.Utc),
                PreOrderRules.IsLate(campaign, today), PreOrderRules.HardDeadline(campaign)))
                .ToList()));
    }

    /// <summary>
    /// BR-PRE-04 Allocate Harvest: after the campaign closed, serves paid pre-orders in payment order from the season's
    /// batches in stock. Allocated pre-orders become Pending in the Farmer's order list (UC-FAR-06). With LastHarvest,
    /// the next pre-order may be served in part and every quantity not served is refunded in full (MSG-PRE shortfall);
    /// the campaign becomes Fulfilling. Batch quantity left over stays kept for the campaign until the Farmer opens it
    /// for ordinary sale (ReleaseStockAsync).
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> AllocateAsync(long id, PreOrderAllocateRequest request,
        CancellationToken cancellationToken)
    {
        return await ChangeAsync(id, request.Version, async (campaign, now, today) =>
        {
            if (campaign.Status is not (PreOrderRules.Closed or PreOrderRules.Fulfilling))
            {
                return ChangeOutcome.Fail("CAMPAIGN_NOT_CLOSED",
                    "Chỉ phân bổ hàng sau khi chiến dịch đã đóng nhận đặt trước.");
            }
            var batches = await FreshBatchesAsync(campaign, today, today, cancellationToken);
            var orders = await repository.CampaignOrdersAsync(campaign.PreOrderCampaignId, cancellationToken);
            var queue = PreOrderAllocation.Queue(orders);
            if (queue.Count == 0)
            {
                return ChangeOutcome.Fail("NOTHING_TO_ALLOCATE", "Không còn đơn đặt trước nào chờ thu hoạch.");
            }
            var plan = PreOrderAllocation.Plan(queue,
                batches.Sum(x => PreOrderAllocation.Usable(x, campaign.PreOrderCampaignId)), request.LastHarvest);
            if (!request.LastHarvest && plan.All(x => x.Outcome == PreOrderAllocation.Outcome.Waiting))
            {
                return ChangeOutcome.Fail("NOT_ENOUGH_HARVEST",
                    $"Kho của mùa vụ chưa đủ cho đơn đặt trước kế tiếp ({queue[0].Item.Quantity:0.###} {campaign.Product.Unit}). "
                    + "Hãy nhập thêm lô thu hoạch, hoặc chọn \"Đây là lần thu hoạch cuối\" để giao phần có và hoàn tiền phần thiếu.");
            }
            int full = 0, partial = 0, cancelled = 0;
            decimal served = 0;
            foreach (var decision in plan)
            {
                var (order, item, allocated, shortfall, outcome) = decision;
                var campaignOfItem = item.PreOrderReservation!.PreOrderCampaign;
                string? content = null;
                if (outcome is PreOrderAllocation.Outcome.Full or PreOrderAllocation.Outcome.Partial)
                {
                    decimal refund = 0;
                    if (outcome == PreOrderAllocation.Outcome.Partial)
                    {
                        refund = PreOrderAllocation.Shrink(order, item, PreOrderAllocation.Allocated(item) + allocated);
                        campaignOfItem.CommittedYield = Math.Max(0, campaignOfItem.CommittedYield - shortfall);
                        var account = await repository.RefundAccountAsync(order.BuyerUserId, cancellationToken);
                        PreOrderCancellation.AddRefunds(order, refund,
                            $"Thu hoạch thiếu {shortfall:0.###} {item.UnitSnapshot} cho đơn đặt trước", "preorder-shortfall",
                            actor.UserId, account, now);
                        partial++;
                    }
                    else
                    {
                        full++;
                    }
                    foreach (var movement in PreOrderAllocation.Reserve(order, item, allocated, batches, actor.UserId,
                                 now, today))
                    {
                        repository.AddMovement(movement);
                    }
                    PreOrderAllocation.Release(order, item, actor.UserId, now);
                    served += allocated;
                    content = outcome == PreOrderAllocation.Outcome.Full
                        ? $"Đơn đặt trước {order.OrderCode} đã có hàng thu hoạch và đang được chuẩn bị giao."
                        : $"Rất xin lỗi bạn: đây là lô thu hoạch cuối của mùa vụ nên đơn đặt trước {order.OrderCode} chỉ có "
                          + $"{allocated:0.###}/{allocated + shortfall:0.###} {item.UnitSnapshot}. Phần thiếu {shortfall:0.###} {item.UnitSnapshot} "
                          + $"được hoàn {PreOrderRules.Vnd(refund)} (100%). Đơn đang được chuẩn bị giao. Cảm ơn bạn đã thông cảm.";
                }
                else if (outcome == PreOrderAllocation.Outcome.Cancelled)
                {
                    var account = await repository.RefundAccountAsync(order.BuyerUserId, cancellationToken);
                    PreOrderCancellation.Cancel(order, order.FinalAmount, "Thu hoạch không đủ cho đơn đặt trước",
                        "preorder-shortfall", actor.UserId, account, now);
                    await ReverseFeesAsync(order, cancellationToken);
                    cancelled++;
                    content = $"Rất xin lỗi bạn: mùa vụ đã thu hoạch lô cuối nhưng không đủ hàng cho đơn đặt trước {order.OrderCode}. "
                        + $"Đơn đã được hủy và hoàn {PreOrderRules.Vnd(order.FinalAmount)} (100%, gồm phí giao). Cảm ơn bạn đã thông cảm.";
                }
                if (content is not null)
                {
                    foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId,
                                 outcome == PreOrderAllocation.Outcome.Cancelled ? "Đơn đặt trước đã hủy do thu hoạch thiếu"
                                     : outcome == PreOrderAllocation.Outcome.Full ? "Đơn đặt trước đã có hàng"
                                     : "Đơn đặt trước giao thiếu do lô cuối", content, "PreOrder", order.OrderId, now,
                                 $"preorder-allocate:{order.OrderId}"))
                    {
                        repository.AddNotification(notice);
                    }
                }
            }
            campaign.Status = PreOrderRules.Fulfilling;
            if (request.LastHarvest)
            {
                // Last harvest: nothing more will come, the hold for this campaign ends.
                await PreOrderStockHold.ReleaseAsync(repository, campaign, now, cancellationToken);
            }
            var waiting = plan.Count(x => x.Outcome == PreOrderAllocation.Outcome.Waiting);
            return new ChangeOutcome(
                $"Đã phân bổ {served:0.###} {campaign.Product.Unit} cho {full + partial} đơn đặt trước."
                + (partial > 0 ? $" {partial} đơn giao thiếu và được hoàn phần thiếu." : "")
                + (cancelled > 0 ? $" {cancelled} đơn bị hủy và được hoàn 100%." : "")
                + (waiting > 0 ? $" {waiting} đơn còn chờ lô thu hoạch tiếp theo." : "")
                + " Các đơn đã phân bổ nằm trong Xử lý đơn hàng.",
                full + partial + cancelled, "PreOrderCampaignAllocate", request.LastHarvest ? "LastHarvest" : null);
        }, cancellationToken);
    }

    /// <summary>
    /// Allocate one pre-order (Farmer's choice; the list shows the earliest payment first). Enough stock: the whole
    /// quantity is reserved and the pre-order goes to Ready to Ship. Not enough and LastHarvest: this pre-order gets
    /// what is left and the shortfall is refunded; every other pre-order still waiting is cancelled and refunded in
    /// full (nothing more will be harvested), and the campaign's stock hold ends. Customers are notified.
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> AllocateOrderAsync(long id, long orderId,
        PreOrderAllocateRequest request, CancellationToken cancellationToken)
    {
        return await ChangeAsync(id, request.Version, async (campaign, now, today) =>
        {
            if (campaign.Status is not (PreOrderRules.Closed or PreOrderRules.Fulfilling))
            {
                return ChangeOutcome.Fail("CAMPAIGN_NOT_CLOSED",
                    "Chỉ phân bổ hàng sau khi chiến dịch đã đóng nhận đặt trước.");
            }
            var orders = await repository.CampaignOrdersAsync(campaign.PreOrderCampaignId, cancellationToken);
            var queue = PreOrderAllocation.Queue(orders);
            var entry = queue.FirstOrDefault(x => x.Order.OrderId == orderId);
            if (entry.Order is null)
            {
                return ChangeOutcome.Fail("NOT_WAITING", "Đơn đặt trước này không còn chờ hàng. Hãy tải lại danh sách.");
            }
            var (order, item) = entry;
            var unit = campaign.Product.Unit;
            var batches = await FreshBatchesAsync(campaign, today, today, cancellationToken);
            var available = batches.Sum(x => PreOrderAllocation.Usable(x, campaign.PreOrderCampaignId));
            var need = PreOrderAllocation.Need(item);
            if (item.PreOrderReservation!.ProposalDecision == PreOrderRules.ProposalPending && available < need)
            {
                return ChangeOutcome.Fail("PROPOSAL_PENDING",
                    $"Đơn {order.OrderCode} đang chờ khách trả lời đề xuất giao sau. Hãy chờ khách trả lời (tối đa {PreOrderRules.ProposalReplyHours} giờ).");
            }
            if (available < need && !request.LastHarvest)
            {
                return ChangeOutcome.Fail("NOT_ENOUGH_HARVEST",
                    $"Kho của mùa vụ chỉ còn {available:0.###}/{need:0.###} {unit} cho đơn {order.OrderCode}. "
                    + "Hãy nhập thêm lô thu hoạch, hoặc chọn \"Đây là lô cuối\" để giao phần có và hoàn tiền phần thiếu.");
            }
            campaign.Status = PreOrderRules.Fulfilling;
            if (available >= need)
            {
                await ServeAsync(order, item, need, 0, batches, now, today, cancellationToken);
                return new ChangeOutcome(
                    $"Đã phân bổ {need:0.###} {unit} cho đơn {order.OrderCode}. Đơn đã sang Xử lý đơn hàng, trạng thái Sẵn sàng giao.",
                    1, "PreOrderAllocateOrder", order.OrderCode);
            }
            // Last harvest: this pre-order gets what is left; nothing more will come for the others.
            var served = Math.Max(0, available);
            var kept = PreOrderAllocation.Allocated(item);
            if (served > 0 || kept > 0)
            {
                await ServeAsync(order, item, served, need - served, batches, now, today, cancellationToken);
            }
            else
            {
                await CancelForShortfallAsync(order, now, cancellationToken);
            }
            var cancelled = 0;
            foreach (var (other, otherItem) in queue.Where(x => x.Order.OrderId != orderId))
            {
                if (PreOrderAllocation.Allocated(otherItem) > 0)
                {
                    // A part was kept for this customer (deliver-later proposal): deliver that part, refund the rest.
                    await ServeAsync(other, otherItem, 0, PreOrderAllocation.Need(otherItem), batches, now, today,
                        cancellationToken);
                }
                else
                {
                    await CancelForShortfallAsync(other, now, cancellationToken);
                }
                cancelled++;
            }
            await PreOrderStockHold.ReleaseAsync(repository, campaign, now, cancellationToken);
            return new ChangeOutcome(
                (served > 0
                    ? $"Đã phân bổ thêm {served:0.###} {unit} cho đơn {order.OrderCode} (lô cuối); phần thiếu {need - served:0.###} {unit} được hoàn tiền cho khách."
                    : kept > 0
                        ? $"Đơn {order.OrderCode} được giao {kept:0.###} {unit} đã giữ (lô cuối); phần thiếu {need:0.###} {unit} được hoàn tiền cho khách."
                        : $"Kho đã hết: đơn {order.OrderCode} được hủy và hoàn 100%.")
                + (cancelled > 0 ? $" {cancelled} đơn còn chờ khác được xử lý theo lô cuối (giao phần đã giữ nếu có, còn lại hoàn 100%)." : ""),
                1 + cancelled, "PreOrderAllocateOrder", $"LastHarvest:{order.OrderCode}");
        }, cancellationToken);
    }

    /// <summary>
    /// Keep for the order (no notice to the customer): inside the delivery window the harvest covers only part of the
    /// pre-order, so that part is reserved for it now; the rest is allocated when harvested ("Phân bổ phần còn lại").
    /// Batches must still be fresh on arrival if shipped on the last delivery day (BR-PRE-09).
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> KeepAsync(long id, long orderId,
        PreOrderKeepRequest request, CancellationToken cancellationToken)
    {
        return await ChangeAsync(id, request.Version, async (campaign, now, today) =>
        {
            var (order, item, failure) = await WaitingOrderAsync(campaign, orderId, cancellationToken);
            if (failure is not null)
            {
                return failure;
            }
            if (item!.PreOrderReservation!.ProposalDecision == PreOrderRules.ProposalPending)
            {
                return ChangeOutcome.Fail("PROPOSAL_PENDING", "Đơn này đang chờ khách trả lời đề xuất giao muộn.");
            }
            var shipDate = campaign.DeliveryTo is DateOnly to && to > today ? to : today;
            var batches = await FreshBatchesAsync(campaign, today, shipDate, cancellationToken);
            var available = batches.Sum(x => PreOrderAllocation.Usable(x, campaign.PreOrderCampaignId));
            var need = PreOrderAllocation.Need(item);
            if (available <= 0 || available >= need)
            {
                return ChangeOutcome.Fail("KEEP_NOT_NEEDED", available <= 0
                    ? $"Kho chưa có hàng còn đủ hạn sử dụng cho đơn này (cần hạn từ {shipDate.AddDays(PreOrderRules.ShippingDays + PreOrderRules.MinShelfDaysOnArrival):dd/MM/yyyy})."
                    : "Kho đã đủ hàng cho đơn này, hãy bấm Phân bổ.");
            }
            foreach (var movement in PreOrderAllocation.Reserve(order!, item, available, batches, actor.UserId, now, today))
            {
                repository.AddMovement(movement);
            }
            campaign.Status = PreOrderRules.Fulfilling;
            return new ChangeOutcome(
                $"Đã giữ thêm {available:0.###} {campaign.Product.Unit} cho đơn {order!.OrderCode} (đã giữ {PreOrderAllocation.Allocated(item):0.###}/{item.Quantity:0.###}). Khi thu hoạch thêm, bấm Phân bổ phần còn lại.",
                1, "PreOrderKeepForOrder", order.OrderCode);
        }, cancellationToken);
    }

    /// <summary>
    /// Late-delivery proposal (only once the pre-order is late, until Giao đến + 3): whatever is in stock is kept for
    /// the customer and the Farmer promises a day (tomorrow … Giao đến + 3) to deliver the whole quantity in one
    /// shipment. The customer chooses within 24 hours: wait, take the part kept now (shortfall refunded) or cancel
    /// (100% refund).
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> ProposeAsync(long id, long orderId,
        PreOrderProposeRequest request, CancellationToken cancellationToken)
    {
        var note = request.Note?.Trim();
        if (note is { Length: > 500 })
        {
            return UseCaseResult<PreOrderActionResult>.Validation(new Dictionary<string, string[]>
            {
                ["Note"] = ["Lý do tối đa 500 ký tự."]
            });
        }
        return await ChangeAsync(id, request.Version, async (campaign, now, today) =>
        {
            var (order, item, failure) = await WaitingOrderAsync(campaign, orderId, cancellationToken);
            if (failure is not null)
            {
                return failure;
            }
            if (!PreOrderRules.IsLate(campaign, today) || PreOrderRules.HardDeadline(campaign) is not DateOnly hard
                || today > hard)
            {
                return ChangeOutcome.Fail("NOT_LATE",
                    "Chỉ gửi đề xuất giao muộn khi đơn đã trễ khung giao (từ ngày sau Giao đến) và chưa quá hạn cuối.");
            }
            if (request.DeliveryDate <= today || request.DeliveryDate > hard)
            {
                return ChangeOutcome.Fail("INVALID_DATE",
                    $"Ngày giao đủ phải từ {today.AddDays(1):dd/MM/yyyy} đến {hard:dd/MM/yyyy} (hạn cuối = Giao đến + {PreOrderRules.LateHardDays} ngày).");
            }
            var reservation = item!.PreOrderReservation!;
            if (reservation.ProposalDecision is not null)
            {
                return ChangeOutcome.Fail("PROPOSAL_EXISTS", "Đơn này đã có đề xuất giao muộn, mỗi đơn chỉ đề xuất một lần.");
            }
            var stale = item.OrderItemBatchAllocations
                .Where(x => x.AllocationStatus == "Reserved" && !PreOrderRules.FreshEnough(x.HarvestBatch, request.DeliveryDate))
                .Select(x => x.HarvestBatch).FirstOrDefault();
            if (stale is not null)
            {
                return ChangeOutcome.Fail("NOT_FRESH",
                    $"Hàng đã giữ ở lô {stale.BatchCode} (hạn {stale.ExpirationDate:dd/MM/yyyy}) không còn đủ hạn sử dụng nếu giao ngày {request.DeliveryDate:dd/MM/yyyy}. Hãy chọn ngày sớm hơn.");
            }
            var batches = await FreshBatchesAsync(campaign, today, request.DeliveryDate, cancellationToken);
            var available = Math.Min(batches.Sum(x => PreOrderAllocation.Usable(x, campaign.PreOrderCampaignId)),
                PreOrderAllocation.Need(item));
            if (available >= PreOrderAllocation.Need(item))
            {
                return ChangeOutcome.Fail("PROPOSAL_NOT_NEEDED", "Kho đã đủ hàng cho đơn này, hãy bấm Phân bổ.");
            }
            if (available > 0)
            {
                foreach (var movement in PreOrderAllocation.Reserve(order!, item, available, batches, actor.UserId, now, today))
                {
                    repository.AddMovement(movement);
                }
            }
            campaign.Status = PreOrderRules.Fulfilling;
            reservation.ProposedQuantity = PreOrderAllocation.Allocated(item);
            reservation.ProposedDeliveryDate = request.DeliveryDate;
            reservation.ProposalNote = string.IsNullOrEmpty(note) ? null : note;
            reservation.ProposedAt = now;
            reservation.ProposalDecision = PreOrderRules.ProposalPending;
            foreach (var notice in PreOrderCancellation.Notices(order!.BuyerUserId, "Đơn đặt trước giao muộn – mời bạn chọn",
                         PreOrderProposal.ProposalText(order, item, today), "PreOrder", order.OrderId, now,
                         $"preorder-proposal:{order.OrderId}"))
            {
                repository.AddNotification(notice);
            }
            return new ChangeOutcome(
                $"Đã gửi đề xuất giao đủ vào {request.DeliveryDate:dd/MM/yyyy} cho đơn {order.OrderCode} (đang giữ {reservation.ProposedQuantity:0.###}/{item.Quantity:0.###} {campaign.Product.Unit}). Khách có {PreOrderRules.ProposalReplyHours} giờ để trả lời.",
                1, "PreOrderProposeLateDelivery", $"{order.OrderCode}:{request.DeliveryDate:yyyy-MM-dd}");
        }, cancellationToken);
    }

    /// <summary>The paid pre-order still waiting for harvest in a closed campaign, or why it cannot be acted on.</summary>
    private async Task<(Order? Order, OrderItem? Item, ChangeOutcome? Failure)> WaitingOrderAsync(
        PreOrderCampaign campaign, long orderId, CancellationToken cancellationToken)
    {
        if (campaign.Status is not (PreOrderRules.Closed or PreOrderRules.Fulfilling))
        {
            return (null, null, ChangeOutcome.Fail("CAMPAIGN_NOT_CLOSED",
                "Chỉ xử lý đơn sau khi chiến dịch đã đóng nhận đặt trước."));
        }
        var orders = await repository.CampaignOrdersAsync(campaign.PreOrderCampaignId, cancellationToken);
        var entry = PreOrderAllocation.Queue(orders).FirstOrDefault(x => x.Order.OrderId == orderId);
        return entry.Order is null
            ? (null, null, ChangeOutcome.Fail("NOT_WAITING", "Đơn đặt trước này không còn chờ hàng. Hãy tải lại danh sách."))
            : (entry.Order, entry.Item, null);
    }

    /// <summary>Season batches the campaign can use that are still fresh on arrival when shipped on
    /// <paramref name="shipDate"/> (BR-PRE-09).</summary>
    private async Task<IReadOnlyList<HarvestBatch>> FreshBatchesAsync(PreOrderCampaign campaign, DateOnly today,
        DateOnly shipDate, CancellationToken cancellationToken) =>
        (await repository.SeasonBatchesAsync(campaign.ProductId, campaign.CropSeasonId, today, cancellationToken))
        .Where(x => PreOrderRules.FreshEnough(x, shipDate)).ToList();

    /// <summary>Reserves <paramref name="allocated"/> for the pre-order (shrinking it and refunding a shortfall),
    /// moves it to Ready to Ship and notifies the customer.</summary>
    private async Task ServeAsync(Order order, OrderItem item, decimal allocated, decimal shortfall,
        IReadOnlyList<HarvestBatch> batches, DateTime now, DateOnly today, CancellationToken cancellationToken)
    {
        decimal refund = 0;
        if (shortfall > 0)
        {
            refund = PreOrderAllocation.Shrink(order, item, PreOrderAllocation.Allocated(item) + allocated);
            var campaignOfItem = item.PreOrderReservation!.PreOrderCampaign;
            campaignOfItem.CommittedYield = Math.Max(0, campaignOfItem.CommittedYield - shortfall);
            var account = await repository.RefundAccountAsync(order.BuyerUserId, cancellationToken);
            PreOrderCancellation.AddRefunds(order, refund,
                $"Thu hoạch thiếu {shortfall:0.###} {item.UnitSnapshot} cho đơn đặt trước (lô cuối)", "preorder-shortfall",
                actor.UserId, account, now);
        }
        foreach (var movement in PreOrderAllocation.Reserve(order, item, allocated, batches, actor.UserId, now, today))
        {
            repository.AddMovement(movement);
        }
        PreOrderAllocation.Release(order, item, actor.UserId, now);
        var total = item.Quantity;
        var content = shortfall > 0
            ? $"Rất xin lỗi bạn: đây là lô thu hoạch cuối của mùa vụ nên đơn đặt trước {order.OrderCode} chỉ có "
              + $"{total:0.###}/{total + shortfall:0.###} {item.UnitSnapshot}. Phần thiếu {shortfall:0.###} {item.UnitSnapshot} "
              + $"được hoàn {PreOrderRules.Vnd(refund)} (100%). Đơn đang được chuẩn bị giao. Cảm ơn bạn đã thông cảm."
            : $"Đơn đặt trước {order.OrderCode} đã có đủ hàng thu hoạch ({total:0.###} {item.UnitSnapshot}) và đang được chuẩn bị giao.";
        foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId,
                     shortfall > 0 ? "Đơn đặt trước giao thiếu do lô cuối" : "Đơn đặt trước đã có hàng", content,
                     "PreOrder", order.OrderId, now, $"preorder-allocate:{order.OrderId}"))
        {
            repository.AddNotification(notice);
        }
    }

    /// <summary>Cancels a paid pre-order that gets nothing from the last harvest: 100% refund, fees reversed,
    /// apology notice.</summary>
    private async Task CancelForShortfallAsync(Order order, DateTime now, CancellationToken cancellationToken)
    {
        var account = await repository.RefundAccountAsync(order.BuyerUserId, cancellationToken);
        PreOrderCancellation.Cancel(order, order.FinalAmount, "Thu hoạch không đủ cho đơn đặt trước (lô cuối)",
            "preorder-shortfall", actor.UserId, account, now);
        await ReverseFeesAsync(order, cancellationToken);
        var content = $"Rất xin lỗi bạn: mùa vụ đã thu hoạch lô cuối nhưng không đủ hàng cho đơn đặt trước {order.OrderCode}. "
            + $"Đơn đã được hủy và hoàn {PreOrderRules.Vnd(order.FinalAmount)} (100%, gồm phí giao). Cảm ơn bạn đã thông cảm.";
        foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đơn đặt trước đã hủy do thu hoạch thiếu",
                     content, "PreOrder", order.OrderId, now, $"preorder-allocate:{order.OrderId}"))
        {
            repository.AddNotification(notice);
        }
    }

    /// <summary>
    /// Open for ordinary sale: once every paid pre-order is served (allocated, or refunded for a shortfall) and no
    /// unpaid one can still be paid, the quantity kept for the campaign goes on the marketplace. Batches recorded
    /// afterwards are ordinary stock.
    /// </summary>
    public async Task<UseCaseResult<PreOrderActionResult>> ReleaseStockAsync(long id, PreOrderReleaseStockRequest request,
        CancellationToken cancellationToken)
    {
        return await ChangeAsync(id, request.Version, async (campaign, now, _) =>
        {
            if (campaign.StockReleasedAt is not null)
            {
                return ChangeOutcome.Fail("STOCK_RELEASED", "Hàng của chiến dịch này đã được mở bán thường.");
            }
            if (campaign.Status is not (PreOrderRules.Closed or PreOrderRules.Fulfilling))
            {
                return ChangeOutcome.Fail("CAMPAIGN_NOT_CLOSED",
                    "Chỉ mở bán thường sau khi chiến dịch đã đóng nhận đặt trước.");
            }
            var orders = await repository.CampaignOrdersAsync(campaign.PreOrderCampaignId, cancellationToken);
            var waiting = orders.Where(x => x.OrderStatus == PreOrderRules.AwaitingHarvest).ToList();
            if (waiting.Count > 0)
            {
                var quantity = waiting.SelectMany(x => x.SellerOrders).SelectMany(x => x.OrderItems)
                    .Where(x => x.PreOrderCampaignId == campaign.PreOrderCampaignId).Sum(x => x.Quantity);
                return ChangeOutcome.Fail("PREORDERS_WAITING",
                    $"Còn {waiting.Count} đơn đặt trước đang chờ hàng ({quantity:0.###} {campaign.Product.Unit}). "
                    + "Hãy phân bổ hàng cho các đơn này, hoặc tích \"Đây là lô thu hoạch cuối của mùa vụ\" rồi bấm \"Phân bổ lô cuối\" trong Phân bổ hàng để hoàn tiền phần thiếu, rồi mới mở bán thường.");
            }
            if (orders.Any(x => x.OrderStatus == "PendingPayment" && x.ReservationExpiresAt > now))
            {
                return ChangeOutcome.Fail("PREORDERS_UNPAID",
                    "Còn đơn đặt trước đang chờ thanh toán. Hãy đợi khách thanh toán hoặc hết hạn thanh toán rồi mở bán thường.");
            }
            var released = await PreOrderStockHold.ReleaseAsync(repository, campaign, now, cancellationToken);
            return new ChangeOutcome(released > 0
                    ? $"Đã mở bán thường {released:0.###} {campaign.Product.Unit} còn lại. Khách hàng đã có thể mua sản phẩm như hàng thường."
                    : "Đã mở bán thường. Các lô thu hoạch tiếp theo của mùa vụ sẽ được bán như hàng thường.",
                0, "PreOrderCampaignReleaseStock", released.ToString("0.###"));
        }, cancellationToken);
    }

    // ---------- helpers ----------

    private const string Msg200 =
        "MSG200: Sản phẩm hoặc mùa vụ này không thể mở chiến dịch đặt trước, hoặc sản phẩm đã có chiến dịch đang mở.";

    private sealed record Capacity(decimal OfftakeCommitted, decimal OtherCampaigns, decimal MaxTarget);

    /// <summary>Result of one campaign action; Error set means nothing is saved.</summary>
    private sealed record ChangeOutcome(string Message, int Affected, string Action, string? Reason,
        Error? Error = null)
    {
        public static ChangeOutcome Fail(string code, string message, string? field = null) =>
            new("", 0, "", null, field is null
                ? new Error(code, message, code == "VALIDATION" ? "Validation" : "Conflict")
                : new Error(code, message, "Validation", new Dictionary<string, string[]> { [field] = [message] }));
    }

    private delegate Task<ChangeOutcome> Change(PreOrderCampaign campaign, DateTime nowUtc, DateOnly today);

    /// <summary>Runs one campaign action in a Serializable transaction with the MSG122 version check and an audit row.</summary>
    private async Task<UseCaseResult<PreOrderActionResult>> ChangeAsync(long id, string? version, Change change,
        CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        var farm = await FarmerAsync(cancellationToken);
        if (farm is null)
        {
            return Denied<PreOrderActionResult>();
        }
        var campaign = await repository.FarmerCampaignAsync(farm.FarmerProfileId, id, cancellationToken);
        if (campaign is null)
        {
            return NotFound<PreOrderActionResult>();
        }
        if (version is not null && version != Version(campaign))
        {
            return UseCaseResult<PreOrderActionResult>.Failure("MSG122", Msg122, "Conflict");
        }
        var now = clock.GetUtcNow().UtcDateTime;
        var before = Snapshot(campaign);
        Sync(campaign, PreOrderRules.VietnamToday(clock.GetUtcNow()), now);
        var outcome = await change(campaign, now, PreOrderRules.VietnamToday(clock.GetUtcNow()));
        if (outcome.Error is not null)
        {
            return new UseCaseResult<PreOrderActionResult>(default, outcome.Error);
        }
        campaign.UpdatedAt = now;
        repository.AddAudit(Audit(campaign, outcome.Action, before, outcome.Reason, now));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return UseCaseResult<PreOrderActionResult>.Success(new PreOrderActionResult(outcome.Message,
            ToDto(campaign, 0), outcome.Affected));
    }

    /// <summary>Stores the status JOB-14 would set (Upcoming → Active, Active → Closed) before an action.</summary>
    private static void Sync(PreOrderCampaign campaign, DateOnly today, DateTime nowUtc)
    {
        var effective = PreOrderRules.EffectiveStatus(campaign, today);
        if (effective != campaign.Status)
        {
            campaign.Status = effective;
            campaign.UpdatedAt = nowUtc;
        }
    }

    /// <summary>
    /// BR-PRE-02 / BR-CAP-01 capacity of a season for a new or larger target, in the season unit except MaxTarget
    /// (product unit): estimated yield − offtake − other campaigns (<see cref="SeasonCapacity"/>). Null when units
    /// cannot be converted.
    /// </summary>
    private async Task<Capacity?> CapacityAsync(CropSeason season, string productUnit, long? exceptCampaignId,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var offtakeLines = await repository.OfftakeCommitmentsAsync(season.CropSeasonId, cancellationToken);
        var campaigns = await repository.SeasonCampaignsAsync(season.CropSeasonId, cancellationToken);
        var offtake = SeasonCapacity.Offtake(season, offtakeLines);
        var others = SeasonCapacity.Campaigns(season, campaigns, exceptCampaignId, now);
        if (offtake is null || others is null)
        {
            return null;
        }
        var remaining = Math.Max(0, season.EstimatedYield - offtake.Value - others.Value);
        if (!OfftakeContractRules.TryConvertQuantity(remaining, season.YieldUnit, productUnit, out var maxTarget))
        {
            return null;
        }
        return new Capacity(offtake.Value, others.Value, decimal.Round(maxTarget, 3, MidpointRounding.ToZero));
    }

    private static PreOrderSeasonOption Option(CropSeason season, Capacity capacity) =>
        new(season.CropSeasonId, season.SeasonName, season.ProductId, season.Status, season.EstimatedHarvestDate,
            season.EstimatedYield, season.YieldUnit, capacity.OfftakeCommitted, capacity.OtherCampaigns,
            capacity.MaxTarget);

    private async Task<FarmerProfile?> FarmerAsync(CancellationToken cancellationToken)
    {
        var farm = await repository.FarmerByUserAsync(actor.UserId, cancellationToken);
        return farm is not null && farm.User.Role == "Farmer" && farm.User.Status == "Active"
            && !farm.User.IsTemporarilyLocked(clock.GetUtcNow()) && farm.VerificationStatus == "Approved"
            ? farm : null;
    }

    private async Task ReverseFeesAsync(Order order, CancellationToken cancellationToken)
    {
        if (fees is null)
        {
            return;
        }
        foreach (var seller in order.SellerOrders)
        {
            // BR-FEE-08: a cancelled seller order carries no fee.
            await fees.ReverseCancelledAsync(seller.SellerOrderId, cancellationToken);
        }
    }

    public static string Version(PreOrderCampaign campaign) =>
        (campaign.UpdatedAt ?? campaign.CreatedAt ?? DateTime.MinValue).Ticks.ToString();

    /// <summary>Row actions the screen shows for a status (screen item 4).</summary>
    public static IReadOnlyList<string> Actions(string status, bool rescheduled, bool stockReleased = true)
    {
        var actions = new List<string>();
        if (status is PreOrderRules.Draft or PreOrderRules.Upcoming or PreOrderRules.Active)
        {
            actions.Add("edit");
        }
        if (status == PreOrderRules.Active)
        {
            actions.Add("close");
        }
        if (!rescheduled && status is PreOrderRules.Upcoming or PreOrderRules.Active or PreOrderRules.Closed)
        {
            actions.Add("reschedule");
        }
        if (status is PreOrderRules.Draft or PreOrderRules.Upcoming or PreOrderRules.Active or PreOrderRules.Closed)
        {
            actions.Add("cancel");
        }
        if (status is PreOrderRules.Closed or PreOrderRules.Fulfilling)
        {
            actions.Add("allocate");
            if (!stockReleased)
            {
                actions.Add("releaseStock");
            }
        }
        return actions;
    }

    private PreOrderCampaignDto ToDto(PreOrderCampaign campaign, int paidPreOrders)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var status = PreOrderRules.EffectiveStatus(campaign, PreOrderRules.VietnamToday(clock.GetUtcNow()));
        var held = PreOrderRules.Held(campaign, now);
        return new PreOrderCampaignDto(campaign.PreOrderCampaignId, campaign.CampaignName, campaign.ProductId,
            campaign.Product?.ProductName ?? "", campaign.Product?.Unit ?? "", campaign.CropSeasonId,
            campaign.CropSeason?.SeasonName ?? "", campaign.CropSeason?.EstimatedHarvestDate ?? default, status,
            campaign.PreOrderPrice, campaign.TargetYield, campaign.CommittedYield, held,
            PreOrderRules.Remaining(campaign, now), campaign.MaxPerCustomer, PreOrderRules.StartDay(campaign),
            PreOrderRules.CutOffDay(campaign), campaign.DeliveryFrom, campaign.DeliveryTo,
            campaign.RescheduledAt.HasValue, campaign.RescheduleReason, campaign.CancelReason, paidPreOrders,
            Version(campaign), Actions(status, campaign.RescheduledAt.HasValue, campaign.StockReleasedAt.HasValue),
            campaign.StockReleasedAt);
    }

    private static string Snapshot(PreOrderCampaign campaign) => JsonSerializer.Serialize(new
    {
        campaign.CampaignName, campaign.Status, campaign.PreOrderPrice, campaign.TargetYield,
        campaign.CommittedYield, campaign.MaxPerCustomer, campaign.StartDate, campaign.EndDate,
        campaign.DeliveryFrom, campaign.DeliveryTo
    });

    private AuditLog Audit(PreOrderCampaign campaign, string action, string? before, string? reason, DateTime now) =>
        new()
        {
            EntityType = "PreOrderCampaign", EntityId = campaign.PreOrderCampaignId == 0 ? null
                : campaign.PreOrderCampaignId,
            Action = action, OldValue = before, NewValue = Snapshot(campaign), Reason = reason,
            PerformedByUserId = actor.UserId, OccurredAt = now, TraceId = actor.TraceId
        };

    private static UseCaseResult<T> Field<T>(string field, string message) =>
        new(default, new Error(message.StartsWith("MSG") ? message[..6] : "VALIDATION", message, "Validation",
            new Dictionary<string, string[]> { [field] = [message] }));

    private static UseCaseResult<T> Denied<T>() => UseCaseResult<T>.Failure("MSG121",
        "MSG121: Chỉ nông hộ đã được duyệt hồ sơ mới quản lý chiến dịch đặt trước.", "Forbidden");

    private static UseCaseResult<T> NotFound<T>() => UseCaseResult<T>.Failure("NOT_FOUND",
        "Không tìm thấy chiến dịch đặt trước.", "NotFound");
}
