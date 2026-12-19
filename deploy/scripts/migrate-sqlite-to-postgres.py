#!/usr/bin/env python3
"""Переносит данные из SQLite DiAvto в PostgreSQL (схема уже создана миграцией EF Core).

Использование:
  python3 migrate-sqlite-to-postgres.py /opt/diavto/backups/diavto.db "host=127.0.0.1 dbname=diavto user=diavto password=..."

Скрипт:
  * проверяет, что целевые таблицы PostgreSQL пусты (или очищает их с флагом --truncate);
  * копирует таблицы в порядке зависимостей внешних ключей через COPY;
  * преобразует SQLite INTEGER 0/1 в boolean, сохраняет пустые строки и NULL;
  * выставляет последовательности identity-колонок;
  * сверяет количество строк по каждой таблице.
"""
from __future__ import annotations

import argparse
import csv
import io
import sqlite3
import sys
import psycopg2
from psycopg2 import sql


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("sqlite_db", help="Путь к файлу SQLite")
    parser.add_argument("pg_dsn", help="Строка подключения psycopg2 (host=... dbname=... user=... password=...)")
    parser.add_argument("--truncate", action="store_true", help="Очистить таблицы PostgreSQL перед копированием")
    return parser.parse_args()


def pg_public_tables(cur) -> list[str]:
    cur.execute(
        """
        select table_name
        from information_schema.tables
        where table_schema = 'public' and table_type = 'BASE TABLE'
        order by table_name
        """
    )
    return [row[0] for row in cur.fetchall() if row[0] != "__EFMigrationsHistory"]


def pg_columns(cur, table: str) -> list[dict]:
    cur.execute(
        """
        select column_name, data_type, udt_name, is_nullable,
               coalesce(column_default, ''), is_identity, is_generated
        from information_schema.columns
        where table_schema = 'public' and table_name = %s
        order by ordinal_position
        """,
        (table,),
    )
    columns = []
    for name, data_type, udt_name, nullable, default, identity, generated in cur.fetchall():
        columns.append(
            {
                "name": name,
                "data_type": data_type,
                "udt_name": udt_name,
                "nullable": nullable == "YES",
                "default": default,
                "identity": identity == "YES",
                "generated": generated != "NEVER",
            }
        )
    return columns


def pg_foreign_keys(cur) -> dict[str, set[str]]:
    cur.execute(
        """
        select c.relname, r.relname
        from pg_constraint con
        join pg_class c on c.oid = con.conrelid
        join pg_class r on r.oid = con.confrelid
        join pg_namespace n on n.oid = c.relnamespace
        where con.contype = 'f' and n.nspname = 'public'
        """
    )
    deps: dict[str, set[str]] = {}
    for table, referenced in cur.fetchall():
        if table != referenced:
            deps.setdefault(table, set()).add(referenced)
    return deps


def topo_order(tables: list[str], deps: dict[str, set[str]]) -> list[str]:
    remaining = set(tables)
    ordered: list[str] = []
    while remaining:
        ready = sorted(t for t in remaining if not (deps.get(t, set()) & remaining))
        if not ready:
            # Цикл внешних ключей — добираем оставшиеся таблицы.
            ready = sorted(remaining)
        for table in ready:
            ordered.append(table)
            remaining.remove(table)
    return ordered


def json_bool_value(value) -> str:
    if isinstance(value, str):
        normalized = value.strip().lower()
        if normalized in ("1", "true", "t", "yes", "y"):
            return "true"
        if normalized in ("0", "false", "f", "no", "n", ""):
            return "false"
        raise ValueError(f"Некорректное boolean-значение: {value!r}")
    return "true" if bool(value) else "false"


def sqlite_tables(conn: sqlite3.Connection) -> set[str]:
    cur = conn.execute("select name from sqlite_master where type='table'")
    return {row[0] for row in cur.fetchall()}


def sqlite_columns(conn: sqlite3.Connection, table: str) -> list[str]:
    quoted = '"' + table.replace('"', '""') + '"'
    return [row[1] for row in conn.execute(f"PRAGMA table_info({quoted})").fetchall()]


def sqlite_count(conn: sqlite3.Connection, table: str) -> int:
    quoted = '"' + table.replace('"', '""') + '"'
    return conn.execute(f"SELECT COUNT(*) FROM {quoted}").fetchone()[0]


