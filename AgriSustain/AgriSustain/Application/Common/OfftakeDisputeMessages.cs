namespace AgriSustain.Application.Common;

/// <summary>UC-WB-07 delivery dispute (DSP) messages exchanged between the Farmer and the WholesaleBuyer.</summary>
public static class OfftakeDisputeMessages
{
    public const string NotFound = "Không tìm thấy hồ sơ tranh chấp giao hàng.";
    public const string Stale = "Hồ sơ đã thay đổi hoặc đã được chốt. Vui lòng tải lại.";
    public const string SaveFailed = "Chưa lưu được thao tác. Vui lòng thử lại.";
    public const string PartyNote = "Nhập nội dung trao đổi, tối đa 2.000 ký tự.";
    public const string PartyFiles = "Đính kèm tối đa 5 tệp bằng chứng hợp lệ (JPG, PNG, PDF).";
    public const string Closed = "Hồ sơ tranh chấp đã được chốt.";
}
