using System.Globalization;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Common;

internal static class OfftakeReviewMessages
{
    public const string Forbidden = "Bạn không có quyền xét yêu cầu chấm dứt hợp đồng.";
    public const string NotFound = "Không tìm thấy yêu cầu chấm dứt hợp đồng.";
    public const string Stale = "Yêu cầu đã được xử lý hoặc hợp đồng đã thay đổi. Vui lòng tải lại.";
    public const string Decision = "Chọn quyết định, nhập lý do và chọn bên vi phạm nếu chấp thuận.";
    public const string Settlement = "Kiểm tra căn cứ và số tiền quyết toán. Khoản xử lý từ tiền đã thu không được vượt số dư còn có thể quyết toán.";
    public const string Beneficiary = "Chọn bên nhận khoản phải trả thêm.";
    public const string FinanceUnavailable = "Chưa có nhân viên tài chính hoạt động để nhận yêu cầu quyết toán.";
    public const string Saved = "Đã ghi nhận quyết định cho yêu cầu";
    public const string SaveFailed = "Chưa thể lưu quyết định. Vui lòng tải lại hồ sơ và thử lại.";
    public const string MissingEvidence = "Không tìm thấy tệp bằng chứng.";
    public const string DecisionAuditAction = "SupportTerminationDecision";
    public static string FinanceReference(ContractTerminationReview review)
    {
        var culture = CultureInfo.GetCultureInfo("vi-VN");
        var details = new List<string> { $"Mã yêu cầu TERM-{review.ContractTerminationRequestId}." };
        if (review.Amount > 0)
        {
            var action = review.Disposition == "Refund" ? "Hoàn cho doanh nghiệp" : "Chi cho nông dân";
            details.Add($"{action}: {review.Amount.ToString("N0", culture)} đ.");
        }
        if (review.AdditionalAmount > 0)
        {
            var party = review.AdditionalBeneficiary == "Farmer" ? "nông dân" : "doanh nghiệp";
            details.Add($"Khoản phải trả thêm cho {party}: {review.AdditionalAmount.ToString("N0", culture)} đ.");
        }
        return string.Join(" ", details);
    }
}
