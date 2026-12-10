using System.Data;
using System.Text.Json;
using AgriSustain.Application.Services;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

internal static class PreOrderPayoutInvoices
{
    public static async Task PrepareAsync(AgriSustainContext db, long farmerId, CancellationToken ct)
    {
        var candidates = db.SellerOrders.Where(seller =>
            seller.FarmerProfileId == farmerId
            && seller.B2bcontractId == null
            && seller.Order.OrderType == PreOrderRules.OrderType
            && seller.ReceivedAt != null
            && (seller.Status == "Completed" || seller.Status == "Received")
            && !seller.Invoices.Any()
            && seller.OrderItems.Any()
            && !seller.OrderItems.Any(item => item.InvoiceLines.Any()
                || item.OrderItemBatchAllocations.Any(allocation =>
                    allocation.ShipmentItems.Any(shipmentItem => shipmentItem.InvoiceLines.Any())))
        );
        var cancelled = db.SellerOrders.Where(seller =>
            seller.FarmerProfileId == farmerId
            && seller.B2bcontractId == null
            && seller.Order.OrderType == PreOrderRules.OrderType
            && seller.Order.SellerOrders.Count == 1
            && seller.Status == "Cancelled"
            && seller.Order.OrderStatus == "Cancelled"
            && !seller.Invoices.Any(invoice => invoice.InvoiceStatus != "Cancelled"
                || invoice.InvoiceNumber.StartsWith(FarmerPayoutRules.PreOrderCompensationPrefix))
            && !seller.OrderItems.Any(item => item.InvoiceLines.Any(line => line.Invoice.InvoiceStatus != "Cancelled"))
        );
        var cancellations = db.AuditLogs.AsNoTracking().Where(log =>
            log.EntityId.HasValue && log.EntityType == "Order" && log.Action == "PreOrderCancel"
            && cancelled.Any(seller => seller.OrderId == log.EntityId)
        );
        if (!await candidates.AnyAsync(ct) && !await cancellations.AnyAsync(ct))
            return;

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.FarmerProfiles.FromSqlInterpolated(
                $"SELECT * FROM dbo.FarmerProfile WITH (UPDLOCK,HOLDLOCK) WHERE FarmerProfileId={farmerId}"
            )
            .AsNoTracking()
            .ToListAsync(ct);
        var sellers = await candidates
            .Include(x => x.OrderItems)
            .Include(x => x.Order).ThenInclude(x => x.PaymentTransactions)
            .ThenInclude(x => x.PaymentInvoiceAllocations)
            .AsSplitQuery()
            .ToListAsync(ct);
        var invoices = new List<Invoice>();
        foreach (var seller in sellers)
        {
            var payments = seller.Order.PaymentTransactions
                .Where(payment => payment.PaidAt.HasValue && FarmerPayoutRules.Captured(payment))
                .OrderBy(payment => payment.PaymentTransactionId)
                .ToList();
            // A placed pre-order has one seller. Do not infer a payout split for inconsistent data.
            if (seller.FinalAmount != seller.Order.FinalAmount
                || payments.Sum(payment => payment.Amount) < seller.Order.FinalAmount)
                continue;

            var items = seller.OrderItems.Where(item => item.SubTotal > 0 && item.Quantity > 0).ToList();
            decimal goods = items.Sum(item => item.SubTotal);
            if (goods <= 0 || goods != seller.Subtotal
                || payments.Sum(AvailableAmount) < goods)
                continue;

            var invoice = new Invoice
            {
                SellerOrderId = seller.SellerOrderId,
                InvoiceNumber = $"PRE-PAYOUT-{seller.SellerOrderId}",
                IssuedAt = seller.ReceivedAt!.Value,
                InvoiceStatus = "Draft",
                TotalAmount = goods,
            };
            foreach (var item in items)
            {
                invoice.InvoiceLines.Add(new InvoiceLine
                {
                    OrderItemId = item.OrderItemId,
                    Quantity = item.Quantity,
                    UnitPriceSnapshot = item.UnitPriceSnapshot,
                    LineAmount = item.SubTotal,
                });
            }
            decimal remaining = goods;
            foreach (var payment in payments)
            {
                decimal applied = Math.Min(remaining, AvailableAmount(payment));
                if (applied <= 0)
                    continue;
                invoice.PaymentInvoiceAllocations.Add(new PaymentInvoiceAllocation
                {
                    PaymentTransactionId = payment.PaymentTransactionId,
                    Amount = applied,
                    RequestKey = $"{invoice.InvoiceNumber}:{payment.PaymentTransactionId}",
                    CreatedAt = payment.PaidAt!.Value > invoice.IssuedAt
                        ? payment.PaidAt.Value
                        : invoice.IssuedAt,
                });
                remaining -= applied;
            }
            invoices.Add(invoice);
        }
        await PrepareCompensationAsync(db, cancelled, cancellations, farmerId, invoices, ct);
        if (invoices.Count > 0)
        {
            // Lines require a Draft invoice, while payment allocations require an Issued invoice.
            var pendingAllocations = invoices.ToDictionary(invoice => invoice,
                invoice => invoice.PaymentInvoiceAllocations.ToList());
            foreach (var invoice in invoices)
                invoice.PaymentInvoiceAllocations.Clear();
            db.Invoices.AddRange(invoices);
            await db.SaveChangesAsync(ct);

            foreach (var invoice in invoices)
                invoice.InvoiceStatus = "Issued";
            await db.SaveChangesAsync(ct);

            foreach (var invoice in invoices)
                foreach (var allocation in pendingAllocations[invoice])
                    invoice.PaymentInvoiceAllocations.Add(allocation);
            await db.SaveChangesAsync(ct);

            foreach (var invoice in invoices)
                invoice.InvoiceStatus = "Paid";
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static async Task PrepareCompensationAsync(
        AgriSustainContext db,
        IQueryable<SellerOrder> cancelled,
        IQueryable<AuditLog> cancellations,
        long farmerId,
        List<Invoice> invoices,
        CancellationToken ct
    )
    {
        var logs = await cancellations.OrderByDescending(log => log.AuditLogId).ToListAsync(ct);
        if (logs.Count == 0)
            return;

        var latest = logs.GroupBy(log => log.EntityId!.Value).ToDictionary(group => group.Key, group => group.First());
        var sellers = await cancelled.Where(seller => cancellations.Any(log => log.EntityId == seller.OrderId))
            .Include(seller => seller.OrderItems)
            .Include(seller => seller.Order).ThenInclude(order => order.PaymentTransactions)
                .ThenInclude(payment => payment.PaymentInvoiceAllocations)
            .Include(seller => seller.Order).ThenInclude(order => order.PaymentTransactions)
                .ThenInclude(payment => payment.RefundTransactions)
            .AsSplitQuery()
            .ToListAsync(ct);
        foreach (var seller in sellers)
        {
            var log = latest[seller.OrderId];
            var item = seller.OrderItems.Count == 1 ? seller.OrderItems.Single() : null;
            var cancellation = ReadCompensation(log.NewValue);
            if (item is null || item.Quantity <= 0 || cancellation is null || cancellation.FarmerProfileId != farmerId
                || item.PreOrderCampaignId != cancellation.PreOrderCampaignId
                || cancellation.Compensation <= 0)
                continue;
            var (expectedRefund, expectedCompensation) = PreOrderRules.RefundAmounts(seller.Order, 90);
            if (cancellation.Compensation != expectedCompensation || cancellation.Refund != expectedRefund
                || expectedRefund <= 0)
                continue;

            var payments = seller.Order.PaymentTransactions.Where(FarmerPayoutRules.Captured)
                .OrderBy(payment => payment.PaymentTransactionId).ToList();
            var cancellationRefunds = payments.SelectMany(payment => payment.RefundTransactions)
                .Where(refund => FarmerPayoutRules.IsPreOrderCancellationRefund(refund, seller.OrderId))
                .ToList();
            if (cancellationRefunds.Any(refund => !FarmerPayoutRules.Refunded(refund))
                || cancellationRefunds.Sum(refund => refund.Amount) != expectedRefund
                || payments.Sum(payment => FarmerPayoutRules.AvailableCompensationFunding(
                    payment, payment.RefundTransactions)) < expectedCompensation)
                continue;

            var invoice = new Invoice
            {
                SellerOrderId = seller.SellerOrderId,
                InvoiceNumber = $"{FarmerPayoutRules.PreOrderCompensationPrefix}{seller.SellerOrderId}",
                IssuedAt = cancellationRefunds.Max(refund => refund.ProcessedAt!.Value),
                InvoiceStatus = "Draft",
                TotalAmount = expectedCompensation,
            };
            invoice.InvoiceLines.Add(new InvoiceLine
            {
                OrderItemId = item.OrderItemId,
                Quantity = item.Quantity,
                UnitPriceSnapshot = decimal.Round(expectedCompensation / item.Quantity, 2),
                LineAmount = expectedCompensation,
            });
            decimal remaining = expectedCompensation;
            foreach (var payment in payments)
            {
                decimal applied = Math.Min(remaining,
                    FarmerPayoutRules.AvailableCompensationFunding(payment, payment.RefundTransactions));
                if (applied <= 0)
                    continue;
                invoice.PaymentInvoiceAllocations.Add(new PaymentInvoiceAllocation
                {
                    PaymentTransactionId = payment.PaymentTransactionId,
                    Amount = applied,
                    RequestKey = $"{invoice.InvoiceNumber}:{payment.PaymentTransactionId}",
                    CreatedAt = invoice.IssuedAt,
                });
                remaining -= applied;
                if (remaining == 0)
                    break;
            }
            invoices.Add(invoice);
        }
    }

    private sealed record CompensationAudit(long FarmerProfileId, long PreOrderCampaignId, decimal Refund, decimal Compensation);

    private static CompensationAudit? ReadCompensation(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<CompensationAudit>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static decimal AvailableAmount(PaymentTransaction payment) =>
        Math.Max(0, payment.Amount - payment.PaymentInvoiceAllocations.Sum(allocation => allocation.Amount));
}
