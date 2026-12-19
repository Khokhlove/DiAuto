# Развёртывание DiAvto

Инструкция для двух приложений: основного сайта и сайта менеджеров. Оба работают на одном сервере, используют общую базу PostgreSQL, отправляют логи в Seq и проксируются через Nginx.

## Состав

| Компонент | Домен / адрес | Порт | Каталог / том | Служба |
|---|---|---|---|---|
| Основной сайт | `diautogo.ru`, `www.diautogo.ru` | `8080` | `/opt/diavto/main` | `diavto-main` |
| Сайт менеджеров | `admin.diautogo.ru` | `8081` | `/opt/diavto/manager` | `diavto-manager` |
| PostgreSQL 18 | `127.0.0.1` | `5432` | `/var/lib/postgresql/18/main` | `postgresql` |
| Seq (Docker) | UI: `https://admin.diautogo.ru:8443`, ingestion: `127.0.0.1:5341` | `8443` / `5341` / `5380` | `/opt/diavto/seq` | контейнер `diavto-seq` |
| Nginx | `80/443/8443` | — | `/etc/nginx` | `nginx` |

Nginx проксирует `diautogo.ru` на `8080`, `admin.diautogo.ru` на `8081` и `admin.diautogo.ru:8443` на Seq UI/API (`127.0.0.1:5380`). Оба приложения работают под пользователем `diavto`.

## Требования

- Ubuntu 22.04+ (проверено на 26.04), x86_64.
- Nginx, `certbot` для HTTPS.
- PostgreSQL 18 + `postgresql-client-18`, `python3-psycopg2` (для скрипта переноса SQLite → PostgreSQL).
- Docker (`docker.io`) для Seq; при 2 ГБ RAM желателен swap 2 ГБ.
- DNS-записи `A` для `diautogo.ru`, `www.diautogo.ru` и `admin.diautogo.ru` на IP сервера.
- .NET на сервере не нужен: публикация выполняется self-contained.

## 1. Локальная проверка

На машине разработчика требуется .NET 10 SDK.

```powershell
dotnet restore DiAvto.slnx
dotnet build DiAvto.slnx -c Release
dotnet test src\Tests\DiAvto.Tests\DiAvto.Tests.csproj -c Release
```

Запуск приложений (в `Development` используется SQLite `src/data/diavto.db`, схема создаётся автоматически):

```powershell
dotnet run --project src\Presentation\DiAvto.MainSite\DiAvto.MainSite.csproj
# http://localhost:5263

dotnet run --project src\Presentation\DiAvto.ManagerSite\DiAvto.ManagerSite.csproj
# http://localhost:5204
```

Выбор провайдера БД: `Database:Provider` = `Postgres` или `Sqlite`. Если ключ не задан, провайдер определяется по строке подключения (`Host=`/`Server=` → PostgreSQL, иначе SQLite).

Миграции EF Core в репозитории генерируются под PostgreSQL:

```powershell
dotnet ef migrations add <Имя> --project src\Infrastructure\DiAvto.Infrastructure --startup-project src\Presentation\DiAvto.ManagerSite --output-dir Persistence\Migrations
dotnet ef migrations script --idempotent --project src\Infrastructure\DiAvto.Infrastructure --startup-project src\Presentation\DiAvto.ManagerSite --output deploy\scripts\postgres-schema.sql
```

## 2. Публикация

Сборка под Linux выполняется на Windows или Linux:

```powershell
dotnet publish src\Presentation\DiAvto.MainSite\DiAvto.MainSite.csproj -c Release -r linux-x64 --self-contained true -o publish-linux\main
dotnet publish src\Presentation\DiAvto.ManagerSite\DiAvto.ManagerSite.csproj -c Release -r linux-x64 --self-contained true -o publish-linux\manager
tar.exe -czf diavto-main.tar.gz -C publish-linux\main .
tar.exe -czf diavto-manager.tar.gz -C publish-linux\manager .
```

В архивах уже есть `appsettings.Production.json`, статические файлы и исполняемые файлы приложений. Пароль PostgreSQL в репозиторий не попадает: он задаётся в `/etc/diavto/diavto.env` на сервере.

## 3. Первичная установка на сервере

### 3.1. Пользователь, каталоги, swap

```bash
useradd --system --home /opt/diavto --shell /usr/sbin/nologin diavto
mkdir -p /opt/diavto/main /opt/diavto/manager /opt/diavto/Data /opt/diavto/backups /opt/diavto/logs
```

При 2 ГБ RAM добавить swap 2 ГБ (см. `fallocate -l 2G /swapfile && mkswap /swapfile && swapon /swapfile` и строку в `/etc/fstab`).

### 3.2. PostgreSQL

```bash
apt-get update
apt-get install -y postgresql-18 postgresql-client-18 python3-psycopg2 docker.io
```

