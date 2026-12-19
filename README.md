# DiAvto

Два веб-приложения для импорта автомобилей из Японии, Кореи и Китая:

- **Основной сайт:** [diautogo.ru](https://diautogo.ru) — визитка, этапы работы, автокредит, отзывы, контакты, заявки и публичная карточка клиента.
- **Сайт менеджеров:** `admin.diautogo.ru` — витрина, контент, заявки, карточки клиента, каталог, тарифы, пользователи, роли и права, журнал действий.
- **Источники поиска:** che168 (Китай, юань), Dongchedi (Китай, юань), Encar (Корея, вона), Autolife Japan (Япония, иена). При переключении источника валюта бюджета, курса и цен переключается на местную.
- **Стек:** Blazor (.NET 10, Interactive Server), Clean Architecture, EF Core 10 + PostgreSQL 18 (в production), SQLite для локальной разработки и тестов, Serilog + Seq для централизованных логов.
- **Доступ:** пользователи, настраиваемые роли с наборами прав на разделы и личные права; журнал действий (`/admin/audit`) и структурированные логи запросов в Seq.
- **Без внешних платформ:** проект самобытный, инфраструктура Maltat не используется.

## Структура решения

```text
src/
  Domain/
    DiAvto.Domain/                  сущности и правила, без EF Core
  Application/
    DiAvto.Application/             DTO, интерфейсы, бизнес-логика, поиск, расчёты
  Infrastructure/
    DiAvto.Infrastructure/          EF Core (PostgreSQL/SQLite), миграции, сидеры, Serilog, реализации сервисов
  Presentation/
    DiAvto.UI/                      общие Blazor-компоненты и форматирование
    DiAvto.MainSite/                основной сайт (diautogo.ru)
    DiAvto.ManagerSite/             сайт менеджеров (admin.diautogo.ru)
  Tests/
    DiAvto.Tests/                   unit-тесты
tools/
  DiAvto.Seed/                      миграции и заполнение БД
  DiAvto.MigrateLegacy/             перенос данных из старой БД
legacy/
  DiAvto.Web/                       старый монолит, не входит в решение
  DiAvto.Tests/                     старые тесты, не входят в решение
deploy/                             systemd, nginx, backup
docs/                               архитектура и развёртывание
```

Направление зависимостей: `Domain ← Application ← Infrastructure ← Presentation`.

Подробности: [docs/architecture.md](docs/architecture.md) и [docs/deployment.md](docs/deployment.md).

## Локальный запуск

Требуется .NET 10 SDK.

```powershell
dotnet restore DiAvto.slnx
dotnet build DiAvto.slnx
```

В Development-окружении (`appsettings.Development.json`) используется SQLite: база создаётся автоматически при старте приложения в `src/data/diavto.db`. В Production используется PostgreSQL (`Database:Provider=Postgres`, строка подключения `ConnectionStrings:DefaultConnection`); схема применяется миграциями EF Core при старте сайта менеджеров. Демо-контент загружается из `showcase-seed.json`.

### Основной сайт

```powershell
dotnet run --project src\Presentation\DiAvto.MainSite\DiAvto.MainSite.csproj
```

Открыть: `http://localhost:5263`.

### Сайт менеджеров

```powershell
dotnet run --project src\Presentation\DiAvto.ManagerSite\DiAvto.ManagerSite.csproj
```

Открыть: `http://localhost:5204`. Логин по умолчанию — `admin` / `admin` (задаётся в `appsettings.json` → `Seed`). Смените пароль после первого входа.

### Заполнение БД вручную

```powershell
dotnet run --project tools\DiAvto.Seed\DiAvto.Seed.csproj
```

## Тесты

```powershell
dotnet test src\Tests\DiAvto.Tests\DiAvto.Tests.csproj
```

105 тестов: расчёты импорта и таможни (включая электромобили), бюджеты в юанях/иенах/вонах, переключение валюты источника, переводы характеристик, подпись che168, доступ к сайту менеджеров и страницы ролей, витрина, сидирование, публичная карточка клиента и упаковка фото в ZIP.

## Публичная карточка клиента

Ссылка вида `https://diautogo.ru/card/{PublicId}` формируется на сайте менеджеров:

1. **Автомобили** → выбрать автомобиль → **Сформировать карточку клиента**.
2. **Карточки клиента** → указать **Публичный адрес сайта** (`https://diautogo.ru`).
3. Скопировать ссылку и отправить клиенту.

Карточка живёт на основном хосте, закрыта от индексации и показывает итоговую стоимость под ключ.
В мобильном режиме доступно скачивание всех фото одним ZIP-архивом (`/card/{PublicId}/photos.zip`), скачивание отдельных фото и сохранение фото в приложение «Фото» на iPhone через системное меню «Поделиться».

## Пользователи, роли и журнал

- **Пользователи** (`/admin/users`): создание учётных записей, назначение ролей, личные права на разделы, смена пароля, блокировка и удаление.
- **Роли и права** (`/admin/roles`): наборы прав на разделы кабинета. Роли хранятся в стандартных таблицах ASP.NET Identity (`AspNetRoles`, `AspNetRoleClaims`), права — claim типа `admin_page`. Роль `Admin` всегда имеет полный доступ; `Manager` — системная роль с редактируемым набором прав.
- **Журнал** (`/admin/audit`): кто, когда и что делал (входы, поиски, карточки, скачивание фото, экспорт, настройки, права), с IP-адресом. События также уходят в Seq.
- **Seq**: централизованный сбор логов обоих приложений (`Seq:Url`), структурированные HTTP-запросы с пользователем, IP, User-Agent, статусом и временем ответа, аудит-события.

## Публикация

Инструкция по развёртыванию обоих приложений: [docs/deployment.md](docs/deployment.md).

Публикация выполняется вручную (workflow `Deploy (manual)`), автоматического деплоя с каждой ветки нет.

### Учётные данные Autolife

Логин и пароль Autolife задаются в `src/Presentation/DiAvto.ManagerSite/appsettings.json` → `Autolife:Login` / `Autolife:Password`. На сервере их можно переопределить переменными окружения `Autolife__Login` и `Autolife__Password`. Без входа лоты Autolife доступны без цен; после входа цены в иенах рассчитываются в рублях.

## Legacy

Старый проект `legacy/DiAvto.Web` и `legacy/DiAvto.Tests` оставлены как источник миграции и не входят в `DiAvto.slnx`.


