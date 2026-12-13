using System.IO.Compression;
using System.Text;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Revenue;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using Xunit;

namespace AgriSustain.IntegrationTests.UT3X;

// Service + aggregation + real export writers. No SQL or browser assertions here.
[Trait("UseCase", "UC-FAR-09")]
public sealed class FarmReviewRevenueTests
{
    private static readonly DateOnly Day = new(2026, 1, 2);
    private static readonly DateTime Start = Day.ToDateTime(TimeOnly.MinValue).AddHours(-7);
    private static FarmerRevenueEvent Row(string id, string channel = "Retail") =>
        new(id, Start, "REF-" + id, "Sale", channel, 1, "Mango", "Goods", "Eligible", Sales: 70, Eligible: 65, Commission: 5);

    private sealed class Ledger(params FarmerRevenueEvent[] rows) : IFarmerRevenueRepository
    {
        public int Reads { get; private set; }
        public Task<bool> CanReadAsync(long actor, CancellationToken ct) => Task.FromResult(actor == 1);
        public Task<object> SeasonsAsync(long actor, CancellationToken ct) => Task.FromResult<object>(Array.Empty<object>());
        public Task<IReadOnlyList<FarmerRevenueEvent>> ReadFinancialEventsAsync(long actor, DateTime asOf, CancellationToken ct)
        {
            Assert.Equal(1, actor);
            Reads++;
            return Task.FromResult<IReadOnlyList<FarmerRevenueEvent>>(rows);
        }
    }

    private static void AssertChart(RevenueReportResponse report)
    {
        var chart = System.Text.Json.JsonSerializer.SerializeToElement(report.Chart);
        Assert.Equal(1, chart.GetArrayLength());
        Assert.Equal("Retail", chart[0].GetProperty("channel").GetString());
        Assert.Equal(report.Items.Sum(x=>x.Sales), chart[0].GetProperty("sales").GetDecimal());
        Assert.Equal(report.Totals.Sales, chart[0].GetProperty("sales").GetDecimal());
    }

    private static RevenueFilterRequest Filter() => new() { From = Day, To = Day };

    [Theory]
    [InlineData("Retail")]
    [InlineData("Wholesale")]
    [InlineData("Contract")]
    [InlineData("PreOrder")]
    public async Task IT_FAR_09_009_Channel(string channel)
    {
        var rows = new[] { "Retail", "Wholesale", "Contract", "PreOrder" }.Select(c => Row(c, c)).ToArray();
        var service = new FarmerRevenueService(new Ledger(rows), new());
        var filter = Filter();
        filter.Channel = channel;
        var report = await service.GetRevenueAsync(1, filter, default);
        Assert.True(report.IsSuccess, report.Error?.Message);
        Assert.Equal(channel, Assert.Single(report.Value!.Items).Channel);
        Assert.Equal(70m, report.Value.Totals.Sales);
    }

    [Fact]
    public async Task IT_FAR_09_010_CombinedFilters()
    {
        var service = new FarmerRevenueService(new Ledger(Row("match"), Row("season") with { SeasonId = 2 },
            Row("stage") with { Stage = "Deposit" }, Row("state") with { State = "Held" }), new());
        var filter = Filter();
        foreach (var individual in new[] {
            new RevenueFilterRequest { From=Day, To=Day, Season=1 },
            new RevenueFilterRequest { From=Day, To=Day, PaymentStage="Goods" },
            new RevenueFilterRequest { From=Day, To=Day, SettlementState="Eligible" } })
        {
            var result = (await service.GetRevenueAsync(1, individual, default)).Value!;
            Assert.Equal(3, result.Total);
            Assert.DoesNotContain(result.Items, x => x.Id == (individual.Season != null ? "season" : individual.PaymentStage == "Goods" ? "stage" : "state"));
            Assert.Equal(210m, result.Totals.Sales);
            AssertChart(result);
        }
        filter.Season = 1;
        filter.PaymentStage = "Goods";
        filter.SettlementState = "Eligible";
        var report = await service.GetRevenueAsync(1, filter, default);
        AssertChart(report.Value!);
        Assert.Equal("match", Assert.Single(report.Value!.Items).Id);
        Assert.Equal(70m, report.Value.Totals.Sales);
    }

    [Fact]
    public async Task IT_FAR_09_013_IctBoundaries()
    {
        var service = new FarmerRevenueService(new Ledger(Row("start"), Row("before") with { At = Start.AddTicks(-1) },
            Row("last") with { At = Start.AddDays(1).AddTicks(-1) }, Row("next") with { At = Start.AddDays(1) }), new());
        var report = await service.GetRevenueAsync(1, Filter(), default);
        Assert.Equal(new[] { "last", "start" }, report.Value!.Items.Select(x => x.Id));
        Assert.Equal(140m, report.Value.Totals.Sales);
    }

