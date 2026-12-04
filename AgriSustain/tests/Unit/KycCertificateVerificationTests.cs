using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Verification;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests;

public sealed class KycCertificateVerificationTests
{
    private static readonly DateOnly Today = new(2026, 11, 8);
    private static readonly DateTime NowUtc = new(2026, 11, 8, 2, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Verified", true)]
    [InlineData("Approved", true)]
    [InlineData("PendingReview", false)]
    [InlineData("Pending", false)]
    [InlineData("Rejected", false)]
    [InlineData("Revoked", false)]
    [InlineData(null, false)]
    public void ValidCertificate_StatusCheck_AcceptsVerifiedAndApproved(string? status, bool expected)
    {
        var cert = new FarmCertificate
        {
            FarmCertificateId = 1,
            VerificationStatus = status!,
            IssueDate = Today.AddDays(-10),
            ExpiryDate = Today.AddDays(30)
        };

        var predicate = MarketplaceRules.ValidCertificate(Today).Compile();
        Assert.Equal(expected, predicate(cert));
    }

    [Fact]
    public void ValidCertificate_ExpiredOrFuture_ReturnsFalse()
    {
        var expired = new FarmCertificate
        {
            FarmCertificateId = 1,
            VerificationStatus = "Verified",
            IssueDate = Today.AddDays(-30),
            ExpiryDate = Today.AddDays(-1)
        };

        var future = new FarmCertificate
        {
            FarmCertificateId = 2,
            VerificationStatus = "Verified",
            IssueDate = Today.AddDays(5),
            ExpiryDate = Today.AddDays(60)
        };

        var predicate = MarketplaceRules.ValidCertificate(Today).Compile();
        Assert.False(predicate(expired));
        Assert.False(predicate(future));
    }

    [Fact]
    public async Task ReviewAsync_ApproveFarmer_OnlyUpdatesPendingToVerified_PreservesOthers()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var farmerUser = CreateFarmerUser(10);

        var pendingCert = new FarmCertificate
        {
            FarmCertificateId = 1,
            VerificationStatus = "PendingReview",
            CertificateType = "VietGAP"
        };
        var existingVerified = new FarmCertificate
        {
            FarmCertificateId = 2,
            VerificationStatus = "Verified",
            CertificateType = "GlobalGAP"
        };
        var revokedCert = new FarmCertificate
        {
            FarmCertificateId = 3,
            VerificationStatus = "Revoked",
            CertificateType = "Organic",
            RevocationReason = "Vi phạm tồn dư"
        };

        farmerUser.FarmerProfile!.FarmCertificates = [pendingCert, existingVerified, revokedCert];
        repo.Users[10] = farmerUser;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("approve", "Hồ sơ hợp lệ"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Verified", pendingCert.VerificationStatus);
        Assert.Equal("Verified", existingVerified.VerificationStatus);
        Assert.Equal("Revoked", revokedCert.VerificationStatus);
        Assert.Equal("Vi phạm tồn dư", revokedCert.RevocationReason);
        Assert.Equal("Active", farmerUser.Status);
    }

    [Fact]
    public async Task ReviewAsync_RejectFarmer_MaintainsActiveStatus_SetsVerificationStatusToRejected_AndRecordsReason()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var farmerUser = CreateFarmerUser(10);
        farmerUser.Status = "Active";
        repo.Users[10] = farmerUser;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("reject", "Giấy tờ pháp lý không hợp lệ"), default);

