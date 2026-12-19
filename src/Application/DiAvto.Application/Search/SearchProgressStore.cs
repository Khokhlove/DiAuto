using System.Collections.Concurrent;
using DiAvto.Domain;

namespace DiAvto.Application.Search;

/// <summary>Ключи этапов поиска. Новые enum не заводим — это обычные строковые метки.</summary>
public static class SearchStage
{
    public const string Preparing = "preparing";
    public const string Searching = "searching";
    public const string Selecting = "selecting";
    public const string Details = "details";
    public const string Saving = "saving";
    public const string Completed = "completed";
    public const string Failed = "failed";
}

public sealed record SearchProgress(
    string Stage,
    string Text,
    SearchStatus Status,
    int Completed,
    int Total,
    DateTime UpdatedAt)
{
    public int Percent => Total <= 0
        ? 0
        : Math.Clamp((int)Math.Round(Completed * 100d / Total), 0, 100);
}

/// <summary>
/// Живой прогресс поиска для интерфейса. Хранится в памяти процесса:
/// поиск выполняется в фоне, поэтому страница может переоткрыться и снова увидеть этапы.
/// </summary>
public sealed class SearchProgressStore
{
    private readonly ConcurrentDictionary<string, SearchProgress> _items = new(StringComparer.Ordinal);

    public void Set(
        string publicId,
        string stage,
        string text,
        SearchStatus status = SearchStatus.Running,
        int completed = 0,
        int total = 0)
    {
        _items[publicId] = new SearchProgress(stage, text, status, completed, total, DateTime.UtcNow);
    }

    public SearchProgress? Get(string publicId)
    {
        return _items.TryGetValue(publicId, out var progress) ? progress : null;
    }

    public void Remove(string publicId)
    {
        _items.TryRemove(publicId, out _);
    }
}
