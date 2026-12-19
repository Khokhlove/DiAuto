namespace DiAvto.Domain;

/// <summary>
/// Строка сводного каталога: одна позиция «страна импорта + марка + модель + год + пробег».
/// Формат повторяет таблицу, с которой работает отдел продаж.
/// </summary>
public class CatalogEntry
{
    public int Id { get; set; }

    /// <summary>Ключ группы для сопоставления строк между выгрузками и поисками.</summary>
    public string GroupKey { get; set; } = string.Empty;

    /// <summary>Страна торговой марки.</summary>
    public string CountryBrand { get; set; } = CatalogPlaceholders.NotSpecified;

    /// <summary>Страна, из которой импортируется автомобиль.</summary>
    public string CountryImport { get; set; } = CatalogPlaceholders.NotSpecified;

    public string Brand { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;

    public string BodyType { get; set; } = CatalogPlaceholders.NotSpecified;
    public string Drive { get; set; } = CatalogPlaceholders.NotSpecified;
    public string Engine { get; set; } = CatalogPlaceholders.NotSpecified;
    public string Gearbox { get; set; } = CatalogPlaceholders.NotSpecified;
    public string Power { get; set; } = CatalogPlaceholders.NotSpecified;

    public int? Age { get; set; }
    public int? Year { get; set; }

    /// <summary>Средняя актуальная цена группы, рублей. Пусто, если актуальных предложений нет.</summary>
    public decimal? PriceFrom { get; set; }

    public string? Note { get; set; }

    /// <summary>Ссылка на исходное объявление или страницу модели.</summary>
    public string? ModelUrl { get; set; }

    public string Mileage { get; set; } = CatalogPlaceholders.NotSpecified;

    /// <summary>Прежние расчёты, уникальные суммы через «/».</summary>
    public string? OldPrice { get; set; }

    /// <summary>Источник строки: <see cref="CatalogEntrySources.Excel"/> или <see cref="CatalogEntrySources.Search"/>.</summary>
    public string Source { get; set; } = CatalogEntrySources.Excel;

    /// <summary>Поиск, который последним обновил строку.</summary>
    public int? LastSearchRequestId { get; set; }
    public SearchRequest? LastSearchRequest { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public static class CatalogEntrySources
{
    public const string Excel = "excel";
    public const string Search = "search";
    public const string Autolife = "autolife";
}

public static class CatalogPlaceholders
{
    public const string NotSpecified = "Не указано";
    public const string NeedsClarification = "Требует уточнения";
    public const string UnknownMileage = "Не уточнён";
    public const string NotInSources = "Не указано в исходниках";
}
