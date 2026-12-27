using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Application.Services.Orders;
using AgriSustain.Infrastructure.BackgroundWorkers;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net.Http.Json;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

public sealed class CarrierStatusSyncSqlTests
{
    [CommerceSqlFact(DisplayName = "Sync worker: failed, then cancelled by the carrier, is stored and polled no more")]
    public async Task Worker_StoresCarrierStatus()
    {
        await using var f = await CommerceDatabase.Create();
        foreach (var operation in new[] { "confirm", "ready", "dispatch" })
        {
            using var response = await f.Farmer().PostAsJsonAsync(
                $"api/farmer/orders/{f.SellerId}/{operation}", await f.Action());
            response.EnsureSuccessStatusCode();
        }
        var carrier = new FakeTracking();
        var worker = new CarrierStatusSyncWorker(new Scopes(f.Host.Services, carrier),
            new ConfigurationBuilder().Build(), NullLogger<CarrierStatusSyncWorker>.Instance);

        await worker.RunOnceAsync(default);
        await using (var db = f.Open())
        {
            Assert.Equal("Shipping", (await db.SellerOrders.SingleAsync(x => x.SellerOrderId == f.SellerId)).Status);
            // An undelivered waybill never reaches auto-complete, however old the dispatch is.
            var order = (await new OrderAutoCompleteRepository(db).ShippedRetailOrdersAsync(
                DateTime.UtcNow.AddYears(5), 0, 50, default)).SingleOrDefault(o => o.SellerOrders.Any(s => s.SellerOrderId == f.SellerId));
            Assert.NotNull(order);
            Assert.False(OrderAutoCompleteService.IsDue(order, DateTime.UtcNow.AddYears(5), 3));
        }

        foreach (var state in new[] { CarrierDeliveryState.Failed, CarrierDeliveryState.Cancelled })
        {
            carrier.Next = new CarrierTracking(state, "T", null);
            await worker.RunOnceAsync(default);
        }
        int calls = carrier.Calls;
        await worker.RunOnceAsync(default);

        Assert.Equal(3, calls);
        Assert.Equal(calls, carrier.Calls);
        await using var saved = f.Open();
        var seller = await saved.SellerOrders.Include(x => x.Order).Include(x => x.Shipments)
            .Include(x => x.DisputeTickets).SingleAsync(x => x.SellerOrderId == f.SellerId);
        Assert.Equal(("DeliveryFailed", "DeliveryFailed"), (seller.Status, seller.Order.OrderStatus));
        Assert.Equal("Cancelled", Assert.Single(seller.Shipments).ShipmentStatus);
        Assert.Equal(seller.Order.BuyerUserId, Assert.Single(seller.DisputeTickets).SubmittedByUserId);
        Assert.Equal(2, await saved.AuditLogs.CountAsync(x => x.Action == "carrier-status"));
    }

