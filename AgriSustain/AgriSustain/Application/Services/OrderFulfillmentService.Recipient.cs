using System.Text.Json;
using System.Text.RegularExpressions;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

/// <summary>
/// UC-RC-04: the customer corrects the recipient name, phone or street of an order. The ward stays, because the
/// delivery fee and the carrier's route depend on it. Parcels already handed over are corrected at the carrier too.
/// </summary>
public sealed partial class OrderFulfillmentService
{
    public async Task<FeatureResult<UpdateRecipientResult>> UpdateRecipientAsync(long buyerId, long sellerOrderId,
        UpdateRecipientRequest request, CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.RequestKey, "D", out _))
        {
            return FeatureResult<UpdateRecipientResult>.Fail("VALIDATION", FarmerOrderMessages.InvalidAction);
        }
        string name = request.RecipientName?.Trim() ?? "";
        string phone = request.Phone?.Trim() ?? "";
        string detail = request.Detail?.Trim() ?? "";
        if (RecipientErrors(name, phone, detail) is { Count: > 0 } errors)
        {
            return new(default, new FeatureError("VALIDATION", errors.Values.First()[0], errors));
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var parts = await repository.LoadBuyerPartsAsync(buyerId, sellerOrderId, cancellationToken);
        var target = parts.FirstOrDefault(x => x.SellerOrderId == sellerOrderId);
        if (target is null)
        {
            return FeatureResult<UpdateRecipientResult>.Fail("NOT_FOUND", "Không tìm thấy đơn hàng.");
        }
        if (await repository.HasRequestAsync(request.RequestKey!, cancellationToken))
        {
            return FeatureResult<UpdateRecipientResult>.Fail("CONFLICT", FarmerOrderMessages.Stale);
        }
        var order = target.Order;
        if (!RecipientRules.CanEdit(order))
        {
            return FeatureResult<UpdateRecipientResult>.Fail("CONFLICT",
                "Đơn đã giao, đã hủy hoặc đã kết thúc nên không thể sửa thông tin nhận hàng.");
        }

        var old = CurrentRecipient(order);
        var changed = new Recipient(name, phone, detail);
        if (changed == old)
        {
            return FeatureResult<UpdateRecipientResult>.Fail("VALIDATION", "Thông tin nhận hàng chưa có gì thay đổi.");
        }

        var (error, waybills) = await SendRecipientAsync(parts, old, changed, cancellationToken);
        if (error is not null)
        {
            return new(default, error);
        }
        try
        {
            var now = clock.GetUtcNow().UtcDateTime;
            WriteRecipient(order, parts, old, changed, buyerId, "Khách", now);
            repository.AddAudit(new AuditLog
            {
                PerformedByUserId = buyerId, EntityType = "SellerOrder", EntityId = target.SellerOrderId,
                Action = "BuyerUpdateRecipient", TraceId = request.RequestKey, OccurredAt = now,
                OldValue = JsonSerializer.Serialize(old),
                NewValue = JsonSerializer.Serialize(new { changed.Name, changed.Phone, changed.Detail, Waybills = waybills })
            });
            await repository.SaveFulfillmentAsync(target, unitOfWork, cancellationToken);
        }
        catch
        {
            await RestoreRecipientAsync(waybills, old);
            throw;
        }

        return FeatureResult<UpdateRecipientResult>.Ok(new(waybills.Count > 0
            ? "Đã sửa thông tin nhận hàng và cập nhật sang đơn vị vận chuyển."
            : "Đã sửa thông tin nhận hàng."));
    }

    private static Recipient CurrentRecipient(Order order) => new(order.RecipientNameSnapshot,
        order.RecipientPhoneSnapshot,
        string.IsNullOrWhiteSpace(order.AddressDetailSnapshot) ? order.ShippingAddress : order.AddressDetailSnapshot);

    private static IEnumerable<SellerOrder> OpenParts(IEnumerable<SellerOrder> parts) =>
        parts.Where(x => x.Status is not ("Cancelled" or "Rejected"));

    /// <summary>
    /// Corrects the parcels that are with the carrier: all of them or none, so the ones already corrected go back when
    /// a later one fails.
    /// </summary>
    private async Task<(FeatureError? Error, List<string> Waybills)> SendRecipientAsync(IEnumerable<SellerOrder> parts,
        Recipient old, Recipient changed, CancellationToken cancellationToken)
    {
        var waybills = new List<string>();
        foreach (var part in OpenParts(parts).Where(x => RecipientRules.IsWithCarrier(x.Status)))
        {
            if (Waybill(part)?.TrackingNumber is not { } waybill)
            {
                return (new FeatureError("CONFLICT",
                    $"Đơn {part.SellerOrderCode} đang giao nhưng không có mã vận đơn nên không sửa được. Vui lòng liên hệ hỗ trợ."), []);
            }
            waybills.Add(waybill);
        }

        // Listed before the call: a lost answer may still mean that the carrier made the change.
        var corrected = new List<string>();
        try
        {
            foreach (string waybill in waybills)
            {
                corrected.Add(waybill);
                var update = await shipmentBooking.UpdateRecipientAsync(waybill, changed.Name, changed.Phone,
                    changed.Detail, cancellationToken);
                if (!update.Succeeded)
                {
                    if (update.IsRefused)
                    {
                        corrected.Remove(waybill);
                    }
                    await RestoreRecipientAsync(corrected, old);
                    return (new FeatureError(update.IsRefused ? "CONFLICT" : "UNAVAILABLE", update.Error!), []);
                }
            }
        }
        catch
        {
            await RestoreRecipientAsync(corrected, old);
            throw;
        }
        return (null, waybills);
    }

    private static Shipment? Waybill(SellerOrder part) => part.Shipments.OrderByDescending(x => x.ShipmentId)
        .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.TrackingNumber));

    /// <summary>Saves the new recipient on the order, with the history and a notice for each farm.</summary>
    private void WriteRecipient(Order order, IEnumerable<SellerOrder> parts, Recipient old, Recipient changed,
        long actorId, string actorName, DateTime now)
    {
        order.RecipientNameSnapshot = changed.Name;
        order.RecipientPhoneSnapshot = changed.Phone;
        order.AddressDetailSnapshot = changed.Detail;
        string address = string.Join(", ", new[]
        {
            changed.Detail, order.WardNameSnapshot, order.DistrictNameSnapshot, order.ProvinceNameSnapshot
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        order.ShippingAddress = address[..Math.Min(address.Length, 500)];

        string what = string.Join(", ", new[]
        {
            changed.Name == old.Name ? null : "tên người nhận", changed.Phone == old.Phone ? null : "số điện thoại",
            changed.Detail == old.Detail ? null : "số nhà, tên đường"
        }.Where(x => x is not null));
        foreach (var part in OpenParts(parts))
        {
            History(part, actorId, part.Status, $"{actorName} sửa thông tin nhận hàng: {what}", now);
            if (part.Status != "PendingPayment")
            {
                repository.Notify(part.FarmerProfile.UserId, $"{actorName} sửa thông tin nhận hàng",
                    $"{actorName} đã sửa {what} của đơn {part.SellerOrderCode}. "
                    + (RecipientRules.IsWithCarrier(part.Status)
                        ? "Đơn vị vận chuyển đã nhận thông tin mới, bạn không cần làm gì thêm."
                        : "Vui lòng xem lại thông tin trên đơn trước khi đóng gói và giao hàng."),
                    part.SellerOrderId);
            }
        }
    }

    private async Task RestoreRecipientAsync(IEnumerable<string> waybills, Recipient old)
    {
        foreach (string waybill in waybills)
        {
            await shipmentBooking.UpdateRecipientAsync(waybill, old.Name, old.Phone, old.Detail, CancellationToken.None);
        }
    }

    private static Dictionary<string, string[]> RecipientErrors(string name, string phone, string detail)
    {
        var errors = new Dictionary<string, string[]>();
        if (name.Length is < 2 or > 100)
        {
            errors["recipientName"] = ["Tên người nhận phải từ 2 đến 100 ký tự."];
        }
        if (!VietnameseMobile().IsMatch(phone))
        {
            errors["phone"] = ["Số điện thoại di động Việt Nam không hợp lệ."];
        }
        if (detail.Length > 255)
        {
            errors["detail"] = ["Số nhà, tên đường không quá 255 ký tự."];
        }
        else if (!RecipientRules.IsUsableDetail(detail))
        {
            errors["detail"] = [RecipientRules.VagueDetail];
        }
        return errors;
    }

    private sealed record Recipient(string Name, string Phone, string Detail);

    [GeneratedRegex(@"^(0[35789][0-9]{8}|\+84[35789][0-9]{8})\z")]
    private static partial Regex VietnameseMobile();
}