Создать роль и базу (пароль заменить на сильный):

```bash
runuser -u postgres -- psql -c "CREATE ROLE diavto LOGIN PASSWORD 'ЗАМЕНИТЕ_ПАРОЛЬ';"
runuser -u postgres -- createdb -O diavto -E UTF8 -T template0 diavto
```

Рекомендуемые настройки для небольшого сервера (`ALTER SYSTEM` + `systemctl restart postgresql`): `listen_addresses='localhost'`, `max_connections=60`, `shared_buffers='128MB'`, `effective_cache_size='512MB'`, `work_mem='4MB'`, `maintenance_work_mem='64MB'`, `timezone='UTC'`, `password_encryption='scram-sha-256'`. В `pg_hba.conf` подключения с `127.0.0.1/32` и `::1/128` должны идти по `scram-sha-256`.

### 3.3. Seq

```bash
mkdir -p /opt/diavto/seq
# Хэш пароля администратора Seq:
printf '%s' 'ПАРОЛЬ_АДМИНИСТРАТОРА_SEQ' | docker run --rm -i datalust/seq config hash
```

Запуск контейнера (подставить hash из предыдущей команды). Seq слушает UI/API только на `127.0.0.1:5380`, ingestion — на `127.0.0.1:5341`; наружу публикуется только UI через Nginx на порту 8443.

```bash
docker run -d --name diavto-seq --restart unless-stopped \
  --memory=640m --memory-swap=1024m --cpus=0.8 \
  -e ACCEPT_EULA=Y \
  -e SEQ_FIRSTRUN_ADMINUSERNAME=admin \
  -e SEQ_FIRSTRUN_ADMINPASSWORDHASH='ВСТАВИТЬ_HASH' \
  -e SEQ_API_CANONICALURI=https://admin.diautogo.ru:8443 \
  -v /opt/diavto/seq:/data \
  -p 127.0.0.1:5380:80 -p 127.0.0.1:5341:5341 \
  datalust/seq:latest
```

В `appsettings.Production.json` обоих приложений уже указаны `Seq:Url=http://127.0.0.1:5341` и `Seq:PublicUrl=https://admin.diautogo.ru:8443`. API-ключ не требуется, пока в Seq не включено «Require an API key for HTTP ingestion».

### 3.4. Распаковка приложений

```bash
tar -xzf /tmp/diavto-main.tar.gz -C /opt/diavto/main
tar -xzf /tmp/diavto-manager.tar.gz -C /opt/diavto/manager
chown -R diavto:diavto /opt/diavto/main /opt/diavto/manager /opt/diavto/logs
chmod 755 /opt/diavto/main/DiAvto.MainSite /opt/diavto/manager/DiAvto.ManagerSite
```

### 3.5. Systemd и секреты

Секреты и строка подключения хранятся в `/etc/diavto/diavto.env` (владелец `root`, режим `600`):

```bash
mkdir -p /etc/diavto
cat >/etc/diavto/diavto.env <<'ENV'
ConnectionStrings__DefaultConnection="Host=127.0.0.1;Port=5432;Database=diavto;Username=diavto;Password=ЗАМЕНИТЕ_ПАРОЛЬ;Maximum Pool Size=20;Minimum Pool Size=0;Timeout=15;Command Timeout=60"
Seq__Url=http://127.0.0.1:5341
Seq__PublicUrl=https://admin.diautogo.ru:8443
ENV
chmod 600 /etc/diavto/diavto.env
```

```bash
cp deploy/systemd/diavto-main.service /etc/systemd/system/
cp deploy/systemd/diavto-manager.service /etc/systemd/system/
systemctl daemon-reload
systemctl enable diavto-manager diavto-main
```

Пароль администратора кабинета задаётся через `systemctl edit diavto-manager` (`Seed__AdminPassword`, `Seed__AdminEmail`) и не хранится в репозитории.

Порядок первого запуска: сначала сайт менеджеров (применяет миграции PostgreSQL, создаёт роли/права и администратора), затем основной сайт.

```bash
systemctl start diavto-manager
systemctl start diavto-main
```

### 3.6. Проверка

```bash
curl http://127.0.0.1:8080/health     # OK
curl http://127.0.0.1:8081/healthz    # JSON: database=true, provider=postgres
systemctl status diavto-main diavto-manager
journalctl -u diavto-main -f
journalctl -u diavto-manager -f
```

## 4. Nginx и HTTPS

```bash
cp deploy/nginx/diautogo.conf /etc/nginx/sites-available/diautogo.conf
ln -s /etc/nginx/sites-available/diautogo.conf /etc/nginx/sites-enabled/diavto.conf
cp deploy/nginx/diavto-seq.conf /etc/nginx/sites-available/diavto-seq.conf
ln -s /etc/nginx/sites-available/diavto-seq.conf /etc/nginx/sites-enabled/diavto-seq.conf
nginx -t
systemctl reload nginx
```

