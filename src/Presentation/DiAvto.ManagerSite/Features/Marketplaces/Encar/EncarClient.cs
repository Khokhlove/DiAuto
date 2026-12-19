using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using DiAvto.Application.Formatting;
using Microsoft.Extensions.Options;

namespace DiAvto.ManagerSite.Features.Marketplaces.Encar;

public sealed class EncarOptions
{
    public const string SectionName = "Encar";

    public string BaseUrl { get; set; } = "https://api.encar.com";
    public string DetailUrlTemplate { get; set; } = "https://fem.encar.com/cars/detail/{infoid}";
    public int TimeoutSeconds { get; set; } = 35;
    public int MaxRetries { get; set; } = 3;
}

/// <summary>
/// Клиент корейской площадки Encar (encar.com) через мобильный JSON API api.encar.com.
/// Поиск: /search/car/list/general, карточка: /v1/readside/vehicle/{id}.
/// Цены в выдаче приходят в десятках тысяч вон (만원), в проект сохраняются полные KRW.
/// </summary>
public sealed class EncarClient : IMarketplaceClient
{
    private static readonly (string Korean, string English)[] ManufacturerList =
    [
        ("기아", "Kia"), ("현대", "Hyundai"), ("제네시스", "Genesis"), ("르노코리아(삼성)", "Renault Korea"),
        ("KG모빌리티(쌍용)", "KG Mobility (SsangYong)"), ("BMW", "BMW"), ("벤츠", "Mercedes-Benz"),
        ("아우디", "Audi"), ("폭스바겐", "Volkswagen"), ("포르쉐", "Porsche"), ("미니", "MINI"),
        ("스마트", "Smart"), ("마이바흐", "Maybach"), ("볼보", "Volvo"), ("폴스타", "Polestar"),
        ("사브", "Saab"), ("랜드로버", "Land Rover"), ("재규어", "Jaguar"), ("벤틀리", "Bentley"),
        ("롤스로이스", "Rolls-Royce"), ("애스턴마틴", "Aston Martin"), ("맥라렌", "McLaren"),
        ("로터스", "Lotus"), ("이네오스", "Ineos"), ("도요타", "Toyota"), ("렉서스", "Lexus"),
        ("혼다", "Honda"), ("닛산", "Nissan"), ("인피니티", "Infiniti"), ("마쯔다", "Mazda"),
        ("스바루", "Subaru"), ("스즈키", "Suzuki"), ("포드", "Ford"), ("지프", "Jeep"),
        ("캐딜락", "Cadillac"), ("링컨", "Lincoln"), ("닷지", "Dodge"), ("GMC", "GMC"),
        ("크라이슬러", "Chrysler"), ("머큐리", "Mercury"), ("테슬라", "Tesla"), ("페라리", "Ferrari"),
        ("람보르기니", "Lamborghini"), ("마세라티", "Maserati"), ("알파 로메오", "Alfa Romeo"),
        ("피아트", "Fiat"), ("푸조", "Peugeot"), ("르노", "Renault"), ("BYD", "BYD"),
        ("동풍소콘", "Dongfeng Sokon (DFSK)"), ("지리", "Geely"), ("쉐보레(GM대우)", "Chevrolet")
    ];

    private static readonly Dictionary<string, string> FuelTranslations = new(StringComparer.Ordinal)
    {
        ["가솔린"] = "Бензин",
        ["디젤"] = "Дизель",
        ["전기"] = "Электро",
        ["가솔린+전기"] = "Гибрид",
        ["디젤+전기"] = "Гибрид",
        ["가솔린+LPG"] = "Бензин/LPG",
        ["가솔린+전기+LPG"] = "Гибрид",
        ["수소"] = "Водород"
    };

    private static readonly Dictionary<string, string> TransmissionTranslations = new(StringComparer.Ordinal)
    {
        ["오토"] = "Автомат",
        ["수동"] = "Механика",
        ["세미오토"] = "Робот",
        ["CVT"] = "Вариатор"
    };

