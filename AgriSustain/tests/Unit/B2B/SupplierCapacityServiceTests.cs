using AgriSustain.Application.DTOs.B2B;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.B2B;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.B2B;

[Trait("UseCase", "UC-WB-02")]
public sealed class SupplierCapacityServiceTests
{
    private sealed class FakeSupplierCapacityRepository : ISupplierCapacityRepository
    {
        public readonly Dictionary<long, FarmerProfile> Profiles = new();
        public readonly Dictionary<long, FarmCertificate> Certificates = new();
        public readonly Dictionary<long, List<CultivationLog>> SeasonLogs = new();
        public SupplierPerformanceStatsDto Stats = new(10, 9, 90.0, 1, 10.0, 4.8, 5);
        public List<SupplierReviewDto> Reviews = new();

        public int GetFarmerProfileWithDetailsCalls { get; private set; }
        public int GetFarmerProfileByUserIdCalls { get; private set; }
        public int GetFarmerPerformanceStatsCalls { get; private set; }
        public int GetRecentReviewsCalls { get; private set; }

        public Task<FarmerProfile?> GetFarmerProfileWithDetailsAsync(long farmerProfileId, CancellationToken cancellationToken)
        {
            GetFarmerProfileWithDetailsCalls++;
            Profiles.TryGetValue(farmerProfileId, out var profile);
            return Task.FromResult(profile);
        }

        public Task<FarmerProfile?> GetFarmerProfileByUserIdAsync(long userId, CancellationToken cancellationToken)
        {
            GetFarmerProfileByUserIdCalls++;
            var profile = Profiles.Values.FirstOrDefault(p => p.UserId == userId);
            return Task.FromResult(profile);
        }

        public Task<IReadOnlyList<FarmerProfile>> GetSuppliersDirectoryAsync(string? keyword, string? province, CancellationToken cancellationToken)
        {
            var query = Profiles.Values.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                query = query.Where(p =>
                    p.FarmName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    p.RepresentativeName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    p.Address.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(province))
            {
                query = query.Where(p => p.ProvinceCode == province);
            }
            return Task.FromResult<IReadOnlyList<FarmerProfile>>(query.ToList());
        }

        public Task<FarmCertificate?> GetCertificateDossierAsync(long certificateId, CancellationToken cancellationToken)
        {
            Certificates.TryGetValue(certificateId, out var cert);
            return Task.FromResult(cert);
        }

        public Task<IReadOnlyList<CultivationLog>> GetSeasonCultivationLogsAsync(long cropSeasonId, CancellationToken cancellationToken)
        {
            if (SeasonLogs.TryGetValue(cropSeasonId, out var logs))
            {
                return Task.FromResult<IReadOnlyList<CultivationLog>>(logs);
            }
            return Task.FromResult<IReadOnlyList<CultivationLog>>(new List<CultivationLog>());
        }

        public Task<SupplierPerformanceStatsDto> GetFarmerPerformanceStatsAsync(long farmerProfileId, CancellationToken cancellationToken)
        {
            GetFarmerPerformanceStatsCalls++;
            return Task.FromResult(Stats);
        }

        public Task<IReadOnlyList<SupplierReviewDto>> GetRecentReviewsAsync(long farmerProfileId, int limit, CancellationToken cancellationToken)
        {
            GetRecentReviewsCalls++;
            return Task.FromResult<IReadOnlyList<SupplierReviewDto>>(Reviews.Take(limit).ToList());
        }
    }

