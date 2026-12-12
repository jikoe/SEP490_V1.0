using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Verification;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests;

[Trait("UseCase", "UC-VO-01")]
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

    [Fact(DisplayName = "[UC-VO-01 UTC01] Approving Farmer KYC sets Approved/Active, cascades pending certs to Verified, logs ApproveKyc, notifies, and returns MSG27")]
    public async Task ReviewAsync_ApproveFarmer_CascadesPendingCertsToVerifiedAndLogsAudit()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        var farmerUser = CreateFarmerUser(201);
        farmerUser.FarmerProfile!.FarmName = "Nông trại Xanh Măng Đen";

        var cert1 = new FarmCertificate { FarmCertificateId = 1, VerificationStatus = "Pending", CertificateType = "VietGAP" };
        var cert2 = new FarmCertificate { FarmCertificateId = 2, VerificationStatus = "Pending", CertificateType = "Organic" };
        farmerUser.FarmerProfile.FarmCertificates = [cert1, cert2];
        repo.Users[201] = farmerUser;

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(201, new KycReviewDecisionRequest("approve", null), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Approved", result.Value!.VerificationStatus);
        Assert.Equal("Active", result.Value.AccountStatus);
        Assert.Equal(KycVerificationService.MSG27, result.Value.Message);
        Assert.Equal(NowUtc, farmerUser.FarmerProfile.ApprovedAt);
        Assert.Null(farmerUser.FarmerProfile.RejectReason);
        Assert.Equal("Active", farmerUser.Status);
        Assert.All(farmerUser.FarmerProfile.FarmCertificates, c =>
        {
            Assert.Equal("Verified", c.VerificationStatus);
            Assert.Equal(2L, c.ReviewedByUserId);
            Assert.Equal(NowUtc, c.ReviewedAt);
        });
        var audit = Assert.Single(repo.Audits);
        Assert.Equal("ApproveKyc", audit.Action);
        Assert.Equal(2L, audit.PerformedByUserId);
        var notif = Assert.Single(repo.Notifications);
        Assert.Equal(201L, notif.UserId);
        Assert.Equal("InApp", notif.DeliveryChannel);
        Assert.Equal(1, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC02] Approving WholesaleBuyer KYC with optional note sets Approved/Active, keeps RejectReason null, logs note, and returns MSG27")]
    public async Task ReviewAsync_ApproveWholesaleBuyerWithOptionalNote_Succeeds()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        var buyerUser = CreateWholesaleBuyerUser(202, "GreenMart", "0316894210");
        repo.Users[202] = buyerUser;

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        const string note = "Hồ sơ pháp lý GPKD và MST hợp lệ";
        var result = await service.ReviewAsync(202, new KycReviewDecisionRequest("approve", note), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Approved", result.Value!.VerificationStatus);
        Assert.Equal("Active", result.Value.AccountStatus);
        Assert.Equal(KycVerificationService.MSG27, result.Value.Message);
        Assert.Equal(NowUtc, buyerUser.WholesaleBuyerProfile!.ApprovedAt);
        Assert.Null(buyerUser.WholesaleBuyerProfile.RejectReason);
        Assert.Equal("Active", buyerUser.Status);
        var audit = Assert.Single(repo.Audits);
        Assert.Equal("ApproveKyc", audit.Action);
        Assert.Equal(note, audit.Reason);
        var notif = Assert.Single(repo.Notifications);
        Assert.Equal(202L, notif.UserId);
        Assert.Equal(1, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC03] Rejecting Farmer KYC saves reason, keeps account Active, cascades pending certs to Rejected, logs RejectKyc, and returns MSG28")]
    public async Task ReviewAsync_RejectFarmer_SavesReasonCascadesPendingCertsAndNotifies()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        var farmerUser = CreateFarmerUser(201);
        var pendingCert = new FarmCertificate { FarmCertificateId = 1, VerificationStatus = "Pending", CertificateType = "VietGAP" };
        farmerUser.FarmerProfile!.FarmCertificates = [pendingCert];
        repo.Users[201] = farmerUser;

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        const string reason = "Giấy phép VietGAP đã hết hạn hiệu lực";
        var result = await service.ReviewAsync(201, new KycReviewDecisionRequest("reject", reason), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Rejected", result.Value!.VerificationStatus);
        Assert.Equal("Active", result.Value.AccountStatus);
        Assert.Equal(KycVerificationService.MSG28, result.Value.Message);
        Assert.Equal(reason, farmerUser.FarmerProfile.RejectReason);
        Assert.Null(farmerUser.FarmerProfile.ApprovedAt);
        Assert.Equal("Active", farmerUser.Status);
        Assert.Equal("Rejected", pendingCert.VerificationStatus);
        Assert.Equal(reason, pendingCert.RevocationReason);
        var audit = Assert.Single(repo.Audits);
        Assert.Equal("RejectKyc", audit.Action);
        Assert.Equal(reason, audit.Reason);
        var notif = Assert.Single(repo.Notifications);
        Assert.Contains(reason, notif.Content);
        Assert.Equal(1, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC04] Requesting additional info for WholesaleBuyer sets AdditionalInfoRequired/Active, saves instructions, logs RequestKycInfo, and returns MSG_REQUEST_INFO")]
    public async Task ReviewAsync_RequestInfoWholesaleBuyer_SavesInstructionsAndNotifies()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        var buyerUser = CreateWholesaleBuyerUser(203, "GreenMart", "0316894210");
        repo.Users[203] = buyerUser;

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        const string instruction = "Vui lòng bổ sung bản sao công chứng GPKD";
        var result = await service.ReviewAsync(203, new KycReviewDecisionRequest("request-info", instruction), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("AdditionalInfoRequired", result.Value!.VerificationStatus);
        Assert.Equal("Active", result.Value.AccountStatus);
        Assert.Equal(KycVerificationService.MSG_REQUEST_INFO, result.Value.Message);
        Assert.Equal(instruction, buyerUser.WholesaleBuyerProfile!.RejectReason);
        Assert.Null(buyerUser.WholesaleBuyerProfile.ApprovedAt);
        Assert.Equal("Active", buyerUser.Status);
        var audit = Assert.Single(repo.Audits);
        Assert.Equal("RequestKycInfo", audit.Action);
        Assert.Equal(instruction, audit.Reason);
        var notif = Assert.Single(repo.Notifications);
        Assert.Contains(instruction, notif.Content);
        Assert.Equal(1, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC05] SearchAsync trims keyword and filters by Role, Status, and pagination")]
    public async Task SearchAsync_KeywordRoleStatus_ReturnsFilteredPage()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        repo.Summaries.AddRange(
        [
            new KycApplicationSummaryDto(201, "farmer201", "Nông dân 201", "Nông trại Xanh Măng Đen", "Nông trại Xanh Măng Đen",
                "Nguyễn A", "f201@test.com", "0901111111", "Farmer", "Pending", "Pending", "BL-01", "Kon Tum", 2, NowUtc, null, null, 2),
            new KycApplicationSummaryDto(202, "buyer202", "GreenMart", "GreenMart", "GreenMart",
                "Trần B", "b202@test.com", "0902222222", "WholesaleBuyer", "Active", "Approved", "0316894210", "TP.HCM", 1, NowUtc, NowUtc, "Officer", 0)
        ]);

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        var result = await service.SearchAsync(new KycApplicationSearch(Keyword: "  Măng Đen  ", Role: "Farmer", Status: "Pending", Page: 1, PageSize: 10), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Măng Đen", repo.LastSearch!.Keyword);
        Assert.Equal("Farmer", repo.LastSearch.Role);
        Assert.Equal("Pending", repo.LastSearch.Status);
        Assert.Equal(1, result.Value!.Total);
        var item = Assert.Single(result.Value.Items);
        Assert.Equal(201L, item.UserId);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC06] Non-officer actor (RetailCustomer) is denied with FORBIDDEN without saving")]
    public async Task ReviewAsync_UnauthorizedCustomerRole_ReturnsForbiddenWithoutSaving()
    {
        var repo = new FakeKycRepo();
        repo.Users[99] = new User { UserId = 99, Username = "cust", FullName = "Khách lẻ", Email = "cust@test.com", Role = "RetailCustomer", Status = "Active" };
        repo.Users[201] = CreateFarmerUser(201);

        var service = new KycVerificationService(repo, new FakeActorContext(99), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(201, new KycReviewDecisionRequest("approve", null), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("FORBIDDEN", result.Error!.Code);
        Assert.Equal("Bạn không có quyền truy cập chức năng thẩm định KYC.", result.Error.Message);
        Assert.Empty(repo.Audits);
        Assert.Empty(repo.Notifications);
        Assert.Equal(0, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC07] Rejecting KYC with whitespace reason returns REASON_REQUIRED without saving")]
    public async Task ReviewAsync_RejectWhitespaceReason_ReturnsReasonRequired()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        repo.Users[201] = CreateFarmerUser(201);

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(201, new KycReviewDecisionRequest("reject", "   "), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("REASON_REQUIRED", result.Error!.Code);
        Assert.Equal("Vui lòng nhập lý do từ chối hồ sơ KYC.", result.Error.Message);
        Assert.Equal(0, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC08] Requesting additional info with empty reason returns REASON_REQUIRED without saving")]
    public async Task ReviewAsync_RequestInfoEmptyReason_ReturnsReasonRequired()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        repo.Users[201] = CreateFarmerUser(201);

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(201, new KycReviewDecisionRequest("request-info", ""), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("REASON_REQUIRED", result.Error!.Code);
        Assert.Equal("Vui lòng nhập nội dung yêu cầu bổ sung thông tin KYC.", result.Error.Message);
        Assert.Equal(0, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC09] Unsupported KYC action returns INVALID_ACTION without saving")]
    public async Task ReviewAsync_InvalidAction_ReturnsInvalidAction()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        repo.Users[201] = CreateFarmerUser(201);

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        var result = await service.ReviewAsync(201, new KycReviewDecisionRequest("delete_record", "Thao tác không hợp lệ"), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_ACTION", result.Error!.Code);
        Assert.Equal("Thao tác thẩm định không hợp lệ. Chỉ chấp nhận approve, reject, request-info hoặc revoke.", result.Error.Message);
        Assert.Equal(0, repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-VO-01 UTC10] Rejection reason of 501 chars returns REASON_TOO_LONG while exact 500 chars succeeds")]
    public async Task ReviewAsync_ReasonLengthBoundary_Rejects501AndAccepts500()
    {
        var repo = new FakeKycRepo();
        repo.Users[2] = CreateOfficerUser(2);
        repo.Users[201] = CreateFarmerUser(201);

        var service = new KycVerificationService(repo, new FakeActorContext(2), new FakeClock(NowUtc));
        var tooLong = await service.ReviewAsync(201, new KycReviewDecisionRequest("reject", new string('A', 501)), default);

        Assert.False(tooLong.IsSuccess);
        Assert.Equal("REASON_TOO_LONG", tooLong.Error!.Code);
        Assert.Equal("Lý do hoặc nội dung yêu cầu không được vượt quá 500 ký tự.", tooLong.Error.Message);
        Assert.Equal(0, repo.SaveCalls);

        var exact500 = new string('B', 500);
        var accepted = await service.ReviewAsync(201, new KycReviewDecisionRequest("reject", exact500), default);

        Assert.True(accepted.IsSuccess);
        Assert.Equal("Rejected", accepted.Value!.VerificationStatus);
        Assert.Equal(exact500, repo.Users[201].FarmerProfile!.RejectReason);
        Assert.Equal(1, repo.SaveCalls);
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

    private static User CreateWholesaleBuyerUser(long userId, string companyName, string taxCode)
    {
        return new User
        {
            UserId = userId,
            Username = $"buyer{userId}",
            FullName = companyName,
            Email = $"buyer{userId}@test.com",
            IsEmailVerified = true,
            Role = "WholesaleBuyer",
            Status = "Pending",
            WholesaleBuyerProfile = new WholesaleBuyerProfile
            {
                WholesaleBuyerProfileId = userId,
                UserId = userId,
                CompanyName = companyName,
                TaxCode = taxCode,
                RepresentativeName = "Đại diện doanh nghiệp",
                BusinessAddress = "TP. Hồ Chí Minh",
                VerificationStatus = "Pending"
            }
        };
    }

    private sealed class FakeKycRepo : IKycVerificationRepository
    {
        public Dictionary<long, User> Users { get; } = [];
        public Dictionary<long, FarmCertificate> Certificates { get; } = [];
        public HashSet<string> DuplicateLicenses { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<KycApplicationSummaryDto> Summaries { get; } = [];
        public KycApplicationSearch? LastSearch { get; private set; }
        public List<AuditLog> Audits { get; } = [];
        public List<Notification> Notifications { get; } = [];
        public int SaveCalls { get; private set; }

        public Task<User?> FindActorAsync(long userId, CancellationToken cancellationToken)
        {
            Users.TryGetValue(userId, out var user);
            return Task.FromResult(user);
        }

        public Task<Page<KycApplicationSummaryDto>> SearchAsync(KycApplicationSearch search, CancellationToken cancellationToken)
        {
            LastSearch = search;
            var query = Summaries.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(search.Keyword))
            {
                query = query.Where(x =>
                    (x.OrganizationName?.Contains(search.Keyword, StringComparison.OrdinalIgnoreCase) ?? false)
                    || x.FullName.Contains(search.Keyword, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(search.Role))
            {
                query = query.Where(x => string.Equals(x.Role, search.Role, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(search.Status))
            {
                query = query.Where(x => string.Equals(x.VerificationStatus, search.Status, StringComparison.OrdinalIgnoreCase));
            }
            var filtered = query.ToList();
            var slice = filtered.Skip((search.Page - 1) * search.PageSize).Take(search.PageSize).ToList();
            return Task.FromResult(new Page<KycApplicationSummaryDto>(slice, filtered.Count, search.Page, search.PageSize));
        }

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
        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            return Task.CompletedTask;
        }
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
