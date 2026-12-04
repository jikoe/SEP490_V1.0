namespace AgriSustain.Application.Common;

/// <summary>UC-CS-03 messages (MSG-CS-12 to MSG-CS-20, MSG-OC-23 to MSG-OC-24 in Report 3).</summary>
public static class OfftakeDisputeMessages
{
    public const string Forbidden = "Bạn không có quyền xử lý tranh chấp giao hàng.";
    public const string NotFound = "Không tìm thấy hồ sơ tranh chấp giao hàng.";
    public const string Stale = "Hồ sơ đã thay đổi hoặc đã có quyết định. Vui lòng tải lại.";
    public const string SaveFailed = "Chưa lưu được thao tác. Vui lòng thử lại.";
    public const string PartyRequired = "Chọn bên cần bổ sung bằng chứng.";
    public const string NoteRequired = "Nội dung yêu cầu phải từ 10 đến 1.000 ký tự.";
    public const string AlreadyRequested = "Bên này đang có yêu cầu bổ sung chưa đến hạn.";
    public const string WaitingEvidence = "Đang chờ bổ sung bằng chứng. Chỉ quyết định sau khi bên được yêu cầu phản hồi hoặc hết hạn.";
    public const string NotInspected = "Doanh nghiệp chưa kiểm nhận lô giao. Yêu cầu doanh nghiệp ghi nhận số lượng nhận trước khi quyết định.";
    public const string FaultRequired = "Chọn bên có lỗi hoặc ghi nhận chưa đủ căn cứ quy lỗi.";
    public const string ReasonRequired = "Căn cứ quyết định phải từ 20 đến 1.000 ký tự.";
    public const string Quantities = "Nhập số nghiệm thu cuối cho từng lô, không vượt số đã nhận.";
    public const string Saved = "Đã ghi nhận quyết định cho hồ sơ";
    public const string PartyNote = "Giải trình phải từ 15 đến 2.000 ký tự.";
    public const string PartyFiles = "Đính kèm từ 1 đến 5 tệp bằng chứng hợp lệ.";
    public const string Closed = "Hồ sơ tranh chấp đã đóng.";
    public const string Decided = "Customer Support đã quyết định hồ sơ tranh chấp giao hàng.";
    public const string FirstResponse = "Hồ sơ tranh chấp đã chuyển Customer Support. Bên còn lại vui lòng gửi giải trình và bằng chứng.";

    public static string FaultLabel(string? party) => party switch
    {
        "Farmer" => "Bên có lỗi: Nông dân.",
        "WholesaleBuyer" => "Bên có lỗi: Doanh nghiệp mua hàng.",
        _ => "Chưa đủ căn cứ quy lỗi cho bên nào.",
    };
}
