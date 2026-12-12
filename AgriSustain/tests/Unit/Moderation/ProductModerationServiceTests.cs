using System.Reflection;
using AgriSustain.Api.Controllers;
using AgriSustain.Application.DTOs.Moderation;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.UnitTests.DuIte1;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AgriSustain.UnitTests.Moderation;

/// <summary>UC-CM-01 unit tests for ProductModerationService and ProductModerationController.</summary>
[Trait("UseCase", "UC-CM-01")]
public sealed class ProductModerationServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeModerationRepository _repo = new();

    private ProductModerationService CreateService(long moderatorId = 7) =>
        new(_repo, new StubActorContext(moderatorId, "cm01-trace"), new FakeClock(FixedNow));

    private ProductModerationController CreateController(long moderatorId = 7) =>
        new(CreateService(moderatorId));

    [Fact(DisplayName = "[UC-CM-01 UTC01] Pending queue trims search keyword, forwards pagination, and returns 200 OK")]
    public async Task List_PendingWithKeyword_TrimsKeywordAndReturnsPagedList()
    {
        _repo.ListResult = (1,
        [
            new ProductModerationListItemDto(
                Id: 101,
                Name: "Cà chua Beef Đà Lạt",
                Status: "Pending",
                Category: "Rau củ",
                FarmerName: "Nguyễn Văn Nông",
                FarmName: "Nông trại Xanh Đà Lạt",
                SubmittedAt: FixedNow.UtcDateTime.AddHours(-2),
                ImageUrl: "https://cdn.agrisustain.vn/tomato.jpg",
                ReviewedAt: null,
                ReviewedBy: null)
        ]);

        var actionResult = await CreateController().List("  Cà chua  ", "Pending", page: 1, pageSize: 10, default);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var dto = Assert.IsType<ProductModerationListDto>(ok.Value);
        Assert.Equal("Pending", _repo.LastListStatus);
        Assert.Equal("Cà chua", _repo.LastListKeyword);
        Assert.Equal(1, _repo.LastListPage);
        Assert.Equal(10, _repo.LastListPageSize);
        Assert.Equal(1, dto.Total);
        Assert.Single(dto.Items);
        Assert.Equal("Cà chua Beef Đà Lạt", dto.Items[0].Name);
    }

    [Fact(DisplayName = "[UC-CM-01 UTC02] Product detail returns full product, farmer, farm, harvest, traceability, and certificate data")]
    public async Task Detail_ExistingProduct_ReturnsFullModerationDetail()
    {
        _repo.DetailResult = new ProductModerationDetailDto(
            Id: 101,
            SubmittedAt: FixedNow.UtcDateTime.AddHours(-2),
            ModerationStatus: "Pending",
            RejectionReason: null,
            Name: "Cà chua Beef Đà Lạt",
            Description: "Cà chua hữu cơ canh tác nhà kính",
            Category: "Rau củ",
            Images: [new ProductModerationImageDto("https://cdn.agrisustain.vn/tomato.jpg", "Primary")],
            RetailPrice: 45000m,
            WholesalePrice: 30000m,
            WholesaleMinQuantity: 100m,
            Unit: "kg",
            Quantity: 500m,
            Farmer: new ProductModerationFarmerDto("Nguyễn Văn Nông", "farmer@agrisustain.vn", "0901234567"),
            Farm: new ProductModerationFarmDto("Nông trại Xanh Đà Lạt", "Xuân Thọ, Đà Lạt", "5 ha", "49", "Approved"),
            Harvest:
            [
                new ProductModerationHarvestDto(
                    "BATCH-01", 500m, 500m, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11),
                    new DateOnly(2026, 12, 25), "Đạt chuẩn loại 1", "Vụ Đông 2026", "Beef F1",
                    new DateOnly(2026, 9, 15), "InStock", "Nhà kính nhỏ giọt")
            ],
            Traceability: [new ProductModerationTraceabilityDto("BATCH-01", "https://agrisustain.vn/t/BATCH-01", "QR-01", false)],
            Certificates:
            [
                new ProductModerationCertificateDto(
                    10, "VietGAP", "VG-2026-01", "TT Khảo kiểm nghiệm", new DateOnly(2026, 1, 1),
                    new DateOnly(2028, 1, 1), "https://cdn.agrisustain.vn/vg.pdf", "Verified")
            ],
            ReviewedAt: null,
            ReviewedBy: null);

        var okResult = await CreateController().Detail(101, default);
        var ok = Assert.IsType<OkObjectResult>(okResult);
        var detail = Assert.IsType<ProductModerationDetailDto>(ok.Value);
        Assert.Equal(101L, detail.Id);
        Assert.Equal("Approved", detail.Farm.VerificationStatus);
        Assert.Single(detail.Harvest);
        Assert.Single(detail.Traceability);
        Assert.Single(detail.Certificates);

        _repo.DetailResult = null;
        var notFoundResult = await CreateController().Detail(9999, default);
        Assert.IsType<NotFoundResult>(notFoundResult);
    }

    [Fact(DisplayName = "[UC-CM-01 UTC03] Approving pending product from verified farm publishes it, logs audit, notifies farmer, and returns 200 OK")]
    public async Task Approve_VerifiedFarmPendingProduct_PublishesAuditsNotifiesAndReturns200()
    {
        var product = NewPendingProduct(verificationStatus: "Approved");
        _repo.ProductForModeration = product;

        var actionResult = await CreateController(moderatorId: 7).Approve(product.ProductId, default);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        Assert.Equal(StatusCodes.Status200OK, ok.StatusCode);
        Assert.Equal("Approved", product.ApprovalStatus);
        Assert.True(product.IsPublished);
        Assert.Null(product.RejectionReason);

        var audit = Assert.Single(_repo.Audits);
        Assert.Equal(7L, audit.PerformedByUserId);
        Assert.Equal("Product", audit.EntityType);
        Assert.Equal(product.ProductId, audit.EntityId);
        Assert.Equal("ApproveProduct", audit.Action);
        Assert.Equal("Pending", audit.OldValue);
        Assert.Equal("Approved", audit.NewValue);
        Assert.Equal(FixedNow.UtcDateTime, audit.OccurredAt);

        var notification = Assert.Single(_repo.Notifications);
        Assert.Equal(product.FarmerProfile.UserId, notification.UserId);
        Assert.Equal("ProductModeration", notification.NotificationType);
        Assert.Equal("InApp", notification.DeliveryChannel);
        Assert.Equal(1, _repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-CM-01 UTC04] Rejecting pending product trims reason, keeps unpublished, logs audit, notifies farmer, and returns 200 OK")]
    public async Task Reject_ValidReason_SavesTrimmedReasonUnpublishedAuditsAndNotifies()
    {
        var product = NewPendingProduct(verificationStatus: "Approved");
        _repo.ProductForModeration = product;

        var actionResult = await CreateController(moderatorId: 7)
            .Reject(product.ProductId, new RejectProductRequest("  Product information is incomplete.  "), default);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        Assert.Equal(StatusCodes.Status200OK, ok.StatusCode);
        Assert.Equal("Rejected", product.ApprovalStatus);
        Assert.False(product.IsPublished);
        Assert.Equal("Product information is incomplete.", product.RejectionReason);

        var audit = Assert.Single(_repo.Audits);
        Assert.Equal("RejectProduct", audit.Action);
        Assert.Equal("Pending", audit.OldValue);
        Assert.Equal("Rejected", audit.NewValue);
        Assert.Equal("Product information is incomplete.", audit.Reason);

        var notification = Assert.Single(_repo.Notifications);
        Assert.Equal("ProductModeration", notification.NotificationType);
        Assert.Contains("Product information is incomplete.", notification.Content);
        Assert.Equal(1, _repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-CM-01 UTC05] Reviewed tab clamps page/pageSize bounds and rejects unsupported status with 400")]
    public async Task List_ReviewedClampsPaginationAndRejectsInvalidStatus()
    {
        _repo.ListResult = (2,
        [
            new ProductModerationListItemDto(
                201, "Xoài Cát Hòa Lộc", "Rejected", "Trái cây", "Lê Văn B", "Vườn Xoài Tiền Giang",
                FixedNow.UtcDateTime.AddDays(-2), null, FixedNow.UtcDateTime.AddHours(-1), "Moderator A")
        ]);

        var reviewedResult = await CreateController().List(null, "Reviewed", page: 0, pageSize: 250, default);
        var ok = Assert.IsType<OkObjectResult>(reviewedResult);
        var dto = Assert.IsType<ProductModerationListDto>(ok.Value);
        Assert.Equal("Reviewed", _repo.LastListStatus);
        Assert.Equal(1, dto.Page);
        Assert.Equal(100, dto.PageSize);

        var invalidResult = await CreateController().List(null, "Approved", page: 1, pageSize: 10, default);
        var problem = Assert.IsType<ObjectResult>(invalidResult);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
    }

    [Theory(DisplayName = "[UC-CM-01 UTC06] Approving product from unverified farm returns 409 FarmerNotVerified without mutating DB")]
    [InlineData("Pending")]
    [InlineData("Rejected")]
    public async Task Approve_UnverifiedFarm_Returns409WithoutSaving(string farmVerificationStatus)
    {
        var product = NewPendingProduct(verificationStatus: farmVerificationStatus);
        _repo.ProductForModeration = product;

        var actionResult = await CreateController().Approve(product.ProductId, default);

        var problem = Assert.IsType<ObjectResult>(actionResult);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Equal("Pending", product.ApprovalStatus);
        Assert.False(product.IsPublished);
        Assert.Empty(_repo.Audits);
        Assert.Empty(_repo.Notifications);
        Assert.Equal(0, _repo.SaveCalls);
    }

    [Theory(DisplayName = "[UC-CM-01 UTC07] Rejecting with null, empty, or whitespace reason returns 400 InvalidReason without saving")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("    ")]
    public async Task Reject_EmptyOrWhitespaceReason_Returns400WithoutSaving(string? invalidReason)
    {
        var product = NewPendingProduct(verificationStatus: "Approved");
        _repo.ProductForModeration = product;

        var actionResult = await CreateController()
            .Reject(product.ProductId, new RejectProductRequest(invalidReason), default);

        var problem = Assert.IsType<ObjectResult>(actionResult);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        var details = Assert.IsType<ProblemDetails>(problem.Value);
        Assert.Equal("Lý do từ chối phải có từ 1 đến 500 ký tự.", details.Detail);
        Assert.Equal("Pending", product.ApprovalStatus);
        Assert.Empty(_repo.Audits);
        Assert.Empty(_repo.Notifications);
        Assert.Equal(0, _repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-CM-01 UTC08] Rejection reason over 500 chars returns 400 while exact 500 chars succeeds")]
    public async Task Reject_ReasonLengthBoundary_Rejects501AndAccepts500()
    {
        var productTooLong = NewPendingProduct(verificationStatus: "Approved");
        _repo.ProductForModeration = productTooLong;

        var tooLongResult = await CreateController()
            .Reject(productTooLong.ProductId, new RejectProductRequest(new string('A', 501)), default);

        var problem = Assert.IsType<ObjectResult>(tooLongResult);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        Assert.Equal("Pending", productTooLong.ApprovalStatus);
        Assert.Null(productTooLong.RejectionReason);
        Assert.Equal(0, _repo.SaveCalls);

        var productExact = NewPendingProduct(verificationStatus: "Approved");
        _repo.ProductForModeration = productExact;
        var exactReason = new string('B', 500);

        var exactResult = await CreateController()
            .Reject(productExact.ProductId, new RejectProductRequest(exactReason), default);

        Assert.IsType<OkObjectResult>(exactResult);
        Assert.Equal("Rejected", productExact.ApprovalStatus);
        Assert.Equal(exactReason, productExact.RejectionReason);
        Assert.Equal(1, _repo.SaveCalls);
    }

    [Fact(DisplayName = "[UC-CM-01 UTC09] Controller enforces ContentModerator authorization policy and returns 404 for missing product")]
    public async Task Controller_EnforcesModeratorRoleAndReturns404WhenProductMissing()
    {
        var authorize = typeof(ProductModerationController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authorize);
        Assert.Equal("ContentModerator,Content Moderator", authorize!.Roles);

        _repo.ProductForModeration = null;
        var approveMissing = await CreateController().Approve(999, default);
        var rejectMissing = await CreateController().Reject(999, new RejectProductRequest("Lý do hợp lệ"), default);

        Assert.IsType<NotFoundResult>(approveMissing);
        Assert.IsType<NotFoundResult>(rejectMissing);
        Assert.Equal(0, _repo.SaveCalls);
        Assert.Empty(_repo.Audits);
        Assert.Empty(_repo.Notifications);
    }

    [Theory(DisplayName = "[UC-CM-01 UTC10] Re-moderating an already Approved or Rejected product returns 409 Conflict without duplicate logs")]
    [InlineData("Approved")]
    [InlineData("Rejected")]
    public async Task Moderate_AlreadyProcessedProduct_Returns409ConflictWithoutSaving(string existingStatus)
    {
        var product = NewPendingProduct(verificationStatus: "Approved");
        product.ApprovalStatus = existingStatus;
        _repo.ProductForModeration = product;

        var actionResult = await CreateController()
            .Reject(product.ProductId, new RejectProductRequest("Duplicate moderation attempt"), default);

        var problem = Assert.IsType<ObjectResult>(actionResult);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        var details = Assert.IsType<ProblemDetails>(problem.Value);
        Assert.Equal("Sản phẩm đã được xử lý trước đó.", details.Detail);
        Assert.Equal(existingStatus, product.ApprovalStatus);
        Assert.Empty(_repo.Audits);
        Assert.Empty(_repo.Notifications);
        Assert.Equal(0, _repo.SaveCalls);
    }

    private static Product NewPendingProduct(string verificationStatus) => new()
    {
        ProductId = 101,
        ProductName = "Cà chua Beef Đà Lạt",
        ApprovalStatus = "Pending",
        IsPublished = false,
        FarmerProfile = new FarmerProfile
        {
            FarmerProfileId = 12,
            UserId = 42,
            FarmName = "Nông trại Xanh Đà Lạt",
            VerificationStatus = verificationStatus
        }
    };

    private sealed class StubActorContext(long userId, string? traceId) : IActorContext
    {
        public long UserId => userId;
        public string? TraceId => traceId;
    }

    private sealed class FakeModerationRepository : IProductModerationRepository
    {
        public (int Total, IReadOnlyList<ProductModerationListItemDto> Items) ListResult { get; set; } = (0, []);
        public ProductModerationDetailDto? DetailResult { get; set; }
        public Product? ProductForModeration { get; set; }

        public string? LastListStatus { get; private set; }
        public string? LastListKeyword { get; private set; }
        public int LastListPage { get; private set; }
        public int LastListPageSize { get; private set; }

        public List<AuditLog> Audits { get; } = [];
        public List<Notification> Notifications { get; } = [];
        public int SaveCalls { get; private set; }

        public Task<(int Total, IReadOnlyList<ProductModerationListItemDto> Items)> GetListAsync(
            string status, string? keyword, int page, int pageSize, CancellationToken cancellationToken)
        {
            LastListStatus = status;
            LastListKeyword = keyword;
            LastListPage = page;
            LastListPageSize = pageSize;
            return Task.FromResult(ListResult);
        }

        public Task<ProductModerationDetailDto?> GetDetailAsync(long productId, CancellationToken cancellationToken) =>
            Task.FromResult(DetailResult);

        public Task<Product?> GetForModerationAsync(long productId, CancellationToken cancellationToken) =>
            Task.FromResult(ProductForModeration);

        public void AddAudit(AuditLog audit) => Audits.Add(audit);
        public void AddNotification(Notification notification) => Notifications.Add(notification);

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            return Task.CompletedTask;
        }
    }
}