def main() -> int:
    args = parse_args()
    sqlite_conn = sqlite3.connect(f"file:{args.sqlite_db}?mode=ro", uri=True)
    sqlite_conn.row_factory = sqlite3.Row
    pg_conn = psycopg2.connect(args.pg_dsn)
    pg_conn.autocommit = False

    try:
        with pg_conn.cursor() as pg_cur:
            pg_cur.execute("SET TIME ZONE 'UTC'")
            tables = pg_public_tables(pg_cur)
            if not tables:
                print("В PostgreSQL нет таблиц. Сначала примените postgres-schema.sql.", file=sys.stderr)
                return 2

            sq_tables = sqlite_tables(sqlite_conn)
            missing = [t for t in tables if t not in sq_tables]
            if missing:
                raise RuntimeError(f"В SQLite отсутствуют таблицы: {', '.join(missing)}")

            if args.truncate:
                quoted = ", ".join('"' + t.replace('"', '""') + '"' for t in tables)
                pg_cur.execute(f"TRUNCATE TABLE {quoted} RESTART IDENTITY CASCADE")
                print("Целевые таблицы очищены (--truncate).")
            else:
                non_empty = []
                for table in tables:
                    pg_cur.execute(sql.SQL("SELECT COUNT(*) FROM {}").format(sql.Identifier(table)))
                    if pg_cur.fetchone()[0] != 0:
                        non_empty.append(table)
                if non_empty:
                    raise RuntimeError(
                        "Целевые таблицы PostgreSQL не пусты: " + ", ".join(non_empty) +
                        ". Используйте --truncate для повторного переноса."
                    )

            deps = pg_foreign_keys(pg_cur)
            ordered = topo_order(tables, deps)
            print("Порядок копирования:", ", ".join(ordered))

            total_rows = 0

            for table in ordered:
                columns = pg_columns(pg_cur, table)
                sq_cols = set(sqlite_columns(sqlite_conn, table))

                copy_columns = []
                for column in columns:
                    if column["generated"]:
                        continue
                    if column["name"] not in sq_cols:
                        if not column["nullable"] and not column["default"]:
                            raise RuntimeError(
                                f"В SQLite нет обязательной колонки {table}.{column['name']}"
                            )
                        continue
                    copy_columns.append(column)

                if not copy_columns:
                    continue

                select_sql = "SELECT " + ", ".join(
                    '"' + c["name"].replace('"', '""') + '"' for c in copy_columns
                ) + " FROM \"" + table.replace('"', '""') + "\""

                buffer = io.StringIO()
                writer = csv.writer(buffer, lineterminator="\n")
                row_count = 0

                for row in sqlite_conn.execute(select_sql):
                    out = []
                    for idx, column in enumerate(copy_columns):
                        value = row[idx]
                        if value is None:
                            out.append(r"\N")
                            continue

                        data_type = column["data_type"]
                        if data_type == "boolean":
                            out.append(json_bool_value(value))
                        elif isinstance(value, (bytes, bytearray)):
                            raise RuntimeError(f"Неожиданные бинарные данные в {table}.{column['name']}")
                        elif isinstance(value, float):
                            out.append(repr(value))
                        else:
                            out.append(str(value))
                    writer.writerow(out)
                    row_count += 1

                buffer.seek(0)
                copy_sql = (
                    "COPY " + '"' + table.replace('"', '""') + '" (' +
                    ", ".join('"' + c["name"].replace('"', '""') + '"' for c in copy_columns) +
                    ") FROM STDIN WITH (FORMAT csv, NULL '\\N')"
                )
                pg_cur.copy_expert(copy_sql, buffer)
                total_rows += row_count

            # Сброс последовательностей identity-колонок.
            pg_cur.execute(
                """
                select table_name, column_name,
                       pg_get_serial_sequence(format('%I', table_name), column_name)
                from information_schema.columns
                where table_schema = 'public'
                  and (is_identity = 'YES' or column_default like 'nextval%')
                """
            )
            sequences = [row for row in pg_cur.fetchall() if row[2]]
            for table_name, column_name, sequence_name in sequences:
                pg_cur.execute(
                    sql.SQL(
                        "SELECT setval(%s, COALESCE((SELECT MAX({col}) FROM {tbl}), 1), "
                        "(SELECT MAX({col}) FROM {tbl}) IS NOT NULL)"
                    ).format(
                        col=sql.Identifier(column_name),
                        tbl=sql.Identifier(table_name),
                    ),
                    (sequence_name,),
                )
            print(f"Обновлено последовательностей: {len(sequences)}")

            pg_cur.execute("ANALYZE")
            pg_conn.commit()

            print("\nСверка количества строк (SQLite -> PostgreSQL):")
            mismatches = 0
            for table in ordered:
                sq_count = sqlite_count(sqlite_conn, table)
                pg_cur.execute(sql.SQL("SELECT COUNT(*) FROM {}").format(sql.Identifier(table)))
                pg_count = pg_cur.fetchone()[0]
                marker = "OK" if sq_count == pg_count else "MISMATCH"
                if sq_count != pg_count:
                    mismatches += 1
                print(f"  {marker:8} {table:28} {sq_count:7} -> {pg_count:7}")
            if mismatches:
                raise RuntimeError(f"Обнаружено расхождений: {mismatches}")
            print(f"\nПеренос завершён успешно. Всего строк: {total_rows}.")
            return 0
    except Exception:
        pg_conn.rollback()
        raise
    finally:
        sqlite_conn.close()
        pg_conn.close()


if __name__ == "__main__":
    sys.exit(main())