    [Fact(DisplayName = "[UC-WB-02 UTC01] Valid FarmerProfileId returns full capacity profile with sorted valid certs and aggregated inventory")]
    public async Task GetCapacityProfileAsync_ValidFarmer_ReturnsFullCapacityProfile()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var repo = new FakeSupplierCapacityRepository();
        var profile = new FarmerProfile
        {
            FarmerProfileId = 1,
            UserId = 10,
            FarmName = "Nông Trại Hữu Cơ Đà Lạt",
            RepresentativeName = "Nguyễn Văn Nông",
            Address = "123 Đa Quý, Phường Xuân Thọ, Đà Lạt",
            ProvinceCode = "49",
            CultivationZone = "Cao nguyên Lâm Viên",
            CultivatedArea = 5.5m,
            ProductionModel = "Cooperative",
            ProductionScale = "5.5 ha",
            VerificationStatus = "Approved",
            ReputationScore = 95.0m,
            User = new User { UserId = 10, Email = "farmer1@agrisustain.vn", FullName = "Nguyễn Văn Nông", PhoneNumber = "0987654321" },
            FarmCertificates = new List<FarmCertificate>
            {
                new()
                {
                    FarmCertificateId = 100,
                    CertificateType = "GlobalGAP",
                    CertificateNumber = "GG-2024-EXPIRED",
                    IssuedBy = "BVQI",
                    IssueDate = today.AddYears(-2),
                    ExpiryDate = today.AddDays(-10),
                    VerificationStatus = "Verified",
                    DocumentUrl = "https://example.com/certs/expired.pdf"
                },
                new()
                {
                    FarmCertificateId = 101,
                    CertificateType = "VietGAP",
                    CertificateNumber = "VG-2026-001",
                    IssuedBy = "Trung tâm Khảo kiểm nghiệm Lâm Đồng",
                    IssueDate = today.AddMonths(-6),
                    ExpiryDate = today.AddMonths(12),
                    VerificationStatus = "Verified",
                    DocumentUrl = "https://example.com/certs/vietgap.pdf"
                }
            },
            CropSeasons = new List<CropSeason>
            {
                new()
                {
                    CropSeasonId = 201,
                    SeasonName = "Dâu Tây Xuân 2026",
                    CropVariety = "Dâu tây New Zealand",
                    CultivatedArea = 2.0m,
                    PlantingDate = new DateOnly(2026, 1, 15),
                    EstimatedHarvestDate = new DateOnly(2026, 4, 30),
                    EstimatedYield = 4000m,
                    YieldUnit = "kg",
                    Status = "InProgress",
                    Product = new Product { ProductId = 301, ProductName = "Dâu Tây Đà Lạt Cao Cấp" }
                }
            },
            Products = new List<Product>
            {
                new()
                {
                    ProductId = 301,
                    ProductName = "Dâu Tây Đà Lạt Cao Cấp",
                    Unit = "kg",
                    BaseRetailPrice = 180000m,
                    WholesalePrice = 130000m,
                    WholesaleMinQuantity = 50m,
                    ApprovalStatus = "Approved",
                    IsPublished = true,
                    HarvestBatches = new List<HarvestBatch>
                    {
                        new()
                        {
                            HarvestBatchId = 401,
                            BatchCode = "BATCH-DAU-001",
                            AvailableQuantity = 300m,
                            Status = "InStock",
                            ActualHarvestDate = new DateOnly(2026, 3, 1),
                            TraceabilityQrcode = new TraceabilityQrcode
                            {
                                QrcontentString = "TRACE-DAU-001",
                                TargetUrl = "https://agrisustain.vn/trace/BATCH-DAU-001",
                                ScanCount = 28
                            }
                        },
                        new()
                        {
                            HarvestBatchId = 402,
                            BatchCode = "BATCH-DAU-002",
                            AvailableQuantity = 120m,
                            Status = "Available",
                            ActualHarvestDate = new DateOnly(2026, 3, 5)
                        },
                        new()
                        {
                            HarvestBatchId = 403,
                            BatchCode = "BATCH-DAU-003",
                            AvailableQuantity = 80m,
                            Status = "Harvested",
                            ActualHarvestDate = new DateOnly(2026, 3, 8)
                        },
                        new()
                        {
                            HarvestBatchId = 404,
                            BatchCode = "BATCH-DAU-SOLD",
                            AvailableQuantity = 999m,
                            Status = "Depleted",
                            ActualHarvestDate = new DateOnly(2026, 2, 1)
                        }
                    }
                }
            }
        };

