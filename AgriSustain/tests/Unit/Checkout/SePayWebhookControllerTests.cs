using System.Text.Json;
using AgriSustain.Api.Controllers;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Infrastructure.Payments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgriSustain.UnitTests.Checkout;

/// <summary>
/// UC-RC-03 Pay Retail Order, component tests of SePayWebhookController (Report 3 §6.3 steps 5, 8-9, AF4).
/// The reconciler is not created (null): any branch that reached the database would throw, so the tests
/// also prove that a rejected or ignored webhook does not touch orders. Order updates themselves need the
/// database and are covered by the integration tests in tests/Integration/UT1X/SePayWebhookSqlTests.cs.
/// </summary>
public sealed class SePayWebhookControllerTests
{
    private const string ApiKey = "nongsanviet";

    private static readonly Dictionary<string, string?> Settings = new()
    {
        ["Payment:SePay:BankName"] = "MB Bank",
        ["Payment:SePay:BankBin"] = "970422",
        ["Payment:SePay:BankShortName"] = "MB",
        ["Payment:SePay:AccountNumber"] = "0000499456980",
        ["Payment:SePay:AccountName"] = "CONG TY CP NONG SAN VIET",
        ["Payment:SePay:WebhookApiKey"] = ApiKey
    };

    private readonly ClaimingHandler _handler = new();

    private SePayWebhookController Create(string? authorization, bool withPayoutService = false)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings).Build();
        FinanceFarmerPayoutService? payouts = withPayoutService
            ? new FinanceFarmerPayoutService(null!, new FarmerPayoutRules(configuration),
                new SePayPayoutGateway(new HttpClient(), configuration), null!)
            : null;
        var controller = new SePayWebhookController(
            null!, [_handler], configuration, NullLogger<SePayWebhookController>.Instance,
            new ProductionEnvironment(), payouts)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        if (authorization is not null)
        {
            controller.Request.Headers.Authorization = authorization;
        }
        return controller;
    }

    private static JsonElement Body(object? value) => JsonSerializer.SerializeToElement(value);

    [Fact(DisplayName = "UTC-RC03-01 GET /api/payment/config returns the configured beneficiary account")]
    public void GetPaymentConfig_ReturnsConfiguredBeneficiary()
    {
        var result = Assert.IsType<OkObjectResult>(Create(null).GetPaymentConfig());
        var body = Body(result.Value);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode ?? 200);
        Assert.Equal("MB Bank", body.GetProperty("bankName").GetString());
        Assert.Equal("970422", body.GetProperty("bankBin").GetString());
        Assert.Equal("MB", body.GetProperty("bankShortName").GetString());
        Assert.Equal("0000499456980", body.GetProperty("accountNumber").GetString());
        Assert.Equal("CONG TY CP NONG SAN VIET", body.GetProperty("accountName").GetString());
    }

    [Theory(DisplayName = "UTC-RC03-06 Missing or wrong API key: 401 Unauthorized and nothing is processed (AF4)")]
    [InlineData("Apikey wrong_key")]
    [InlineData(null)]
    public async Task Receive_WrongOrMissingApiKey_Returns401(string? authorization)
    {
        var payload = new SePayWebhookPayload
        {
            Id = 1001, TransferType = "in", TransferAmount = 214500, Content = "ORD98231"
        };

        var result = Assert.IsType<UnauthorizedObjectResult>(await Create(authorization).Receive(payload, default));

        var body = Body(result.Value);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal("Unauthorized", body.GetProperty("message").GetString());
        Assert.Equal(0, _handler.Calls);
    }

    [Theory(DisplayName = "UTC-RC03-07 Null payload or payload without id: 400 Invalid payload and nothing is processed")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receive_NullOrMalformedPayload_Returns400(bool emptyObject)
    {
        SePayWebhookPayload? payload = emptyObject ? new SePayWebhookPayload { Id = null } : null;

        var result = Assert.IsType<BadRequestObjectResult>(
            await Create($"Apikey {ApiKey}").Receive(payload, default));

        var body = Body(result.Value);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal("Invalid payload", body.GetProperty("message").GetString());
        Assert.Equal(0, _handler.Calls);
    }

    [Fact(DisplayName = "UTC-RC03-08 Outgoing transfer is acknowledged with 200 and does not touch orders or payouts")]
    public async Task Receive_OutgoingTransfer_AcknowledgedWithoutWrite()
    {
        // A real SePay "out" notification carries gateway, accountNumber and transactionDate.
        var payload = new SePayWebhookPayload
        {
            Id = 1002, TransferType = "out", TransferAmount = 500000, Content = "Tra tien hang",
            BankGateway = "MBBank", AccountNumber = "0000499456980", TransactionDate = "2026-11-02 13:45:10"
        };

        var result = Assert.IsType<OkObjectResult>(
            await Create($"Apikey {ApiKey}", withPayoutService: true).Receive(payload, default));

        Assert.True(Body(result.Value).GetProperty("success").GetBoolean());
        Assert.Equal(0, _handler.Calls);                 // no retail order handler ran
        // The payout repository is null: a lookup or save would have thrown.
    }

    /// <summary>Counts calls; an incoming-transfer handler must not run for rejected or outgoing webhooks.</summary>
    private sealed class ClaimingHandler : IBankTransferHandler
    {
        public int Calls { get; private set; }

        public Task<bool> TryHandleAsync(IncomingBankTransfer transfer, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }

    private sealed class ProductionEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "AgriSustain";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
