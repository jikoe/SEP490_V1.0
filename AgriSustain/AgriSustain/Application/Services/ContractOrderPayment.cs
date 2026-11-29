using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public static class ContractOrderPayment
{
    public static bool AppliesTo(Order order) =>
        string.Equals(order.PaymentMethod, "Contract", StringComparison.OrdinalIgnoreCase)
        || order.SellerOrders.Any(seller => seller.B2bcontractId.HasValue);

    public static string Status(IEnumerable<SellerOrder> sellerOrders)
    {
        var milestones = sellerOrders.SelectMany(seller => seller.Shipments)
            .Select(shipment => shipment.ContractMilestone)
            .OfType<ContractMilestone>()
            .DistinctBy(milestone => milestone.ContractMilestoneId)
            .ToList();
        var invoices = milestones.SelectMany(milestone => milestone.Invoices)
            .Where(invoice => invoice.InvoiceStatus != "Cancelled")
            .ToList();

        if (invoices.Count == 0)
            return "AwaitingInvoice";
        if (milestones.All(milestone =>
            milestone.Invoices.Any(invoice => invoice.InvoiceStatus == "Paid")
            && !milestone.Invoices.Any(invoice => invoice.InvoiceStatus != "Cancelled" && invoice.InvoiceStatus != "Paid")))
            return "Paid";

        return invoices.Any(invoice => invoice.InvoiceStatus is "Paid" or "PartiallyPaid")
            ? "PartiallyPaid"
            : "PendingPayment";
    }
}
