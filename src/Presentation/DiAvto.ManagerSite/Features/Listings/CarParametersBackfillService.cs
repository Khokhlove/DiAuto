using DiAvto.Infrastructure.Persistence;
using DiAvto.ManagerSite.Features.Marketplaces.Che168;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.ManagerSite.Features.Listings;

/// <summary>
/// Догружает параметры автомобилей, которых ещё нет в карточках: мощность,
/// привод и тип кузова. che168 отдаёт их отдельным запросом, поэтому старые
/// карточки нужно один раз обогатить после обновления.
/// </summary>
public sealed class CarParametersBackfillService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CarParametersBackfillService> _logger;

    public CarParametersBackfillService(
        IServiceScopeFactory scopeFactory,
        ILogger<CarParametersBackfillService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        var updated = 0;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DiAvtoDbContext>();
            var client = scope.ServiceProvider.GetRequiredService<Che168ApiClient>();

            var items = await db.CarListings
                .AsNoTracking()
                .Where(x => x.DriveType == null && x.SourceSite.Key == "che168")
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.ExternalId })
                .ToListAsync(stoppingToken);

            if (items.Count == 0)
            {
                return;
            }

            var processed = 0;

            foreach (var item in items)
            {
                stoppingToken.ThrowIfCancellationRequested();

                try
                {
                    var parameters = await client.GetParametersAsync(item.ExternalId, stoppingToken);

                    await db.CarListings
                        .Where(x => x.Id == item.Id)
                        .ExecuteUpdateAsync(
                            setters => setters
                                .SetProperty(x => x.PowerHp, x => x.PowerHp ?? (parameters.PowerHp ?? 0))
                                .SetProperty(x => x.DriveType, parameters.Drive ?? "")
                                .SetProperty(x => x.BodyStyle, parameters.BodyStyle ?? ""),
                            stoppingToken);

                    if (parameters.PowerHp is > 0 || parameters.Drive is not null || parameters.BodyStyle is not null)
                    {
                        updated++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Не удалось догрузить параметры автомобиля {ListingId}.", item.Id);
                }

                processed++;

                if (processed % 10 == 0)
                {
                    _logger.LogInformation(
                        "Догрузка параметров: обработано {Processed} из {Total}, обновлено {Updated}.",
                        processed, items.Count, updated);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200), stoppingToken);
            }

            if (updated > 0)
            {
                _logger.LogInformation("Догрузка параметров завершена, обновлено: {Count}.", updated);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Догрузка параметров остановлена вместе с приложением.");
        }
    }
}
