using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Infrastructure.BackgroundWorkers;

/// <summary>
/// Asks Goship for the status of every waybill still on its way and applies it to the order. Polling is used because
/// a Goship webhook needs a public address.
/// </summary>
public sealed class CarrierStatusSyncWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<CarrierStatusSyncWorker> logger
) : BackgroundService
{
    private const int PageSize = 50;

    /// <summary>Consecutive checks in which Goship did not know a waybill, by shipment id; a restart starts over.</summary>
    private readonly Dictionary<long, int> _missing = [];

    /// <summary>Runs every Orders:CarrierSyncMinutes (default 5); an error is logged and the next run retries.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int minutes = Math.Max(1, configuration.GetValue("Orders:CarrierSyncMinutes", 5));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        try
        {
            do
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Carrier status sync failed; next run will retry");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping the host also cancels the wait between runs.
        }
    }

    /// <summary>
    /// Goes through all undelivered waybills page by page. Goship is asked outside any transaction and each order is
    /// saved in its own scope, so one failure does not stop the others.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        int changed = 0, unknown = 0;
        int missingChecks = Math.Max(1, configuration.GetValue("Orders:CarrierMissingChecks", 3));
        long afterShipmentId = 0;
        while (true)
        {
            IReadOnlyList<UndeliveredWaybill> page;
            await using (var scope = scopes.CreateAsyncScope())
            {
                if (!scope.ServiceProvider.GetRequiredService<ICarrierTrackingService>().IsEnabled)
                {
                    return;
                }
                page = await scope.ServiceProvider.GetRequiredService<IOrderRepository>()
                    .UndeliveredWaybillsAsync(afterShipmentId, PageSize, cancellationToken);
            }

            foreach (var waybill in page)
            {
                afterShipmentId = waybill.ShipmentId;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var tracking = await scope.ServiceProvider.GetRequiredService<ICarrierTrackingService>()
                        .GetAsync(waybill.TrackingNumber, cancellationToken);
                    if (tracking is null)
                    {
                        // The carrier could not be asked: says nothing about the waybill, so the count stays.
                        unknown++;
                        continue;
                    }

                    if (tracking.State == CarrierDeliveryState.NotFound)
                    {
                        unknown++;
                        int count = _missing[waybill.ShipmentId] = _missing.GetValueOrDefault(waybill.ShipmentId) + 1;
                        if (count >= missingChecks
                            && await scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>()
                                .ReportMissingWaybillAsync(waybill.SellerOrderId, waybill.TrackingNumber,
                                    cancellationToken))
                        {
                            logger.LogWarning("The carrier has no waybill of seller order {SellerOrderId}; support was told",
                                waybill.SellerOrderId);
                        }
                        continue;
                    }

                    _missing.Remove(waybill.ShipmentId);
                    if (await scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>()
                        .ApplyCarrierStatusAsync(waybill.SellerOrderId, waybill.TrackingNumber, tracking,
                            cancellationToken))
                    {
                        changed++;
                    }
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Carrier status sync failed for seller order {SellerOrderId}",
                        waybill.SellerOrderId);
                }
            }

            if (page.Count < PageSize)
            {
                break;
            }
        }

        if (changed + unknown > 0)
        {
            logger.LogInformation("Carrier status sync: {Changed} orders updated, {Unknown} waybills without an answer",
                changed, unknown);
        }
    }
}