    [CommerceSqlFact(DisplayName = "Failed delivery: support corrects the address and asks again, then it is delivered")]
    public async Task Support_CorrectsAndRedelivers()
    {
        await using var f = await CommerceDatabase.Create();
        foreach (var operation in new[] { "confirm", "ready", "dispatch" })
        {
            using var response = await f.Farmer().PostAsJsonAsync(
                $"api/farmer/orders/{f.SellerId}/{operation}", await f.Action());
            response.EnsureSuccessStatusCode();
        }
        var carrier = new FakeTracking();
        var worker = new CarrierStatusSyncWorker(new Scopes(f.Host.Services, carrier),
            new ConfigurationBuilder().Build(), NullLogger<CarrierStatusSyncWorker>.Instance);
        Assert.Equal(0, (await List("")).Total);

        await Report(CarrierDeliveryState.Failed);
        Assert.Equal("DeliveryFailed", Assert.Single((await List("")).Items).Status);
        Assert.Equal(0, (await List("không có")).Total);

        await using (var db = f.Open())
        {
            await using var scope = f.Host.Services.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>();
            long support = await db.Users.Where(x => x.Role == "CustomerSupport").Select(x => x.UserId).FirstAsync();
            var detail = (await service.GetFailedDeliveryAsync(f.SellerId, default)).Value!;
            var result = await service.RequestRedeliveryAsync(support, f.SellerId, new RedeliveryRequest("Trần B",
                "0912345678", "12 Lê Lợi", "Khách báo sai số nhà", detail.Version, Guid.NewGuid().ToString("D")), default);
            Assert.True(result.IsSuccess, result.Error?.Message);
        }

        await Report(CarrierDeliveryState.Moving);
        Assert.Equal("Shipping", Assert.Single((await List("")).Items).Status);
        await Report(CarrierDeliveryState.Delivered);

        await using var saved = f.Open();
        var seller = await saved.SellerOrders.Include(x => x.Order).Include(x => x.Shipments)
            .SingleAsync(x => x.SellerOrderId == f.SellerId);
        Assert.Equal("Delivered", Assert.Single(seller.Shipments).ShipmentStatus);
        Assert.Equal(("Trần B", "12 Lê Lợi"), (seller.Order.RecipientNameSnapshot, seller.Order.AddressDetailSnapshot));

        async Task Report(CarrierDeliveryState state)
        {
            carrier.Next = new CarrierTracking(state, "T", null);
            await worker.RunOnceAsync(default);
        }

        async Task<PageResult<FailedDeliveryRow>> List(string keyword)
        {
            await using var scope = f.Host.Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>()
                .GetFailedDeliveriesAsync(new FailedDeliveryQuery(keyword), default)).Value!;
        }
    }

    [CommerceSqlFact(DisplayName = "Sync worker: only consecutive missing answers are reported, once, order unchanged")]
    public async Task Worker_ReportsMissingWaybillOnce()
    {
        await using var f = await CommerceDatabase.Create();
        foreach (var operation in new[] { "confirm", "ready", "dispatch" })
        {
            using var response = await f.Farmer().PostAsJsonAsync(
                $"api/farmer/orders/{f.SellerId}/{operation}", await f.Action());
            response.EnsureSuccessStatusCode();
        }
        var carrier = new FakeTracking();
        var worker = NewWorker();
        var missing = new CarrierTracking(CarrierDeliveryState.NotFound, "T", null);
        var waiting = new CarrierTracking(CarrierDeliveryState.Waiting, "T", null);

        // Found again after two misses: the count starts over. No answer (null) neither counts nor resets.
        foreach (var answer in new[] { missing, missing, waiting, missing, null, missing })
        {
            await Run(answer);
        }
        Assert.Equal(0, await Reports());

        await Run(missing);
        Assert.Equal(1, await Reports());

        // Not again on later checks, nor after a restart.
        await Run(missing);
        worker = NewWorker();
        for (int i = 0; i < 4; i++)
        {
            await Run(missing);
        }
        Assert.Equal(1, await Reports());

        await using var db = f.Open();
        var seller = await db.SellerOrders.Include(x => x.Shipments).Include(x => x.DisputeTickets)
            .SingleAsync(x => x.SellerOrderId == f.SellerId);
        Assert.Equal(("Shipping", "InTransit"), (seller.Status, Assert.Single(seller.Shipments).ShipmentStatus));
        Assert.Empty(seller.DisputeTickets);
        int support = await db.Users.CountAsync(x => x.Status == "Active" && x.Role == "CustomerSupport");
        Assert.Equal(support, await db.Notifications.CountAsync(x => x.Content.Contains("đơn vị vận chuyển không còn vận đơn")));

        CarrierStatusSyncWorker NewWorker() => new(new Scopes(f.Host.Services, carrier),
            new ConfigurationBuilder().Build(), NullLogger<CarrierStatusSyncWorker>.Instance);

        async Task Run(CarrierTracking? answer)
        {
            carrier.Next = answer;
            await worker.RunOnceAsync(default);
        }

        async Task<int> Reports()
        {
            await using var check = f.Open();
            return await check.AuditLogs.CountAsync(x => x.Action == "carrier-waybill-missing");
        }
    }

    [CommerceSqlFact(DisplayName = "Journey: the buyer and the farm see it, another user gets 404, no answer is Unavailable")]
    public async Task Journey_IsLimitedToBothParties()
    {
        await using var f = await CommerceDatabase.Create();
        foreach (var operation in new[] { "confirm", "ready", "dispatch" })
        {
            using var response = await f.Farmer().PostAsJsonAsync(
                $"api/farmer/orders/{f.SellerId}/{operation}", await f.Action());
            response.EnsureSuccessStatusCode();
        }

        await using var db = f.Open();
        var seller = await db.SellerOrders.Include(x => x.Order).Include(x => x.FarmerProfile)
            .Include(x => x.Shipments).SingleAsync(x => x.SellerOrderId == f.SellerId);
        long other = await db.Users.Where(x => x.UserId != seller.Order.BuyerUserId
            && x.UserId != seller.FarmerProfile.UserId).Select(x => x.UserId).FirstAsync();
        await using var scope = f.Host.Services.CreateAsyncScope();
        var service = new ShipmentJourneyService(
            scope.ServiceProvider.GetRequiredService<IOrderRepository>(), new FakeTracking());

        foreach (long party in new[] { seller.Order.BuyerUserId, seller.FarmerProfile.UserId })
        {
            var result = await service.GetAsync(party, f.SellerId, default);
            var journey = Assert.Single(result.Data!);
            Assert.Equal((Assert.Single(seller.Shipments).TrackingNumber, "Unavailable"),
                (journey.TrackingNumber, journey.Availability));
        }

        Assert.Equal("ORDER_NOT_FOUND", (await service.GetAsync(other, f.SellerId, default)).Error!.Code);
    }

    private sealed class FakeTracking : ICarrierTrackingService
    {
        public Task<ShipmentJourneyDto?> GetJourneyAsync(string trackingNumber, CancellationToken cancellationToken) =>
            Task.FromResult<ShipmentJourneyDto?>(null);

        public CarrierTracking? Next { get; set; }

        public int Calls { get; private set; }

        public bool IsEnabled => true;

        public Task<CarrierTracking?> GetAsync(string trackingNumber, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Next);
        }
    }

    /// <summary>The host's scopes with the fake carrier in front.</summary>
    private sealed class Scopes(IServiceProvider services, ICarrierTrackingService carrier) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new Scope(services.CreateScope(), carrier);

        private sealed class Scope(IServiceScope inner, ICarrierTrackingService carrier) : IServiceScope, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type type) => type == typeof(ICarrierTrackingService)
                ? carrier : inner.ServiceProvider.GetService(type);

            public void Dispose() => ((IAsyncDisposable)inner).DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
