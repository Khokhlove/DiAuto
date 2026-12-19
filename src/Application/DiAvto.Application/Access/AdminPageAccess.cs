using System.Security.Claims;

namespace DiAvto.Application.Access;

public sealed record AdminPageDefinition(string Key, string Title, string Description = "");

public static class AdminPageAccess
{
    public const string ClaimType = "admin_page";
    public const string RoleDescriptionClaimType = "role_description";
    public const string PolicyPrefix = "AdminPage.";
    public const string PanelPolicy = "AdminPanel";
    public const string AdminRole = "Admin";
    public const string ManagerRole = "Manager";

    public static IReadOnlyList<AdminPageDefinition> Pages { get; } =
    [
        new("dashboard", "Дашборд", "Сводка по заявкам, поискам и автомобилям"),
        new("searches", "Поиски", "Запуск поисков и просмотр результатов"),
        new("catalogtable", "Сводная таблица", "Сводная таблица и экспорт в CSV/XLSX"),
        new("listings", "Автомобили", "Найденные автомобили, карточки и фото"),
        new("cards", "Карточки клиента", "Список публичных карточек и настройки ссылок"),
        new("showcase", "Витрина автомобилей", "Публичная витрина на основном сайте"),
        new("reviews", "Отзывы", "Отзывы клиентов на сайте"),
        new("offices", "Офисы", "Адреса и телефоны офисов"),
        new("leads", "Заявки", "Заявки с сайта и их обработка"),
        new("sitecontent", "Контент сайта", "Тексты, FAQ, секции и калькулятор"),
        new("tariffs", "Тарифы доставки и осмотра", "Тарифы для расчёта стоимости"),
        new("sources", "Источники", "Настройки парсеров и проверка связи"),
        new("catalog", "Каталог", "Синхронизация марок и моделей"),
        new("rates", "Курс валют", "Курс ЦБ и наценка"),
        new("users", "Пользователи", "Список пользователей и выдача прав"),
        new("roles", "Роли и права", "Наборы прав, которые назначаются пользователям"),
        new("audit", "Журнал", "Журнал действий и запросов"),
        new("integration", "Интеграция", "Параметры интеграций и ключи")
    ];

    public static bool HasPage(ClaimsPrincipal user, string pageKey)
    {
        return user.IsInRole(AdminRole) || user.HasClaim(ClaimType, pageKey);
    }

    public static bool HasAnyPage(ClaimsPrincipal user)
    {
        return user.IsInRole(AdminRole) || user.HasClaim(claim => claim.Type == ClaimType);
    }

    public static string Policy(string pageKey) => PolicyPrefix + pageKey;

    public static string Title(string pageKey)
    {
        return Pages.FirstOrDefault(x => x.Key == pageKey)?.Title ?? pageKey;
    }
}
