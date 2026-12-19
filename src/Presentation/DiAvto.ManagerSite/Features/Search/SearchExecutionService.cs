using System.Collections.Concurrent;
using DiAvto.ManagerSite.Data;
using DiAvto.Domain;
using DiAvto.ManagerSite.Features.Currency;
using DiAvto.ManagerSite.Features.CatalogTable;
using DiAvto.ManagerSite.Features.Listings;
using DiAvto.ManagerSite.Features.Marketplaces;
using DiAvto.Application.Formatting;
using DiAvto.Application.Pricing;
using DiAvto.Application.Search;
using DiAvto.ManagerSite.Features.Settings;using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DiAvto.ManagerSite.Features.Search;

public sealed class SearchExecutionService
{
    private readonly DiAvtoDbContext _db;
    private readonly IMarketplaceClientFactory _clients;
    private readonly CurrencyService _currency;
    private readonly ServiceTariffService _tariffs;
    private readonly AppSettingsService _settings;
    private readonly SearchOptions _options;
    private readonly ILogger<SearchExecutionService> _logger;
    private readonly SearchProgressStore _progress;
    private readonly CatalogTableService _catalogTable;

    public SearchExecutionService(
        DiAvtoDbContext db,
        IMarketplaceClientFactory clients,
        CurrencyService currency,
        ServiceTariffService tariffs,
        AppSettingsService settings,
        IOptions<SearchOptions> options,
        ILogger<SearchExecutionService> logger,
        SearchProgressStore progress,
        CatalogTableService catalogTable)
    {
        _db = db;
        _clients = clients;
        _currency = currency;
        _tariffs = tariffs;
        _settings = settings;
        _options = options.Value;
        _logger = logger;
        _progress = progress;
        _catalogTable = catalogTable;
    }

