using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Verification;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces;

public interface IKycVerificationRepository
{
    Task<User?> FindActorAsync(long userId, CancellationToken cancellationToken);

    Task<Page<KycApplicationSummaryDto>> SearchAsync(
        KycApplicationSearch search,
        CancellationToken cancellationToken);

    Task<KycApplicationDetailDto?> GetDetailAsync(
        long userId,
        CancellationToken cancellationToken);

    Task<User?> GetUserForKycReviewAsync(
        long userId,
        CancellationToken cancellationToken);

    Task<FarmCertificate?> FindCertificateAsync(
        long certificateId,
        CancellationToken cancellationToken);

    Task<bool> IsBusinessLicenseDuplicateAsync(
        string businessLicenseNumber,
        long excludeUserId,
        CancellationToken cancellationToken) => Task.FromResult(false);

    void AddAudit(AuditLog audit);

    void AddNotification(Notification notification);

    Task SaveChangesAsync(CancellationToken cancellationToken);

    async Task<bool> TrySaveKycReviewAsync(
        long userId,
        string role,
        string expectedVerificationStatus,
        CancellationToken cancellationToken)
    {
        await SaveChangesAsync(cancellationToken);
        return true;
    }
}

