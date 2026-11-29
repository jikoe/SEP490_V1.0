const orderPaymentDisplay = {
  canPayWholesale: order => order.paymentMethod !== "Contract"
    && order.paymentStatus === "PendingPayment" && order.orderStatus !== "Cancelled",

  label(order, paid, pending) {
    if (order.paymentStatus === "Cancelled" || order.orderStatus === "Cancelled")
      return order.paymentMethod === "Contract" ? "Đã hủy" : "✕ Đã hủy (Quá hạn TT)";

    switch (order.paymentStatus) {
      case "AwaitingInvoice": return "Chưa phát hành hóa đơn";
      case "PartiallyPaid": return "Thanh toán một phần";
      case "Paid": return order.paymentMethod === "Contract" ? "Đã thanh toán hóa đơn" : paid;
      default: return order.paymentMethod === "Contract" ? "Chờ thanh toán hóa đơn" : pending;
    }
  },

  contractLink: order => order.contractId
    ? `contracts.html?record=${encodeURIComponent(order.contractId)}`
    : "contracts.html",
};
