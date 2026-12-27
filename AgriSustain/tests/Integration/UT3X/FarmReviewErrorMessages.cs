using System.Net.Http.Json;
using AgriSustain.Api.Middlewares;
using AgriSustain.Application.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT3X;

public sealed class FarmReviewErrorMessages
{
    [Theory]
    [InlineData("/api/farmer/revenue/payment-requests", "POST", 500, "MSG178")]
    [InlineData("/api/finance/farmer-payouts/7/reconcile", "POST", 500, "MSG178")]
    [InlineData("/api/finance/farmer-payouts", "GET", 500, "MSG177")]
    [InlineData("/api/farmer/revenue/payment-requests", "POST", 409, "MSG174")]
    public async Task PaymentFailure(string path, string method, int status, string code)
    {
        var builder=WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        await using var app=builder.Build();
        app.UseMiddleware<FeatureExceptionMiddleware>();
        app.Run((HttpContext _) => Task.FromException(status==409
            ? new DbUpdateConcurrencyException("internal-only") : new IOException("internal-only")));
        await app.StartAsync();
        using var client=app.GetTestClient();
        using var response=await client.SendAsync(new HttpRequestMessage(new HttpMethod(method),path));
        Assert.Equal(status,(int)response.StatusCode);
        var result=await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(FinancePayoutMessages.Text(code),result!.Title);
        Assert.DoesNotContain("internal-only",await response.Content.ReadAsStringAsync());
    }
}
