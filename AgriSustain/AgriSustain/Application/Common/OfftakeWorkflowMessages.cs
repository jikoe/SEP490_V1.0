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
    public const string InvalidDepositRevision = "Nhập lý do điều chỉnh mức cọc từ 20 đến 500 ký tự.";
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
}
