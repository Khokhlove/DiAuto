namespace DiAvto.ManagerSite.Features.Marketplaces.Autolife;

public sealed class AutolifeOptions
{
    public const string SectionName = "Autolife";

    public string BaseUrl { get; set; } = "https://auc.autolife-auction.ru";
    public string UserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Логин Autolife. Если пуст, парсер работает в гостевом режиме.</summary>
    public string? Login { get; set; }

    /// <summary>Пароль Autolife. Не храните в репозитории — задавайте через окружение/секреты.</summary>
    public string? Password { get; set; }
}

public sealed record AutolifeSearchQuery
{
    public string BrandId { get; init; } = string.Empty;
    public string? Model { get; init; }
    public int? YearFrom { get; init; }
    public int? YearTo { get; init; }
    public int? MileageMaxKm { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed class AutolifeSearchResult
{
    public List<AutolifeLot> Lots { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
    public bool IsGuest { get; init; }
}

public sealed class AutolifeLot
{
    public string ExternalId { get; init; } = string.Empty;
    public string LotNumber { get; init; } = string.Empty;
    public string Auction { get; init; } = string.Empty;
    public string AuctionDate { get; init; } = string.Empty;
    public int? Year { get; init; }
    public string? ModelCode { get; init; }
    public string? Grade { get; init; }
    public string? Transmission { get; init; }
    public int? EngineCc { get; init; }
    public int? PowerHp { get; init; }
    public int? MileageKm { get; init; }
    public string? Color { get; init; }
    public string? Drive { get; init; }
    public decimal? StartPriceJpy { get; init; }
    public decimal? FinishPriceJpy { get; init; }
    public decimal? AveragePriceJpy { get; init; }
    public string? PhotoUrl { get; init; }
    public string? DetailUrl { get; init; }
    public string? Status { get; init; }

    /// <summary>
    /// Цена лота: цена продажи, если лот продан, иначе стартовая цена.
    /// Если обе не опубликованы, используется средняя цена по аукциону (PriceIsAverage = true).
    /// </summary>
    public decimal? PriceJpy =>
        FinishPriceJpy is > 0
            ? FinishPriceJpy
            : StartPriceJpy is > 0
                ? StartPriceJpy
                : AveragePriceJpy is > 0
                    ? AveragePriceJpy
                    : null;

    /// <summary>Цена является средней по аукциону, а не текущей ставкой лота.</summary>
    public bool PriceIsAverage => !(FinishPriceJpy is > 0) && !(StartPriceJpy is > 0) && AveragePriceJpy is > 0;

    public string? Title { get; set; }
}
