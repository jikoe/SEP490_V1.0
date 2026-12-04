namespace AgriSustain.Application.Common;

public static class OfftakeWorkflowMessages
{
    public const string Forbidden = "Bạn không có quyền thực hiện thao tác này.";
    public const string Missing = "Không tìm thấy hồ sơ phù hợp.";
    public const string Invalid = "Vui lòng kiểm tra thông tin đã nhập.";
    public const string Changed = "Hồ sơ đã thay đổi. Vui lòng tải lại.";
    public const string DepositReturned = "Doanh nghiệp đề nghị xem lại mức cọc.";
    public const string ScheduleDecision = "Đã ghi nhận quyết định về lịch giao.";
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
    public const string ContractExpired = "Hợp đồng đã hết hiệu lực giao hàng.";
}
