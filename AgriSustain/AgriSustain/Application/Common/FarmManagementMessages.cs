namespace AgriSustain.Application.Common;

// Vietnamese equivalents of Report-3 V.2; shared by all three farm-management features.
public static class FarmManagementMessages
{
    public const string MSG89 = "Đã tạo kế hoạch mùa vụ thành công.";

    public const string MSG90 = "Đã cập nhật mùa vụ thành công.";

    public const string MSG91 = "Đã hoàn thành và chốt sản lượng thực tế từ các lô thu hoạch.";

    public const string MSG92 = "Ngày thu hoạch dự kiến phải sau ngày bắt đầu, ở tương lai nếu lập mới và thuộc năm theo dõi đối với cây lâu năm.";

    public const string MSG93 = "Sản lượng dự kiến phải lớn hơn 0 và dùng đơn vị nhất quán.";

    public const string MSG94 = "Đã ghi nhận nhật ký canh tác thành công.";

    public const string MSG95 = "Ngày thực hiện không được ở tương lai.";

    public const string MSG96 = "Ảnh bằng chứng phải là JPG, JPEG hoặc PNG và không vượt quá 5 MB mỗi ảnh.";

    public const string MSG97 = "Vui lòng chọn loại hoạt động và nhập mô tả; không được để trống hoặc chỉ nhập khoảng trắng.";

    public const string MSG99 = "Nhãn QR đã sẵn sàng để tải xuống hoặc in; giữ nguyên mã truy xuất hiện có.";

    public const string MSG100 = "Đã cập nhật thông tin lô thu hoạch thành công.";

    public const string MSG101 = "Mã lô đã tồn tại. Vui lòng chọn mã khác.";

    public const string MSG102 = "Hạn sử dụng phải sau ngày thu hoạch.";

    public const string MSG103 = "Số lượng, đơn vị hoặc số dư tồn kho không hợp lệ. Không được ảnh hưởng lượng đã giữ chỗ hoặc đã xuất.";

    public const string MSG120 = "Thông tin chưa hợp lệ. Vui lòng kiểm tra các trường được đánh dấu; dữ liệu hợp lệ đã được giữ lại.";

    public const string MSG121 = "Bạn không có quyền thực hiện thao tác hoặc truy cập dữ liệu của nông trại này. Tài khoản phải hoạt động và hồ sơ nông trại đã được duyệt.";

    public const string MSG122 = "Yêu cầu xung đột với dữ liệu hiện tại hoặc đã được xử lý. Vui lòng tải lại; không thực hiện thao tác trùng lặp.";

    public const string MSG123 = "Không thể lưu dữ liệu hoặc bằng chứng. Không có thay đổi nghiệp vụ dở dang được lưu. Vui lòng thử lại.";

    public const string MSG124 = "Không có dữ liệu phù hợp với điều kiện đã chọn.";

    public const string MSG126 = SharedFeatureMessages.LoadFailed;

    public const string MSG128 = "Mùa vụ đã chuyển sang giai đoạn thu hoạch.";

    public const string MSG129 = "Đã ghi nhận hủy mùa vụ hoặc mất mùa. Lịch sử và các cam kết hiện có được giữ nguyên.";

    public const string MSG130 = "Thay đổi này ảnh hưởng sản lượng hoặc lịch giao đã cam kết nên không thể được chấp nhận.";

    public const string MSG131 = "Không thể thực hiện thao tác ở trạng thái hiện tại hoặc mở lại mùa vụ đã kết thúc.";

    public const string MSG132 = "Đã thêm bản đính chính. Bản gốc, lý do và liên kết đính chính được giữ nguyên.";

    public const string MSG133 = "Giai đoạn này chưa cho phép ghi nhật ký mới. Có thể đính chính hoạt động đã lưu.";

    public static string MSG203(string campaignName) =>
        $"Đã lưu lô. Lô được giữ cho đơn đặt trước của chiến dịch \"{campaignName}\" "
        + "và chưa bán trên sàn cho đến khi bạn mở bán thường.";

    public static string BatchNotHeldForPreOrder(string campaignName, DateOnly minimumExpiry) =>
        $" Lô không đủ hạn sử dụng để giao cho đơn đặt trước của chiến dịch \"{campaignName}\" "
        + $"(cần còn hạn đến ít nhất {minimumExpiry:dd/MM/yyyy}) nên được bán thường trên sàn.";

