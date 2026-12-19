using System.Text.Json;
using DiAvto.Application.Catalog;
using DiAvto.Domain;
using DiAvto.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.Infrastructure.Seed;

/// <summary>
/// Загружает сводную таблицу из приложенного файла один раз — пока таблица пуста.
/// Повторный импорт не перезаписывает строки, которые уже обновил поиск.
/// </summary>
public static class CatalogEntrySeeder
{
    public static async Task SeedAsync(DiAvtoDbContext db, CancellationToken cancellationToken = default)
    {
        if (await db.CatalogEntries.AnyAsync(cancellationToken))
        {
            return;
        }

        var path = Path.Combine(AppContext.BaseDirectory, "Seed", "catalog-entries.json");
        if (!File.Exists(path))
        {
            return;
        }

        await using var stream = File.OpenRead(path);
        var items = await JsonSerializer.DeserializeAsync<List<SeedItem>>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
            cancellationToken);

        if (items is null || items.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var entries = new List<CatalogEntry>(items.Count);
        var keys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in items)
        {
            var countryImport = Value(item.CountryImport, CatalogPlaceholders.NotSpecified);
            var brand = CatalogTableRules.NormalizeBrand(item.Brand);
            var model = CatalogTableRules.NormalizeModel(item.Model);
            var key = CatalogTableRules.BuildGroupKey(
                countryImport,
                brand,
                model,
                item.Year,
                item.Mileage);

            if (!keys.Add(key))
            {
                continue;
            }

            entries.Add(new CatalogEntry
            {
                GroupKey = key,
                CountryBrand = Value(item.CountryBrand, CatalogPlaceholders.NotSpecified),
                CountryImport = countryImport,
                Brand = brand,
                Model = model,
                BodyType = Value(item.BodyType, CatalogPlaceholders.NotSpecified),
                Drive = Value(item.Drive, CatalogPlaceholders.NotSpecified),
                Engine = Value(item.Engine, CatalogPlaceholders.NotSpecified),
                Gearbox = Value(item.Gearbox, CatalogPlaceholders.NotSpecified),
                Power = Value(item.Power, CatalogPlaceholders.NotSpecified),
                Age = item.Age ?? CatalogTableRules.ResolveAge(item.Year),
                Year = item.Year,
                PriceFrom = item.PriceFrom,
                Note = EmptyToNull(item.Note),
                ModelUrl = EmptyToNull(item.ModelUrl),
                Mileage = item.Mileage?.Trim() ?? string.Empty,
                OldPrice = EmptyToNull(item.OldPrice),
                Source = CatalogEntrySources.Excel,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        if (entries.Count == 0)
        {
            return;
        }

        db.CatalogEntries.AddRange(entries);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string Value(string? value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static string? EmptyToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private sealed record SeedItem(
        string? CountryBrand,
        string? CountryImport,
        string? Brand,
        string? Model,
        string? BodyType,
        string? Drive,
        string? Engine,
        string? Gearbox,
        string? Power,
        int? Age,
        int? Year,
        decimal? PriceFrom,
        string? Note,
        string? ModelUrl,
        string? Mileage,
        string? OldPrice);
}
