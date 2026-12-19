# Production-сервер

Актуальная инструкция по развёртыванию: [deployment.md](deployment.md).

## Параметры

| Параметр | Значение |
|---|---|
| IP | `179.66.186.141` |
| ОС | Ubuntu 26.04 LTS, x86_64 |
| Каталог приложения | `/opt/diavto` |
| База данных | `/opt/diavto/Data/diavto.db` |
| Часовой пояс | `Asia/Krasnoyarsk` (UTC+7) |

## Контур приложений

| Компонент | Служба | Порт | Каталог |
|---|---|---|---|
| Основной сайт | `diavto-main` | `8080` | `/opt/diavto/main` |
| Сайт менеджеров | `diavto-manager` | `8081` | `/opt/diavto/manager` |

## Переход со старого контура

На сервере может работать старый `DiAvto.Web` (`diavto.service`, порт 80). Перед первым запуском нового контура:

1. Остановить и отключить `diavto.service`.
2. Сохранить старую БД в `/opt/diavto/backups`.
3. Убрать старый файл `/opt/diavto/Data/diavto.db` из рабочего пути или перенести данные.
4. Запустить `diavto-manager`, затем `diavto-main` — они создадут новую схему.

Старая база несовместима с новой историей миграций EF Core. Подробности и команды — в разделе «Первый деплой поверх старого приложения» файла [deployment.md](deployment.md).

## Управление

```bash
systemctl status diavto-main diavto-manager
systemctl restart diavto-manager diavto-main
journalctl -u diavto-main -f
journalctl -u diavto-manager -f
```

Проверка:

```bash
curl http://127.0.0.1:8080/health
curl http://127.0.0.1:8081/healthz
```

## Резервное копирование

```bash
su -s /bin/bash diavto -c '/opt/diavto/backup.sh'
ls -lh /opt/diavto/backups
```

Скрипт и инструкция: `deploy/backup/diavto-backup.sh`, [deployment.md](deployment.md).

