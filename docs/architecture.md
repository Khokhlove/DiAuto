# Архитектура DiAvto

## Что это

Два независимых веб-приложения на Blazor (.NET 10, Interactive Server) и общее ядро на Clean Architecture:

| Приложение | Домен | Назначение |
|---|---|---|
| `DiAvto.MainSite` | `diautogo.ru` | Основной сайт: визитка, отзывы, заявки, публичная карточка клиента |
| `DiAvto.ManagerSite` | `admin.diautogo.ru` | Сайт менеджеров: витрина, контент, заявки, карточки клиента, каталог che168, пользователи |

Оба хоста используют одну базу SQLite и один набор Application/Infrastructure-сервисов, но не имеют общих страниц и маршрутов.

## Слои

```text
src/
  Domain/
    DiAvto.Domain/              сущности и правила, без EF Core
  Application/
    DiAvto.Application/         DTO, интерфейсы, бизнес-логика импорта и поиска
  Infrastructure/
    DiAvto.Infrastructure/      EF Core, SQLite, сидеры, реализации сервисов
  Presentation/
    DiAvto.UI/                  общие Blazor-компоненты и форматирование
    DiAvto.MainSite/            основной сайт
    DiAvto.ManagerSite/         сайт менеджеров
  Tests/
    DiAvto.Tests/               unit-тесты
tools/
  DiAvto.Seed/                  миграции и первичное заполнение БД
  DiAvto.MigrateLegacy/         перенос старых таблиц в новую схему
legacy/
  DiAvto.Web/                   старый монолит, не входит в решение
  DiAvto.Tests/                 старые тесты, не входят в решение
```

Направление зависимостей: `Domain ← Application ← Infrastructure ← Presentation`.

- `Domain` не знает про EF Core, ASP.NET и SQLite.
- `Application` содержит сценарии, DTO, расчёты импорта, поиск и переводы характеристик.
- `Infrastructure` содержит `DiAvtoDbContext`, миграции, сидеры и реализации публичных сервисов.
- `Presentation/DiAvto.UI` содержит переиспользуемые компоненты (`LeadForm`, шапка/подвал сайта) и форматирование.
- `Presentation/DiAvto.MainSite` и `Presentation/DiAvto.ManagerSite` — composition root и страницы своих приложений.

## Основной сайт

Страницы `DiAvto.MainSite`:

- `/` — главная визитка;
- `/stages-of-work`, `/auto-credit`, `/reviews`, `/about`, `/contacts`;
- `/privacy-policy`;
- `/card/{PublicId}` — персональная карточка клиента с итоговой стоимостью (закрыта от индексации);
- `/health` — health-check.

Публичные данные читаются через интерфейсы Application:

- `IReviewService`, `IOfficeService`, `IFaqService`;
- `ISiteSettingsService` — телефоны, соцсети, название;
- `IContentSectionService` — настраиваемые секции;
- `ILeadService` — заявки с форм;
- `IClientCardPublicService` — карточка клиента по `PublicId`.

## Сайт менеджеров

`DiAvto.ManagerSite` содержит:

- сводку, поиски, автомобили che168, карточки клиента, тарифы, источники, каталог, курсы;
- витрину публичного сайта;
- отзывы, офисы, заявки;
- настройки сайта, FAQ, секции и карточки секций;
- пользователей, журнал, интеграции.

Доступ — ASP.NET Core Identity, роли `Admin` / `Manager` и политики `AdminPage.*`.

## База данных

- Провайдер: SQLite через EF Core.
- Локально: `src/data/diavto.db`.
- Production: `/opt/diavto/Data/diavto.db`.
- Миграции применяются при старте приложения. Публичный контент сидирует только `DiAvto.MainSite`, чтобы два хоста не дублировали данные.
- Демо-контент: `src/Infrastructure/DiAvto.Infrastructure/Seed/showcase-seed.json`.
- Фотографии витрины: `src/Presentation/DiAvto.MainSite/wwwroot/images/cars`.

## Конфигурация

`appsettings.json` — локальная разработка:

- основной сайт: `http://localhost:5263`;
- сайт менеджеров: `http://localhost:5204`;
- БД: `../../data/diavto.db` относительно каталога проекта.

`appsettings.Production.json`:

- основной сайт слушает `http://0.0.0.0:8080`;
- сайт менеджеров слушает `http://0.0.0.0:8081`;
- БД: `/opt/diavto/Data/diavto.db`;
- HTTPS завершается на Nginx;
- systemd-службы: `diavto-main` и `diavto-manager`.

## Тесты

`src/Tests/DiAvto.Tests` — 55 unit-тестов:

- расчёт стоимости импорта и таможни;
- планирование бюджета поиска;
- переводы марок/моделей и характеристик;
- подпись запросов che168;
- политики доступа сайта менеджеров;
- миграции и сидирование публичного контента;
- маппинг публичной карточки клиента;
- фильтры и сортировка витрины.