        repo.Profiles[1] = profile;
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCapacityProfileAsync(1, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.Equal("Nông Trại Hữu Cơ Đà Lạt", result.Data!.FarmName);
        Assert.Equal("Lâm Đồng", result.Data.ProvinceName);
        Assert.True(result.Data.IsVerified);
        Assert.Equal("Approved", result.Data.VerificationStatus);
        Assert.Equal(5.5m, result.Data.CultivatedArea);
        Assert.Equal(2, result.Data.Certificates.Count);
        Assert.True(result.Data.Certificates[0].IsValid);
        Assert.Equal("VietGAP", result.Data.Certificates[0].CertificateType);
        Assert.False(result.Data.Certificates[1].IsValid);
        Assert.Single(result.Data.CropCycles);
        Assert.Single(result.Data.AvailableInventory);
        Assert.Equal(500m, result.Data.AvailableInventory[0].AvailableQuantity); // 300 + 120 + 80 (Depleted excluded)
        Assert.Equal(130000m, result.Data.AvailableInventory[0].WholesalePrice);
        Assert.Equal(4, result.Data.TraceabilityBatches.Count);
        Assert.Equal(90.0, result.Data.PerformanceStats.FulfillmentRate);
        Assert.Equal(1, repo.GetFarmerProfileWithDetailsCalls);
        Assert.Equal(1, repo.GetFarmerPerformanceStatsCalls);
        Assert.Equal(1, repo.GetRecentReviewsCalls);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC02] Valid UserId returns matching supplier capacity profile")]
    public async Task GetCapacityProfileByUserIdAsync_ValidUserId_ReturnsProfile()
    {
        var repo = new FakeSupplierCapacityRepository();
        repo.Profiles[2] = new FarmerProfile
        {
            FarmerProfileId = 2,
            UserId = 5,
            FarmName = "HTX Trái Cây Tiền Giang",
            RepresentativeName = "Lê Minh Tâm",
            Address = "Cái Bè, Tiền Giang",
            ProvinceCode = "82",
            VerificationStatus = "Verified",
            User = new User { UserId = 5, Email = "tam@agrisustain.vn", FullName = "Lê Minh Tâm" }
        };
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCapacityProfileByUserIdAsync(5, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.Equal(5L, result.Data!.UserId);
        Assert.Equal(2L, result.Data.FarmerProfileId);
        Assert.Equal("Tiền Giang", result.Data.ProvinceName);
        Assert.True(result.Data.IsVerified);
        Assert.Equal(1, repo.GetFarmerProfileByUserIdCalls);
        Assert.Equal(1, repo.GetFarmerPerformanceStatsCalls);
        Assert.Equal(1, repo.GetRecentReviewsCalls);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC03] Directory filters by keyword and province and aggregates valid badges, active seasons, and published products")]
    public async Task GetDirectoryAsync_FiltersByKeywordAndProvince_AndAggregatesBadgesAndCounts()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var repo = new FakeSupplierCapacityRepository();
        repo.Profiles[1] = new FarmerProfile
        {
            FarmerProfileId = 1,
            UserId = 1,
            FarmName = "Nông Trại Hữu Cơ Đà Lạt",
            RepresentativeName = "Nguyễn Văn Nông",
            Address = "Đà Lạt, Lâm Đồng",
            ProvinceCode = "49",
            VerificationStatus = "Approved",
            ReputationScore = 95,
            FarmCertificates = new List<FarmCertificate>
            {
                new() { FarmCertificateId = 1, CertificateType = "VietGAP", VerificationStatus = "Verified", ExpiryDate = today.AddDays(90) },
                new() { FarmCertificateId = 2, CertificateType = "GlobalGAP", VerificationStatus = "Verified", ExpiryDate = today.AddDays(-5) }
            },
            CropSeasons = new List<CropSeason>
            {
                new() { CropSeasonId = 1, Status = "Planting" },
                new() { CropSeasonId = 2, Status = "InProgress" },
                new() { CropSeasonId = 3, Status = "Completed" },
                new() { CropSeasonId = 4, Status = "Cancelled" }
            },
            Products = new List<Product>
            {
                new() { ProductId = 1, ApprovalStatus = "Approved", IsPublished = true },
                new() { ProductId = 2, ApprovalStatus = "Approved", IsPublished = true },
                new() { ProductId = 3, ApprovalStatus = "Approved", IsPublished = false },
                new() { ProductId = 4, ApprovalStatus = "Pending", IsPublished = true }
            }
        };
        repo.Profiles[2] = new FarmerProfile
        {
            FarmerProfileId = 2,
            UserId = 2,
            FarmName = "Vườn Xoài Cát Tiền Giang",
            RepresentativeName = "Trần Thị Mía",
            Address = "Cái Bè, Tiền Giang",
            ProvinceCode = "82",
            VerificationStatus = "Approved",
            ReputationScore = 88
        };

        var service = new SupplierCapacityService(repo);

        var result = await service.GetDirectoryAsync("Đà Lạt", "49", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        var item = Assert.Single(result.Data!);
        Assert.Equal("Nông Trại Hữu Cơ Đà Lạt", item.FarmName);
        Assert.Equal("Lâm Đồng", item.ProvinceName);
        Assert.Equal(["VietGAP"], item.CertifiedBadges);
        Assert.Equal(2, item.ActiveSeasonCount);
        Assert.Equal(2, item.AvailableProductCount);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC04] Valid certificate dossier with null reviewer falls back to default officer name")]
    public async Task GetCertificateDossierAsync_ApprovedFutureCertWithNullReviewer_UsesDefaultOfficerName()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var repo = new FakeSupplierCapacityRepository();
        repo.Certificates[10] = new FarmCertificate
        {
            FarmCertificateId = 10,
            FarmerProfileId = 1,
            CertificateType = "VietGAP",
            CertificateNumber = "VG-2026-010",
            IssuedBy = "Trung tâm Chất lượng Nông lâm thủy sản",
            IssueDate = today.AddDays(-30),
            ExpiryDate = today.AddDays(180),
            VerificationStatus = "Approved",
            DocumentUrl = "https://agrisustain.vn/certs/vg10.pdf",
            FarmerProfile = new FarmerProfile { FarmName = "Nông Trại Đà Lạt" },
            ReviewedByUser = null
        };
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCertificateDossierAsync(10, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.True(result.Data!.IsValid);
        Assert.Equal("Chuyên viên Thẩm định Hệ thống", result.Data.ReviewedByOfficerName);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC05] Incomplete optional capacity info uses safe defaults and excludes unpublished products")]
    public async Task GetCapacityProfileAsync_IncompleteCapacityInfo_AF3_AF5_GracefulFallbacks()
    {
        var repo = new FakeSupplierCapacityRepository();
        var profile = new FarmerProfile
        {
            FarmerProfileId = 3,
            UserId = 20,
            FarmName = "Vườn Rau Anh Ba",
            RepresentativeName = "Trần Văn Ba",
            Address = "Huyện Cái Bè, Tiền Giang",
            ProvinceCode = "82",
            CultivatedArea = null,
            CultivationZone = null,
            ProductionModel = null,
            ProductionScale = null,
            ShortDescription = "Vườn rau sạch gia đình tại Tiền Giang",
            VerificationStatus = "PendingReview",
            FarmCertificates = new List<FarmCertificate>(),
            Products = new List<Product>
            {
                new()
                {
                    ProductId = 501,
                    ProductName = "Rau Cải Chưa Mở Bán",
                    Unit = "kg",
                    ApprovalStatus = "Approved",
                    IsPublished = false,
                    HarvestBatches = new List<HarvestBatch>
                    {
                        new() { HarvestBatchId = 601, BatchCode = "B-UNPUB", AvailableQuantity = 100m, Status = "InStock" }
                    }
                }
            },
            User = new User { UserId = 20, Email = "ba@example.com" }
        };
        repo.Profiles[3] = profile;
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCapacityProfileAsync(3, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.Null(result.Data!.CultivatedArea);
        Assert.Equal(["Quy chuẩn canh tác an toàn địa phương"], result.Data.FarmingMethods);
        Assert.Contains("chuỗi kho lạnh", result.Data.StorageInfrastructure);
        Assert.Equal("Vùng canh tác chưa phân vùng đặc thù", result.Data.CultivationZone);
        Assert.Empty(result.Data.Certificates);
        Assert.Empty(result.Data.AvailableInventory);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC06] Non-existent FarmerProfileId returns 404 without querying stats or reviews")]
    public async Task GetCapacityProfileAsync_NotFound_Returns404WithoutExtraQueries()
    {
        var repo = new FakeSupplierCapacityRepository();
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCapacityProfileAsync(999, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(404, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Equal("Không tìm thấy thông tin hồ sơ nhà cung cấp", result.Message);
        Assert.Equal(0, repo.GetFarmerPerformanceStatsCalls);
        Assert.Equal(0, repo.GetRecentReviewsCalls);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC07] Non-existent UserId returns 404 without querying stats or reviews")]
    public async Task GetCapacityProfileByUserIdAsync_NotFound_Returns404()
    {
        var repo = new FakeSupplierCapacityRepository();
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCapacityProfileByUserIdAsync(999, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(404, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Equal("Không tìm thấy thông tin hồ sơ nhà cung cấp từ tài khoản người dùng", result.Message);
        Assert.Equal(0, repo.GetFarmerPerformanceStatsCalls);
        Assert.Equal(0, repo.GetRecentReviewsCalls);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC08] Non-existent certificate dossier returns 404 with Vietnamese error message")]
    public async Task GetCertificateDossierAsync_NotFound_Returns404()
    {
        var repo = new FakeSupplierCapacityRepository();
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCertificateDossierAsync(404, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(404, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Equal("Không tìm thấy hồ sơ thẩm định chứng chỉ chất lượng", result.Message);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC09] Expired verified certificate is marked IsValid=false")]
    public async Task GetCertificateDossierAsync_ExpiredVerifiedCert_SetsIsValidFalse()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var repo = new FakeSupplierCapacityRepository();
        repo.Certificates[12] = new FarmCertificate
        {
            FarmCertificateId = 12,
            FarmerProfileId = 1,
            CertificateType = "VietGAP",
            CertificateNumber = "VG-EXPIRED-012",
            IssuedBy = "Trung tâm Kiểm định",
            IssueDate = today.AddYears(-1),
            ExpiryDate = today.AddDays(-1),
            VerificationStatus = "Verified",
            DocumentUrl = "https://agrisustain.vn/certs/expired12.pdf",
            FarmerProfile = new FarmerProfile { FarmName = "Nông Trại Đà Lạt" }
        };
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCertificateDossierAsync(12, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.False(result.Data!.IsValid);
    }

    [Fact(DisplayName = "[UC-WB-02 UTC10] Certificate expiring today stays valid and traceability batches cap at 15 newest")]
    public async Task GetCapacityProfileAsync_BoundaryExpiryTodayAnd20Batches_CapsAt15Newest()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var repo = new FakeSupplierCapacityRepository();
        var batches = Enumerable.Range(1, 20)
            .Select(i => new HarvestBatch
            {
                HarvestBatchId = 1000 + i,
                BatchCode = $"BATCH-{i:D2}",
                AvailableQuantity = 10m * i,
                Status = "InStock",
                ActualHarvestDate = today.AddDays(-25 + i)
            })
            .ToList();

        repo.Profiles[1] = new FarmerProfile
        {
            FarmerProfileId = 1,
            UserId = 10,
            FarmName = "Nông Trại Quy Mô Lớn",
            RepresentativeName = "Nguyễn Văn A",
            Address = "Đà Lạt, Lâm Đồng",
            ProvinceCode = "49",
            VerificationStatus = "Approved",
            User = new User { UserId = 10, Email = "a@agrisustain.vn" },
            FarmCertificates = new List<FarmCertificate>
            {
                new()
                {
                    FarmCertificateId = 77,
                    CertificateType = "Organic",
                    CertificateNumber = "ORG-TODAY-77",
                    IssuedBy = "Tổ chức Hữu cơ VN",
                    IssueDate = today.AddYears(-1),
                    ExpiryDate = today,
                    VerificationStatus = "Verified"
                }
            },
            Products = new List<Product>
            {
                new()
                {
                    ProductId = 301,
                    ProductName = "Cà Rốt Hữu Cơ",
                    Unit = "kg",
                    ApprovalStatus = "Approved",
                    IsPublished = true,
                    HarvestBatches = batches
                }
            }
        };

        var service = new SupplierCapacityService(repo);
        var result = await service.GetCapacityProfileAsync(1, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.Single(result.Data!.Certificates);
        Assert.True(result.Data.Certificates[0].IsValid);
        Assert.Equal(15, result.Data.TraceabilityBatches.Count);
        Assert.Equal("BATCH-20", result.Data.TraceabilityBatches[0].BatchCode);
        Assert.Equal("BATCH-06", result.Data.TraceabilityBatches[^1].BatchCode);
    }

    [Fact]
    public async Task GetCapacityProfileAsync_UnverifiedFarm_AF4_SetsIsVerifiedFalse()
    {
        var repo = new FakeSupplierCapacityRepository();
        repo.Profiles[3] = new FarmerProfile
        {
            FarmerProfileId = 3,
            UserId = 30,
            FarmName = "Nông trại Mới Thành Lập",
            RepresentativeName = "Lê Hoàng Lúa",
            Address = "Chợ Mới, An Giang",
            ProvinceCode = "89",
            VerificationStatus = "PendingReview",
            User = new User { UserId = 30, Email = "lua@example.com" }
        };
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCapacityProfileAsync(3, default);

        Assert.True(result.IsSuccess);
        Assert.False(result.Data!.IsVerified);
        Assert.Equal("PendingReview", result.Data.VerificationStatus);
    }

    [Fact]
    public async Task GetCapacityProfileAsync_NoPriorReviewsOrOrders_AF6_ReturnsSafeZeroStats()
    {
        var repo = new FakeSupplierCapacityRepository
        {
            Stats = new SupplierPerformanceStatsDto(0, 0, 100.0, 0, 0.0, 5.0, 0),
            Reviews = new List<SupplierReviewDto>()
        };
        repo.Profiles[5] = new FarmerProfile
        {
            FarmerProfileId = 5,
            UserId = 50,
            FarmName = "Nông trại Cà Phê Mới",
            RepresentativeName = "Hoàng Minh Cà Phê",
            Address = "Buôn Ma Thuột, Đắk Lắk",
            ProvinceCode = "66",
            VerificationStatus = "Approved",
            User = new User { UserId = 50, Email = "caphe@example.com" }
        };
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCapacityProfileAsync(5, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Data!.PerformanceStats.TotalOrders);
        Assert.Equal(0, result.Data.PerformanceStats.DisputeCount);
        Assert.Equal(0, result.Data.PerformanceStats.ReviewCount);
        Assert.Empty(result.Data.RecentReviews);
    }

    [Fact]
    public async Task GetCertificateDossierAsync_AF1_ReturnsFullDossierWithReviewerName()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var repo = new FakeSupplierCapacityRepository();
        repo.Certificates[999] = new FarmCertificate
        {
            FarmCertificateId = 999,
            FarmerProfileId = 1,
            CertificateType = "GlobalGAP",
            CertificateNumber = "GG-2026-9999",
            IssuedBy = "Tổ chức Chứng nhận Quốc tế BVQI",
            IssueDate = today.AddMonths(-6),
            ExpiryDate = today.AddYears(2),
            VerificationStatus = "Verified",
            DocumentUrl = "https://agrisustain.vn/storage/certs/gg999.pdf",
            ReviewedAt = DateTime.UtcNow.AddDays(-10),
            FarmerProfile = new FarmerProfile { FarmName = "Nông Trại Hữu Cơ Đà Lạt" },
            ReviewedByUser = new User { FullName = "Huy - Chuyên Viên Thẩm Định" }
        };
        var service = new SupplierCapacityService(repo);

        var result = await service.GetCertificateDossierAsync(999, default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal("GG-2026-9999", result.Data!.CertificateNumber);
        Assert.Equal("GlobalGAP", result.Data.CertificateType);
        Assert.True(result.Data.IsValid);
        Assert.Equal("Huy - Chuyên Viên Thẩm Định", result.Data.ReviewedByOfficerName);
        Assert.Equal("Nông Trại Hữu Cơ Đà Lạt", result.Data.FarmName);
    }

    [Fact]
    public async Task GetSeasonCultivationLogsAsync_AF2_ReturnsLogsInOrder()
    {
        var repo = new FakeSupplierCapacityRepository();
        repo.SeasonLogs[500] = new List<CultivationLog>
        {
            new()
            {
                CultivationLogId = 1,
                CropSeasonId = 500,
                ActionDate = new DateTime(2026, 2, 1, 8, 0, 0),
                ActionType = "Làm đất & Gieo giống",
                DetailDescription = "Cày ải đất, phơi đất 5 ngày và bón lót phân vi sinh trùn quế",
                InputMaterial = "Hạt giống F1 New Zealand",
                Dosage = "1500 cây/sào",
                PerformedBy = "Tổ làm đất A"
            },
            new()
            {
                CultivationLogId = 2,
                CropSeasonId = 500,
                ActionDate = new DateTime(2026, 2, 15, 9, 0, 0),
                ActionType = "Bón phân đợt 1",
                DetailDescription = "Bón thúc phân hữu cơ rong biển qua hệ thống tưới nhỏ giọt Israel",
                InputMaterial = "Phân hữu cơ Seasol",
                Dosage = "5 lít/ha",
                PerformedBy = "Kỹ thuật viên Nguyễn Văn A"
            }
        };

        var service = new SupplierCapacityService(repo);
        var result = await service.GetSeasonCultivationLogsAsync(500, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.Count);
        Assert.Equal("Làm đất & Gieo giống", result.Data[0].ActionType);
        Assert.Equal("Bón phân đợt 1", result.Data[1].ActionType);
    }
}
