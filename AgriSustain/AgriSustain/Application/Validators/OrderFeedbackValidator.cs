using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Validators;

public static class OrderFeedbackValidator
{
    public const int MaximumAttachments = 5;
    public const int MaximumImageBytes = 5 * 1024 * 1024;
    public const int MaximumVideoBytes = 20 * 1024 * 1024;
    public const string VideoContentType = "video/mp4";
    public const string EvidenceLimitsMessage =
        "Vui lòng đính kèm từ 1 đến 4 ảnh JPG/PNG (tối đa 5 MB mỗi ảnh) và 1 video MP4 (tối đa 20 MB).";
    public const string RefusalEvidenceLimitsMessage =
        "Vui lòng chụp từ 1 đến 4 ảnh JPG/PNG (tối đa 5 MB mỗi ảnh) cho kiện hàng bị từ chối; video MP4 (tối đa 20 MB) không bắt buộc.";

    public static bool IsValid(ReviewSubmission request) =>
        request.Rating is >= 1 and <= 5 && IsTextValid(request.Comment, 1000);

    /// <summary>
    /// Return policy reasons a RetailCustomer may give for delivered fresh produce: not as described, damaged or
    /// bruised, missing items, wrong item, expired or spoiled, other; plus refusal at the door (GBR-24).
    /// </summary>
    public static readonly IReadOnlySet<string> ComplaintReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "NotAsDescribed", "Damaged", "MissingItems", "WrongItem", "Expired", "Other",
        OrderFeedbackRules.RefusedAtDeliveryReason
    };

    public static bool IsValid(ComplaintSubmission request) =>
        request.OrderItemIds is { Count: > 0 }
        && request.OrderItemIds.All(id => id > 0)
        && request.OrderItemIds.Distinct().Count() == request.OrderItemIds.Count
        && request.Reason is not null && ComplaintReasons.Contains(request.Reason)
        && AreQuantitiesValid(request)
        && IsTextValid(request.Description, 500);

    /// <summary>
    /// Requested refund quantities are optional (missing = the whole delivered quantity of each line); when sent,
    /// there is one positive quantity with at most 3 decimals per selected line, in the same order.
    /// The upper bound (delivered quantity) is checked against the order.
    /// </summary>
    public static bool AreQuantitiesValid(ComplaintSubmission request) =>
        request.Quantities is not { Count: > 0 } quantities
        || quantities.Count == request.OrderItemIds.Count
            && quantities.All(quantity => quantity > 0 && decimal.Round(quantity, 3) == quantity);

    public static bool AreFilesValid(IReadOnlyList<FeedbackFile> files) =>
        files.Count is >= 2 and <= MaximumAttachments
        && files.All(file => IsFileValid(file.FileName, file.Length))
        && files.Count(file => EvidenceContentType(file.FileName) == VideoContentType) == 1;

    /// <summary>Refusal at the door: 1–4 photos and at most one optional video (GBR-24).</summary>
    public static bool AreRefusalFilesValid(IReadOnlyList<FeedbackFile> files)
    {
        int videos = files.Count(file => EvidenceContentType(file.FileName) == VideoContentType);
        return files.All(file => IsFileValid(file.FileName, file.Length))
            && files.Count - videos is >= 1 and <= MaximumAttachments - 1
            && videos <= 1;
    }

    public static bool IsFileValid(string name, long length) =>
        EvidenceContentType(name) is { } type && length > 0 && length <= MaximumFileBytes(type);

    public static int MaximumFileBytes(string contentType) =>
        contentType == VideoContentType ? MaximumVideoBytes : MaximumImageBytes;

    public static string? EvidenceContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".mp4" => VideoContentType,
        _ => null
    };

    private static bool IsTextValid(string? text, int maximumLength) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= maximumLength
        && !text.Any(character => char.IsControl(character)
            && character is not ('\r' or '\n' or '\t'));
}
