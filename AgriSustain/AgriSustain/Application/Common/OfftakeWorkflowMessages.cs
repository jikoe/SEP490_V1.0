namespace AgriSustain.Application.Common;

public static class OfftakeWorkflowMessages
{
    public const string Forbidden = "Bạn không có quyền thực hiện thao tác này.";
    public const string Missing = "Không tìm thấy hồ sơ phù hợp.";
    public const string Invalid = "Vui lòng kiểm tra thông tin đã nhập.";
    public const string Changed = "Hồ sơ đã thay đổi. Vui lòng tải lại.";
    public const string DepositReturned = "Doanh nghiệp đề nghị xem lại mức cọc.";
    public const string DepositReturnReason = "Vui lòng nhập lý do, tối đa 500 ký tự.";
    public const string ScheduleDecision = "Đã ghi nhận quyết định về lịch giao.";
    public const string ShortageApproved = "Đã duyệt số lượng đề nghị chốt giao thiếu.";
    public const string ShortageRejected = "Đã từ chối đề nghị chốt giao thiếu. Cam kết giao hiện tại giữ nguyên.";
    public const string ShortageApprovalRequired = "Cần có đề nghị chốt giao thiếu đã được duyệt cho đợt này.";
    public const string ShortageQuantityChanged = "Số lượng đề nghị chốt phải khớp với số lượng nghiệm thu khi chốt. Hãy thống nhất và duyệt lại nếu số lượng đã thay đổi.";
    public const string ShortageAgreementRequired = "Vui lòng xác nhận hai bên đã thống nhất xử lý phần thiếu ngoài hệ thống.";
    public const string EvidenceRequested = "Đã gửi yêu cầu bổ sung bằng chứng.";
    public const string EvidenceReceived = "Đã nhận bằng chứng bổ sung.";
    public const string AccountRequired = "Vui lòng xác nhận tài khoản nhận hoàn cọc.";
    public const string Refunded = "Đã xác minh hoàn tiền cọc.";
    public const string AwaitingTransfer = "Giao dịch tiền ra chưa được xác minh hoặc chưa khớp.";
    public const string TransferFailed = "Chỉ chuyển lại sau khi xác nhận tài khoản nguồn chưa bị trừ tiền.";
    public const string GatewayUnavailable = "Chưa thể sử dụng nguồn hoàn cọc đã cấu hình.";
    public const string AccountConfirmed = "Đã xác nhận tài khoản nhận hoàn cọc.";
    public const string DepositOverdue = "Hoàn phần tiền cọc do hợp đồng hủy vì quá hạn đặt cọc.";
    public const string RefundReady = "Đã tạo yêu cầu hoàn cọc cho nhân viên tài chính.";
    public const string DeliveryReviewOnly = "Hồ sơ bao tiêu cần được xử lý theo luồng tranh chấp giao hàng.";
    public const string ShipmentDisputed = "Đợt giao đang tranh chấp, chưa thể chốt hoặc lập hóa đơn.";
    public const string TerminationWithdrawn = "Đã rút yêu cầu chấm dứt. Hợp đồng tiếp tục theo điều khoản hiện hành.";
    public const string DepositWindow = "Hạn đặt cọc phải kết thúc trước ngày giao đầu tiên. Hãy điều chỉnh ngày giao hoặc thời hạn đặt cọc.";
    public const string InvalidDepositRate = "Nhập tỷ lệ đặt cọc nguyên từ 10% đến 80%.";
    public const string RequiredReason = "Vui lòng nhập lý do có nội dung sau khi bỏ khoảng trắng đầu và cuối, tối đa 500 ký tự.";
    public const string InvalidDepositRevision = RequiredReason;
    public const string ShortageSubmitted = "Đã gửi đề nghị chốt giao thiếu.";
    public const string ShortageDecision = "Đã ghi nhận quyết định về đề nghị chốt giao thiếu.";
    public const string InvalidShortageQuantity = "Nhập tổng số lượng chốt lớn hơn 0, ít nhất bằng lượng đã nghiệm thu và thấp hơn cam kết, tối đa 3 chữ số thập phân.";
    public const string InvalidRescheduleDate = "Chọn ngày giao từ hôm nay và trong thời hạn hợp đồng.";
    public const string RequestAlreadyPending = "Đợt giao đã có đề nghị chờ doanh nghiệp xem xét.";
    public const string ShortageUnavailable = "Đợt giao không còn ở trạng thái cho phép chốt theo thực tế.";
    public const string ShortageInspectionRequired = "Cần hoàn tất kiểm nhận và giải quyết các khiếu nại giao hàng trước khi chốt đợt giao.";
    public const string ShortageFinalized = "Đã chốt đợt giao theo thực tế.";
    public const string ShortageFinalizedComplete = "Đã chốt đợt giao theo thực tế và hoàn thành hợp đồng.";
    public const string ShortageFinalizedRefund = "Đã chốt đợt giao theo thực tế và tạo phiếu hoàn phần cọc dư cho doanh nghiệp.";
    public const string ShortageFinalizedInvoice = "Đã chốt đợt giao theo thực tế và phát hành hóa đơn theo số lượng đã nghiệm thu.";
    public static string FinalizedQuantity(decimal quantity, string? unit, string reason) =>
        $"Đã nghiệm thu: {DeliveryQuantity(quantity, unit)}. Lý do: {reason}.";
    public static string ProposalQuantity(decimal quantity, string? unit) =>
        $"Số lượng đề nghị chốt: {DeliveryQuantity(quantity, unit)}.";
    private static string DeliveryQuantity(decimal quantity, string? unit) =>
        string.Join(" ", new[] { quantity.ToString("0.###", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")), unit }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    public const string SharedDeliveryUpdated = "Hồ sơ giao hàng đã được cập nhật.";
    public const string SharedDeliveryEvidence = "Vui lòng nhập nội dung và đính kèm bằng chứng khi mở hồ sơ hoặc khi được yêu cầu.";
    public const string BuyerCancellationRefund = "Hoàn phần tiền cọc đã xác minh sau khi doanh nghiệp hủy hợp đồng.";
    public const string DeliveryAgreement = "Hai bên đã thống nhất số lượng nghiệm thu theo từng lô.";
    public const string SharedDeliveryOnly = "Mở hồ sơ giao hàng chung để trao đổi và thống nhất kết quả.";
    public const string Terminated = "Hợp đồng đã chấm dứt. Vui lòng xem tiến độ quyết toán.";
    public const string TerminationReason = "Nhập lý do chấm dứt hợp đồng (tối đa 500 ký tự).";
    public const string TerminationActiveOnly = "Chỉ được chấm dứt hợp đồng đang thực hiện. Trước khi kích hoạt, chỉ doanh nghiệp được hủy.";
    public const string LegacyCasesOnly = "Chỉ xử lý hồ sơ vi phạm đã mở trước khi áp dụng chấm dứt đơn phương.";
    public const string ChangeEntireRemainder = "Chỉ có thể đổi lịch toàn bộ phần giao còn lại của đợt.";
    public const string BuyerCancelled = "Doanh nghiệp đã hủy hợp đồng trước khi kích hoạt.";
    public const string CancelRefund = "Hoàn phần tiền cọc đã xác minh do doanh nghiệp hủy hợp đồng trước khi kích hoạt.";
    public const string CancelReason = "Vui lòng nhập lý do hủy, tối đa 500 ký tự.";
    public const string FarmerPayoutReady = "Đã tạo phiếu chi tiền cọc cho nông dân. Nông dân cần xác nhận tài khoản nhận tiền.";
    public const string FarmerPayoutReason = "Chi tiền cọc cho nông dân do doanh nghiệp chấm dứt hợp đồng.";
    public const string ContractExpired = "Hợp đồng đã hết hiệu lực giao hàng.";
    public const string InspectionOverdue = "Lô giao đã quá 48 giờ kể từ khi nông dân xác nhận giao hàng nhưng doanh nghiệp chưa hoàn tất kiểm nhận. Vui lòng kiểm nhận ngay; nông dân đã có thể chuyển hồ sơ lên Bộ phận hỗ trợ nếu cần.";
    public const string RescheduleAutoRejected = "Đề nghị đổi lịch giao hàng đã tự động bị từ chối do quá 24 giờ không nhận được phản hồi từ doanh nghiệp. Ngày giao hiện hành của đợt giao được giữ nguyên.";
    public const string ShortageAutoRejected = "Đề nghị chốt giao thiếu đã tự động bị từ chối do quá 24 giờ không nhận được phản hồi từ doanh nghiệp. Số lượng cam kết hiện hành của đợt giao được giữ nguyên.";
    public const string BilateralDisputeExpired = "Thời hạn 48 giờ trao đổi song phương cho khiếu nại giao hàng đã hết mà chưa có phản hồi. Các bên có thể chuyển hồ sơ khiếu nại kèm bằng chứng lên Bộ phận hỗ trợ để xem xét.";
    public const string FinalInvoiceOverdue = "Hóa đơn thanh toán cuối của hợp đồng bao tiêu đã quá hạn. Vui lòng hoàn tất thanh toán ngay; nếu quá hạn từ 24 giờ chưa thanh toán, nông dân có thể gửi yêu cầu hỗ trợ công nợ.";
    public const string RefundAccountReminder = "Phiếu hoàn/chi tiền cọc đã quá 72 giờ nhưng người thụ hưởng chưa xác nhận tài khoản ngân hàng mặc định. Tiền cọc tiếp tục được giữ an toàn cho đến khi tài khoản được xác nhận.";
    public const string FinanceRefundSlaOverdue = "Phiếu hoàn/chi tiền cọc đã đủ điều kiện chuyển tiền quá 3 ngày làm việc nhưng chưa được hoàn tất. Vui lòng kiểm tra trạng thái và đối soát giao dịch đã có trước khi xử lý tiếp.";
    public const string ScheduleProposalExpired = "Đề nghị giao hàng đã quá thời hạn phản hồi 24 giờ và đã tự động bị từ chối.";
    public const string InvoiceFollowUpScope = " Bộ phận hỗ trợ sẽ liên hệ doanh nghiệp ngoài hệ thống để nhắc thanh toán. Yêu cầu này không mở khiếu nại giao hàng và không thay đổi công nợ.";
    public const string InvoiceSupportRequested = "Đã gửi yêu cầu hỗ trợ công nợ hóa đơn quá hạn đến Bộ phận hỗ trợ và thông báo cho doanh nghiệp." + InvoiceFollowUpScope;
    public const string InvoiceSupportNotEligible = "Chỉ được gửi yêu cầu hỗ trợ công nợ khi hóa đơn cuối đã quá hạn thanh toán từ 24 giờ và chưa được thanh toán đủ.";
    public const string InvoiceSupportAlreadyRequested = "Hóa đơn quá hạn này đã được gửi yêu cầu hỗ trợ công nợ trước đó.";
}
