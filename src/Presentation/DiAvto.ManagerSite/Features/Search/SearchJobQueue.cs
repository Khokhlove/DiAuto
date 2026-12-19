using System.Threading.Channels;

namespace DiAvto.ManagerSite.Features.Search;

public sealed record SearchJob(string PublicId);

/// <summary>
/// Очередь фоновых поисков. Позволяет пережить закрытие страницы или обрыв Blazor-соединения:
/// сам поиск выполняет hosted service в отдельном DI-scope.
/// </summary>
public sealed class SearchJobQueue
{
    private readonly Channel<SearchJob> _channel = Channel.CreateUnbounded<SearchJob>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

    public ValueTask EnqueueAsync(SearchJob job, CancellationToken cancellationToken = default)
    {
        return _channel.Writer.WriteAsync(job, cancellationToken);
    }

    public IAsyncEnumerable<SearchJob> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }
}
