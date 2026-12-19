# Production-сервер

Актуальная инструкция по развёртыванию: [deployment.md](deployment.md).

## Параметры

| Параметр | Значение |
|---|---|
| IP | `179.66.186.141` |
| ОС | Ubuntu 26.04 LTS, x86_64 |
| Каталог приложения | `/opt/diavto` |
| PostgreSQL 18 | `127.0.0.1:5432`, база `diavto`, пользователь `diavto` |
| Seq (Docker) | UI: `https://admin.diautogo.ru:8443`, ingestion: `127.0.0.1:5341` |
| Секреты приложений | `/etc/diavto/diavto.env` (root, `600`) |
| Логи приложений | `/opt/diavto/logs/` + Seq |
| Часовой пояс ОС | `Asia/Krasnoyarsk` (UTC+7); PostgreSQL и метки времени приложений — UTC |

## Контур приложений

| Компонент | Служба | Порт | Каталог |
|---|---|---|---|
| Основной сайт | `diavto-main` | `8080` | `/opt/diavto/main` |
| Сайт менеджеров | `diavto-manager` | `8081` | `/opt/diavto/manager` |
| PostgreSQL 18 | `postgresql` | `5432` (localhost) | `/var/lib/postgresql/18/main` |
| Seq | Docker-контейнер `diavto-seq` | `5380`, `5341` (localhost), `8443` (Nginx TLS) | `/opt/diavto/seq` |

Nginx: `/etc/nginx/sites-available/diavto.conf` (443 → 8080/8081) и `diavto-seq.conf` (8443 → 5380).

## Переход на PostgreSQL

Выполнен 19.12.2026: SQLite-база сохранена в `/opt/diavto/backups/diavto-before-pg-2026-12-19_14-22-47.db`, данные перенесены в PostgreSQL скриптом `deploy/scripts/migrate-sqlite-to-postgres.py` (все 29 таблиц, последовательности выставлены, количество строк сверено). Резервные копии приложений и unit-файлов до перехода лежат в `/opt/diavto/backups/*-before-pg-*`.

## Управление

```bash
systemctl status diavto-main diavto-manager postgresql docker
systemctl restart diavto-manager diavto-main
journalctl -u diavto-main -f
journalctl -u diavto-manager -f
docker ps --filter name=diavto-seq
docker logs --tail 50 diavto-seq
```

Проверка:

```bash
curl http://127.0.0.1:8080/health
curl http://127.0.0.1:8081/healthz      # database=true, provider=postgres
curl -sS http://127.0.0.1:5380/health   # Seq
```

## Резервное копирование

```bash
su -s /bin/bash diavto -c '/opt/diavto/backup.sh'
ls -lh /opt/diavto/backups/diavto-*.dump
```

Cron: `/etc/cron.d/diavto-backup` (ежедневно в 03:15 от пользователя `diavto`). Пароль PostgreSQL для `pg_dump` хранится в `/opt/diavto/.pgpass` (`600`). Скрипт и инструкция: `deploy/backup/diavto-backup.sh`, [deployment.md](deployment.md).