    private static readonly Dictionary<string, string> CityTranslations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["서울"] = "Сеул",
        ["경기"] = "Кёнгидо",
        ["부산"] = "Пусан",
        ["인천"] = "Инчхон",
        ["대구"] = "Тэгу",
        ["대전"] = "Тэджон",
        ["광주"] = "Кванджу",
        ["울산"] = "Ульсан",
        ["세종"] = "Седжон",
        ["강원"] = "Канвондо",
        ["충북"] = "Чхунчхон-букдо",
        ["충남"] = "Чхунчхон-намдо",
        ["전북"] = "Чолла-букто",
        ["전남"] = "Чолла-намдо",
        ["경북"] = "Кёнсан-букто",
        ["경남"] = "Кёнсан-намдо",
        ["제주"] = "Чеджу",
        ["전남광주"] = "Чолла/Кванджу"
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly EncarOptions _options;
    private readonly ILogger<EncarClient> _logger;

    public EncarClient(
        IHttpClientFactory httpClientFactory,
        IOptions<EncarOptions> options,
        ILogger<EncarClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public string Key => "encar";
    public string DisplayName => "Encar · автомобили Кореи";

    public Task<IReadOnlyList<MarketplaceBrand>> GetBrandsAsync(CancellationToken cancellationToken = default)
    {
        var brands = ManufacturerList
            .Select((item, index) => new MarketplaceBrand(
                item.Korean,
                item.Korean,
                item.English,
                null,
                index + 1))
            .ToList();

        return Task.FromResult<IReadOnlyList<MarketplaceBrand>>(brands);
    }

    public async Task<IReadOnlyList<MarketplaceSeries>> GetSeriesAsync(
        string brandExternalId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(brandExternalId))
        {
            return [];
        }

        var query = $"(And.Hidden.N._.CarType.Y._.Manufacturer.{EscapeValue(brandExternalId)}.)";
        var models = new HashSet<string>(StringComparer.Ordinal);

        // За один запрос API отдаёт максимум 300 позиций; двух страниц достаточно,
        // чтобы собрать актуальные поколения моделей бренда.
        foreach (var offset in new[] { 0, 300 })
        {
            using var document = await GetJsonAsync(
                "/search/car/list/general",
                new Dictionary<string, string?>
                {
                    ["count"] = "true",
                    ["q"] = query,
                    ["sr"] = $"|ModifiedDate|{offset}|300"
                },
                cancellationToken);

            if (!document.RootElement.TryGetProperty("SearchResults", out var results) ||
                results.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            foreach (var item in results.EnumerateArray())
            {
                var model = GetString(item, "Model");
                if (!string.IsNullOrWhiteSpace(model) &&
                    !model.Trim().Equals("기타", StringComparison.Ordinal))
                {
                    models.Add(model.Trim());
                }
            }

            if (results.GetArrayLength() < 300)
            {
                break;
            }
        }

        return models
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(model => new MarketplaceSeries(model, model, model, null, null))
            .ToList();
    }

    public async Task<MarketplaceSearchPage> SearchAsync(
        MarketplaceSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        var pageIndex = Math.Max(1, query.PageIndex);
        var pageSize = Math.Clamp(query.PageSize, 1, 20);
        var offset = (pageIndex - 1) * pageSize;
        var encarQuery = BuildQuery(query);
        var sort = query.Sort switch
        {
            MarketplaceSort.PriceAscending => "PriceAsc",
            MarketplaceSort.PriceDescending => "PriceDesc",
            _ => "ModifiedDate"
        };

        using var document = await GetJsonAsync(
            "/search/car/list/general",
            new Dictionary<string, string?>
            {
                ["count"] = "true",
                ["q"] = encarQuery,
                ["sr"] = $"|{sort}|{offset}|{pageSize}"
            },
            cancellationToken);

        var root = document.RootElement;
        var total = GetInt(root, "Count") ?? 0;
        var page = new MarketplaceSearchPage
        {
            TotalCount = total,
            PageIndex = pageIndex,
            PageCount = total <= 0 ? 1 : (int)Math.Ceiling(total / (double)pageSize)
        };

        if (root.TryGetProperty("SearchResults", out var cars) && cars.ValueKind == JsonValueKind.Array)
        {
            foreach (var car in cars.EnumerateArray())
            {
                var item = ReadSearchItem(car);
                if (item is not null)
                {
                    page.Items.Add(item);
                }
            }
        }

        return page;
    }

    public async Task<MarketplaceCarDetails> GetCarDetailsAsync(
        string externalId,
        CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync(
            $"/v1/readside/vehicle/{Uri.EscapeDataString(externalId)}",
            null,
            cancellationToken);

        return ReadDetails(document.RootElement, externalId);
    }

    public async Task<MarketplaceHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var document = await GetJsonAsync(
                "/search/car/list/general",
                new Dictionary<string, string?>
                {
                    ["count"] = "true",
                    ["q"] = "(And.Hidden.N._.CarType.Y.)",
                    ["sr"] = "|ModifiedDate|0|1"
                },
                cancellationToken);

            var count = GetInt(document.RootElement, "Count") ?? 0;
            return new MarketplaceHealth(true, $"API Encar отвечает, объявлений: {count:N0}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MarketplaceHealth(false, ex.Message);
        }
    }