Сертификаты:

```bash
certbot --nginx -d diautogo.ru -d www.diautogo.ru
certbot --nginx -d admin.diautogo.ru
```

Для Blazor Server обязательно проксирование WebSocket (`Upgrade` и `Connection`) — оно уже включено в шаблонах.

Проверка:

- `https://diautogo.ru` — основной сайт, `https://diautogo.ru/health` — `OK`;
- `https://admin.diautogo.ru` — вход на сайт менеджеров;
- `https://admin.diautogo.ru:8443` — Seq UI (логин/пароль администратора Seq).

## 5. Перенос данных SQLite → PostgreSQL

Скрипты: `deploy/scripts/postgres-schema.sql` (идемпотентная схема из миграции EF Core) и `deploy/scripts/migrate-sqlite-to-postgres.py` (копирует все таблицы через `COPY`, преобразует `0/1` в boolean, выставляет последовательности и сверяет количество строк).

Порядок:

1. Остановить службы `diavto-main` и `diavto-manager`, чтобы заморозить SQLite.
2. Сделать консистентную копию: `sqlite3 /opt/diavto/Data/diavto.db ".backup '/opt/diavto/backups/diavto-before-pg.db'"`.
3. Создать схему в пустой базе: `PGPASSWORD=... psql -h 127.0.0.1 -U diavto -d diavto -v ON_ERROR_STOP=1 -f /tmp/postgres-schema.sql`.
4. Перенести данные:
   ```bash
   python3 /tmp/migrate-sqlite-to-postgres.py /opt/diavto/backups/diavto-before-pg.db \
     "host=127.0.0.1 dbname=diavto user=diavto password=..."
   ```
   Скрипт откажется работать с непустой базой (для повторного переноса есть флаг `--truncate`) и завершится ошибкой при расхождении количества строк.
5. Обновить `/etc/diavto/diavto.env` (строка подключения PostgreSQL), перезапустить приложения и проверить `/healthz` (`"provider":"postgres"`).

## 6. Обновление приложения

1. Собрать и упаковать архивы (раздел 2).
2. Загрузить на сервер: `scp diavto-main.tar.gz diavto-manager.tar.gz user@server:/tmp/`.
3. Остановить службы, сделать резервную копию БД (см. раздел 9) и распаковать архивы:
   ```bash
   systemctl stop diavto-main diavto-manager
   /opt/diavto/backup.sh
   tar -xzf /tmp/diavto-main.tar.gz -C /opt/diavto/main
   tar -xzf /tmp/diavto-manager.tar.gz -C /opt/diavto/manager
   chown -R diavto:diavto /opt/diavto/main /opt/diavto/manager /opt/diavto/logs
   chmod 755 /opt/diavto/main/DiAvto.MainSite /opt/diavto/manager/DiAvto.ManagerSite
   systemctl start diavto-manager
   systemctl start diavto-main
   ```

Миграции PostgreSQL применяются при старте сайта менеджеров (`MigrateAsync`), приложения не перезаписывают `/etc/diavto/diavto.env` и данные Seq. В Production `appsettings.Production.json` содержит placeholder пароля БД, реальная строка подключения берётся из systemd-окружения.

## 7. Публикация через GitHub Actions

Workflow `Deploy (manual)` запускается вручную и требует подтверждения (`deploy`). Он собирает оба приложения, пакует архивы, загружает их на сервер и перезапускает службы.

Секреты репозитория: `DEPLOY_SSH_KEY`, `DEPLOY_HOST`, `DEPLOY_USER`, `DEPLOY_PORT` (по умолчанию `22`).

Workflow выполняет `preflight-db.sh` для старого SQLite-файла (если он есть) и перезапускает службы; systemd-юниты и `/etc/diavto/diavto.env` должны быть настроены заранее по разделам 3–4.

## 8. Пользователи, роли, журнал и Seq

- **Пользователи** (`/admin/users`): создание, роли, личные права на разделы, смена пароля, блокировка, удаление. Личные права и права ролей хранятся как claim `admin_page` в стандартных таблицах ASP.NET Identity.
- **Роли и права** (`/admin/roles`): создание и редактирование наборов прав. `Admin` — полный доступ без редактирования, `Manager` — системная роль с редактируемым набором (по умолчанию: дашборд, поиски, автомобили). Изменение ролей обновляет security stamp пользователей.
- **Журнал** (`/admin/audit`): таблица `AdminAuditLogs` в PostgreSQL (пользователь, действие, детали, IP, путь, время) с фильтрами; ключевые действия пишутся через `AuditService`, туда же попадают входы/выходы, поиски, карточки, скачивание фото, экспорт, настройки и права.
- **Seq**: оба приложения пишут через Serilog в консоль, файл (`/opt/diavto/logs/*.log`, 14 дней) и Seq. HTTP-запросы логируются с полями `UserName`, `ClientIp`, `UserAgent`, `Host`, `RequestId`, `StatusCode`, `Elapsed`; аудит-события — с `AuditAction`, `AuditUser`, `AuditIp`, `AuditPath`, `AuditDetails`.