        Assert.True(result.IsSuccess);
        // Option 2: Account is NOT locked out, user remains Active so they can log in and resubmit
        Assert.Equal("Active", farmerUser.Status);
        Assert.Equal("Rejected", farmerUser.FarmerProfile!.VerificationStatus);
        Assert.Equal("Giấy tờ pháp lý không hợp lệ", farmerUser.FarmerProfile.RejectReason);
        Assert.Equal("Active", result.Value!.AccountStatus);
        Assert.Equal("Rejected", result.Value.VerificationStatus);
        Assert.Equal("Giấy tờ pháp lý không hợp lệ", result.Value.Reason);
        Assert.Single(repo.Notifications);
        Assert.Single(repo.Audits);
    }

    [Fact]
    public async Task ReviewAsync_RequestAdditionalInfo_MaintainsActiveStatus_SetsVerificationStatusToAdditionalInfoRequired()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var farmerUser = CreateFarmerUser(10);
        farmerUser.Status = "Active";
        var pendingCert = new FarmCertificate
        {
            FarmCertificateId = 11,
            VerificationStatus = "PendingReview",
            CertificateType = "VietGAP"
        };
        farmerUser.FarmerProfile!.FarmCertificates = [pendingCert];
        repo.Users[10] = farmerUser;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("request-info", "Vui lòng chụp lại ảnh CCCD mặt sau"), default);

        Assert.True(result.IsSuccess);
        // Option 2: Account is NOT locked out, user remains Active
        Assert.Equal("Active", farmerUser.Status);
        Assert.Equal("AdditionalInfoRequired", farmerUser.FarmerProfile!.VerificationStatus);
        Assert.Equal("Vui lòng chụp lại ảnh CCCD mặt sau", farmerUser.FarmerProfile.RejectReason);
        // Requesting additional info must NOT reject pending certificates
        Assert.Equal("PendingReview", pendingCert.VerificationStatus);
        Assert.Null(pendingCert.RevocationReason);
        Assert.Equal("Active", result.Value!.AccountStatus);
        Assert.Equal("AdditionalInfoRequired", result.Value.VerificationStatus);
        Assert.Single(repo.Notifications);
        Assert.Single(repo.Audits);
    }

    [Fact]
    public async Task ReviewCertificateAsync_Approve_SetsToVerified()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var cert = new FarmCertificate
        {
            FarmCertificateId = 42,
            FarmerProfileId = 5,
            FarmerProfile = new FarmerProfile { User = new User { UserId = 100 } },
            VerificationStatus = "PendingReview",
            CertificateType = "VietGAP"
        };
        repo.Certificates[42] = cert;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewCertificateAsync(42, new CertificateReviewDecisionRequest("approve"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Verified", cert.VerificationStatus);
        Assert.Equal(NowUtc, cert.ReviewedAt);
        Assert.Equal(1, cert.ReviewedByUserId);
        Assert.Single(repo.Notifications);
        Assert.Single(repo.Audits);
    }

    [Fact]
    public async Task ReviewCertificateAsync_RejectWithoutReason_Fails()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var cert = new FarmCertificate
        {
            FarmCertificateId = 42,
            VerificationStatus = "PendingReview"
        };
        repo.Certificates[42] = cert;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewCertificateAsync(42, new CertificateReviewDecisionRequest("reject", ""), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("REASON_REQUIRED", result.Error!.Code);
    }

    [Fact]
    public async Task ReviewCertificateAsync_RejectWithReason_SetsRejectedAndReason()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var cert = new FarmCertificate
        {
            FarmCertificateId = 42,
            FarmerProfileId = 5,
            FarmerProfile = new FarmerProfile { User = new User { UserId = 100 } },
            VerificationStatus = "PendingReview",
            CertificateType = "VietGAP"
        };
        repo.Certificates[42] = cert;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewCertificateAsync(42, new CertificateReviewDecisionRequest("reject", "Chứng nhận đã mờ không đọc được mã số"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Rejected", cert.VerificationStatus);
        Assert.Equal("Chứng nhận đã mờ không đọc được mã số", cert.RevocationReason);
    }

    [Fact]
    public async Task ReviewCertificateAsync_Revoke_SetsRevokedAndReason()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var cert = new FarmCertificate
        {
            FarmCertificateId = 42,
            FarmerProfileId = 5,
            FarmerProfile = new FarmerProfile { User = new User { UserId = 100 } },
            VerificationStatus = "Verified",
            CertificateType = "VietGAP"
        };
        repo.Certificates[42] = cert;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewCertificateAsync(42, new CertificateReviewDecisionRequest("revoke", "Chứng nhận bị đình chỉ hiệu lực"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Revoked", cert.VerificationStatus);
        Assert.Equal("Chứng nhận bị đình chỉ hiệu lực", cert.RevocationReason);
    }

    [Fact]
    public async Task ReviewAsync_ApproveSuspendedAccount_Fails()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var farmer = CreateFarmerUser(10);
        farmer.Status = "Suspended";
        repo.Users[10] = farmer;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("approve"), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("ACCOUNT_SUSPENDED", result.Error!.Code);
    }

    [Fact]
    public async Task ReviewAsync_ApproveUnverifiedEmail_Fails()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var farmer = CreateFarmerUser(10);
        farmer.IsEmailVerified = false;
        repo.Users[10] = farmer;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("approve"), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("EMAIL_NOT_VERIFIED", result.Error!.Code);
    }

    [Fact]
    public async Task ReviewAsync_ApproveDuplicateBusinessLicense_Fails()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var farmer = CreateFarmerUser(10);
        farmer.FarmerProfile!.BusinessLicenseNumber = "HTX-001";
        repo.Users[10] = farmer;
        repo.DuplicateLicenses.Add("HTX-001");

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("approve"), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("BUSINESS_LICENSE_EXISTS", result.Error!.Code);
    }

    [Fact]
    public async Task ReviewAsync_StaleExpectedVersion_ReturnsConcurrentModification()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        repo.Users[10] = CreateFarmerUser(10);

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("approve", null, "STALE_VERSION_TOKEN"), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("CONCURRENT_MODIFICATION", result.Error!.Code);
    }

    [Fact]
    public async Task ReviewAsync_RevokeApprovedKyc_SetsRevokedAndClearsApprovedAt()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        var farmer = CreateFarmerUser(10);
        farmer.Status = "Active";
        farmer.FarmerProfile!.VerificationStatus = VerificationStatuses.Approved;
        farmer.FarmerProfile.ApprovedAt = NowUtc.AddDays(-5);
        repo.Users[10] = farmer;

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var expectedVersion = KycVerificationService.ComputeConcurrencyVersion(farmer);
        var result = await service.ReviewAsync(
            10,
            new KycReviewDecisionRequest("revoke", "Phát hiện giấy phép kinh doanh đã hết hiệu lực", expectedVersion),
            default);

        Assert.True(result.IsSuccess);
        Assert.Equal(VerificationStatuses.Revoked, farmer.FarmerProfile.VerificationStatus);
        Assert.Null(farmer.FarmerProfile.ApprovedAt);
        Assert.Equal("Phát hiện giấy phép kinh doanh đã hết hiệu lực", farmer.FarmerProfile.RejectReason);
        Assert.Single(repo.Audits);
        Assert.Equal("RevokeKyc", repo.Audits[0].Action);
        Assert.Single(repo.Notifications);
    }

    [Fact]
    public async Task ReviewAsync_RevokePendingKyc_Fails()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        repo.Users[10] = CreateFarmerUser(10);

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(10, new KycReviewDecisionRequest("revoke", "Lý do"), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_STATUS", result.Error!.Code);
    }

    [Fact]
    public async Task ReviewCertificateAsync_ApproveExpiredCertificate_Fails()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        repo.Certificates[42] = new FarmCertificate
        {
            FarmCertificateId = 42,
            FarmerProfileId = 5,
            VerificationStatus = "PendingReview",
            CertificateType = "VietGAP",
            ExpiryDate = Today
        };

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var result = await service.ReviewCertificateAsync(42, new CertificateReviewDecisionRequest("approve"), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("CERTIFICATE_EXPIRED", result.Error!.Code);
    }

    [Fact]
    public async Task ReviewCertificateAsync_InvalidStateTransitions_Fail()
    {
        var repo = new FakeKycRepo();
        repo.Users[1] = CreateOfficerUser(1);
        repo.Certificates[42] = new FarmCertificate
        {
            FarmCertificateId = 42,
            VerificationStatus = "PendingReview"
        };
        repo.Certificates[43] = new FarmCertificate
        {
            FarmCertificateId = 43,
            VerificationStatus = "Revoked"
        };

        var service = new KycVerificationService(repo, new FakeActorContext(1), new FakeClock(NowUtc));
        var revokePending = await service.ReviewCertificateAsync(42, new CertificateReviewDecisionRequest("revoke", "Lý do"), default);
        var approveRevoked = await service.ReviewCertificateAsync(43, new CertificateReviewDecisionRequest("approve"), default);

        Assert.False(revokePending.IsSuccess);
        Assert.Equal("INVALID_CERTIFICATE_STATUS", revokePending.Error!.Code);
        Assert.False(approveRevoked.IsSuccess);
        Assert.Equal("INVALID_CERTIFICATE_STATUS", approveRevoked.Error!.Code);
    }

    private static User CreateOfficerUser(long userId)
    {
        return new User
        {
            UserId = userId,
            Username = "officer",
            FullName = "Chuyên viên thẩm định",
            Email = "officer@agrisustain.com",
            Role = "VerificationOfficer",
            Status = "Active"
        };
    }

    private static User CreateFarmerUser(long userId)
    {
        return new User
        {
            UserId = userId,
            Username = $"farmer{userId}",
            FullName = $"Nông dân {userId}",
            Email = $"farmer{userId}@test.com",
            IsEmailVerified = true,
            Role = "Farmer",
            Status = "Pending",
            FarmerProfile = new FarmerProfile
            {
                FarmerProfileId = userId,
                UserId = userId,
                FarmName = "Trang trại mẫu",
                VerificationStatus = "Pending"
            }
        };
    }

    private sealed class FakeKycRepo : IKycVerificationRepository
    {
        public Dictionary<long, User> Users { get; } = [];
        public Dictionary<long, FarmCertificate> Certificates { get; } = [];
        public HashSet<string> DuplicateLicenses { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<AuditLog> Audits { get; } = [];
        public List<Notification> Notifications { get; } = [];

        public Task<User?> FindActorAsync(long userId, CancellationToken cancellationToken)
        {
            Users.TryGetValue(userId, out var user);
            return Task.FromResult(user);
        }

        public Task<Page<KycApplicationSummaryDto>> SearchAsync(KycApplicationSearch search, CancellationToken cancellationToken) =>
            Task.FromResult(new Page<KycApplicationSummaryDto>([], 0, 1, 10));

        public Task<KycApplicationDetailDto?> GetDetailAsync(long userId, CancellationToken cancellationToken) =>
            Task.FromResult<KycApplicationDetailDto?>(null);

        public Task<User?> GetUserForKycReviewAsync(long userId, CancellationToken cancellationToken)
        {
            Users.TryGetValue(userId, out var user);
            return Task.FromResult(user);
        }

        public Task<FarmCertificate?> FindCertificateAsync(long certificateId, CancellationToken cancellationToken)
        {
            Certificates.TryGetValue(certificateId, out var cert);
            return Task.FromResult(cert);
        }

        public Task<bool> IsBusinessLicenseDuplicateAsync(string businessLicenseNumber, long excludeUserId, CancellationToken cancellationToken) =>
            Task.FromResult(DuplicateLicenses.Contains(businessLicenseNumber));

        public void AddAudit(AuditLog audit) => Audits.Add(audit);
        public void AddNotification(Notification notification) => Notifications.Add(notification);
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeActorContext(long userId) : IActorContext
    {
        public long UserId => userId;
    }

    private sealed class FakeClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow);
    }
}