    private static string BuildQuery(MarketplaceSearchQuery query)
    {
        // Только обычная продажа: объявления «리스» и «рент» показывают платеж в месяц,
        // а не стоимость автомобиля, и сильно искажают выборку «самых дешёвых».
        var parts = new List<string> { "Hidden.N", "CarType.Y", "SellType.일반" };

        if (!string.IsNullOrWhiteSpace(query.BrandExternalId))
        {
            parts.Add($"Manufacturer.{EscapeValue(query.BrandExternalId)}");
        }

        if (!string.IsNullOrWhiteSpace(query.SeriesExternalId))
        {
            parts.Add($"Model.{EscapeValue(query.SeriesExternalId)}");
        }

        if (query.FuelType is > 0)
        {
            var fuel = query.FuelType.Value switch
            {
                1 => "가솔린",
                2 => "디젤",
                3 => "가솔린+전기",
                5 => "가솔린+전기",
                6 => "가솔린+전기",
                7 => "전기",
                _ => null
            };
            if (fuel is not null)
            {
                parts.Add($"FuelType.{EscapeValue(fuel)}");
            }
        }

        if (query.Gearbox is > 0)
        {
            parts.Add(query.Gearbox.Value == 1 ? "Transmission.수동" : "Transmission.오토");
        }

        // Год в Encar — это дата первой регистрации в формате YYYYMM.
        var currentYear = DateTime.Now.Year + 1;
        if (query.YearFrom is not null || query.YearTo is not null)
        {
            var from = (query.YearFrom ?? 1990) * 100;
            var to = (query.YearTo ?? currentYear) * 100 + 99;
            parts.Add($"Year.range({from}..{to})");
        }

        if (query.PriceFromCny is > 0 || query.PriceToCny is > 0)
        {
            // В Encar цена передаётся в 만원 (10 000 KRW).
            var from = query.PriceFromCny is > 0
                ? (long)Math.Floor(query.PriceFromCny.Value / 10_000m)
                : 0L;
            var to = query.PriceToCny is > 0
                ? (long)Math.Ceiling(query.PriceToCny.Value / 10_000m)
                : 999_999L;
            if (to >= from && to > 0)
            {
                parts.Add($"Price.range({from}..{to})");
            }
        }

        if (query.MileageMaxKm is > 0)
        {
            parts.Add($"Mileage.range(0..{query.MileageMaxKm.Value})");
        }

        return "(And." + string.Join("._.", parts) + ".)";
    }

    /// <summary>
    /// В грамматике запросов Encar закрывающая скобка — служебный символ,
    /// поэтому в значениях (например, «아반떼 (CN7)») она заменяется на «_».
    /// </summary>
    private static string EscapeValue(string value)
    {
        // Закрывающая скобка в значении экранируется как «_)», например
        // «아반떼 (CN7)» → «아반떼 (CN7_)».
        return value.Trim().Replace(")", "_)");
    }

