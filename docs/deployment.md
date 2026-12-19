# Развёртывание DiAvto

Инструкция для двух приложений: основного сайта и сайта менеджеров. Оба работают на одном сервере, используют одну базу SQLite и проксируются через Nginx.

## Состав

| Компонент | Домен | Порт Kestrel | Каталог | Служба | Исполняемый файл |
|---|---|---|---|---|---|
| Основной сайт | `diautogo.ru`, `www.diautogo.ru` | `8080` | `/opt/diavto/main` | `diavto-main` | `DiAvto.MainSite` |
| Сайт менеджеров | `admin.diautogo.ru` | `8081` | `/opt/diavto/manager` | `diavto-manager` | `DiAvto.ManagerSite` |
| SQLite | — | — | `/opt/diavto/Data/diavto.db` | — | — |

Nginx принимает HTTP/HTTPS на `80/443` и проксирует каждый домен на свой порт. Оба приложения работают под пользователем `diavto`.

## Требования

- Ubuntu 22.04+ (проверено на 26.04), x86_64.
- Nginx.
- `sqlite3` для резервного копирования.
- `certbot` для HTTPS.
- DNS-записи `A` для `diautogo.ru`, `www.diautogo.ru` и `admin.diautogo.ru` на IP сервера.
- .NET на сервере не нужен: публикация выполняется self-contained.

## 1. Локальная проверка

На машине разработчика требуется .NET 10 SDK.

```powershell
dotnet restore DiAvto.slnx
dotnet build DiAvto.slnx -c Release
dotnet test src\Tests\DiAvto.Tests\DiAvto.Tests.csproj -c Release
```

Запуск основного сайта:

```powershell
dotnet run --project src\Presentation\DiAvto.MainSite\DiAvto.MainSite.csproj
# http://localhost:5263
```

Запуск сайта менеджеров:

```powershell
dotnet run --project src\Presentation\DiAvto.ManagerSite\DiAvto.ManagerSite.csproj
# http://localhost:5204
```

Локальная БД создаётся автоматически: `src/data/diavto.db`.

## 2. Публикация

Сборка под Linux выполняется на Windows или Linux:

```powershell
dotnet publish src\Presentation\DiAvto.MainSite\DiAvto.MainSite.csproj -c Release -r linux-x64 --self-contained true -o publish-linux\main
dotnet publish src\Presentation\DiAvto.ManagerSite\DiAvto.ManagerSite.csproj -c Release -r linux-x64 --self-contained true -o publish-linux\manager
```

Архивы:

```powershell
tar.exe -czf diavto-main.tar.gz -C publish-linux\main .
tar.exe -czf diavto-manager.tar.gz -C publish-linux\manager .
```

В архивах уже есть `appsettings.Production.json`, статические файлы и исполняемые файлы приложений.

## 3. Первичная установка на сервере

### 3.1. Пользователь и каталоги

```bash
useradd --system --home /opt/diavto --shell /usr/sbin/nologin diavto
mkdir -p /opt/diavto/main /opt/diavto/manager /opt/diavto/Data /opt/diavto/backups
```

### 3.2. Распаковка

```bash
tar -xzf /tmp/diavto-main.tar.gz -C /opt/diavto/main
tar -xzf /tmp/diavto-manager.tar.gz -C /opt/diavto/manager
```

Права:

```bash
chown -R diavto:diavto /opt/diavto
chmod 755 /opt/diavto/main/DiAvto.MainSite
chmod 755 /opt/diavto/manager/DiAvto.ManagerSite
```

### 3.3. Systemd

```bash
cp deploy/systemd/diavto-main.service /etc/systemd/system/
cp deploy/systemd/diavto-manager.service /etc/systemd/system/
systemctl daemon-reload
systemctl enable diavto-manager diavto-main
```

Пароль администратора задаётся через drop-in, а не хранится в репозитории:

```bash
systemctl edit diavto-manager
```

Добавить:

```ini
[Service]
Environment=Seed__AdminPassword=ЗАМЕНИТЕ_НА_СИЛЬНЫЙ_ПАРОЛЬ
Environment=Seed__AdminEmail=admin@example.ru
Environment=Seed__AdminUserName=admin
```

Применить и запустить сначала сайт менеджеров, затем основной сайт:

```bash
systemctl daemon-reload
systemctl start diavto-manager
systemctl start diavto-main
```

Порядок важен: сайт менеджеров создаёт схему БД и администратора, основной сайт дозагружает публичный контент, если база пустая.

### 3.4. Проверка

```bash
curl http://127.0.0.1:8080/health     # OK
curl http://127.0.0.1:8081/healthz    # JSON-статус
systemctl status diavto-main diavto-manager
journalctl -u diavto-main -f
journalctl -u diavto-manager -f
```

## 4. Nginx и HTTPS

```bash
cp deploy/nginx/diautogo.conf /etc/nginx/sites-available/diautogo.conf
ln -s /etc/nginx/sites-available/diautogo.conf /etc/nginx/sites-enabled/diautogo.conf
nginx -t
systemctl reload nginx
```

Сертификаты:

```bash
certbot --nginx -d diautogo.ru -d www.diautogo.ru
certbot --nginx -d admin.diautogo.ru
```

Для Blazor Server обязательно проксирование WebSocket (`Upgrade` и `Connection`) — оно уже включено в шаблоне.

Проверка доменов:

- `https://diautogo.ru` — основной сайт;
- `https://admin.diautogo.ru` — вход на сайт менеджеров.

## 5. Первый деплой поверх старого приложения

Старая база `DiAvto.Web` имеет другую историю миграций EF Core. Нельзя запускать новую схему поверх неё.

