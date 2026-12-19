using DiAvto.Application.Search;
using DiAvto.Domain;

namespace DiAvto.Tests;

public sealed class SearchProgressStoreTests
{
    [Fact]
    public void SetAndGet_KeepsStageStatusAndProgress()
    {
        var store = new SearchProgressStore();

        store.Set("abc", SearchStage.Details, "Загружаем детали: 2 из 4", SearchStatus.Running, 2, 4);

        var progress = store.Get("abc");

        Assert.NotNull(progress);
        Assert.Equal(SearchStage.Details, progress.Stage);
        Assert.Equal(SearchStatus.Running, progress.Status);
        Assert.Equal(2, progress.Completed);
        Assert.Equal(4, progress.Total);
        Assert.Equal(50, progress.Percent);
    }

    [Fact]
    public void Set_OverwritesPreviousStageAndCanComplete()
    {
        var store = new SearchProgressStore();

        store.Set("abc", SearchStage.Searching, "Ищем", SearchStatus.Running);
        store.Set("abc", SearchStage.Completed, "Готово", SearchStatus.Completed, 6, 6);

        var progress = store.Get("abc");

        Assert.NotNull(progress);
        Assert.Equal(SearchStage.Completed, progress.Stage);
        Assert.Equal(SearchStatus.Completed, progress.Status);
        Assert.Equal(100, progress.Percent);
    }

    [Fact]
    public void Remove_DeletesProgress()
    {
        var store = new SearchProgressStore();
        store.Set("abc", SearchStage.Preparing, "Проверяем", SearchStatus.Running);

        store.Remove("abc");

        Assert.Null(store.Get("abc"));
    }
}