    [Fact]
    public async Task IT_FAR_09_014_ReversedDates()
    {
        var ledger = new Ledger(Row("sample"));
        var service = new FarmerRevenueService(ledger, new());
        var filter = Filter();
        filter.To = Day.AddDays(-1);
        Assert.Equal("MSG111", (await service.GetRevenueAsync(1, filter, default)).Error?.Code);
        Assert.Equal(0, ledger.Reads);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("csv")]
    public async Task IT_FAR_09_016_017_ExportAllFilteredPages(string format)
    {
        var rows = Enumerable.Range(1, 12).Select(i => Row($"item{i:D2}")).Append(Row("excluded","Wholesale")).ToArray();
        var service = new FarmerRevenueService(new Ledger(rows), new());
        var filter = Filter();
        filter.Channel = "Retail";
        filter.Page = 2;
        var report = (await service.GetRevenueAsync(1, filter, default)).Value!;
        Assert.Equal(12, report.Total);
        Assert.Equal(2, report.Items.Count);
        Assert.Equal(840m, report.Totals.Sales);
        var file = (await service.ExportRevenueAsync(1, filter, format, default)).Value!;
        Assert.EndsWith("." + format, file.FileName);
        string content;
        if (format == "xlsx")
        {
            using var zip = new ZipArchive(new MemoryStream(file.Content));
            using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            content = await reader.ReadToEndAsync();
        }
        else content = new UTF8Encoding(false,true).GetString(file.Content);
        Assert.Contains("VND", content);
        Assert.Contains("Thời điểm tạo", content);
        Assert.Contains("Ngày ghi nhận sự kiện tài chính (giờ Việt Nam)", content);
        Assert.Contains(Day.ToString(), content);
        Assert.Contains("Kênh=Retail", content);
        Assert.Matches(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}", content);
        foreach (var item in rows.Take(12)) Assert.Contains(item.Reference, content);
        Assert.DoesNotContain("excluded", content);
        Assert.Contains("840", content);
    }

    [Fact]
    public async Task IT_FAR_09_019_EmptyOnlyOnSuccess()
    {
        var service = new FarmerRevenueService(new Ledger(), new());
        var report = (await service.GetRevenueAsync(1, Filter(), default)).Value!;
        Assert.Empty(report.Items);
        Assert.Equal(0, report.Total);
        Assert.Equal(FarmerBusinessMessages.Text("MSG110"), report.Message);
        Assert.Equal("FORBIDDEN", (await service.GetRevenueAsync(2, Filter(), default)).Error?.Code);
    }

    [Fact]
    public async Task IT_FAR_09_008_ThirtyDayChart()
    {
        var ledger=new Ledger(Row("first"),Row("early") with {At=Start.AddTicks(-1)},
            Row("last") with {At=Start.AddDays(30).AddTicks(-1)},Row("after") with {At=Start.AddDays(30)});
        var service=new FarmerRevenueService(ledger,new());
        var filter=new RevenueFilterRequest { From=Day,To=Day.AddDays(29) };
        var report=(await service.GetRevenueAsync(1,filter,default)).Value!;
        Assert.Equal(new[]{"last","first"},report.Items.Select(x=>x.Id));
        Assert.Equal(140m,report.Totals.Sales);
        AssertChart(report);
        Assert.Equal("FORBIDDEN",(await service.GetRevenueAsync(2,filter,default)).Error?.Code);
        Assert.Equal(1,ledger.Reads);
    }

    [Fact]
    public async Task IT_FAR_09_015_DetailMetadata()
    {
        var held=Row("held") with { State="Held", Eligible=0, Held=65, HoldReason="Pending verification", Deductions=2 };
        var paid=Row("paid") with { State="Processed", Eligible=0,Payout=65,TransferReference="REF-039" };
        var ledger=new Ledger(held,paid);
        var service=new FarmerRevenueService(ledger,new());
        foreach(var row in new[]{held,paid})
        {
            Assert.Equal(row,(await service.GetTransactionDetailAsync(1,row.Id,default)).Value);
            var denied=await service.GetTransactionDetailAsync(2,row.Id,default);
            Assert.Equal("FORBIDDEN",denied.Error?.Code);
            Assert.Null(denied.Value);
        }
        Assert.Equal(2,ledger.Reads);
    }
}