1. Остановить старую службу:
   ```bash
   systemctl stop diavto 2>/dev/null || true
   systemctl disable diavto 2>/dev/null || true
   ```
2. Сохранить старую БД:
   ```bash
   cp /opt/diavto/Data/diavto.db /opt/diavto/backups/diavto-legacy-$(date +%F).db
   ```
3. Проверить схему:
   ```bash
   bash /opt/diavto/preflight-db.sh /opt/diavto/Data/diavto.db
   ```
   Код `0` — схема новая, можно запускать. Код `1` — старая или неизвестная.
4. Если старые данные нужны, перенести их:
   ```powershell
   # на Windows
   dotnet publish tools\DiAvto.MigrateLegacy -c Release -r linux-x64 --self-contained true -o publish-linux\migrate
   ```
   ```bash
   # на сервере
   ./migrate/DiAvto.MigrateLegacy /opt/diavto/Data/diavto.db /opt/diavto/Data/diavto-new.db
   mv /opt/diavto/Data/diavto.db /opt/diavto/Data/diavto-legacy.db
   mv /opt/diavto/Data/diavto-new.db /opt/diavto/Data/diavto.db
   ```
   Если перенос не нужен:
   ```bash
   mv /opt/diavto/Data/diavto.db /opt/diavto/Data/diavto-legacy.db
   ```
5. Запустить службы:
   ```bash
   systemctl start diavto-manager
   systemctl start diavto-main
   ```

## 6. Обновление приложения

1. Собрать и упаковать архивы (раздел 2).
2. Загрузить на сервер:
   ```bash
   scp diavto-main.tar.gz diavto-manager.tar.gz user@server:/tmp/
   ```
3. Остановить службы, сохранить БД и распаковать:
   ```bash
   systemctl stop diavto-main diavto-manager
   cp /opt/diavto/Data/diavto.db /opt/diavto/backups/diavto-before-update-$(date +%F_%H-%M).db
   tar -xzf /tmp/diavto-main.tar.gz -C /opt/diavto/main
   tar -xzf /tmp/diavto-manager.tar.gz -C /opt/diavto/manager
   chown -R diavto:diavto /opt/diavto
   systemctl start diavto-manager
   systemctl start diavto-main
   ```

`tar -xzf` не удаляет `Data` и `appsettings.Production.json`. Миграции применяются при старте приложения.

## 7. Публикация через GitHub Actions

Workflow `Deploy (manual)` запускается вручную и требует подтверждения (`deploy`). Он собирает оба приложения, пакует архивы, загружает их на сервер и перезапускает службы.

Секреты репозитория:

- `DEPLOY_SSH_KEY` — приватный SSH-ключ.
- `DEPLOY_HOST` — IP или домен сервера.
- `DEPLOY_USER` — пользователь с правами на `/opt/diavto` и `systemctl`.
- `DEPLOY_PORT` — SSH-порт, по умолчанию `22`.

Первичная установка systemd/nginx workflow не выполняется — она делается вручную по разделам 3–4.

## 8. Управление и логи

```bash
systemctl status diavto-main diavto-manager
systemctl restart diavto-manager diavto-main
systemctl stop diavto-main diavto-manager

journalctl -u diavto-main -f
journalctl -u diavto-manager -f
journalctl -u diavto-main --since "1 hour ago"
```

Проверка:

```bash
curl http://127.0.0.1:8080/health
curl http://127.0.0.1:8081/healthz
```

## 9. Резервное копирование и восстановление

Скрипт: `deploy/backup/diavto-backup.sh`. Он делает консистентную копию SQLite через `sqlite3 .backup` и хранит 14 дней.

```bash
cp deploy/backup/diavto-backup.sh /opt/diavto/backup.sh
chmod 755 /opt/diavto/backup.sh
crontab -e
# 15 3 * * * /opt/diavto/backup.sh
```

Восстановление:

```bash
systemctl stop diavto-main diavto-manager
gunzip -c /opt/diavto/backups/diavto-ГГГГ-ММ-ДД_ЧЧ-ММ-СС.db.gz > /opt/diavto/Data/diavto.db
chown diavto:diavto /opt/diavto/Data/diavto.db
systemctl start diavto-manager
systemctl start diavto-main
```

## 10. Частые проблемы

| Симптом | Что проверить |
|---|---|
| Nginx отдаёт 502 | `systemctl status diavto-main diavto-manager`, порты `8080/8081`, `journalctl -u ...` |
| Сайт менеджеров не пускает | `Seed__AdminPassword` в drop-in, логи `diavto-manager`, существование БД |
| Ошибка миграций при старте | Схема старой БД; выполнить preflight и перенос/удаление старого файла |
| `database is locked` | Не копировать БД во время записи; использовать `sqlite3 .backup`; проверить, что оба хоста смотрят на один файл |
| Нет картинок на основном сайте | Проверить `wwwroot/images` в `/opt/diavto/main`, права `diavto` |
| Не работает Blazor | Проверить WebSocket-заголовки `Upgrade`/`Connection` в Nginx |
| Не выпускается сертификат | DNS должен указывать на сервер, порт 80 открыт, Nginx запущен |

## 11. Ограничения

- che168 — неофициальный мобильный API, возможны ограничения и изменение формата.
- Фотографии витрины лежат в `wwwroot` основного сайта (~172 МБ). При необходимости их можно вынести на Nginx/CDN.
- SQLite подходит для текущей нагрузки; при росте числа одновременных записей стоит перейти на PostgreSQL.
- Сайт менеджеров использует домен `admin.diautogo.ru`. Если он меняется, обновите `AllowedHosts` в `appsettings.Production.json`, конфигурацию Nginx и сертификат.

