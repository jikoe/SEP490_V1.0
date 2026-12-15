namespace AgriSustain.Application.Common;

/// <summary>UC-WB-07 delivery dispute (DSP) messages exchanged between the Farmer and the WholesaleBuyer.</summary>
public static class OfftakeDisputeMessages
{
    public const string NotFound = "Không tìm thấy hồ sơ tranh chấp giao hàng.";
    public const string Stale = "Hồ sơ đã thay đổi hoặc đã được chốt. Vui lòng tải lại.";
    public const string SaveFailed = "Chưa lưu được thao tác. Vui lòng thử lại.";
    public const string PartyNote = "Nhập nội dung trao đổi, tối đa 500 ký tự.";
    public const string PartyFiles = "Đính kèm tối đa 5 tệp bằng chứng hợp lệ (JPG, PNG, PDF).";
    public const string Closed = "Hồ sơ tranh chấp đã được chốt.";
    public const string ProposalExceedsReceipt = "Số lượng đề xuất vượt số thực nhận đang ghi nhận. Vui lòng chuyển hồ sơ đến Bộ phận hỗ trợ để xác minh.";
    public const string InvalidDecision = "Vui lòng chọn Theo nông dân hoặc Theo doanh nghiệp và nhập lý do quyết định.";
    public const string InvalidReviewNote = "Nhập lý do cần tiếp tục xem xét, tối đa 500 ký tự.";
    public const string ReviewDeferred = "Đã lưu lý do tiếp tục xem xét. Số liệu giao hàng được giữ nguyên.";
    public const string RequestUnavailable = "Yêu cầu bổ sung đã hết hạn, đã được phản hồi hoặc đã thay đổi. Vui lòng tải lại hồ sơ.";
    public const string DecisionNotice = "Đã ghi nhận kết luận khiếu nại giao hàng. Mở hồ sơ để xem kết luận, lý do và kết quả từng lô.";
    public const string InvalidQuantity = "Kiểm tra số lượng từng lô. Số nghiệm thu không vượt số thực nhận đã xác minh.";
    public const string DecisionSaved = "Đã ghi nhận kết quả xử lý hồ sơ giao hàng.";
    public const string NoMatches = "Không có khiếu nại giao hàng phù hợp với bộ lọc.";
    public const string InvalidFilter = "Bộ lọc hồ sơ giao hàng không hợp lệ.";
    public const string Referred = "Hồ sơ giao hàng đã được gửi đến Bộ phận hỗ trợ.";
    public const string SupplementRequired = "Vui lòng gửi bằng chứng khi phản hồi yêu cầu bổ sung.";
    public const string ReferralEvidence = "Đính kèm hoặc chọn bằng chứng đã nộp để gửi Bộ phận hỗ trợ.";
    public const string ReferralNote = "Nhập lý do gửi khiếu nại, tối đa 500 ký tự.";
    public const string Waiting = "Hồ sơ còn chờ phản hồi hoặc bổ sung bằng chứng.";
    public const string Taken = "Đã tiếp nhận hồ sơ.";
    public const string NotAssigned = "Hãy tiếp nhận hồ sơ trước khi xử lý.";
    public const string EvidenceRequest = "Chọn bên cần bổ sung và nhập nội dung yêu cầu, tối đa 500 ký tự.";
    public const string DuplicateRequest = "Bên được chọn đã có yêu cầu bổ sung bằng chứng chưa xử lý.";
    public const string EvidenceRequested = "Đã gửi yêu cầu bổ sung bằng chứng.";
    public const string ReconcileFirst = "Lô đã được ghi nhận vào hóa đơn hoặc dữ liệu chưa nhất quán. Cần đối soát trước khi điều chỉnh.";
    public const string SupportDecisionSlaOverdue = "Hồ sơ khiếu nại giao hàng đã đủ điều kiện kết luận quá 72 giờ nhưng chưa được xử lý xong. Vui lòng ưu tiên xem xét và ban hành quyết định.";
    public const string UninspectedTooEarly = "Chỉ được chuyển lô chưa kiểm nhận lên Bộ phận hỗ trợ sau 48 giờ kể từ thời điểm giao hàng.";
    public const string BuyerMustInspectFirst = "Doanh nghiệp cần thực hiện kiểm nhận lô giao trước khi gửi khiếu nại lên Bộ phận hỗ trợ.";
}