    public async Task<SearchRequest> PrepareAsync(SearchCriteria criteria, CancellationToken cancellationToken = default)
    {
        SearchCriteriaValidator.Validate(criteria);

        var brand = await _db.Brands
            .Include(x => x.SourceSite)
            .FirstOrDefaultAsync(x => x.Id == criteria.BrandId, cancellationToken)
            ?? throw new InvalidOperationException("Выбранный бренд не найден.");

        if (!brand.SourceSite.IsEnabled)
        {
            throw new InvalidOperationException($"Источник «{brand.SourceSite.Name}» отключён.");
        }

        var requestedSeriesIds = criteria.SeriesIds.Count > 0
            ? criteria.SeriesIds.Distinct().ToList()
            : criteria.SeriesId is > 0 ? [criteria.SeriesId.Value] : [];

        List<CarSeries> seriesList = requestedSeriesIds.Count == 0
            ? []
            : await _db.CarSeries
                .Where(x => requestedSeriesIds.Contains(x.Id))
                .ToListAsync(cancellationToken);

        if (seriesList.Any(x => x.BrandId != brand.Id))
        {
            throw new InvalidOperationException("Выбранная модель не относится к этому бренду.");
        }

        var series = seriesList.FirstOrDefault();

        var localCurrency = SourceCurrencies.ForSourceKey(brand.SourceSite.Key);
        var markup = await _currency.GetMarkupPercentAsync(cancellationToken);

        // Сначала вычитаем расходы из бюджета, и только потом идём на площадку.
        var rates = await _currency.GetRatesAsync(["CNY", "EUR", "JPY", "KRW"], cancellationToken);
        if (!rates.TryGetValue(localCurrency, out var localQuote) || localQuote.Rate <= 0m)
        {
            throw new InvalidOperationException($"Курс {localCurrency}/RUB недоступен.");
        }

        var quote = localQuote;
        criteria.LocalCurrency = localCurrency;
        criteria.ExchangeRate = quote.Rate;
        criteria.MarkupPercent = markup;
        var activeTariffs = await _tariffs.GetActiveAsync(cancellationToken);
        var cityTariff = activeTariffs.FirstOrDefault(x => x.Id == criteria.DeliveryFromVladivostokTariffId)
                         ?? ServiceTariffPicker.PickDefault(
                             activeTariffs.Where(x => x.Kind == ServiceTariffKind.DeliveryFromVladivostok));
        var brokerTariff = ServiceTariffPicker.PickDefault(
            activeTariffs.Where(x => x.Kind == ServiceTariffKind.Broker));

        var template = new ImportPricingParameters
        {
            DeliveryToVladivostokAmount = criteria.DeliveryToVladivostokAmount,
            DeliveryToVladivostokCurrency = criteria.DeliveryToVladivostokCurrency,
            DeliveryToCityRub = cityTariff?.AmountRub ?? 0m,
            IncludeDeliveryToCity = criteria.IncludeDeliveryToCity,
            EngineCc = criteria.EngineCc,
            PowerHp = criteria.PowerHp,
            VehicleYear = criteria.VehicleYear,
            IsDiesel = criteria.IsDiesel,
            IsElectric = criteria.IsElectric,
            IsLegalEntity = criteria.IsLegalEntity,
            UseResaleUtilization = criteria.UseResaleUtilization,
            BrokerLaboratoryRub = brokerTariff?.AmountRub ?? 140_000m,
            Rates = new ImportCurrencyRates
            {
                CnyRub = rates["CNY"].Rate,
                EurRub = rates["EUR"].Rate,
                JpyRub = rates["JPY"].Rate,
                KrwRub = rates["KRW"].Rate
            }
        };

        criteria.BudgetPlan = SearchBudgetPlanner.Build(
            criteria.PriceFrom,
            criteria.PriceTo,
            criteria.PriceCurrency,
            template,
            localCurrency);

        if (criteria.BudgetPlan.IsTooLow)
        {
            throw new InvalidOperationException(
                "Бюджет меньше суммы расходов. Увеличьте бюджет или измените тарифы.");
        }

        var request = new SearchRequest
        {
            PublicId = Guid.NewGuid().ToString("N")[..16],
            SourceSiteId = brand.SourceSiteId,
            BrandName = FirstNonEmpty(brand.NameRu, brand.NameLatin, brand.Name) ?? "Бренд",
            SeriesName = ResolveSeriesLabel(series, brand.Name),
            YearFrom = criteria.YearFrom,
            YearTo = criteria.YearTo,
            PriceFromCny = criteria.PriceFromCny,
            PriceToCny = criteria.PriceToCny,
            MileageMaxKm = criteria.MileageMaxKm,
            CityName = criteria.CityName,
            Status = SearchStatus.Running,
            ExchangeRate = quote.Rate,
            MarkupPercent = markup,
            CriteriaJson = SearchCriteriaSerializer.Serialize(criteria),
            CreatedAt = DateTime.UtcNow
        };

        _db.SearchRequests.Add(request);
        await _db.SaveChangesAsync(cancellationToken);

        _progress.Set(
            request.PublicId,
            SearchStage.Preparing,
            "Параметры проверены, ставим поиск в очередь",
            SearchStatus.Running);

        return request;
    }

