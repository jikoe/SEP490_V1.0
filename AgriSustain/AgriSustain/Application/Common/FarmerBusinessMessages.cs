namespace AgriSustain.Application.Common;

/// <summary>Vietnamese UI wording for Report 3, V.2. Codes are transport metadata only.</summary>
public static class FarmerBusinessMessages
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["MSG02"] = SharedFeatureMessages.RequiredFields,
        ["MSG104"] =
            "Các bên đã xác nhận cùng phiên bản điều khoản. Việc thực hiện vẫn phụ thuộc điều kiện tiền cọc đã thỏa thuận.",
        ["MSG105"] = "Đã gửi phản hồi từ chối đề xuất đến doanh nghiệp mua hàng.",
        ["MSG106"] =
            "Hợp đồng có cập nhật về đề nghị chấm dứt. Mở hồ sơ để xem bước xử lý tiếp theo.",
        ["MSG107"] =
            "Đã lưu đề nghị hoặc phản hồi chấm dứt hợp đồng.",
        ["MSG109"] = OfftakeWorkflowMessages.RequiredReason,
        ["MSG110"] = "Không có dữ liệu doanh thu phù hợp với tiêu chí đã chọn.",
        ["MSG111"] = SharedFeatureMessages.InvalidDateRange,
        ["MSG120"] = "Thông tin không hợp lệ. Vui lòng kiểm tra lại.",
        ["MSG121"] = "Bạn không có quyền truy cập hoặc thực hiện thao tác này.",
        ["MSG122"] =
            "Dữ liệu đã thay đổi hoặc yêu cầu xung đột. Vui lòng tải lại; không thực hiện thao tác trùng.",
        ["MSG123"] = "Không thể lưu dữ liệu hoặc bằng chứng. Vui lòng thử lại.",
        ["MSG124"] = "Không có hợp đồng phù hợp với bộ lọc.",
        ["MSG125"] = "Không thể xuất báo cáo. Vui lòng thử lại.",
        ["MSG126"] = SharedFeatureMessages.LoadFailed,
        ["MSG127"] = "Báo cáo đã sẵn sàng để tải xuống.",
        ["MSG130"] =
            "Không thể đơn phương sửa các cam kết đã thực hiện hoặc có nghĩa vụ được bảo vệ.",
        ["MSG131"] = "Trạng thái hiện tại không cho phép thực hiện thao tác này.",
        ["MSG139"] =
            "Lô hàng không đủ điều kiện giao: kiểm tra thu hoạch thực tế, tồn kho, hạn sử dụng và mã QR.",
        ["MSG145"] =
            "Đã gửi báo cáo chậm hoặc thiếu hàng và phương án đề xuất. Điều khoản đã thống nhất được giữ nguyên.",
        ["MSG151"] =
            "Đã ghi nhận xác nhận của bạn. Đang chờ các xác nhận còn lại trên cùng phiên bản điều khoản.",
        ["MSG152"] = "Hợp đồng đang chờ xác minh đủ tiền cọc theo thỏa thuận.",
        ["MSG153"] = "Hợp đồng đã đủ xác nhận và điều kiện tiền cọc, có thể thực hiện.",
        ["MSG154"] = "Đã gửi đề nghị sửa đổi. Vui lòng chờ bên mua chỉnh sửa và gửi lại đề xuất.",
        ["MSG155"] = "Đã ghi nhận giao hàng. Bên mua có thể kiểm nhận lô vừa giao.",
        ["MSG156"] = "Đợt giao có chênh lệch chưa được giải quyết.",
        ["MSG157"] = "Đang hiển thị kết quả thống nhất đã được ghi nhận.",
        ["MSG158"] = "Đã chuyển đề nghị xem xét tranh chấp đến người có thẩm quyền.",
        ["MSG159"] =
            "Hợp đồng đã hoàn thành. Bên mua đã kiểm nhận đủ hàng và hệ thống đã xác minh thanh toán đầy đủ.",
        ["MSG160"] = "Hợp đồng đã chấm dứt. Xem tình trạng quyết toán trong chi tiết hợp đồng.",
        ["MSG161"] = "Đề nghị chấm dứt đã bị từ chối; điều khoản hiện tại được giữ nguyên.",
        ["MSG162"] =
            "Khoản tiền hoặc nghĩa vụ tài chính đang chờ xử lý, chưa phải chuyển khoản hoàn tất.",
        ["MSG163"] = "Điều khoản đã có phiên bản mới. Vui lòng tải lại trước khi xác nhận.",
        ["MSG-OC-01"] =
            "Đã gửi giải trình và bằng chứng chênh lệch. Phản hồi không tự thay đổi kết quả nghiệm thu.",
        ["MSG-OC-02"] = "Hợp đồng còn hàng chưa được bên mua kiểm nhận hoặc chấp nhận đủ.",
        ["MSG-OC-03"] = "Hợp đồng còn hóa đơn hoặc khoản bên mua phải thanh toán chưa được xác minh đầy đủ.",
        ["MSG-OC-04"] = "Tiền cọc còn chờ áp dụng vào hóa đơn hoặc xử lý hoàn tiền.",
        ["MSG-OC-05"] = "Hợp đồng còn khoản hoàn tiền đang xử lý.",
        ["MSG-OC-06"] = "Hợp đồng có đề nghị chấm dứt đang chờ xem xét.",
        ["MSG-OC-07"] = "Hệ thống chưa ghi nhận hợp đồng hoàn thành.",
        ["MSG-OC-08"] = "Đã gửi mức cọc đề xuất để doanh nghiệp xác nhận.",
        ["MSG-OC-09"] = "Phiên bản đề xuất đã hết hạn phản hồi.",
        ["MSG-OC-10"] = "Hợp đồng đã bị hủy vì tiền cọc chưa được xác minh đủ trước hạn.",
        ["MSG-OC-11"] = "Số lượng phải đạt mức bán sỉ tối thiểu và nằm trong năng lực còn có thể cam kết của một mùa vụ đủ điều kiện.",
        ["MSG-OC-26"] = OfftakeWorkflowMessages.InvalidDepositRate,
        ["MSG-OC-27"] = OfftakeWorkflowMessages.SharedDeliveryUpdated,
        ["MSG-OC-28"] = OfftakeWorkflowMessages.Terminated,
        ["MSG-OC-29"] = OfftakeWorkflowMessages.SharedDeliveryEvidence,
        ["OfftakeDepositWindow"] = OfftakeWorkflowMessages.DepositWindow,
        ["OfftakeDepositRevision"] = OfftakeWorkflowMessages.InvalidDepositRevision,
        ["OfftakeTerminationReason"] = OfftakeWorkflowMessages.TerminationReason,
        ["OfftakeTerminationActiveOnly"] = OfftakeWorkflowMessages.TerminationActiveOnly,
        ["MSG-OC-32"] = OfftakeWorkflowMessages.ShortageSubmitted,
        ["MSG-OC-33"] = OfftakeWorkflowMessages.ShortageDecision,
        ["MSG-OC-34"] = OfftakeWorkflowMessages.InspectionOverdue,
        ["MSG-OC-35"] = OfftakeWorkflowMessages.RescheduleAutoRejected,
        ["MSG-OC-36"] = OfftakeWorkflowMessages.ShortageAutoRejected,
        ["MSG-OC-37"] = OfftakeWorkflowMessages.BilateralDisputeExpired,
        ["MSG-CS-12"] = OfftakeDisputeMessages.SupportDecisionSlaOverdue,
        ["MSG-OC-38"] = OfftakeWorkflowMessages.FinalInvoiceOverdue,
        ["MSG-OC-39"] = OfftakeWorkflowMessages.RefundAccountReminder,
        ["MSG-OC-40"] = OfftakeWorkflowMessages.FinanceRefundSlaOverdue,
        ["OfftakeInvoiceSupportRequested"] = OfftakeWorkflowMessages.InvoiceSupportRequested,
        ["OfftakeInvoiceSupportNotEligible"] = OfftakeWorkflowMessages.InvoiceSupportNotEligible,
        ["OfftakeInvoiceSupportAlreadyRequested"] = OfftakeWorkflowMessages.InvoiceSupportAlreadyRequested,
        ["OfftakeShortageQuantity"] = OfftakeWorkflowMessages.InvalidShortageQuantity,
        ["OfftakeRescheduleDate"] = OfftakeWorkflowMessages.InvalidRescheduleDate,
        ["OfftakeRequestPending"] = OfftakeWorkflowMessages.RequestAlreadyPending,
        ["OfftakeWholeRemainder"] = OfftakeWorkflowMessages.ChangeEntireRemainder,
        ["MSG-OC-12"] = "Tiền cọc phải là số nguyên từ 0 đồng đến giá trị hàng hóa của đề xuất.",
        ["MSG-OC-13"] = "Lịch hợp đồng không hợp lệ. Kiểm tra ngày thu hoạch, hiệu lực tối đa 12 tháng và giới hạn 60 ngày sau thu hoạch dự kiến.",
        ["MSG-OC-14"] = "Hợp đồng đã chấm dứt và có khoản cần xử lý. Mở hồ sơ quyết toán để xem chi tiết.",
        ["OfftakeProposalClosed"] = "Đã đóng đề xuất bị từ chối.",
        ["MSG-BIZ-01"] =
            "Thao tác đã được lưu. Một kênh thông báo chưa gửi được và sẽ được thử lại.",
    };

    public static string Text(string code) =>
        All.TryGetValue(code, out var text) ? text : All["MSG120"];
}
