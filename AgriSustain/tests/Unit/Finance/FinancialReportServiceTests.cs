using System.Text;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Finance;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.Finance;
using AgriSustain.Application.Validators;
using AgriSustain.Domain.Entities;
using AgriSustain.UnitTests.DuIte1;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgriSustain.UnitTests.Finance;

/// <summary>UC-FIN-07 unit tests for financial report aggregation, pagination, export CSV, and audit logging.</summary>
[Trait("UseCase", "UC-FIN-07")]
public sealed class FinancialReportServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 10, 20, 8, 30, 0, TimeSpan.Zero);
    private readonly FakeFinanceReportRepository _repo = new();

    private FinanceService CreateService(long userId = 5, string role = "FinanceStaff") =>
        new(_repo, new StubActor(userId, role), new FakeClock(FixedNow), NullLogger<FinanceService>.Instance);

    [Fact(DisplayName = "[UC-FIN-07 UTC01] Monthly financial report aggregates all metrics accurately")]
    public async Task DashboardAsync_MonthlyReport_AggregatesExactMetrics()
    {
        _repo.MetricValues["Gmv"] = 120_000_000m;
        _repo.MetricValues["PlatformFees"] = 6_000_000m;
        _repo.MetricValues["TaxWithheld"] = 600_000m;
        _repo.MetricValues["Subscriptions"] = 15_000_000m;
        _repo.MetricValues["Refunds"] = 2_000_000m;
        _repo.MetricValues["PendingPayouts"] = 40_000_000m;
        _repo.MetricValues["CompletedPayouts"] = 70_000_000m;

        var result = await CreateService().DashboardAsync(new("Month", new DateOnly(2026, 10, 1)), default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(120_000_000m, result.Value!.Metrics["Gmv"]);
        Assert.Equal(6_000_000m, result.Value.Metrics["PlatformFees"]);
        Assert.Equal(600_000m, result.Value.Metrics["TaxWithheld"]);
        Assert.Equal(15_000_000m, result.Value.Metrics["Subscriptions"]);
        Assert.Empty(result.Value.Unavailable);
        Assert.Equal(FixedNow.UtcDateTime, result.Value.RefreshedAt);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC02] Supporting ledger records paginate 10 per page across 25 rows without mutation")]
    public async Task RecordsAsync_PaginatedDrillDown_ReturnsPageSliceAndTotals()
    {
        _repo.SeedRecords(25, new DateTime(2026, 10, 10, 5, 0, 0, DateTimeKind.Utc));

        var result = await CreateService().RecordsAsync(
            new("Gmv", "Month", new DateOnly(2026, 10, 1), Page: 1, PageSize: 10), default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(10, result.Value!.Items.Count);
        Assert.Equal(25, result.Value.Total);
        Assert.Equal(1, result.Value.Page);
        Assert.Equal(10, result.Value.PageSize);
        Assert.Equal(3, (int)Math.Ceiling(result.Value.Total / (double)result.Value.PageSize));
        Assert.Empty(_repo.AuditLogs);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC03] Daily period normalizes exact UTC+7 day boundaries")]
    public async Task DashboardAsync_DailyPeriod_NormalizesVietnamDayBoundaries()
    {
        var result = await CreateService().DashboardAsync(new("Day", new DateOnly(2026, 10, 15)), default);

        Assert.True(result.IsSuccess);
        var period = result.Value!.Period;
        Assert.Equal(new DateOnly(2026, 10, 15), period.Start);
        Assert.Equal(new DateOnly(2026, 10, 15), period.End);
        Assert.Equal(new DateTime(2026, 10, 14, 17, 0, 0, DateTimeKind.Utc), period.From);
        Assert.Equal(new DateTime(2026, 10, 15, 17, 0, 0, DateTimeKind.Utc), period.Until);
        Assert.Equal(TimeSpan.FromDays(1), period.Until - period.From);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC04] Empty reporting period aggregates safely to zero without null exceptions")]
    public async Task DashboardAsync_EmptyPeriod_ReturnsZeroTotalsAndEmptyPendingList()
    {
        var result = await CreateService().DashboardAsync(new("Month", new DateOnly(2025, 1, 1)), default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.All(result.Value!.Metrics.Values, v => Assert.Equal(0m, v));
        Assert.Empty(result.Value.Unavailable);
        Assert.NotNull(result.Value.PendingTransactions);
        Assert.Empty(result.Value.PendingTransactions!);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC05] Exporting CSV returns UTF-8 BOM stream matching preview rows and records ExportFinancialReport audit")]
    public async Task ExportReportAsync_CsvFormat_ReturnsUtf8BomCsvAndLogsAudit()
    {
        _repo.SeedRecords(10, new DateTime(2026, 10, 5, 3, 0, 0, DateTimeKind.Utc));

        var result = await CreateService(userId: 5).ExportReportAsync(
            new("Gmv", "Month", new DateOnly(2026, 10, 1), "CSV"), default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        var export = result.Value!;
        Assert.Equal(10, export.RecordCount);
        Assert.Equal("text/csv; charset=utf-8", export.ContentType);

        // Verify UTF-8 BOM (EF BB BF)
        Assert.True(export.Content.Length > 3);
        Assert.Equal(0xEF, export.Content[0]);
        Assert.Equal(0xBB, export.Content[1]);
        Assert.Equal(0xBF, export.Content[2]);

        var text = Encoding.UTF8.GetString(export.Content, 3, export.Content.Length - 3);
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(11, lines.Length); // 1 header + 10 records
        Assert.StartsWith("STT,Ma Chung Tu,", lines[0]);
        Assert.Contains("ORD-FIN-001", lines[1]);
        Assert.Contains("ORD-FIN-010", lines[10]);

        var audit = Assert.Single(_repo.AuditLogs);
        Assert.Equal(5L, audit.PerformedByUserId);
        Assert.Equal("FinancialReport", audit.EntityType);
        Assert.Equal(FinanceService.ExportReportAuditAction, audit.Action);
        Assert.Contains("\"Metric\":\"Gmv\"", audit.NewValue);
        Assert.Contains("\"Period\":\"Month\"", audit.NewValue);
        Assert.Equal(FixedNow.UtcDateTime, audit.OccurredAt);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC06] Non-Finance actor is denied with FINANCE_ACCESS_DENIED before querying metrics")]
    public async Task DashboardAsync_UnauthorizedRole_ReturnsFinanceAccessDenied()
    {
        _repo.Allowed = false;

        var result = await CreateService(userId: 99, role: "RetailCustomer")
            .DashboardAsync(new("Month", new DateOnly(2026, 10, 1)), default);

        Assert.False(result.IsSuccess);
        Assert.Equal(403, result.StatusCode);
        Assert.Equal("FINANCE_ACCESS_DENIED", result.Error?.Code);
        Assert.Equal("Vui lòng đăng nhập bằng tài khoản nhân viên tài chính đang hoạt động.", result.Error?.Message);
        Assert.Empty(_repo.MetricCalls);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC07] Inactive or suspended FinanceStaff is blocked before running queries or exports")]
    public async Task DashboardAndExport_InactiveFinanceStaff_BlockedWithFinanceAccessDenied()
    {
        _repo.Allowed = false;
        var service = CreateService(userId: 5, role: "FinanceStaff");

        var dash = await service.DashboardAsync(new("Month", new DateOnly(2026, 10, 1)), default);
        var export = await service.ExportReportAsync(new("Gmv", "Month", new DateOnly(2026, 10, 1), "CSV"), default);

        Assert.False(dash.IsSuccess);
        Assert.Equal("FINANCE_ACCESS_DENIED", dash.Error?.Code);
        Assert.False(export.IsSuccess);
        Assert.Equal("FINANCE_ACCESS_DENIED", export.Error?.Code);
        Assert.Empty(_repo.MetricCalls);
        Assert.Empty(_repo.AuditLogs);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC08] Unsupported period filter is rejected before any database query")]
    public async Task DashboardAsync_InvalidPeriod_RejectedBeforeDatabaseQuery()
    {
        Assert.Null(FinanceQueryValidator.Period(new("Decade", new DateOnly(2026, 10, 1)), FixedNow.UtcDateTime));

        var result = await CreateService().DashboardAsync(new("Decade", new DateOnly(2026, 10, 1)), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("Vui lòng chọn kỳ báo cáo hợp lệ.", result.Error?.Message);
        Assert.Empty(_repo.MetricCalls);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC09] Partial failure on Subscriptions preserves other metrics and avoids false zero")]
    public async Task DashboardAsync_SubscriptionsFailure_GracefullyDegradesWithoutZeroCoercion()
    {
        _repo.MetricValues["Gmv"] = 85_000_000m;
        _repo.MetricValues["PlatformFees"] = 4_250_000m;
        _repo.FailedMetric = "Subscriptions";

        var result = await CreateService().DashboardAsync(new("Month", new DateOnly(2026, 10, 1)), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(85_000_000m, result.Value!.Metrics["Gmv"]);
        Assert.Equal(4_250_000m, result.Value.Metrics["PlatformFees"]);
        Assert.Null(result.Value.Metrics["Subscriptions"]);
        Assert.Contains("Subscriptions", result.Value.Unavailable);
    }

    [Fact(DisplayName = "[UC-FIN-07 UTC10] Upper boundary year 9998 executes safely while year 9999 is rejected")]
    public async Task DashboardAsync_MaxDateBoundary9998_AcceptedAnd9999Rejected()
    {
        var accepted = await CreateService().DashboardAsync(new("Month", new DateOnly(9998, 12, 1)), default);

        Assert.True(accepted.IsSuccess);
        Assert.Equal(new DateOnly(9998, 12, 1), accepted.Value!.Period.Start);
        Assert.Equal(new DateOnly(9998, 12, 31), accepted.Value.Period.End);

        Assert.Null(FinanceQueryValidator.Period(new("Month", new DateOnly(9999, 1, 1)), FixedNow.UtcDateTime));
        var rejected = await CreateService().DashboardAsync(new("Month", new DateOnly(9999, 1, 1)), default);
        Assert.False(rejected.IsSuccess);
    }

    private sealed class StubActor(long userId, string role) : ICurrentActor
    {
        public long UserId => userId;
        public string Role => role;
    }

    private sealed class FakeFinanceReportRepository : IFinanceRepository
    {
        public bool Allowed { get; set; } = true;
        public string? FailedMetric { get; set; }
        public Dictionary<string, decimal> MetricValues { get; } = new();
        public List<string> MetricCalls { get; } = [];
        public List<FinanceRecord> Records { get; } = [];
        public List<AuditLog> AuditLogs { get; } = [];

        public void SeedRecords(int count, DateTime baseUtc)
        {
            Records.Clear();
            for (int i = 1; i <= count; i++)
            {
                Records.Add(new FinanceRecord(
                    Id: i,
                    Reference: $"ORD-FIN-{i:D3}",
                    RelatedReference: $"PAY-{i:D3}",
                    Amount: 1_000_000m * i,
                    Status: "Completed",
                    At: baseUtc.AddHours(i),
                    PaymentId: i));
            }
        }

        public Task<bool> CanAccessAsync(long userId, CancellationToken cancellationToken) =>
            Task.FromResult(Allowed);

        public Task<decimal> MetricAsync(string metric, FinancePeriod period, CancellationToken ct)
        {
            MetricCalls.Add(metric);
            if (metric == FailedMetric)
            {
                throw new TimeoutException($"Simulated SQL timeout for {metric}");
            }
            return Task.FromResult(MetricValues.GetValueOrDefault(metric, 0m));
        }

        public Task<PagedResponse<FinanceRecord>> RecordsAsync(
            string metric, FinancePeriod period, int page, int pageSize, CancellationToken ct)
        {
            var slice = Records.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(new PagedResponse<FinanceRecord>(slice, Records.Count, page, pageSize));
        }

        public Task<PagedResponse<FinancePaymentRow>> SearchAsync(FinancePaymentQuery query, CancellationToken ct) =>
            Task.FromResult(new PagedResponse<FinancePaymentRow>([], 0, query.Page, query.PageSize));

        public Task<PaymentTransaction?> PaymentAsync(long id, CancellationToken ct) =>
            Task.FromResult<PaymentTransaction?>(null);

        public Task<IReadOnlyList<AuditLog>> HistoryAsync(long id, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AuditLog>>([]);

        public Task<IReadOnlyList<Invoice>> InvoicesAsync(PaymentTransaction payment, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Invoice>>([]);

        public Task AddAuditLogAsync(AuditLog log, CancellationToken ct)
        {
            AuditLogs.Add(log);
            return Task.CompletedTask;
        }
    }
}