    public async Task ExecutePreparedAsync(string publicId, CancellationToken cancellationToken = default)
    {
        var request = await _db.SearchRequests
            .FirstOrDefaultAsync(x => x.PublicId == publicId, cancellationToken)
            ?? throw new InvalidOperationException("Поиск не найден.");

        if (request.Status != SearchStatus.Running)
        {
            return;
        }

        var criteria = SearchCriteriaSerializer.TryDeserialize(request.CriteriaJson)
            ?? throw new InvalidOperationException("Не удалось прочитать параметры поиска.");

        var brand = await _db.Brands
            .Include(x => x.SourceSite)
            .FirstOrDefaultAsync(x => x.Id == criteria.BrandId, cancellationToken)
            ?? throw new InvalidOperationException("Выбранный бренд не найден.");

        var requestedSeriesIds = criteria.SeriesIds.Count > 0
            ? criteria.SeriesIds.Distinct().ToList()
            : criteria.SeriesId is > 0 ? [criteria.SeriesId.Value] : [];

        List<CarSeries> seriesList = requestedSeriesIds.Count == 0
            ? []
            : await _db.CarSeries
                .Where(x => requestedSeriesIds.Contains(x.Id))
                .ToListAsync(cancellationToken);

        if (seriesList.Any(x => x.BrandId != brand.Id))
        {
            throw new InvalidOperationException("Выбранная модель не относится к этому бренду.");
        }

        var series = seriesList.FirstOrDefault();
        var resultsPerTier = Math.Clamp(
            await _settings.GetIntAsync("SearchResultsPerTier", _options.ResultsPerTier, cancellationToken),
            1,
            10);
        var rate = request.ExchangeRate > 0 ? request.ExchangeRate : criteria.ExchangeRate ?? 0m;
        var markup = request.MarkupPercent;

        try
        {
            var client = _clients.Get(brand.SourceSite.Key);
            var queries = seriesList.Count > 0
                ? seriesList.Select(item => BuildMarketplaceQuery(criteria, brand, item)).ToList()
                : [BuildMarketplaceQuery(criteria, brand, null)];

            var cheapest = new List<MarketplaceSearchItem>();
            for (var index = 0; index < queries.Count; index++)
            {
                _progress.Set(
                    publicId,
                    SearchStage.Searching,
                    QueryProgressText("Ищем самые дешёвые", index, queries.Count),
                    SearchStatus.Running,
                    index,
                    queries.Count);

                cheapest.AddRange(await CollectTierAsync(
                    client, queries[index], MarketplaceSort.PriceAscending, criteria, resultsPerTier,
                    new HashSet<string>(StringComparer.Ordinal), cancellationToken));
            }

            _progress.Set(publicId, SearchStage.Selecting, "Сравниваем самые дешёвые предложения", SearchStatus.Running);

            cheapest = cheapest
                .DistinctBy(x => x.ExternalId)
                .OrderBy(x => x.PriceCny)
                .Take(resultsPerTier)
                .ToList();

            var usedIds = cheapest.Select(x => x.ExternalId).ToHashSet(StringComparer.Ordinal);
            var mostExpensive = new List<MarketplaceSearchItem>();
            for (var index = 0; index < queries.Count; index++)
            {
                _progress.Set(
                    publicId,
                    SearchStage.Searching,
                    QueryProgressText("Ищем самые дорогие", index, queries.Count),
                    SearchStatus.Running,
                    index,
                    queries.Count);

                mostExpensive.AddRange(await CollectTierAsync(
                    client, queries[index], MarketplaceSort.PriceDescending, criteria, resultsPerTier,
                    usedIds, cancellationToken));
            }

            _progress.Set(publicId, SearchStage.Selecting, "Сравниваем самые дорогие предложения", SearchStatus.Running);

            mostExpensive = mostExpensive
                .DistinctBy(x => x.ExternalId)
                .OrderByDescending(x => x.PriceCny)
                .Take(resultsPerTier)
                .ToList();

            var selected = cheapest.Concat(mostExpensive).ToList();

            _progress.Set(
                publicId,
                SearchStage.Details,
                $"Загружаем детали и фото: 0 из {selected.Count}",
                SearchStatus.Running,
                0,
                selected.Count);

            var details = await LoadDetailsAsync(
                client,
                selected,
                cancellationToken,
                (completed, total) => _progress.Set(
                    publicId,
                    SearchStage.Details,
                    $"Загружаем детали и фото: {completed} из {total}",
                    SearchStatus.Running,
                    completed,
                    total));

            // Некоторые площадки (например, Encar) отдают в выдаче несколько ID,
            // ведущих к одной и той же карточке автомобиля. Убираем такие дубли.
            var uniqueSelected = new List<MarketplaceSearchItem>(selected.Count);
            var seenVehicleIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in selected)
            {
                var vehicleKey = details.TryGetValue(item.ExternalId, out var detail) &&
                                 !string.IsNullOrWhiteSpace(detail.ExternalId)
                    ? detail.ExternalId
                    : item.ExternalId;
                if (seenVehicleIds.Add(vehicleKey))
                {
                    uniqueSelected.Add(item);
                }
            }

            selected = uniqueSelected;

            _progress.Set(publicId, SearchStage.Saving, "Сохраняем автомобили и фотографии", SearchStatus.Running);

            var listings = await UpsertListingsAsync(
                brand.SourceSite, brand, seriesList.Count == 1 ? series : null, selected, details, cancellationToken);

            var resultCount = 0;
            AddTierItems(request, listings, cheapest, ResultTier.Cheapest, rate, markup, ref resultCount);
            AddTierItems(request, listings, mostExpensive, ResultTier.MostExpensive, rate, markup, ref resultCount);

            request.ResultCount = resultCount;
            request.Status = SearchStatus.Completed;
            request.CompletedAt = DateTime.UtcNow;
            request.ErrorMessage = null;

            await _db.SaveChangesAsync(cancellationToken);

            try
            {
                var catalogRows = await _catalogTable.ApplySearchAsync(
                    request,
                    request.Items.ToList(),
                    SourceCurrencies.CountryForSourceKey(brand.SourceSite.Key),
                    cancellationToken);

                _logger.LogInformation(
                    "Сводная таблица: обновлено строк {Rows} по поиску {PublicId}.",
                    catalogRows, request.PublicId);
            }
            catch (Exception catalogEx) when (catalogEx is not OperationCanceledException)
            {
                // Таблица не должна ронять уже выполненный поиск.
                _logger.LogWarning(
                    catalogEx,
                    "Не удалось обновить сводную таблицу по поиску {PublicId}.",
                    request.PublicId);
            }

            _progress.Set(
                publicId,
                SearchStage.Completed,
                resultCount == 0 ? "Поиск завершён, подходящих предложений нет" : $"Готово: {resultCount} предложений",
                SearchStatus.Completed,
                resultCount,
                resultCount);

            _logger.LogInformation(
                "Поиск {PublicId} завершён: {Count} автомобилей (бренд {Brand}).",
                request.PublicId, resultCount, brand.Name);
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException
                ? "Поиск прерван. Запустите его снова."
                : ex.Message;

            _logger.LogWarning(ex, "Поиск {PublicId} завершился ошибкой.", publicId);
            await MarkFailedAsync(request, message);
            throw;
        }
    }

    private static string QueryProgressText(string prefix, int index, int total)
    {
        return total > 1 ? $"{prefix}: модель {index + 1} из {total}" : prefix;
    }

    private async Task MarkFailedAsync(SearchRequest request, string message)
    {
        request.Status = SearchStatus.Failed;
        request.CompletedAt = DateTime.UtcNow;
        request.ErrorMessage = message.Length > 2000 ? message[..2000] : message;

        try
        {
            await _db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception saveEx)
        {
            _logger.LogError(saveEx, "Не удалось сохранить статус ошибки поиска {PublicId}.", request.PublicId);
        }

        _progress.Set(
            request.PublicId,
            SearchStage.Failed,
            $"Ошибка: {request.ErrorMessage}",
            SearchStatus.Failed);
    }

    public async Task MarkFailedByPublicIdAsync(
        string publicId,
        string message,
        CancellationToken cancellationToken = default)
    {
        var request = await _db.SearchRequests
            .FirstOrDefaultAsync(x => x.PublicId == publicId, cancellationToken);

        if (request is null || request.Status != SearchStatus.Running)
        {
            return;
        }

        await MarkFailedAsync(request, message);
    }

    public async Task<SearchRequest?> GetByPublicIdAsync(string publicId, CancellationToken cancellationToken = default)
    {
        return await RequestsWithDetails()
            .FirstOrDefaultAsync(x => x.PublicId == publicId, cancellationToken);
    }

    public async Task<SearchRequest?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        return await RequestsWithDetails()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<List<SearchRequest>> GetRecentAsync(int take = 30, CancellationToken cancellationToken = default)
    {
        return await _db.SearchRequests
            .AsNoTracking()
            .Include(x => x.SourceSite)
            .OrderByDescending(x => x.CreatedAt)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(cancellationToken);
    }

    private IQueryable<SearchRequest> RequestsWithDetails()
    {
        return _db.SearchRequests
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.SourceSite)
            .Include(x => x.Items)
                .ThenInclude(x => x.CarListing)
                    .ThenInclude(x => x.Photos)
            .Include(x => x.Items)
                .ThenInclude(x => x.CarListing)
                    .ThenInclude(x => x.SourceSite);
    }

    private static MarketplaceSearchQuery BuildMarketplaceQuery(
        SearchCriteria criteria,
        Brand brand,
        CarSeries? series)
    {
        return new MarketplaceSearchQuery
        {
            BrandExternalId = brand.ExternalId,
            SeriesExternalId = series?.ExternalId,
            CityExternalId = criteria.CityExternalId,
            YearFrom = criteria.YearFrom,
            YearTo = criteria.YearTo,
            PriceFromCny = criteria.PriceFromCny,
            PriceToCny = criteria.PriceToCny,
            MileageMaxKm = criteria.MileageMaxKm,
            DisplacementFromL = criteria.DisplacementFromL,
            DisplacementToL = criteria.DisplacementToL,
            PowerHpFrom = criteria.PowerHpFrom,
            PowerHpTo = criteria.PowerHpTo,
            Gearbox = criteria.Gearbox,
            FuelType = criteria.FuelType,
            Powertrain = criteria.Powertrain,
            CategoryId = criteria.CategoryId,
            Structure = criteria.Structure,
            Environmental = criteria.Environmental,
            Seats = criteria.Seats
        };
    }

    private async Task<List<MarketplaceSearchItem>> CollectTierAsync(
        IMarketplaceClient client,
        MarketplaceSearchQuery baseQuery,
        MarketplaceSort sort,
        SearchCriteria criteria,
        int needed,
        IReadOnlySet<string> excludedIds,
        CancellationToken cancellationToken)
    {
        var result = new List<MarketplaceSearchItem>(needed);
        var seen = new HashSet<string>(excludedIds, StringComparer.Ordinal);

        for (var page = 1; page <= Math.Max(1, _options.MaxPagesPerTier); page++)
        {
            var pageSize = Math.Clamp(_options.PageSize, 1, 20);
            var query = baseQuery.CloneForPage(sort, page, pageSize);
            var response = await client.SearchAsync(query, cancellationToken);

            foreach (var item in response.Items)
            {
                if (!MatchesCriteria(item, criteria))
                {
                    continue;
                }

                if (seen.Add(item.ExternalId))
                {
                    result.Add(item);
                    if (result.Count >= needed)
                    {
                        return result;
                    }
                }
            }

            // Не останавливаемся на «пустой» странице: клиент мог отфильтровать
            // позиции по мощности (che168 / Dongchedi), а подходящие есть дальше.
            if (page >= response.PageCount)
            {
                break;
            }
        }

        return result;
    }

    private static bool MatchesCriteria(MarketplaceSearchItem item, SearchCriteria criteria)
    {
        if (item.PriceCny <= 0 || string.IsNullOrWhiteSpace(item.Title))
        {
            return false;
        }

        if (criteria.YearFrom is not null && (item.Year is null || item.Year < criteria.YearFrom))
        {
            return false;
        }

        if (criteria.YearTo is not null && (item.Year is null || item.Year > criteria.YearTo))
        {
            return false;
        }

        if (criteria.PriceFromCny is not null && item.PriceCny < criteria.PriceFromCny)
        {
            return false;
        }

        if (criteria.PriceToCny is not null && item.PriceCny > criteria.PriceToCny)
        {
            return false;
        }

        if (criteria.MileageMaxKm is not null && (item.MileageKm is null || item.MileageKm > criteria.MileageMaxKm))
        {
            return false;
        }

        // Если задан фильтр по мощности, автомобиль без известной мощности
        // не должен «проскакивать» фильтр (иначе ограничение «до 160 л.с.» игнорируется).
        if (criteria.PowerHpFrom is not null && (item.PowerHp is null || item.PowerHp < criteria.PowerHpFrom))
        {
            return false;
        }

        if (criteria.PowerHpTo is not null && (item.PowerHp is null || item.PowerHp > criteria.PowerHpTo))
        {
            return false;
        }

        return true;
    }

    private async Task<ConcurrentDictionary<string, MarketplaceCarDetails>> LoadDetailsAsync(
        IMarketplaceClient client,
        IReadOnlyList<MarketplaceSearchItem> items,
        CancellationToken cancellationToken,
        Action<int, int>? onProgress = null)
    {
        var result = new ConcurrentDictionary<string, MarketplaceCarDetails>(StringComparer.Ordinal);
        if (items.Count == 0)
        {
            return result;
        }

        using var semaphore = new SemaphoreSlim(Math.Clamp(_options.DetailsConcurrency, 1, 10));
        var completed = 0;

        var tasks = items.Select(async item =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var details = await client.GetCarDetailsAsync(item.ExternalId, cancellationToken);
                result[item.ExternalId] = details;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Не удалось загрузить детали автомобиля {ExternalId}; используем данные из выдачи.", item.ExternalId);
            }
            finally
            {
                semaphore.Release();
                onProgress?.Invoke(Interlocked.Increment(ref completed), items.Count);
            }
        });

        await Task.WhenAll(tasks);
        return result;
    }

    private async Task<Dictionary<string, CarListing>> UpsertListingsAsync(
        SourceSite source,
        Brand brand,
        CarSeries? series,
        IReadOnlyList<MarketplaceSearchItem> items,
        ConcurrentDictionary<string, MarketplaceCarDetails> details,
        CancellationToken cancellationToken)
    {
        var externalIds = items.Select(x => x.ExternalId).Distinct(StringComparer.Ordinal).ToList();
        var existing = await _db.CarListings
            .Include(x => x.Photos)
            .Where(x => x.SourceSiteId == source.Id && externalIds.Contains(x.ExternalId))
            .ToListAsync(cancellationToken);

        var byExternalId = existing.ToDictionary(x => x.ExternalId, StringComparer.Ordinal);
        var localization = await ListingLocalization.LoadAsync(_db, cancellationToken);
        var now = DateTime.UtcNow;

        foreach (var item in items)
        {
            details.TryGetValue(item.ExternalId, out var detail);

            if (byExternalId.TryGetValue(item.ExternalId, out var listing))
            {
                ListingMapper.ApplySearchResult(listing, source, brand, series, item, detail, now);
            }
            else
            {
                listing = ListingMapper.CreateFromSearchResult(source, brand, series, item, detail, now);
                _db.CarListings.Add(listing);
                byExternalId[item.ExternalId] = listing;
            }

            ListingLocalization.Apply(listing, localization);
        }

        await _db.SaveChangesAsync(cancellationToken);
        return byExternalId;
    }

    private static string? ResolveSeriesLabel(CarSeries? series, string brandName)
    {
        if (series is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(series.NameRu))
        {
            var nameRu = CarSpecTranslator.NormalizeSeriesSuffixes(series.NameRu);
            if (!CarSpecTranslator.IsMeaninglessSeriesLabel(nameRu))
            {
                return nameRu;
            }
        }

        var translated = CarSpecTranslator.TranslateSeries(series.Name, brandName);
        if (!string.IsNullOrWhiteSpace(translated))
        {
            return translated;
        }

        return FirstNonEmpty(series.Pinyin, series.Name);
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
    }

    private static void AddTierItems(        SearchRequest request,
        IReadOnlyDictionary<string, CarListing> listings,
        IReadOnlyList<MarketplaceSearchItem> tierItems,
        ResultTier tier,
        decimal rate,
        decimal markup,
        ref int resultCount)
    {
        var rank = 1;

        foreach (var item in tierItems)
        {
            if (!listings.TryGetValue(item.ExternalId, out var listing))
            {
                continue;
            }

            // PriceCny исторически хранит цену в валюте источника (CNY / JPY / KRW).
            var priceLocal = listing.PriceCny;
            request.Items.Add(new SearchResultItem
            {
                SearchRequest = request,
                CarListing = listing,
                Tier = tier,
                Rank = rank++,
                PriceCny = priceLocal,
                PriceRub = PricingCalculator.ToRub(priceLocal, rate, markup)
            });

            resultCount++;
        }
    }
}