    private MarketplaceSearchItem? ReadSearchItem(JsonElement car)
    {
        var id = GetString(car, "Id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var manufacturer = GetString(car, "Manufacturer") ?? string.Empty;
        var model = GetString(car, "Model") ?? string.Empty;
        var badge = GetString(car, "Badge") ?? string.Empty;
        var title = string.Join(" ", new[] { manufacturer, model, badge }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (string.IsNullOrWhiteSpace(title))
        {
            title = $"Encar {id}";
        }

        var priceManWon = GetDecimal(car, "Price") ?? 0m;
        var mileage = GetInt(car, "Mileage");
        var photos = ReadPhotoLocations(car, "Photos");
        var fallbackPhoto = NormalizePhotoUrl(GetString(car, "Photo"));
        var firstPhoto = photos.FirstOrDefault() ?? fallbackPhoto;

        return new MarketplaceSearchItem
        {
            ExternalId = id,
            Title = title,
            BrandName = manufacturer,
            SeriesName = model,
            SpecName = badge,
            // Валюта источника — корейская вона; полная цена = Price * 10 000 KRW.
            PriceCny = decimal.Round(priceManWon * 10_000m, 0, MidpointRounding.AwayFromZero),
            Year = ParseYearFromSearch(car),
            MileageKm = mileage,
            CityName = TranslateCity(GetString(car, "OfficeCityState")),
            ImageUrl = firstPhoto,
            PhotoCount = photos.Count > 0 ? photos.Count : (GetInt(car, "PhotoCount") ?? (firstPhoto is null ? 0 : 1)),
            Displacement = null,
            EmissionStandard = null,
            IsNewEnergy = string.Equals(GetString(car, "GreenType"), "Y", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(GetString(car, "FuelType"), "전기", StringComparison.Ordinal),
            PowerHp = null,
            PublicUrl = BuildPublicUrl(id)
        };
    }

    private MarketplaceCarDetails ReadDetails(JsonElement root, string externalId)
    {
        var category = TryGetObject(root, "category");
        var advertisement = TryGetObject(root, "advertisement");
        var spec = TryGetObject(root, "spec");
        var contents = TryGetObject(root, "contents");
        var contact = TryGetObject(root, "contact");

        var id = GetString(root, "vehicleId") ??
                 (TryGetObject(root, "manage") is { } manage ? GetString(manage, "dummyVehicleId") : null) ??
                 externalId;
        var manufacturer = GetString(category, "manufacturerName") ?? string.Empty;
        var model = GetString(category, "modelName") ?? string.Empty;
        var grade = GetString(category, "gradeName") ?? string.Empty;
        var title = string.Join(" ", new[] { manufacturer, model, grade }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (string.IsNullOrWhiteSpace(title))
        {
            title = $"Encar {externalId}";
        }

        var priceManWon = advertisement is { } adv ? GetDecimal(adv, "price") ?? 0m : 0m;
        var originManWon = category is { } cat ? GetDecimal(cat, "originPrice") : null;
        var photos = ReadPhotoLocations(root, "photos");
        var yearMonth = GetString(category, "yearMonth");
        var year = ParseYear(GetString(category, "formYear")) ?? ParseYearFromYearMonth(yearMonth);
        var fuelRaw = GetString(spec, "fuelName");
        var fuel = TranslateFuel(fuelRaw);
        var displacement = spec is { } sp ? GetInt(sp, "displacement") : null;
        var mileage = spec is { } sp2 ? GetInt(sp2, "mileage") : null;
        var description = GetString(contents, "text");
        var dealer = TryGetObject(TryGetObject(root, "partnership"), "dealer");
        var firm = TryGetObject(dealer, "firm");

        return new MarketplaceCarDetails
        {
            ExternalId = id,
            Title = title,
            BrandName = manufacturer,
            SeriesName = model,
            SpecName = grade,
            PriceCny = decimal.Round(priceManWon * 10_000m, 0, MidpointRounding.AwayFromZero),
            GuidancePriceCny = originManWon is > 0
                ? decimal.Round(originManWon.Value * 10_000m, 0, MidpointRounding.AwayFromZero)
                : null,
            Year = year,
            FirstRegistration = FormatYearMonth(yearMonth),
            MileageKm = mileage,
            CityName = TranslateCity(GetString(contact, "address")),
            Displacement = displacement is > 0
                ? (displacement.Value / 1000m).ToString("0.0", CultureInfo.InvariantCulture)
                : null,
            Gearbox = TranslateTransmission(spec is { } s1 ? GetString(s1, "transmissionName") : null),
            FuelType = fuel,
            EmissionStandard = null,
            Color = TranslateColor(spec is { } s2 ? GetString(s2, "colorName") : null),
            TransferCount = null,
            BodyType = TranslateBody(spec is { } s3 ? GetString(s3, "bodyName") : null),
            ImageUrl = photos.FirstOrDefault(),
            PhotoCount = photos.Count,
            DealerId = GetString(contact, "userId"),
            DealerName = GetString(firm, "name") ?? GetString(dealer, "name"),
            PublicUrl = BuildPublicUrl(externalId),
            Description = description,
            IsNewEnergy = fuel is "Электро" or "Гибрид" or "Водород",
            PowerHp = null,
            PublishedAtText = FormatPublishedAt(advertisement),
            Photos = photos,
            RawJson = root.GetRawText()
        };
    }

    private static List<string> ReadPhotoLocations(JsonElement parent, string property)
    {
        var photos = new List<string>();
        if (!parent.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return photos;
        }

        foreach (var photo in array.EnumerateArray())
        {
            string? location = null;
            if (photo.ValueKind == JsonValueKind.String)
            {
                location = photo.GetString();
            }
            else if (photo.ValueKind == JsonValueKind.Object)
            {
                location = GetString(photo, "location") ?? GetString(photo, "path");
            }

            var url = NormalizePhotoUrl(location);
            if (!string.IsNullOrWhiteSpace(url) && !photos.Contains(url, StringComparer.Ordinal))
            {
                photos.Add(url);
            }
        }

        return photos;
    }

    private static string? NormalizePhotoUrl(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }

        location = location.Trim();
        if (location.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            location.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return location.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase);
        }

        if (!location.StartsWith('/'))
        {
            location = "/" + location;
        }

        // В поиске путь оканчивается на «_», например /carpicture07/pic4287/42875882_.
        if (location.EndsWith('_'))
        {
            location += "001.jpg";
        }

        return "https://ci.encar.com" + location;
    }

    private string BuildPublicUrl(string externalId)
    {
        var template = string.IsNullOrWhiteSpace(_options.DetailUrlTemplate)
            ? "https://fem.encar.com/cars/detail/{infoid}"
            : _options.DetailUrlTemplate;

        return template
            .Replace("{infoid}", Uri.EscapeDataString(externalId), StringComparison.OrdinalIgnoreCase)
            .Replace("{id}", Uri.EscapeDataString(externalId), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<JsonDocument> GetJsonAsync(
        string path,
        IReadOnlyDictionary<string, string?>? query,
        CancellationToken cancellationToken)
    {
        var baseUrl = _options.BaseUrl.TrimEnd('/');
        var url = baseUrl + path;
        if (query is { Count: > 0 })
        {
            url += "?" + string.Join("&", query
                .Where(x => x.Value is not null)
                .Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value!)}"));
        }

        var client = _httpClientFactory.CreateClient("encar");
        Exception? lastError = null;

        for (var attempt = 1; attempt <= Math.Max(1, _options.MaxRetries); attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if ((int)response.StatusCode is 429 or >= 500)
                {
                    lastError = new HttpRequestException($"HTTP {(int)response.StatusCode} от Encar");
                    if (attempt < _options.MaxRetries)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), cancellationToken);
                        continue;
                    }
                }

                response.EnsureSuccessStatusCode();
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                text = text.TrimStart('\uFEFF');
                return JsonDocument.Parse(text);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
                _logger.LogWarning(ex, "Запрос к Encar не удался (попытка {Attempt}/{MaxRetries})", attempt, _options.MaxRetries);
                if (attempt < _options.MaxRetries)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), cancellationToken);
                }
            }
        }

        throw new InvalidOperationException($"Не удалось получить данные от Encar: {lastError?.Message}", lastError);
    }

    private static JsonElement? TryGetObject(JsonElement? element, string property)
    {
        return element is { } value ? TryGetObject(value, property) : null;
    }

    private static JsonElement? TryGetObject(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.Object)
        {
            return value;
        }

        return null;
    }

    private static string? GetString(JsonElement? element, string property)
    {
        if (element is not { } value || value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return GetString(value, property);
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => null
        };
    }

    private static int? GetInt(JsonElement? element, string property)
    {
        if (element is not { } value)
        {
            return null;
        }

        return GetInt(value, property);
    }

    private static int? GetInt(JsonElement element, string property)
    {
        var text = GetString(element, property);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
        {
            return integer;
        }

        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            ? (int)Math.Round(number, MidpointRounding.AwayFromZero)
            : null;
    }

    private static decimal? GetDecimal(JsonElement element, string property)
    {
        var text = GetString(element, property);
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static int? ParseYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = new string(value.Where(char.IsDigit).Take(4).ToArray());
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) && year > 1900
            ? year
            : null;
    }

    private static int? ParseYearFromSearch(JsonElement car)
    {
        return ParseYear(GetString(car, "FormYear")) ?? ParseYearFromYearMonth(GetString(car, "Year"));
    }

    private static int? ParseYearFromYearMonth(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var numeric) && numeric > 100000)
        {
            return (int)Math.Floor(numeric / 100m);
        }

        return ParseYear(text);
    }

    private static string? FormatYearMonth(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 6)
        {
            return value;
        }

        return $"{value[..4]}-{value.Substring(4, 2)}";
    }

    private static string? FormatPublishedAt(JsonElement? advertisement)
    {
        if (advertisement is not { } adv)
        {
            return null;
        }

        var date = GetString(adv, "firstAdvertisedDateTime") ?? GetString(adv, "modifyDateTime");
        return string.IsNullOrWhiteSpace(date) ? null : date.Replace('T', ' ');
    }

    private static string? TranslateFuel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (FuelTranslations.TryGetValue(text, out var translated))
        {
            return translated;
        }

        if (text.Contains("LPG", StringComparison.OrdinalIgnoreCase)) return "LPG";
        if (text.Contains("전기", StringComparison.Ordinal)) return "Электро";
        if (text.Contains("수소", StringComparison.Ordinal)) return "Водород";
        return text;
    }

    private static string? TranslateTransmission(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return TransmissionTranslations.GetValueOrDefault(value.Trim(), value.Trim());
    }

    private static string? TranslateCity(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        foreach (var (korean, russian) in CityTranslations)
        {
            if (text.Contains(korean, StringComparison.OrdinalIgnoreCase))
            {
                return russian;
            }
        }

        return text;
    }

    private static string? TranslateBody(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim() switch
        {
            "준중형차" or "중형차" or "소형차" or "대형차" or "경차" => "Легковой",
            "SUV" => "SUV",
            "RV" => "RV",
            "승합차" => "Минивэн",
            "화물차" => "Грузовик",
            _ => value.Trim()
        };
    }

    private static string? TranslateColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim() switch
        {
            "흰색" => "Белый",
            "검정색" => "Чёрный",
            "쥐색" or "회색" or "은회색" => "Серый",
            "은색" => "Серебристый",
            "청색" or "파란색" => "Синий",
            "빨간색" => "Красный",
            "노란색" => "Жёлтый",
            "녹색" => "Зелёный",
            "갈색" => "Коричневый",
            "주황색" => "Оранжевый",
            "보라색" => "Фиолетовый",
            "하늘색" => "Голубой",
            _ => value.Trim()
        };
    }
}
