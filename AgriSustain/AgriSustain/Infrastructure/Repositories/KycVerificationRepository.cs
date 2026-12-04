using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Verification;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class KycVerificationRepository(AgriSustainContext context) : IKycVerificationRepository
{
    public Task<User?> FindActorAsync(long userId, CancellationToken cancellationToken)
    {
        return context.Users.AsNoTracking()
            .SingleOrDefaultAsync(user => user.UserId == userId, cancellationToken);
    }

    public async Task<Page<KycApplicationSummaryDto>> SearchAsync(
        KycApplicationSearch search,
        CancellationToken cancellationToken)
    {
        var query = context.Users.AsNoTracking()
            .Include(u => u.DeliveryAddress)
            .Include(u => u.FarmerProfile)
                .ThenInclude(f => f!.FarmCertificates)
            .Include(u => u.WholesaleBuyerProfile)
            .Where(user =>
                (user.Role == "Farmer" && user.FarmerProfile != null
                    && user.FarmerProfile.VerificationStatus != null
                    && user.FarmerProfile.VerificationStatus != ""
                    && user.FarmerProfile.VerificationStatus != VerificationStatuses.NotSubmitted)
                ||
                (user.Role == "WholesaleBuyer" && user.WholesaleBuyerProfile != null
                    && user.WholesaleBuyerProfile.VerificationStatus != null
                    && user.WholesaleBuyerProfile.VerificationStatus != ""
                    && user.WholesaleBuyerProfile.VerificationStatus != VerificationStatuses.NotSubmitted));

        if (!string.IsNullOrWhiteSpace(search.Role))
        {
            query = query.Where(user => user.Role == search.Role);
        }

        var keyword = !string.IsNullOrWhiteSpace(search.Keyword)
            ? search.Keyword.Trim()
            : search.Search?.Trim();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(user =>
                user.UserId.ToString() == keyword
                || user.Username.Contains(keyword)
                || user.FullName.Contains(keyword)
                || user.Email.Contains(keyword)
                || (user.PhoneNumber != null && user.PhoneNumber.Contains(keyword))
                || (user.FarmerProfile != null && (
                    user.FarmerProfile.FarmName.Contains(keyword)
                    || user.FarmerProfile.RepresentativeName.Contains(keyword)
                    || (user.FarmerProfile.BusinessLicenseNumber != null
                        && user.FarmerProfile.BusinessLicenseNumber.Contains(keyword))))
                || (user.WholesaleBuyerProfile != null && (
                    user.WholesaleBuyerProfile.CompanyName.Contains(keyword)
                    || user.WholesaleBuyerProfile.RepresentativeName.Contains(keyword)
                    || user.WholesaleBuyerProfile.TaxCode.Contains(keyword))));
        }

        var users = await query
            .OrderByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.UserId)
            .ToListAsync(cancellationToken);

        var userIds = users.Select(u => u.UserId).ToList();
        var audits = userIds.Count == 0
            ? []
            : await context.AuditLogs.AsNoTracking()
                .Include(log => log.PerformedByUser)
                .Where(log => log.EntityType == "KycApplication" && log.EntityId != null && userIds.Contains(log.EntityId.Value))
                .OrderByDescending(log => log.OccurredAt)
                .ThenByDescending(log => log.AuditLogId)
                .ToListAsync(cancellationToken);

        var latestAuditByUser = audits
            .Where(log => log.EntityId.HasValue)
            .GroupBy(log => log.EntityId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var mapped = users.Select(user =>
        {
            latestAuditByUser.TryGetValue(user.UserId, out var latestAudit);
            var farm = user.FarmerProfile;
            var wholesale = user.WholesaleBuyerProfile;
            var delivery = user.DeliveryAddress;

            string rawStatus = user.Role switch
            {
                "Farmer" => farm?.VerificationStatus ?? VerificationStatuses.NotSubmitted,
                "WholesaleBuyer" => wholesale?.VerificationStatus ?? VerificationStatuses.NotSubmitted,
                _ => VerificationStatuses.NotSubmitted
            };

            string normalizedStatus = NormalizeStatusForClient(rawStatus);

            var accountStatus = user.Status == "Suspended" ? "Suspended" : user.Status;

            var organizationName = farm?.FarmName ?? wholesale?.CompanyName ?? user.FullName;
            var representativeName = farm?.RepresentativeName ?? wholesale?.RepresentativeName ?? user.FullName;
            var identificationNumber = farm?.BusinessLicenseNumber
                ?? wholesale?.TaxCode
                ?? user.PhoneNumber;
            var address = farm?.Address
                ?? wholesale?.BusinessAddress
                ?? (delivery is null ? null : $"{delivery.AddressDetail}, {delivery.Ward}, {delivery.ProvinceCity}");

            int docCount = farm is not null
                ? Math.Max(1, farm.FarmCertificates.Count)
                : 1;

            int pendingCertificateCount = farm is null
                ? 0
                : farm.FarmCertificates.Count(c =>
                    string.IsNullOrWhiteSpace(c.VerificationStatus)
                    || VerificationStatuses.IsPending(c.VerificationStatus)
                    || string.Equals(c.VerificationStatus, "PendingReview", StringComparison.OrdinalIgnoreCase));

            var reviewedAt = latestAudit?.OccurredAt
                ?? farm?.ApprovedAt
                ?? wholesale?.ApprovedAt;

            return new KycApplicationSummaryDto(
                user.UserId,
                user.Username,
                user.FullName,
                organizationName,
                organizationName,
                representativeName,
                user.Email,
                user.PhoneNumber,
                user.Role,
                accountStatus,
                normalizedStatus,
                identificationNumber,
                address,
                docCount,
                user.CreatedAt,
                reviewedAt,
                latestAudit?.PerformedByUser?.FullName,
                pendingCertificateCount);
        }).ToList();

        var statusFilter = !string.IsNullOrWhiteSpace(search.Status)
            ? search.Status.Trim()
            : search.VerificationStatus?.Trim();

        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            if (string.Equals(statusFilter, "PendingCertificates", StringComparison.OrdinalIgnoreCase)
                || string.Equals(statusFilter, "HasPendingCertificates", StringComparison.OrdinalIgnoreCase))
            {
                mapped = mapped
                    .Where(item => item.PendingCertificateCount > 0)
                    .ToList();
            }
            else
            {
                var normalizedFilter = NormalizeStatusForClient(statusFilter);
                mapped = mapped
                    .Where(item => string.Equals(item.VerificationStatus, normalizedFilter, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
        }

        var ordered = mapped
            .OrderBy(item => item.VerificationStatus == "Pending" ? 0
                : item.PendingCertificateCount > 0 ? 1
                : item.VerificationStatus == VerificationStatuses.AdditionalInfoRequired ? 2
                : item.VerificationStatus == VerificationStatuses.Rejected ? 3
                : item.VerificationStatus == VerificationStatuses.Revoked ? 4 : 5)
            .ThenByDescending(item => item.PendingCertificateCount)
            .ThenByDescending(item => item.SubmittedAt)
            .ThenByDescending(item => item.UserId)
            .ToList();

        var total = ordered.Count;
        var items = ordered
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .ToList();

        return new Page<KycApplicationSummaryDto>(items, total, search.Page, search.PageSize);
    }

    public async Task<KycApplicationDetailDto?> GetDetailAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        var user = await context.Users.AsNoTracking()
            .Include(u => u.DeliveryAddress)
            .Include(u => u.FarmerProfile)
                .ThenInclude(f => f!.FarmCertificates)
            .Include(u => u.WholesaleBuyerProfile)
            .SingleOrDefaultAsync(u => u.UserId == userId, cancellationToken);

        if (user is null || user.Role is not ("Farmer" or "WholesaleBuyer"))
        {
            return null;
        }

        var latestAudit = await context.AuditLogs.AsNoTracking()
            .Include(log => log.PerformedByUser)
            .Where(log => log.EntityType == "KycApplication" && log.EntityId == user.UserId)
            .OrderByDescending(log => log.OccurredAt)
            .ThenByDescending(log => log.AuditLogId)
            .FirstOrDefaultAsync(cancellationToken);

        var farm = user.FarmerProfile;
        var wholesale = user.WholesaleBuyerProfile;
        var delivery = user.DeliveryAddress;

        string rawVerificationStatus = user.Role switch
        {
            "Farmer" => farm?.VerificationStatus ?? VerificationStatuses.NotSubmitted,
            "WholesaleBuyer" => wholesale?.VerificationStatus ?? VerificationStatuses.NotSubmitted,
            _ => VerificationStatuses.NotSubmitted
        };

        string verificationStatus = NormalizeStatusForClient(rawVerificationStatus);

        string accountStatus = user.Status == "Suspended" ? "Suspended" : user.Status;

        var documents = new List<KycDocumentDto>();
        if (farm is not null && farm.FarmCertificates.Count > 0)
        {
            foreach (var cert in farm.FarmCertificates.OrderByDescending(c => c.IssueDate))
            {
                var certStatus = NormalizeStatusForClient(cert.VerificationStatus);
                documents.Add(new KycDocumentDto(
                    cert.FarmCertificateId,
                    cert.FarmCertificateId,
                    cert.CertificateType,
                    cert.CertificateType,
                    cert.CertificateNumber,
                    cert.CertificateNumber,
                    cert.IssuedBy,
                    cert.IssueDate,
                    cert.ExpiryDate,
                    cert.DocumentUrl,
                    certStatus,
                    certStatus,
                    IsCertificate: true));
            }
        }
        else if (farm is not null)
        {
            var licenseNum = farm.BusinessLicenseNumber ?? $"FARM-{user.UserId}";
            documents.Add(new KycDocumentDto(
                farm.FarmerProfileId,
                0,
                "Giấy phép ĐKKD / Chứng nhận hộ nông dân",
                "Giấy phép ĐKKD / Chứng nhận hộ nông dân",
                licenseNum,
                licenseNum,
                "Cơ quan đăng ký kinh doanh địa phương",
                null,
                null,
                null,
                verificationStatus,
                verificationStatus,
                IsCertificate: false));
        }
        else if (wholesale is not null)
        {
            var taxCode = wholesale.TaxCode ?? $"B2B-{user.UserId}";
            documents.Add(new KycDocumentDto(
                wholesale.WholesaleBuyerProfileId,
                0,
                "Giấy chứng nhận đăng ký doanh nghiệp (B2B)",
                "Giấy chứng nhận đăng ký doanh nghiệp (B2B)",
                taxCode,
                taxCode,
                "Sở Kế hoạch và Đầu tư / Cơ quan Thuế",
                null,
                null,
                wholesale.DocumentUrl,
                verificationStatus,
                verificationStatus,
                IsCertificate: false));
        }

        string? address = farm?.Address
            ?? wholesale?.BusinessAddress
            ?? (delivery is null
                ? null
                : $"{delivery.AddressDetail}, {delivery.Ward}, {delivery.ProvinceCity}");

        string? provinceCode = farm?.ProvinceCode ?? delivery?.ProvinceCode;
        string identificationType = user.Role switch
        {
            "Farmer" => "Giấy phép ĐKKD / Mã số hộ nông dân",
            "WholesaleBuyer" => "Mã số thuế doanh nghiệp (MST)",
            _ => "Thông tin định danh pháp lý"
        };
        string? identificationNumber = user.Role switch
        {
            "Farmer" => farm?.BusinessLicenseNumber,
            "WholesaleBuyer" => wholesale?.TaxCode,
            _ => user.PhoneNumber
        };

        DateTime? approvedAt = farm?.ApprovedAt ?? wholesale?.ApprovedAt;
        DateTime? reviewedAt = latestAudit?.OccurredAt ?? approvedAt;
        string? rejectReason = farm?.RejectReason ?? wholesale?.RejectReason ?? latestAudit?.Reason;
        string? entityName = farm?.FarmName ?? wholesale?.CompanyName ?? user.FullName;

        return new KycApplicationDetailDto(
            user.UserId,
            user.Username,
            user.FullName,
            entityName,
            entityName,
            farm?.RepresentativeName ?? wholesale?.RepresentativeName ?? user.FullName,
            user.Email,
            user.PhoneNumber,
            user.Role,
            accountStatus,
            user.IsEmailVerified,
            user.CreatedAt,
            user.CreatedAt,
            address,
            provinceCode,
            wholesale?.BusinessType ?? "Nông hộ / Trang trại sản xuất",
            farm?.ProductionScale,
            farm?.CultivationZone,
            farm?.Gpscoordinates,
            identificationType,
            identificationNumber,
            verificationStatus,
            approvedAt,
            reviewedAt,
            latestAudit?.PerformedByUser?.FullName,
            rejectReason,
            documents,
            KycVerificationService.ComputeConcurrencyVersion(user));
    }

    public Task<User?> GetUserForKycReviewAsync(long userId, CancellationToken cancellationToken)
    {
        return context.Users
            .Include(u => u.FarmerProfile)
                .ThenInclude(f => f!.FarmCertificates)
            .Include(u => u.WholesaleBuyerProfile)
            .SingleOrDefaultAsync(u => u.UserId == userId, cancellationToken);
    }

    public Task<FarmCertificate?> FindCertificateAsync(long certificateId, CancellationToken cancellationToken)
    {
        return context.FarmCertificates
            .Include(c => c.FarmerProfile)
                .ThenInclude(f => f.User)
            .SingleOrDefaultAsync(c => c.FarmCertificateId == certificateId, cancellationToken);
    }

    public Task<bool> IsBusinessLicenseDuplicateAsync(
        string businessLicenseNumber,
        long excludeUserId,
        CancellationToken cancellationToken)
    {
        return context.FarmerProfiles.AsNoTracking().AnyAsync(
            f => f.UserId != excludeUserId
                && f.BusinessLicenseNumber != null
                && f.BusinessLicenseNumber == businessLicenseNumber,
            cancellationToken);
    }

    public void AddAudit(AuditLog audit)
    {
        context.AuditLogs.Add(audit);
    }

    public void AddNotification(Notification notification)
    {
        context.Notifications.Add(notification);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        return context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TrySaveKycReviewAsync(
        long userId,
        string role,
        string expectedVerificationStatus,
        CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        int claimed = role switch
        {
            "Farmer" => await context.FarmerProfiles
                .Where(f => f.UserId == userId && f.VerificationStatus == expectedVerificationStatus)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.VerificationStatus, f => f.VerificationStatus), cancellationToken),
            "WholesaleBuyer" => await context.WholesaleBuyerProfiles
                .Where(w => w.UserId == userId && w.VerificationStatus == expectedVerificationStatus)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.VerificationStatus, w => w.VerificationStatus), cancellationToken),
            _ => 0
        };

        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static string NormalizeStatusForClient(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus) || rawStatus == VerificationStatuses.NotSubmitted)
        {
            return VerificationStatuses.NotSubmitted;
        }

        if (VerificationStatuses.IsPending(rawStatus))
        {
            return "Pending";
        }

        return rawStatus;
    }
}
