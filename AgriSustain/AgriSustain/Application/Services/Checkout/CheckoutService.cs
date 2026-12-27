using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Validators.Checkout;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.Checkout;

public sealed class CheckoutService(
    ICheckoutRepository repository,
    IAdministrationRepository accounts,
    IUseCaseUnitOfWork unitOfWork,
    IActorContext actor,
    TimeProvider clock,
    CheckoutPolicy policy,
    IAddressCatalog addressCatalog,
    IShippingRateProvider shippingRates,
    IOrderFeeService? fees = null) : ICheckoutService
{
    private static readonly Regex VoucherCodeFormat = new("^[A-Z0-9]{4,20}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Opens the checkout screen: the selected cart lines with their current unit price, the customer's active
    /// delivery addresses (default first), the reward point balance and the vouchers the customer may pick. A farm voucher
    /// is offered only when that farm is in the cart; each voucher says whether it applies to the current lines.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <returns>The checkout context, or 403 FORBIDDEN when the caller is not an active, unlocked Retail Customer.</returns>
    public async Task<UseCaseResult<CheckoutContextDto>> GetContextAsync(
        CancellationToken cancellationToken)
    {
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<CheckoutContextDto>();
        }
        var items = await repository.SelectedItemsAsync(actor.UserId, cancellationToken);
        var addresses = await repository.AddressesAsync(actor.UserId, cancellationToken);
        var vouchers = await repository.VouchersAsync(clock.GetUtcNow(), cancellationToken);
        var uses = await repository.CustomerVoucherUsesAsync(actor.UserId, cancellationToken);
        var lines = items.Select(item => Line(item, [], RetailPricing.UnitPrice(item.Product,
            item.Quantity))).ToList();
        return UseCaseResult<CheckoutContextDto>.Success(new CheckoutContextDto(lines,
            addresses.Select(x => new CheckoutAddress(x.RecipientName, x.RecipientPhone,
                x.ProvinceCode ?? "", x.ProvinceCity, x.DistrictCode ?? "", x.District ?? "",
                x.WardCode ?? "", x.Ward, x.AddressDetail, x.AddressCatalogVersion ?? "")).ToList(),
            await repository.PointsAsync(actor.UserId, cancellationToken),
            vouchers.Where(x => x.FarmerProfileId is null
                || lines.Any(line => line.FarmerId == x.FarmerProfileId))
                .Select(x => VoucherOption(x, lines, uses.GetValueOrDefault(x.VoucherId))).ToList()));
    }

    /// <summary>
    /// Maps a voucher for the picker. Uses the same base as the quote: a farm voucher only counts that farm's lines.
    /// Applicable = the base is above 0, reaches the minimum order amount and the customer still has a use left.
    /// When it is not applicable the reason is returned; a used-up voucher reports UsageLimit even when the base is
    /// also too low, because reaching the minimum would not make it usable.
    /// </summary>
    /// <param name="voucher">Active voucher.</param>
    /// <param name="lines">Selected cart lines.</param>
    /// <param name="customerUses">Uses of this voucher by the customer that still count.</param>
    /// <returns>Picker option.</returns>
    private static VoucherOption VoucherOption(Voucher voucher, IReadOnlyList<CheckoutLine> lines,
        int customerUses)
    {
        // Same base as CalculateAsync: a farm voucher only counts that farm's lines.
        var farmLines = voucher.FarmerProfileId is long farmerId
            ? lines.Where(x => x.FarmerId == farmerId).ToList() : lines;
        var subtotal = farmLines.Sum(x => x.Subtotal);
        var reason = customerUses >= voucher.PerCustomerLimit ? VoucherIneligibleReasons.UsageLimit
            : subtotal <= 0 || subtotal < voucher.MinOrderAmount ? VoucherIneligibleReasons.MinOrder
            : null;
        return new VoucherOption(voucher.VoucherCode, voucher.DiscountType, voucher.DiscountValue,
            voucher.MaxDiscountAmount, voucher.MinOrderAmount, voucher.EndDate,
            voucher.FarmerProfileId,
            voucher.FarmerProfileId is null ? null : farmLines.FirstOrDefault()?.SellerName,
            reason is null, reason);
    }

    /// <summary>
    /// Delivery areas configured by the owner (CheckoutPolicy.Areas); never taken from the browser.
    /// </summary>
    /// <returns>Configured areas.</returns>
    public IReadOnlyList<DeliveryArea> GetAreas() => policy.Areas;

    /// <summary>
    /// Step 4–7 (POST api/checkout/quotes). Runs the full calculation (<c>CalculateAsync</c>) and stores the result as a
    /// RetailCheckoutQuote owned by the customer: a JSON snapshot, its SHA-256 fingerprint and an expiry of
    /// QuoteMinutes (5). Nothing is reserved yet: no stock, voucher or points are held by a quote.
    /// </summary>
    /// <param name="request">Address, delivery method, payment method, voucher code, points and notes.</param>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <returns>The quote (id, lines, delivery fee per farm, discounts, total, expiry, warning), or the first rule that failed.</returns>
    public async Task<UseCaseResult<CheckoutQuoteDto>> QuoteAsync(CheckoutRequest request,
        CancellationToken cancellationToken)
    {
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<CheckoutQuoteDto>();
        }
        var calculated = await CalculateAsync(request, cancellationToken);
        if (!calculated.IsSuccess)
        {
            if (IsUnavailable(calculated.Error))
            {
                // MSG88: keep the deselected cart line.
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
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
    /// Step 8–11 (POST api/checkout/orders). Steps: 1) the request must be confirmed, carry a quote id and a GUID
    /// request key; 2) before any transaction, ask Goship again for each farm's fee (<c>CurrentDeliveryFeesAsync</c>)
    /// so the external call never holds database locks — a changed fee is MSG118; 3) open a transaction; 4) the same
    /// request key or quote already placed returns that order (MSG119), a key reused for another quote is 409;
    /// 5) load the customer's own quote (404 otherwise), refuse it when expired (MSG-CO-04); 6) recalculate with the
    /// accepted fees and refuse when any commercial term changed (MSG118); 7) build the order and one seller order per
    /// farm, reserve the batches, reserve the voucher, record the platform fee lines (BR-FEE-05), hold the points, remove
    /// the cart lines and write the audit row; 8) save and commit. The order is PendingPayment until SePay confirms it.
    /// </summary>
    /// <param name="request">QuoteId, RequestKey (GUID) and Confirmed.</param>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <returns>The new order (201), the existing order for a retry (200 MSG119), or the error to show.</returns>
    public async Task<UseCaseResult<OrderDto>> PlaceAsync(PlaceOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.Confirmed || request.QuoteId == Guid.Empty
            || !Guid.TryParseExact(request.RequestKey, "D", out _))
        {
            return UseCaseResult<OrderDto>.Failure("VALIDATION", "Cần xác nhận bản tính giá hợp lệ.");
        }
        // Step 11: ask Goship again before the Serializable transaction, so the external call never
        // holds database locks. The transaction below re-checks items, prices and discounts.
        var currentFees = await CurrentDeliveryFeesAsync(request, cancellationToken);
        if (!currentFees.IsSuccess)
        {
            if (IsUnavailable(currentFees.Error))
            {
                // MSG88: no order is created, but the deselected cart line is kept.
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            return UseCaseResult<OrderDto>.Failure(currentFees.Error!.Code, currentFees.Error.Message,
                currentFees.Error.Kind);
        }
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<OrderDto>();
        }
        var existing = await repository.ExistingOrderAsync(actor.UserId, request.RequestKey,
            request.QuoteId, cancellationToken);
        if (existing is not null)
        {
            if (existing.RetailQuoteId != request.QuoteId)
            {
                return UseCaseResult<OrderDto>.Failure("IDEMPOTENCY_CONFLICT",
                    "Mã yêu cầu đã được dùng cho bản tính giá khác.", "Conflict");
            }
            return UseCaseResult<OrderDto>.Success(ToOrderDto(existing, true));
        }
        var stored = await repository.QuoteAsync(request.QuoteId, actor.UserId, cancellationToken);
        if (stored is null)
        {
            return UseCaseResult<OrderDto>.Failure(
                "NOT_FOUND", "Không tìm thấy bản tính giá.", "NotFound");
        }
        if (stored.ExpiresAt <= clock.GetUtcNow().UtcDateTime)
        {
            return QuoteExpired();
        }
        var accepted = JsonSerializer.Deserialize<CheckoutQuoteDto>(stored.AcceptedSnapshotJson)!;
        if (accepted.SellerDeliveryFees is null)
        {
            return UseCaseResult<OrderDto>.Failure("MSG118",
                "Bản báo giá cũ chưa lưu phí vận chuyển. Hãy tính lại checkout.", "Conflict");
        }
        var recalculated = await CalculateAsync(accepted.Input, cancellationToken,
            currentFees.Value ?? accepted.SellerDeliveryFees);
        if (!recalculated.IsSuccess)
        {
            if (IsUnavailable(recalculated.Error))
            {
                // MSG88 at Step 11: nothing was reserved yet; only the deselected cart line is committed.
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            return UseCaseResult<OrderDto>.Failure(recalculated.Error!.Code,
                recalculated.Error.Message, recalculated.Error.Kind);
        }
        var current = recalculated.Value!;
        if (!SameCommercialTerms(accepted, current))
        {
            return UseCaseResult<OrderDto>.Failure("MSG118",
                "Giá, sản phẩm hoặc chính sách đã thay đổi. Hãy tính lại và xác nhận.", "Conflict");
        }
        var order = BuildOrder(current with { ExpectedDeliveryAt = accepted.ExpectedDeliveryAt }, request);
        repository.AddOrder(order);
        var items = await repository.SelectedItemsAsync(actor.UserId, cancellationToken);
        var batches = await repository.BatchesAsync(
            current.Lines.Select(x => x.ProductId).Distinct().ToList(), cancellationToken);
        foreach (var seller in order.SellerOrders)
        {
            foreach (var line in current.Lines.Where(x => x.FarmerId == seller.FarmerProfileId))
            {
                AddOrderLine(seller, line, batches, order, request.RequestKey);
            }
        }
        AddVoucherReservation(order, current);
        // BR-FEE-05: seller fee lines are recorded with the order; the buyer pays nothing extra (BR-FEE-09).
        // After the voucher reservation, so a farm voucher lowers that seller's fee base (BR-FEE-06).
        if (fees is not null)
        {
            await fees.ApplyAsync(order, clock.GetUtcNow().UtcDateTime, cancellationToken);
        }
        if (current.Input.Points > 0)
        {
            repository.AddRewardEntry(new RewardPointEntry
            {
                UserId = actor.UserId, Order = order, EntryType = "Hold",
                Points = current.Input.Points, RequestKey = $"checkout:{request.RequestKey}",
                OccurredAt = clock.GetUtcNow().UtcDateTime
            });
        }
        repository.RemoveCartItems(items);
        accounts.AddAudit(new AuditLog
        {
            EntityType = "Order", Action = "RetailCheckout", PerformedByUserId = actor.UserId,
            NewValue = JsonSerializer.Serialize(new { order.OrderCode, order.FinalAmount }),
            OccurredAt = clock.GetUtcNow().UtcDateTime, TraceId = actor.TraceId
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return UseCaseResult<OrderDto>.Success(ToOrderDto(order));
    }

    /// <summary>
    /// Current Goship fee per farm for the stored quote, or null when there is nothing to re-quote
    /// (already placed, missing or expired quote, no access); the transaction reports those cases.
    /// A changed fee is MSG118; no service is MSG117; an unavailable fee is MSG-CO-02.
    /// </summary>
    /// <param name="request">Place request (quote id and key).</param>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <returns>Farm id → fee when unchanged, null to let the transaction decide, or the Goship error.</returns>
    private async Task<UseCaseResult<IReadOnlyDictionary<long, decimal>?>> CurrentDeliveryFeesAsync(
        PlaceOrderRequest request, CancellationToken cancellationToken)
    {
        var none = UseCaseResult<IReadOnlyDictionary<long, decimal>?>.Success(null);
        if (!await IsRetailCustomerAsync(cancellationToken)
            || await repository.ExistingOrderAsync(actor.UserId, request.RequestKey, request.QuoteId,
                cancellationToken) is not null)
        {
            return none;
        }
        var stored = await repository.QuoteAsync(request.QuoteId, actor.UserId, cancellationToken);
        if (stored is null || stored.ExpiresAt <= clock.GetUtcNow().UtcDateTime)
        {
            return none;
        }
        var accepted = JsonSerializer.Deserialize<CheckoutQuoteDto>(stored.AcceptedSnapshotJson)!;
        if (accepted.SellerDeliveryFees is null)
        {
            return none;
        }
        var requoted = await CalculateAsync(accepted.Input, cancellationToken);
        if (!requoted.IsSuccess)
        {
            return UseCaseResult<IReadOnlyDictionary<long, decimal>?>.Failure(requoted.Error!.Code,
                requoted.Error.Message, requoted.Error.Kind);
        }
        var fees = requoted.Value!.SellerDeliveryFees!;
        bool sameFees = fees.OrderBy(x => x.Key).SequenceEqual(accepted.SellerDeliveryFees.OrderBy(x => x.Key));
        return sameFees
            ? UseCaseResult<IReadOnlyDictionary<long, decimal>?>.Success(fees)
            : UseCaseResult<IReadOnlyDictionary<long, decimal>?>.Failure("MSG118",
                "Phí giao hàng của một hoặc nhiều trang trại đã thay đổi. Hãy xem lại tổng tiền mới rồi đặt hàng lại.",
                "Conflict");
    }

    // MSG-CO-04: the screen recalculates the summary when it receives this code.
    /// <summary>
    /// 409 QUOTE_EXPIRED (MSG-CO-04): the screen recalculates the summary when it receives this code.
    /// </summary>
    /// <returns>Failure result.</returns>
    private static UseCaseResult<OrderDto> QuoteExpired() => UseCaseResult<OrderDto>.Failure("QUOTE_EXPIRED",
        "Bản tóm tắt đơn hàng đã hết hạn và đã được tính lại. Vui lòng xem lại trước khi đặt hàng.", "Conflict");

    /// <summary>
    /// Reads one retail order of the current customer (used after placement and by the payment page).
    /// </summary>
    /// <param name="orderId">Order id.</param>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <returns>The order, or 403 / 404.</returns>
    public async Task<UseCaseResult<OrderDto>> GetOrderAsync(long orderId,
        CancellationToken cancellationToken)
    {
        if (!await IsRetailCustomerAsync(cancellationToken))
        {
            return Denied<OrderDto>();
        }
        var order = await repository.GetOrderAsync(actor.UserId, orderId, cancellationToken);
        return order is null ? UseCaseResult<OrderDto>.Failure("NOT_FOUND",
            "Không tìm thấy đơn hàng.", "NotFound") : UseCaseResult<OrderDto>.Success(ToOrderDto(order));
    }

    /// <summary>
    /// The whole price calculation, shared by quote and placement. Order of checks:
    /// 1) CheckoutValidator (address fields, phone, delivery method, SePay, points ≥ 0, note and voucher lengths);
    /// 2) the address is normalised against the Goship catalogue (ADDRESS_INVALID);
    /// 3) the cart has selected lines (CART_EMPTY);
    /// 4) every line: product approved, published, category active and not archived, farm Active and KYC approved, a
    /// primary image, and enough reservable batch stock that does not expire before delivery — explicit batches first,
    /// then earliest expiry (FEFO); price above 0 and not above the base price (otherwise MSG88);
    /// 5) delivery fee per farm: fixed fees from the accepted quote, or Goship with the farm's pickup address
    /// (PICKUP_ADDRESS_MISSING / MSG-CO-05, SHIPPING_RATE_UNAVAILABLE / MSG-CO-02, MSG117);
    /// 6) voucher: an invalid one is dropped with warning MSG116 instead of failing; the discount is capped by the base
    /// and the maximum discount;
    /// 7) points: need a configured policy, must fit the balance and the cap on the subtotal after voucher (MSG-CO-03).
    /// </summary>
    /// <param name="request">Checkout values.</param>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <param name="fixedSellerDeliveryFees">Fees accepted on the quote; when given, Goship is not called and the farms must match.</param>
    /// <returns>The quote with total = subtotal + delivery − voucher − points, or the first failure.</returns>
    private async Task<UseCaseResult<CheckoutQuoteDto>> CalculateAsync(CheckoutRequest request,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<long, decimal>? fixedSellerDeliveryFees = null)
    {
        var validation = await new CheckoutValidator().ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return UseCaseResult<CheckoutQuoteDto>.Validation(validation.Errors
                .GroupBy(x => x.PropertyName)
                .ToDictionary(x => x.Key, x => x.Select(error => error.ErrorMessage).ToArray()));
        }
        var normalizedAddress = await addressCatalog.NormalizeAsync(request.Address,
            cancellationToken);
        if (normalizedAddress is null)
        {
            return UseCaseResult<CheckoutQuoteDto>.Failure("ADDRESS_INVALID",
                "Tỉnh/thành, quận/huyện hoặc phường/xã không hợp lệ. Vui lòng chọn lại địa chỉ.");
        }
        var input = request with
        {
            Address = normalizedAddress
        };
        var items = await repository.SelectedItemsAsync(actor.UserId, cancellationToken);
        if (items.Count == 0)
        {
            return UseCaseResult<CheckoutQuoteDto>.Failure("CART_EMPTY", "Chưa chọn sản phẩm thanh toán.");
        }
        var now = clock.GetUtcNow();
        var days = shippingRates.EstimatedDeliveryDays(input.DeliveryMethod);
        var deliveryAt = now.AddDays(days);
        var deliveryDate = DateOnly.FromDateTime(
            deliveryAt.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var batches = await repository.BatchesAsync(
            items.Select(x => x.ProductId).Distinct().ToList(), cancellationToken);
        var remaining = batches.ToDictionary(x => x.HarvestBatchId, x => x.AvailableQuantity);
        var lines = new List<CheckoutLine>();
        // Allocate explicit batch selections before flexible lines.
        foreach (var item in items.OrderByDescending(x => x.HarvestBatchId.HasValue)
            .ThenBy(x => x.CartItemId))
        {
            var product = item.Product;
            if (item.PreOrderCampaignId.HasValue || item.Quantity <= 0
                || item.Quantity != decimal.Round(item.Quantity, 3)
                || product.BaseRetailPrice <= 0 || product.ApprovalStatus != "Approved"
                || !product.IsPublished || !product.Category.IsActive
                || await repository.IsCategoryArchivedAsync(product.CategoryId, cancellationToken)
                || product.FarmerProfile.User.Status != "Active"
                || product.FarmerProfile.VerificationStatus != "Approved"
                || !product.ProductImages.Any(image => image.IsPrimary))
            {
                return StockFailure(item);
            }
            var needed = item.Quantity;
            var allocations = new List<BatchAllocation>();
            foreach (var batch in batches.Where(x => x.ProductId == item.ProductId
                && (!item.HarvestBatchId.HasValue || x.HarvestBatchId == item.HarvestBatchId)
                && x.IsReservableForCheckout(DateOnly.FromDateTime(now.UtcDateTime))
                && (!x.ExpirationDate.HasValue || x.ExpirationDate > deliveryDate))
                .OrderBy(x => x.ExpirationDate ?? DateOnly.MaxValue)
                .ThenBy(x => x.ActualHarvestDate).ThenBy(x => x.HarvestBatchId))
            {
                var quantity = Math.Min(needed, remaining[batch.HarvestBatchId]);
                if (quantity <= 0)
                {
                    continue;
                }
                allocations.Add(new BatchAllocation(
                    batch.HarvestBatchId, batch.BatchCode, quantity));
                remaining[batch.HarvestBatchId] -= quantity;
                needed -= quantity;
                if (needed == 0)
                {
                    break;
                }
            }
            if (needed > 0)
            {
                return StockFailure(item);
            }
            var price = RetailPricing.UnitPrice(product,
                item.Quantity);
            if (!RetailPricing.IsSellingPriceValid(product, item.Quantity))
            {
                return StockFailure(item);
            }
            lines.Add(Line(item, allocations, price));
        }
        var subtotal = lines.Sum(x => x.Subtotal);
        decimal deliveryFee = 0;
        var sellerDeliveryFees = new Dictionary<long, decimal>();
        var sellerGroups = lines.GroupBy(line => line.FarmerId).ToList();
        if (fixedSellerDeliveryFees is not null)
        {
            if (fixedSellerDeliveryFees.Count != sellerGroups.Count
                || sellerGroups.Any(group => !fixedSellerDeliveryFees.TryGetValue(group.Key, out var fee)
                    || fee < 0))
            {
                return UseCaseResult<CheckoutQuoteDto>.Failure("MSG118",
                    "Phí vận chuyển trong báo giá không khớp với giỏ hàng hiện tại. Hãy tính lại checkout.",
                    "Conflict");
            }
            foreach (var group in sellerGroups)
            {
                var fee = fixedSellerDeliveryFees[group.Key];
                sellerDeliveryFees[group.Key] = fee;
                deliveryFee += fee;
            }
        }
        else
        {
            // UC-RC-02 Step 5: each farm's pickup address comes from its Farmer profile.
            var pickups = items.Select(item => item.Product.FarmerProfile).DistinctBy(farm => farm.FarmerProfileId)
                .ToDictionary(farm => farm.FarmerProfileId, farm => farm.HasPickupAddress
                    ? new ShippingPickup(farm.PickupProvinceCode!, farm.PickupDistrictCode!,
                        farm.PickupWardCode) : null);
            foreach (var sellerLines in sellerGroups)
            {
                if (!shippingRates.HasPickupAddress(sellerLines.Key, pickups.GetValueOrDefault(sellerLines.Key)))
                {
                    string farmName = items.First(item => item.Product.FarmerProfile.FarmerProfileId == sellerLines.Key)
                        .Product.FarmerProfile.FarmName;
                    return UseCaseResult<CheckoutQuoteDto>.Failure("PICKUP_ADDRESS_MISSING",
                        $"Nông trại {farmName} chưa cài đặt địa chỉ lấy hàng nên chưa tính được phí giao hàng. "
                        + "Vui lòng bỏ sản phẩm của nông trại này khỏi đơn hoặc quay lại sau."); // MSG-CO-05
                }
                var shippingRate = await shippingRates.GetRateAsync(new ShippingRateRequest(
                    sellerLines.Key, input.Address,
                    sellerLines.Select(line => new ShippingPackageLine(line.Unit, line.Quantity)).ToList(),
                    sellerLines.Sum(line => line.Subtotal), input.DeliveryMethod,
                    pickups.GetValueOrDefault(sellerLines.Key)), cancellationToken);
                if (shippingRate is null)
                {
                    return UseCaseResult<CheckoutQuoteDto>.Failure("SHIPPING_RATE_UNAVAILABLE",
                        "Hiện chưa tính được phí giao hàng. Vui lòng thử lại."); // MSG-CO-02
                }
                if (!shippingRate.IsSupported || shippingRate.Fee is null)
                {
                    return UseCaseResult<CheckoutQuoteDto>.Failure("MSG117",
                        "Địa chỉ giao hàng này chưa có dịch vụ vận chuyển. Vui lòng chọn hoặc nhập địa chỉ khác."); // MSG117
                }
                deliveryFee += shippingRate.Fee.Value;
                sellerDeliveryFees[sellerLines.Key] = shippingRate.Fee.Value;
            }
        }
        // BR-PV-01: a code is 4–20 characters A–Z / 0–9, stored in upper case. A code outside that format cannot
        // exist, so it is not looked up and ends as an invalid voucher (MSG116) like any other unusable code.
        var voucherCode = input.VoucherCode?.Trim().ToUpperInvariant();
        var voucher = string.IsNullOrEmpty(voucherCode) || !VoucherCodeFormat.IsMatch(voucherCode) ? null
            : await repository.VoucherAsync(voucherCode, cancellationToken);
        var voucherBase = voucher?.FarmerProfileId is long farmerId
            ? lines.Where(x => x.FarmerId == farmerId).Sum(x => x.Subtotal) : subtotal;
        var voucherDiscount = 0m;
        string? warning = null;
        if (!string.IsNullOrWhiteSpace(input.VoucherCode))
        {
            var reserved = voucher is null ? 0
                : await repository.ReservedVoucherCountAsync(voucher.VoucherId, cancellationToken);
            // GBR-17 / BR-PV-03: the customer must still have a use left on this voucher.
            var customerUses = voucher is null ? 0
                : (await repository.CustomerVoucherUsesAsync(actor.UserId, cancellationToken))
                    .GetValueOrDefault(voucher.VoucherId);
            if (voucher is null || !voucher.IsActive || voucher.StartDate > now.UtcDateTime
                || customerUses >= voucher.PerCustomerLimit
                || voucher.EndDate <= now.UtcDateTime || voucherBase < voucher.MinOrderAmount
                || voucherBase <= 0 || voucher.DiscountValue <= 0
                || voucher.DiscountType is not ("Percentage" or "FixedAmount")
                || voucher.DiscountType == "Percentage" && voucher.DiscountValue > 100
                || voucher.UsageLimit.HasValue
                    && voucher.UsedCount + reserved >= voucher.UsageLimit)
            {
                warning = "MSG116: Voucher không hợp lệ hoặc không áp dụng; đã bỏ giảm giá.";
                input = input with { VoucherCode = null };
                voucher = null;
            }
            else
            {
                voucherDiscount = RetailPricing.Money(voucher.DiscountType == "Percentage"
                    ? voucherBase * voucher.DiscountValue / 100 : voucher.DiscountValue);
                voucherDiscount = Math.Min(voucherBase,
                    Math.Min(voucherDiscount, voucher.MaxDiscountAmount ?? voucherBase));
                input = input with { VoucherCode = voucher.VoucherCode };
            }
        }
        var pointsDiscount = 0m;
        long? maxPoints = null;
        var limit = 0m;
        var balance = 0L;
        if (policy.PointValueVnd is > 0 && policy.MaximumPointDiscountPercent is not null)
        {
            // BR-RP-01..03: points discount the item subtotal after voucher, up to the cap. The most points this
            // order accepts is returned with every quote so "Dùng hết" can fill it without a failed quote.
            limit = RetailPricing.Money((subtotal - voucherDiscount)
                * policy.MaximumPointDiscountPercent.Value / 100);
            balance = await repository.PointsAsync(actor.UserId, cancellationToken);
            maxPoints = Math.Max(0, Math.Min(balance,
                (long)Math.Floor(limit / policy.PointValueVnd.Value)));
        }
        if (input.Points > 0)
        {
            if (maxPoints is null)
            {
                return UseCaseResult<CheckoutQuoteDto>.Failure("POINT_POLICY_UNAVAILABLE",
                    "Chưa cấu hình chính sách quy đổi điểm. Có thể tiếp tục với 0 điểm.");
            }
            pointsDiscount = RetailPricing.Money(input.Points * policy.PointValueVnd!.Value);
            // BR-RP-04 / MSG-CO-03: reject and tell the customer the most points this order accepts.
            if (input.Points > balance || pointsDiscount > limit)
            {
                return UseCaseResult<CheckoutQuoteDto>.Failure("POINTS_INVALID",
                    "Điểm thưởng vượt số dư hoặc mức giảm cho phép. "
                    + $"Đơn này dùng tối đa {maxPoints} điểm.");
            }
        }
        return UseCaseResult<CheckoutQuoteDto>.Success(new CheckoutQuoteDto(Guid.NewGuid(), input,
            lines.OrderBy(x => x.CartItemId).ToList(), subtotal, deliveryFee, voucherDiscount,
            pointsDiscount, subtotal + deliveryFee - voucherDiscount - pointsDiscount,
            now.AddMinutes(policy.QuoteMinutes), deliveryAt, voucher?.VoucherId,
            voucher?.FarmerProfileId, warning, sellerDeliveryFees, maxPoints));
    }

    /// <summary>
    /// Creates the order (code RC-{guid}, PendingPayment, reservation expiry = now + ReservationMinutes) with an address
    /// snapshot, and one seller order per farm. The voucher discount is split by farm subtotal (a farm voucher goes to
    /// that farm only); points are split by what is left after the voucher; each seller order keeps its own delivery fee.
    /// </summary>
    /// <param name="quote">Recalculated quote.</param>
    /// <param name="request">Place request (quote id and key).</param>
    /// <returns>The order, not yet added.</returns>
    private Order BuildOrder(CheckoutQuoteDto quote, PlaceOrderRequest request)
    {
        var now = clock.GetUtcNow();
        var address = quote.Input.Address;
        var order = new Order
        {
            BuyerUserId = actor.UserId, OrderCode = $"RC-{Guid.NewGuid():N}", OrderType = "Retail",
            OrderDate = now.UtcDateTime,
            ExpectedDeliveryDate = quote.ExpectedDeliveryAt.UtcDateTime,
            ShippingAddress =
                $"{address.Detail}, {address.Ward}, {address.District}, {address.Province}",
            RecipientNameSnapshot = address.RecipientName, RecipientPhoneSnapshot = address.Phone,
            ProvinceCodeSnapshot = address.ProvinceCode, ProvinceNameSnapshot = address.Province,
            DistrictCodeSnapshot = address.DistrictCode, DistrictNameSnapshot = address.District,
            WardCodeSnapshot = address.WardCode, WardNameSnapshot = address.Ward,
            AddressDetailSnapshot = address.Detail,
            AddressCatalogVersionSnapshot = address.CatalogVersion,
            TotalAmount = quote.Subtotal, DeliveryFee = quote.DeliveryFee,
            DiscountAmount = quote.VoucherDiscount + quote.PointsDiscount,
            FinalAmount = quote.Total,
            VoucherDiscount = quote.VoucherDiscount, PointDiscount = quote.PointsDiscount,
            RedeemedPoints = quote.Input.Points, VoucherCodeSnapshot = quote.Input.VoucherCode,
            OrderStatus = "PendingPayment", ReservationExpiresAt = now.AddMinutes(
                policy.ReservationMinutes).UtcDateTime,
            RetailQuoteId = request.QuoteId, CheckoutRequestKey = request.RequestKey,
            CheckoutCommittedAt = now.UtcDateTime, DeliveryMethod = quote.Input.DeliveryMethod,
            PaymentMethod = quote.Input.PaymentMethod, OrderNotes = quote.Input.Notes
        };
        FinancePaymentRules.AddSePayRequest(order);
        var groups = quote.Lines.GroupBy(x => x.FarmerId).OrderBy(x => x.Key).ToList();
        var subtotals = groups.Select(x => x.Sum(line => line.Subtotal)).ToList();
        var voucherShares = quote.VoucherFarmerId is null
            ? RetailPricing.Split(quote.VoucherDiscount, subtotals)
            : groups.Select(x => x.Key == quote.VoucherFarmerId ? quote.VoucherDiscount : 0m)
                .ToList();
        var pointWeights = subtotals.Select((x, index) => x - voucherShares[index]).ToList();
        var pointShares = pointWeights.Sum() == 0 ? groups.Select(_ => 0m).ToList()
            : RetailPricing.Split(quote.PointsDiscount, pointWeights);
        for (var index = 0; index < groups.Count; index++)
        {
            var discount = voucherShares[index] + pointShares[index];
            var fee = quote.SellerDeliveryFees?.GetValueOrDefault(groups[index].Key)
                ?? quote.DeliveryFee / groups.Count;
            order.SellerOrders.Add(new SellerOrder
            {
                FarmerProfileId = groups[index].Key,
                SellerNameSnapshot = groups[index].First().SellerName,
                SellerOrderCode = $"{order.OrderCode}-{index + 1}", Subtotal = subtotals[index],
                DiscountShare = discount, DeliveryFee = fee,
                FinalAmount = subtotals[index] + fee - discount, Status = "PendingPayment"
            });
        }
        return order;
    }

    /// <summary>
    /// Adds an order item and reserves each allocated batch quantity: the batch reserved quantity grows, an allocation
    /// row is created (Reserved, expires with the order) and an inventory movement "Reserve" is logged with an
    /// idempotency key.
    /// </summary>
    /// <param name="seller">Seller order receiving the item.</param>
    /// <param name="line">Calculated line with its batch allocations.</param>
    /// <param name="batches">Tracked batches of the products.</param>
    /// <param name="order">Parent order (code and expiry).</param>
    /// <param name="key">Checkout request key.</param>
    private void AddOrderLine(SellerOrder seller, CheckoutLine line,
        IReadOnlyList<HarvestBatch> batches, Order order, string key)
    {
        var item = new OrderItem
        {
            ProductId = line.ProductId, ProductNameSnapshot = line.ProductName,
            Quantity = line.Quantity, UnitPriceSnapshot = line.UnitPrice, UnitSnapshot = line.Unit,
            SubTotal = line.Subtotal, ItemStatus = "Allocated"
        };
        seller.OrderItems.Add(item);
        var sequence = 0;
        foreach (var allocation in line.Allocations)
        {
            var batch = batches.Single(x => x.HarvestBatchId == allocation.BatchId);
            batch.Reserve(allocation.Quantity,
                DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
            var reservation = new OrderItemBatchAllocation
            {
                HarvestBatchId = batch.HarvestBatchId, AllocatedQuantity = allocation.Quantity,
                AllocationSequence = ++sequence, AllocationStatus = "Reserved",
                ReservedAt = clock.GetUtcNow().UtcDateTime, ExpiresAt = order.ReservationExpiresAt
            };
            item.OrderItemBatchAllocations.Add(reservation);
            repository.AddMovement(new InventoryMovement
            {
                HarvestBatchId = batch.HarvestBatchId, OrderItemBatchAllocation = reservation,
                RecordedByUserId = actor.UserId, MovementType = "Reserve",
                QuantityChange = -allocation.Quantity, Reason = order.OrderCode,
                OccurredAt = clock.GetUtcNow().UtcDateTime,
                RequestKey = $"reserve:{key}:{line.CartItemId}:{batch.HarvestBatchId}"
            });
        }
    }

    /// <summary>
    /// Holds one use of the voucher (Reserved until payment or expiry). A farm voucher is linked to that farm's seller
    /// order so the platform fee base can deduct it (BR-FEE-06).
    /// </summary>
    /// <param name="order">New order.</param>
    /// <param name="quote">Quote with the chosen voucher.</param>
    private void AddVoucherReservation(Order order, CheckoutQuoteDto quote)
    {
        if (quote.VoucherId is not long voucherId)
        {
            return;
        }
        order.VoucherRedemptions.Add(new VoucherRedemption
        {
            VoucherId = voucherId, DiscountSnapshot = quote.VoucherDiscount, Status = "Reserved",
            ReservedAt = clock.GetUtcNow().UtcDateTime, ExpiresAt = order.ReservationExpiresAt,
            SellerOrder = quote.VoucherFarmerId is long farmerId
                ? order.SellerOrders.Single(x => x.FarmerProfileId == farmerId) : null
        });
    }

    /// <summary>
    /// Reads the caller from the database: role RetailCustomer, Active and not temporarily locked.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <returns>True when the caller may check out.</returns>
    private async Task<bool> IsRetailCustomerAsync(CancellationToken cancellationToken)
    {
        var user = await accounts.FindActorAsync(actor.UserId, cancellationToken);
        return user is not null && user.Role == "RetailCustomer" && user.Status == "Active"
            && !user.IsTemporarilyLocked(clock.GetUtcNow());
    }

    /// <summary>
    /// Maps a cart item to a checkout line with its price, subtotal, primary image and batch allocations.
    /// </summary>
    /// <param name="item">Cart item with product and farm.</param>
    /// <param name="allocations">Batches chosen for it.</param>
    /// <param name="price">Unit price.</param>
    /// <returns>The line.</returns>
    private static CheckoutLine Line(CartItem item, IReadOnlyList<BatchAllocation> allocations,
        decimal price)
    {
        return new CheckoutLine(item.CartItemId, item.ProductId, item.Product.FarmerProfileId,
            item.Product.ProductName, item.Product.FarmerProfile.FarmName, item.Product.Unit,
            item.Quantity, price, RetailPricing.Money(price * item.Quantity),
            item.Product.ProductImages.FirstOrDefault(image => image.IsPrimary)?.ImageUrl,
            allocations);
    }

    /// <summary>
    /// True when the recalculated quote keeps every commercial term of the accepted one: subtotal, total, delivery
    /// fees per farm, voucher and discounts, input and lines. A different batch allocation is allowed.
    /// </summary>
    /// <param name="accepted">Quote the customer accepted.</param>
    /// <param name="current">Quote recalculated now.</param>
    /// <returns>True when the order may be placed.</returns>
    private static bool SameCommercialTerms(CheckoutQuoteDto accepted, CheckoutQuoteDto current)
    {
        // A new FEFO allocation is allowed when commercial terms stay unchanged and stock exists.
        return accepted.Subtotal == current.Subtotal && accepted.Total == current.Total
            && accepted.DeliveryFee == current.DeliveryFee
            && accepted.VoucherId == current.VoucherId
            && accepted.VoucherDiscount == current.VoucherDiscount
            && accepted.PointsDiscount == current.PointsDiscount
            && (accepted.SellerDeliveryFees ?? new Dictionary<long, decimal>()).OrderBy(x => x.Key)
                .SequenceEqual((current.SellerDeliveryFees ?? new Dictionary<long, decimal>())
                    .OrderBy(x => x.Key))
            && accepted.Input == current.Input
            && accepted.Lines.Select(x => (x.CartItemId, x.ProductId, x.FarmerId, x.Unit,
                x.Quantity, x.UnitPrice, x.Subtotal)).SequenceEqual(current.Lines.Select(x =>
                    (x.CartItemId, x.ProductId, x.FarmerId, x.Unit,
                        x.Quantity, x.UnitPrice, x.Subtotal)));
    }

    /// <summary>
    /// Maps the order for the payment page, with MSG119 for a repeated request.
    /// </summary>
    /// <param name="order">Order.</param>
    /// <param name="duplicate">True when the request was already processed.</param>
    /// <returns>The DTO.</returns>
    private static OrderDto ToOrderDto(Order order, bool duplicate = false)
    {
        return new OrderDto(order.OrderId, order.OrderCode, order.OrderStatus, order.FinalAmount,
            new DateTimeOffset(DateTime.SpecifyKind(order.ReservationExpiresAt!.Value,
                DateTimeKind.Utc)), order.PaymentMethod!, null, duplicate,
            duplicate ? "MSG119: Yêu cầu đã được xử lý. Không tạo thêm đơn hoặc giữ hàng lần nữa."
                : "Checkout đã hoàn tất. Vui lòng chuyển khoản đúng tổng tiền hiển thị trong thông tin đơn hàng.");
    }

    /// <summary>
    /// 403 FORBIDDEN: only an active Retail Customer may check out.
    /// </summary>
    /// <typeparam name="T">Result payload type.</typeparam>
    /// <returns>Failure result.</returns>
    private static UseCaseResult<T> Denied<T>() => UseCaseResult<T>.Failure("FORBIDDEN",
        "Chỉ khách hàng bán lẻ có tài khoản hoạt động được thanh toán.", "Forbidden");

    /// <summary>
    /// 409 MSG88: the product cannot be delivered (not sellable or not enough valid stock). The cart line is
    /// deselected so the Shopping Cart shows it unselected when the customer returns there; the caller saves it.
    /// </summary>
    /// <param name="item">Tracked cart line that failed.</param>
    /// <returns>Failure result.</returns>
    private static UseCaseResult<CheckoutQuoteDto> StockFailure(CartItem item)
    {
        item.DeselectUnavailable();
        return UseCaseResult<CheckoutQuoteDto>.Failure("MSG88",
            CartMessages.UnavailableAtCheckout(item.Product.ProductName), "Conflict");
    }

    /// <summary>
    /// True for MSG88, whose cart deselection must be saved even though no order is created.
    /// </summary>
    /// <param name="error">Failure of the calculation.</param>
    /// <returns>True when the deselected cart line must be saved.</returns>
    private static bool IsUnavailable(Error? error) => error?.Code == "MSG88";
}