    public const string MSG135 = "Đã ghi nhận lô thu hoạch, cập nhật sản lượng thực tế và tính lại tồn khả dụng.";

    public const string MSG136 = "Chưa thể cấp QR: cần ngày thu hoạch hợp lệ và ít nhất một nhật ký của mùa vụ hoặc kỳ theo dõi năm.";

    public const string MSG137 = "Đã cấp QR cho lô thu hoạch; mã truy xuất được liên kết cố định với lô này.";

    public const string MSG138 = "Đã lưu điều chỉnh số lượng và cập nhật tồn khả dụng của lô.";
    public const string BatchAdjustmentOnly = "Chỉ có thể điều chỉnh số lượng tồn của lô.";
    public const string BatchAdjustmentQuantity = "Nhập số lượng điều chỉnh khác 0, tối đa 3 chữ số thập phân.";
    public const string BatchAdjustmentBalance = "Không thể giảm quá số lượng tồn khả dụng của lô.";

    public const string MSG139 = "Lô hết hạn, bị thu hồi hoặc bị chặn không đủ điều kiện cấp/cung cấp nhãn QR hoặc phân bổ hàng mới.";

    public static string Field(string label)
    {
        var name = label switch
        {
            "seasonName" => "tên mùa vụ",
            "cropVariety" => "giống cây",
            "cultivatedArea" => "diện tích",
            "yieldUnit" or "unit" => "đơn vị",
            "actionType" => "loại hoạt động",
            "detailDescription" => "mô tả công việc",
            "performedBy" => "người thực hiện",
            "inputMaterial" => "vật tư",
            "dosage" => "liều lượng / cách dùng",
            "correctionReason" => "lý do đính chính",
            "reason" => "lý do",
            "batchCode" => "mã lô",
            "qualityNotes" => "ghi chú chất lượng",
            _ => "thông tin đã nhập"
        };
        return $"Vui lòng kiểm tra {name}; không để trống hoặc chỉ nhập khoảng trắng và không vượt độ dài cho phép.";
    }


    public const string DateRange = "Khoảng ngày không hợp lệ hoặc ngày thực hiện nằm ngoài thời gian cho phép.";

    public const string Quantity = "Nhập số hợp lệ, tối đa 3 chữ số thập phân và trong giới hạn lưu trữ.";

    public const string DuplicateSeason = "Tên mùa vụ đã tồn tại trong nông trại.";

    public const string Unit = "Đơn vị phải nhất quán với sản phẩm hoặc có quy đổi hợp lệ.";

    public const string ProductSeason = "Sản phẩm phải thuộc nông trại và khớp với mùa vụ đã chọn.";

    public const string ProofRequired = "Vui lòng cung cấp ảnh bằng chứng hợp lệ cho thao tác này.";

    public const string StageDate = "Chưa đến ngày bắt đầu trồng hoặc chăm sóc đã lập.";

    public const string Completion = "Ngày hoàn tất phải từ lần thu hoạch gần nhất đến hôm nay, thuộc kỳ theo dõi và sản lượng phải khớp các lô đã ghi nhận.";

    public const string ActualHarvest = "Kiểm tra tổng sản lượng từ các lô đã ghi nhận. Sản lượng phải lớn hơn 0 để hoàn thành.";

    public const string CycleStart = "Ngày bắt đầu chăm sóc phải thuộc năm theo dõi.";

    public const string OrchardSelection = "Vui lòng chọn vườn có sẵn hoặc tạo vườn mới và chọn năm theo dõi.";

    public const string OrchardName = "Vui lòng nhập tên vườn từ 1 đến 150 ký tự.";

    public const string OrchardProduct = "Sản phẩm phải khớp với vườn đã chọn.";

    public const string DuplicateCycle = "Vườn đã có kỳ theo dõi trong năm này.";

    public const string DuplicateOrchard = "Tên vườn đã tồn tại trong nông trại.";

    public const string HarvestStage = "Mùa vụ hoặc kỳ theo dõi chưa cho phép ghi nhận lô thu hoạch.";

    public const string StockInReason = "Ghi nhận thu hoạch thực tế";

    public const string Immutable = "Thông tin định danh và sản lượng nhập kho ban đầu không thể bị ghi đè; hãy dùng thao tác điều chỉnh có lý do.";
}

public sealed class FarmRuleException(
    string message,
    string code = "VALIDATION",
    string? field = null) : Exception(message)
{
    public string Code { get; } = code;

    public string? Field { get; } = field;
}
