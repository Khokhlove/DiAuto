using System.Globalization;
using System.Text.Json;
using DiAvto.Application.Catalog;
using DiAvto.Application.Formatting;
using DiAvto.Domain;
using DiAvto.Infrastructure.Persistence;
using DiAvto.ManagerSite.Features.Formatting;
using DiAvto.ManagerSite.Features.Listings;
using DiAvto.ManagerSite.Features.Marketplaces.Autolife;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.ManagerSite.Features.CatalogTable;

/// <summary>
/// Сводная таблица каталога: импортированные строки Excel и строки,
/// которые формируются каждым поиском.
/// </summary>
public sealed class CatalogTableService
{
    private static readonly Dictionary<string, string> BrandDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["beijingqiche"] = "BAIC",
        ["beijingyueye"] = "BAIC",
        ["jieda"] = "Jetta"
    };

    private static readonly Dictionary<string, string> ModelDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["futef150mengqin"] = "F-150",
        ["lingfangharrier"] = "Harrier",
        ["jiaqiaochong"] = "Beetle",
        ["huaguan"] = "Corolla",
        ["beijingx3"] = "X3",
        ["beiqitaitan700"] = "BJ700",
        ["sierra"] = "Sierra"
    };

    private readonly DiAvtoDbContext _db;
    private readonly ILogger<CatalogTableService> _logger;

    public CatalogTableService(DiAvtoDbContext db, ILogger<CatalogTableService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<(List<CatalogEntry> Items, int Total)> GetPagedAsync(
        CatalogTableFilter filter,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = ApplyFilter(_db.CatalogEntries.AsNoTracking(), filter);

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(x => x.CountryImport)
            .ThenBy(x => x.Brand)
            .ThenBy(x => x.Model)
            .ThenBy(x => x.Year)
            .ThenBy(x => x.Mileage)
            .Skip((Math.Max(1, page) - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public async Task<List<CatalogEntry>> GetAllAsync(
        CatalogTableFilter filter,
        CancellationToken cancellationToken = default)
    {
        return await ApplyFilter(_db.CatalogEntries.AsNoTracking(), filter)
            .OrderBy(x => x.CountryImport)
            .ThenBy(x => x.Brand)
            .ThenBy(x => x.Model)
            .ThenBy(x => x.Year)
            .ThenBy(x => x.Mileage)
            .ToListAsync(cancellationToken);
    }

    public async Task<CatalogTableStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        var total = await _db.CatalogEntries.CountAsync(cancellationToken);
        var withPrice = await _db.CatalogEntries.CountAsync(x => x.PriceFrom != null, cancellationToken);
        var fromSearch = await _db.CatalogEntries.CountAsync(
            x => x.Source == CatalogEntrySources.Search || x.Source == CatalogEntrySources.Autolife,
            cancellationToken);
        var countries = await _db.CatalogEntries
            .Select(x => x.CountryImport)
            .Distinct()
            .CountAsync(cancellationToken);

        return new CatalogTableStats(total, withPrice, fromSearch, countries);
    }

    public async Task<List<string>> GetCountryOptionsAsync(CancellationToken cancellationToken = default)
    {
        return await _db.CatalogEntries
            .AsNoTracking()
            .Select(x => x.CountryImport)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<int>> GetYearOptionsAsync(CancellationToken cancellationToken = default)
    {
        return await _db.CatalogEntries
            .AsNoTracking()
            .Where(x => x.Year != null)
            .Select(x => x.Year!.Value)
            .Distinct()
            .OrderByDescending(x => x)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Переносит результаты поиска в сводную таблицу. Строка ищется по ключу
    /// страна импорта + марка + модель + год + пробег; прежняя цена сохраняется.
    /// </summary>
    public async Task<int> ApplySearchAsync(
        SearchRequest request,
        IReadOnlyCollection<SearchResultItem> items,
        string countryImport,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        var snapshots = items
            .GroupBy(x => x.CarListingId)
            .Select(x => x.First())
            .Select(x => MapSnapshot(x.CarListing, x.PriceRub, countryImport))
            .ToList();

        var drafts = CatalogGroupBuilder.Build(snapshots);
        return await UpsertDraftsAsync(drafts, request.Id, CatalogEntrySources.Search, cancellationToken);
    }

    /// <summary>
    /// Добавляет лоты японского аукциона в ту же сводную таблицу.
    /// Если цена лота скрыта, существующая цена строки не затирается.
    /// </summary>
    public async Task<int> ApplyAutolifeLotsAsync(
        string brand,
        string model,
        IReadOnlyList<AutolifeLot> lots,
        decimal jpyRate,
        decimal markupPercent,
        CancellationToken cancellationToken = default)
    {
        if (lots.Count == 0)
        {
            return 0;
        }

        var multiplier = jpyRate * (1m + markupPercent / 100m);
        var snapshots = lots.Select(lot => new CatalogListingSnapshot
        {
            Brand = brand,
            Model = model,
            CountryImport = "Япония",
            CountryBrand = CatalogTableRules.ResolveCountryBrand(brand),
            Year = lot.Year,
            MileageKm = lot.MileageKm,
            BodyType = null,
            Drive = TranslateAutolifeDrive(lot.Drive),
            Engine = lot.EngineCc is > 0
                ? (lot.EngineCc.Value / 1000m).ToString("0.0", CultureInfo.InvariantCulture)
                : null,
            Gearbox = TranslateAutolifeGearbox(lot.Transmission),
            Power = lot.PowerHp is > 0 ? lot.PowerHp.Value.ToString(CultureInfo.InvariantCulture) : null,
            PriceRub = lot.PriceJpy is > 0
                ? decimal.Round(lot.PriceJpy.Value * multiplier, 2, MidpointRounding.AwayFromZero)
                : 0m,
            Url = lot.DetailUrl
        }).ToList();

        var drafts = CatalogGroupBuilder.Build(
            snapshots,
            sourceLabel: "Autolife Japan",
            noPriceNote: "Цена по запросу: аукционный лот без публичной цены.");

        return await UpsertDraftsAsync(drafts, null, CatalogEntrySources.Autolife, cancellationToken);
    }

    private async Task<int> UpsertDraftsAsync(
        IReadOnlyList<CatalogGroupDraft> drafts,
        int? searchRequestId,
        string source,
        CancellationToken cancellationToken)
    {
        if (drafts.Count == 0)
        {
            return 0;
        }

        var keys = drafts.Select(x => x.GroupKey).ToList();
        var existing = await _db.CatalogEntries
            .Where(x => keys.Contains(x.GroupKey))
            .ToDictionaryAsync(x => x.GroupKey, cancellationToken);

        var now = DateTime.UtcNow;

        foreach (var draft in drafts)
        {
            if (existing.TryGetValue(draft.GroupKey, out var entry))
            {
                Merge(entry, draft, searchRequestId, now);
            }
            else
            {
                entry = new CatalogEntry
                {
                    GroupKey = draft.GroupKey,
                    CountryBrand = draft.CountryBrand,
                    CountryImport = draft.CountryImport,
                    Brand = draft.Brand,
                    Model = draft.Model,
                    BodyType = draft.BodyType,
                    Drive = draft.Drive,
                    Engine = draft.Engine,
                    Gearbox = draft.Gearbox,
                    Power = draft.Power,
                    Age = draft.Age,
                    Year = draft.Year,
                    PriceFrom = draft.PriceFrom,
                    Note = draft.Note,
                    ModelUrl = draft.ModelUrl,
                    Mileage = draft.Mileage,
                    Source = source,
                    LastSearchRequestId = searchRequestId,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                _db.CatalogEntries.Add(entry);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return drafts.Count;
    }

    private void Merge(CatalogEntry entry, CatalogGroupDraft draft, int? searchRequestId, DateTime now)
    {
        // Строки Excel содержат выверенные вручную описания — сохраняем их,
        // а из поиска берём только пустые поля.
        var preserveExcel = entry.Source == CatalogEntrySources.Excel;

        if (draft.PriceFrom is not null)
        {
            var oldPrice = CatalogTableRules.MergeOldPrice(entry.OldPrice, entry.PriceFrom);
            var previousRows = CountOldPrices(oldPrice);

            entry.PriceFrom = draft.PriceFrom;
            entry.OldPrice = oldPrice;
            entry.Note = BuildNote(draft.Note, previousRows);
        }
        else if (entry.PriceFrom is null)
        {
            entry.Note = draft.Note;
        }
        else if (string.IsNullOrWhiteSpace(entry.Note))
        {
            entry.Note = draft.Note;
        }

        if (searchRequestId is not null)
        {
            entry.LastSearchRequestId = searchRequestId;
        }

        entry.UpdatedAt = now;

        entry.CountryBrand = MergeText(entry.CountryBrand, draft.CountryBrand, preserveExcel);
        entry.BodyType = MergeText(entry.BodyType, draft.BodyType, preserveExcel);
        entry.Drive = MergeText(entry.Drive, draft.Drive, preserveExcel);
        entry.Engine = MergeText(entry.Engine, draft.Engine, preserveExcel);
        entry.Gearbox = MergeText(entry.Gearbox, draft.Gearbox, preserveExcel);
        entry.Power = MergeText(entry.Power, draft.Power, preserveExcel);
        entry.Age = entry.Age ?? draft.Age;
        entry.Year = entry.Year ?? draft.Year;
        entry.Mileage = MergeText(entry.Mileage, draft.Mileage, preserveExcel);

        if (string.IsNullOrWhiteSpace(entry.ModelUrl) ||
            entry.ModelUrl == CatalogPlaceholders.NotInSources)
        {
            entry.ModelUrl = draft.ModelUrl;
        }
    }

    private static string BuildNote(string? note, int previousRows)
    {
        if (previousRows == 0)
        {
            return note ?? string.Empty;
        }

        var suffix = $"Прежних расчётов: {previousRows}. Старые суммы сохранены без усреднения.";
        return string.IsNullOrWhiteSpace(note) ? suffix : $"{note} {suffix}";
    }

    private static int CountOldPrices(string? oldPrice)
    {
        return string.IsNullOrWhiteSpace(oldPrice)
            ? 0
            : oldPrice.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
    }

    private static string MergeText(string? current, string? incoming, bool preserveCurrent)
    {
        if (IsPlaceholder(current))
        {
            return string.IsNullOrWhiteSpace(incoming) ? CatalogPlaceholders.NotSpecified : incoming;
        }

        if (preserveCurrent || string.IsNullOrWhiteSpace(incoming) || IsPlaceholder(incoming))
        {
            return current!;
        }

        return incoming;
    }

    private static bool IsPlaceholder(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ||
               value == CatalogPlaceholders.NotSpecified ||
               value == CatalogPlaceholders.NeedsClarification ||
               value == CatalogPlaceholders.NotInSources;
    }

    private static CatalogListingSnapshot MapSnapshot(CarListing listing, decimal priceRub, string countryImport)
    {
        var brand = DisplayBrand(listing.BrandName);
        var model = DisplayModel(listing);
        var year = listing.Year;
        var (isDiesel, isElectric) = CarSpecsParser.DetectFuel(listing.FuelType, listing.IsNewEnergy);

        var power = listing.PowerHp is > 0
            ? listing.PowerHp.Value.ToString(CultureInfo.InvariantCulture)
            : CarSpecsParser.EstimatePowerHp(listing.Title, listing.Displacement, listing.FuelType, year) is { } estimate
                ? $"≈ {estimate}"
                : "";

        return new CatalogListingSnapshot
        {
            Brand = brand,
            Model = model,
            CountryImport = countryImport,
            CountryBrand = CatalogTableRules.ResolveCountryBrand(brand),
            Year = year,
            MileageKm = listing.MileageKm,
            BodyType = FirstNonEmpty(
                listing.BodyStyle,
                CarSpecTranslator.TranslateBodyStyle(listing.BodyType),
                CarSpecTranslator.TranslateBodyStyle(listing.RawJson is null ? null : ReadBodyStyle(listing.RawJson))),
            Drive = FirstNonEmpty(
                listing.DriveType,
                CarSpecTranslator.TranslateDrive(listing.RawJson is null ? null : ReadDrive(listing.RawJson))),
            Engine = BuildEngine(listing, isDiesel, isElectric),
            Gearbox = CarSpecTranslator.TranslateTableGearbox(listing.Gearbox),
            Power = power,
            PriceRub = priceRub,
            Url = ListingUrlBuilder.Build(listing)
        };
    }

    private static string DisplayBrand(string? value)
    {
        var brand = CatalogTableRules.NormalizeBrand(value);
        if (string.IsNullOrWhiteSpace(brand))
        {
            return string.Empty;
        }

        return BrandDisplayNames.GetValueOrDefault(brand, brand);
    }

    private static string DisplayModel(CarListing listing)
    {
        var model = listing.SeriesName;
        if (string.IsNullOrWhiteSpace(model))
        {
            model = listing.SpecName;
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            model = listing.Title;
        }

        model = CarSpecTranslator.NormalizeSeriesSuffixes(model ?? string.Empty);
        model = CarSpecTranslator.CleanSeriesLabel(model);

        var translated = CarSpecTranslator.TranslateSeries(model, listing.BrandName);
        if (!string.IsNullOrWhiteSpace(translated))
        {
            model = translated;
        }

        if (!string.IsNullOrWhiteSpace(listing.BrandName) &&
            model.StartsWith(listing.BrandName, StringComparison.OrdinalIgnoreCase))
        {
            model = model[listing.BrandName.Length..].Trim();
        }

        return ModelDisplayNames.GetValueOrDefault(model, model);
    }

    private static string BuildEngine(CarListing listing, bool isDiesel, bool isElectric)
    {
        if (isElectric)
        {
            return "Электро";
        }

        var displacement = (listing.Displacement ?? string.Empty).Trim();
        if (displacement.Length == 0)
        {
            return string.Empty;
        }

        displacement = displacement.TrimEnd('L', 'l', 'л');
        var hybrid = listing.FuelType?.Contains("混", StringComparison.Ordinal) == true;

        if (isDiesel)
        {
            return $"{displacement} дизель";
        }

        if (hybrid)
        {
            return $"{displacement} гибрид";
        }

        var turbo = CarSpecsParser.IsTurbo(listing.Title) ||
                    CarSpecsParser.IsTurbo(listing.SpecName);
        return turbo && !displacement.EndsWith('T')
            ? $"{displacement}T"
            : displacement;
    }

    private static string TranslateAutolifeDrive(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Contains("4wd", StringComparison.Ordinal) ||
            normalized.Contains("awd", StringComparison.Ordinal) ||
            normalized.Contains("四驱", StringComparison.Ordinal))
        {
            return "4WD";
        }

        if (normalized.Contains("fr", StringComparison.Ordinal) ||
            normalized.Contains("rwd", StringComparison.Ordinal) ||
            normalized.Contains("rear", StringComparison.Ordinal))
        {
            return "RWD";
        }

        if (normalized.Contains("ff", StringComparison.Ordinal) ||
            normalized.Contains("fwd", StringComparison.Ordinal) ||
            normalized.Contains("front", StringComparison.Ordinal))
        {
            return "2WD";
        }

        return value.Trim().ToUpperInvariant();
    }

    private static string TranslateAutolifeGearbox(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Contains("CVT", StringComparison.Ordinal))
        {
            return "CVT";
        }

        if (normalized.Contains("MT", StringComparison.Ordinal) ||
            normalized.Contains("MANUAL", StringComparison.Ordinal))
        {
            return "МКПП";
        }

        if (normalized.Contains("DCT", StringComparison.Ordinal) ||
            normalized.Contains("DSG", StringComparison.Ordinal))
        {
            return "РКПП";
        }

        if (normalized.Contains("AT", StringComparison.Ordinal) ||
            normalized.Contains("FAT", StringComparison.Ordinal) ||
            normalized.Contains("AUTO", StringComparison.Ordinal))
        {
            return "АКПП";
        }

        return value.Trim();
    }

    private static string ReadDrive(string rawJson)
    {
        try
        {
            using var document = JsonDocument.Parse(rawJson);
            if (document.RootElement.TryGetProperty("result", out var result) &&
                result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("drivingmode", out var drive))
            {
                return drive.GetString() ?? "";
            }
        }
        catch (JsonException)
        {
            // Старый или частичный JSON — не повод ломать таблицу.
        }

        return "";
    }

    private static string ReadBodyStyle(string rawJson)
    {
        try
        {
            using var document = JsonDocument.Parse(rawJson);
            if (document.RootElement.TryGetProperty("result", out var result) &&
                result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("levelname", out var level))
            {
                return level.GetString() ?? "";
            }
        }
        catch (JsonException)
        {
            // Старый или частичный JSON — не повод ломать таблицу.
        }

        return "";
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";
    }

    private static IQueryable<CatalogEntry> ApplyFilter(IQueryable<CatalogEntry> query, CatalogTableFilter filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            // ToLower().Contains() одинаково работает в SQLite и PostgreSQL
            // и не зависит от регистрочувствительности LIKE в PostgreSQL.
            var term = filter.Search.Trim().ToLower();
            query = query.Where(x =>
                x.Brand.ToLower().Contains(term) ||
                x.Model.ToLower().Contains(term) ||
                (x.Note ?? "").ToLower().Contains(term) ||
                x.Engine.ToLower().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(filter.CountryImport))
        {
            query = query.Where(x => x.CountryImport == filter.CountryImport);
        }

        if (filter.Year is not null)
        {
            query = query.Where(x => x.Year == filter.Year);
        }

        if (!string.IsNullOrWhiteSpace(filter.Source))
        {
            query = query.Where(x => x.Source == filter.Source);
        }

        if (filter.SearchRequestId is not null)
        {
            query = query.Where(x => x.LastSearchRequestId == filter.SearchRequestId);
        }

        return query;
    }
}

public sealed record CatalogTableFilter(
    string? Search = null,
    string? CountryImport = null,
    int? Year = null,
    string? Source = null,
    int? SearchRequestId = null);

public sealed record CatalogTableStats(
    int Total,
    int WithPrice,
    int FromSearch,
    int Countries);
