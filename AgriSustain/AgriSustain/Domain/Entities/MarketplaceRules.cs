using System.Linq.Expressions;

namespace AgriSustain.Domain.Entities;

public static class MarketplaceRules
{
    public const string ApprovedStatus = "Approved";
    public const string ActiveStatus = "Active";
    public const string AvailableStatus = "Available";
    public const string VerifiedStatus = "Verified";

    /// <summary>
    /// A product customers can see and buy: approved, published, in an active category,
    /// from a verified farm whose account is active. Used by the product page and by the
    /// pre-order box, so both always agree.
    /// </summary>
    public static readonly Expression<Func<Product, bool>> PublicProduct = product =>
        product.ApprovalStatus == ApprovedStatus
        && product.IsPublished
        && product.Category.IsActive
        && product.FarmerProfile.VerificationStatus == ApprovedStatus
        && product.FarmerProfile.User.Status == ActiveStatus;

    private static readonly Func<Product, bool> s_isPublicProduct = PublicProduct.Compile();

    /// <summary>
    /// <see cref="PublicProduct"/> for a product already loaded with its Category and
    /// FarmerProfile.User.
    /// </summary>
    public static bool IsPublicProduct(Product product) => s_isPublicProduct(product);

    public static Expression<Func<HarvestBatch, bool>> AvailableBatch(DateOnly today) => batch =>
        batch.Status == AvailableStatus
        && batch.AvailableQuantity > 0
        && (batch.ExpirationDate == null || batch.ExpirationDate >= today);

    public static Expression<Func<FarmCertificate, bool>> ValidCertificate(DateOnly today) =>
        certificate => (certificate.VerificationStatus == VerifiedStatus
                || certificate.VerificationStatus == ApprovedStatus)
            && certificate.IssueDate <= today
            && (certificate.ExpiryDate == null || certificate.ExpiryDate >= today);

    public static readonly Expression<Func<ProductReview, bool>> PublicReview = review =>
        review.ModerationStatus == ApprovedStatus && review.IsPurchasedVerified;
}