Управление Seq:

```bash
docker ps --filter name=diavto-seq
docker logs --tail 50 diavto-seq
docker restart diavto-seq
```

## 9. Резервное копирование и восстановление

Скрипт `deploy/backup/diavto-backup.sh` делает `pg_dump -Fc` в `/opt/diavto/backups/diavto-*.dump` и хранит 14 дней. Запускается от `diavto`; пароль читается из `/opt/diavto/.pgpass`:

```bash
cat >/opt/diavto/.pgpass <<'PASS'
127.0.0.1:5432:diavto:diavto:ЗАМЕНИТЕ_ПАРОЛЬ
PASS
chown diavto:diavto /opt/diavto/.pgpass
chmod 600 /opt/diavto/.pgpass
install -m 755 deploy/backup/diavto-backup.sh /opt/diavto/backup.sh
```

Cron (пример в `/etc/cron.d/diavto-backup`):

```cron
15 3 * * * diavto /opt/diavto/backup.sh >> /opt/diavto/logs/backup.log 2>&1
```

Восстановление:

```bash
systemctl stop diavto-main diavto-manager
runuser -u postgres -- dropdb --if-exists diavto_restore
runuser -u postgres -- createdb -O diavto -E UTF8 -T template0 diavto_restore
pg_restore -h 127.0.0.1 -U diavto -d diavto_restore --no-owner --no-privileges /opt/diavto/backups/diavto-ГГГГ-ММ-ДД_ЧЧ-ММ-СС.dump
# затем переключить приложения на diavto_restore или переименовать базы
```

Файлы Seq хранятся в `/opt/diavto/seq` (bind mount контейнера `/data`); для резервной копии достаточно остановить контейнер и скопировать каталог.

## 10. Скачивание фотографий

- Публичная карточка (`https://diautogo.ru/card/{PublicId}`): кнопка «Скачать все фото» → `GET /card/{PublicId}/photos.zip` (потоковый ZIP, без буферизации всего архива в памяти), кнопки скачивания у каждого фото → `GET /card/{PublicId}/photos/{index}`. В лайтбоксе — «Сохранить в Фото» (Web Share API на iPhone, иначе скачивание файла) и «Скачать файл».
- Кабинет менеджера: `GET /cars/{id}/photos.zip` и `GET /cars/{id}/photos/{index}` (требуется вход), ссылки есть в карточке автомобиля и лайтбоксе.
- Скачиваются только публичные http/https URL с внешних CDN; локальные и приватные адреса отклоняются, размер одного фото ограничен 30 МБ, архива — 120 фото.

## 11. Частые проблемы

| Симптом | Что проверить |
|---|---|
| Nginx отдаёт 502 | `systemctl status diavto-main diavto-manager postgresql docker`, порты `8080/8081/5432`, `journalctl -u ...` |
| `healthz` показывает `database:false` | `systemctl status postgresql`, строку подключения в `/etc/diavto/diavto.env`, `psql -h 127.0.0.1 -U diavto -d diavto` |
| Сайт менеджеров не пускает | `Seed__AdminPassword` в drop-in, логи `diavto-manager`, наличие пользователя в `AspNetUsers` |
| Ошибка миграций при старте | Схема БД не соответствует миграциям; проверить `__EFMigrationsHistory` и логи |
| Нет логов в Seq | `curl http://127.0.0.1:5341/health` (404 допустим для ingestion-порта), `docker logs diavto-seq`, `Seq:Url` в `appsettings.Production.json` |
| Не сохраняются фото на iPhone | Использовать «Сохранить в Фото» в лайтбоксе (меню «Поделиться» → «Сохранить изображение») или скачать ZIP в «Файлы» и распаковать |
| Не работает Blazor | Проверить WebSocket-заголовки `Upgrade`/`Connection` в Nginx |
| Не выпускается сертификат | DNS должен указывать на сервер, порт 80 открыт, Nginx запущен |

## 12. Ограничения

- che168, Dongchedi, Encar — неофициальные API/мобильные шлюзы, возможны ограничения и изменение формата.
- Фотографии витрины лежат в `wwwroot` основного сайта (~172 МБ). При необходимости их можно вынести на Nginx/CDN.
- Seq работает в Docker с ограничением 640 МБ RAM; при росте объёма логов увеличьте лимит и настройте retention в Seq UI.
- Сайт менеджеров использует домен `admin.diautogo.ru`. Если он меняется, обновите `AllowedHosts` в `appsettings.Production.json`, конфигурацию Nginx и сертификат.
