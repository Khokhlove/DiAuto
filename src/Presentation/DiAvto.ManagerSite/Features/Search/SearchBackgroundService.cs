using DiAvto.Domain;
using DiAvto.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.ManagerSite.Features.Search;

/// <summary>
/// Выполняет поиски вне Blazor-соединения. Если страницу закрыть или соединение оборвётся,
/// поиск продолжит работать, а статус и этапы сохранятся.
/// </summary>
public sealed class SearchBackgroundService : BackgroundService
{
    private readonly SearchJobQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SearchBackgroundService> _logger;

    public SearchBackgroundService(
        SearchJobQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<SearchBackgroundService> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using (var scope = _scopeFactory.CreateScope())
        {
            _ = scope.ServiceProvider.GetRequiredService<SearchExecutionService>();
        }

        _logger.LogInformation("Сервис фоновых поисков запущен.");
        await RecoverInterruptedSearchesAsync(stoppingToken);

        await foreach (var job in _queue.ReadAllAsync(stoppingToken))
        {
            using var scope = _scopeFactory.CreateScope();
            var search = scope.ServiceProvider.GetRequiredService<SearchExecutionService>();
            _logger.LogInformation("Фоновый поиск {PublicId} взят в работу.", job.PublicId);

            try
            {
                await search.ExecutePreparedAsync(job.PublicId, stoppingToken);
                _logger.LogInformation("Фоновый поиск {PublicId} завершён.", job.PublicId);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                _logger.LogInformation("Фоновый поиск {PublicId} остановлен вместе с приложением.", job.PublicId);
                await search.MarkFailedByPublicIdAsync(
                    job.PublicId,
                    "Поиск был прерван перезапуском сервиса. Запустите его снова.",
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Фоновый поиск {PublicId} завершился необработанной ошибкой.", job.PublicId);
                await search.MarkFailedByPublicIdAsync(
                    job.PublicId,
                    $"Поиск прерван: {ex.Message}",
                    CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// После перезапуска приложения старых активных поисков быть не может:
    /// очередь живёт в памяти. Помечаем их ошибкой, чтобы они не висели «выполняются».
    /// </summary>
    private async Task RecoverInterruptedSearchesAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DiAvtoDbContext>();

            var running = await db.SearchRequests
                .Where(x => x.Status == SearchStatus.Running)
                .ToListAsync(cancellationToken);

            if (running.Count == 0)
            {
                return;
            }

            var now = DateTime.UtcNow;
            foreach (var request in running)
            {
                request.Status = SearchStatus.Failed;
                request.CompletedAt = now;
                request.ErrorMessage = "Поиск был прерван перезапуском сервиса. Запустите его снова.";
            }

            await db.SaveChangesAsync(cancellationToken);
            _logger.LogWarning("После перезапуска помечено прерванных поисков: {Count}.", running.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не удалось восстановить статусы прерванных поисков.");
        }
    }
}
