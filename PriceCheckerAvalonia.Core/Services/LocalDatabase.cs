using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Threading;
using Dapper;
using Microsoft.Data.Sqlite;
using PriceCheckerAvalonia.Core.Model;

namespace PriceCheckerAvalonia.Core.Services
{
    public class LocalDatabase
    {
        private readonly string _connectionString;
        private static readonly object WriteGate = new();

        public LocalDatabase(string dbPath)
        {
            var connectionStringBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                DefaultTimeout = 30,
                Pooling = false
            };
            _connectionString = connectionStringBuilder.ToString();
            InitializeSchema();
        }

        public long StartTaskRun(string taskName)
        {
            long runId = 0;
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Open();
                conn.Execute("""
                INSERT INTO task_runs (task_name, started_at, status, details)
                VALUES (@TaskName, @StartedAt, 'Виконується', 'Завдання запущено');
            """, new
            {
                TaskName = taskName,
                StartedAt = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            });

                runId = conn.ExecuteScalar<long>("SELECT last_insert_rowid();");
            });
            return runId;
        }

        public void CompleteTaskRun(long id, string status, string details)
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Execute("""
                UPDATE task_runs
                SET finished_at = @FinishedAt, status = @Status, details = @Details
                WHERE id = @Id;
            """, new
            {
                Id = id,
                FinishedAt = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Status = status,
                    Details = details
                });
            });
        }

        public List<TaskRunHistoryEntry> GetRecentTaskRuns(int limit = 100)
        {
            using var conn = OpenConnection();
            return conn.Query<TaskRunHistoryEntry>("""
                SELECT id AS Id, task_name AS TaskName, started_at AS StartedAt,
                       finished_at AS FinishedAt, status AS Status, details AS Details
                FROM task_runs
                ORDER BY id DESC
                LIMIT @Limit;
            """, new { Limit = Math.Clamp(limit, 1, 500) }).AsList();
        }

        // Для частих завдань: залишає в історії лише останні запуски
        public void TrimTaskRuns(string taskName, int keep)
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Execute("""
                    DELETE FROM task_runs
                    WHERE task_name = @taskName
                      AND id NOT IN (SELECT id FROM task_runs WHERE task_name = @taskName
                                     ORDER BY id DESC LIMIT @keep);
                """, new { taskName, keep });
            });
        }

        public void MarkInterruptedTaskRuns()
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Execute("""
                UPDATE task_runs
                SET finished_at = @FinishedAt,
                    status = 'Перервано',
                    details = details || char(10) || 'Завдання перерване під час попереднього завершення програми.'
                WHERE status = 'Виконується';
            """, new
            {
                    FinishedAt = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                });
            });
        }

        private const int EventLogKeepDays = 90;

        public void AddEvent(EventLogEntry entry)
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Execute("""
                    INSERT INTO event_log (created_at, device, source, event, numeric_value, value)
                    VALUES (@CreatedAt, @Device, @Source, @Event, @NumericValue, @Value);
                """, entry);
                conn.Execute("DELETE FROM event_log WHERE created_at < @Oldest;", new
                {
                    Oldest = DateTime.UtcNow.AddDays(-EventLogKeepDays).ToString("O", CultureInfo.InvariantCulture)
                });
            });
        }

        public List<EventLogEntry> GetRecentEvents(int limit = 1000)
        {
            using var conn = OpenConnection();
            return conn.Query<EventLogEntry>("""
                SELECT created_at AS CreatedAt, device AS Device, source AS Source, event AS Event,
                       CAST(numeric_value AS REAL) AS NumericValue, value AS Value
                FROM event_log
                ORDER BY created_at DESC, id DESC
                LIMIT @limit;
            """, new { limit }).AsList();
        }

        private const int CurrentDbVersion = 6;

        private void InitializeSchema()
        {
            using var conn = OpenConnection();
            conn.Open();
            conn.Execute("PRAGMA journal_mode=WAL;");
            conn.Execute("PRAGMA synchronous=NORMAL;");
            conn.Execute("PRAGMA foreign_keys=ON;");

            conn.Execute("""
                CREATE TABLE IF NOT EXISTS products (
                    id            INTEGER PRIMARY KEY,
                    barcode       TEXT NOT NULL UNIQUE,
                    name          TEXT NOT NULL,
                    price         REAL NOT NULL,
                    category      TEXT,
                    country       TEXT,
                    brand         TEXT,
                    product_type  TEXT,
                    stock_qty     INTEGER DEFAULT 0,
                    image_path    TEXT,
                    updated_at    TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_products_barcode
                    ON products(barcode);

                CREATE INDEX IF NOT EXISTS idx_products_barcode_nocase
                    ON products(barcode COLLATE NOCASE);

                CREATE TABLE IF NOT EXISTS sync_meta (
                    key   TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS t_bar (
                    id_bar     INTEGER PRIMARY KEY,
                    id_article INTEGER NOT NULL,
                    id_measure INTEGER NOT NULL,
                    bar        TEXT,
                    dtype      INTEGER,
                    memo       TEXT,
                    price      REAL
                );

                CREATE INDEX IF NOT EXISTS idx_t_bar_id_article
                    ON t_bar(id_article);

                CREATE INDEX IF NOT EXISTS idx_t_bar_bar
                    ON t_bar(bar COLLATE NOCASE);

                CREATE TABLE IF NOT EXISTS task_runs (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    task_name   TEXT NOT NULL,
                    started_at  TEXT NOT NULL,
                    finished_at TEXT,
                    status      TEXT NOT NULL,
                    details     TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS stock_archive (
                    article       INTEGER PRIMARY KEY,
                    quantity      REAL NOT NULL,
                    last_modified TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS national_cashback (
                    article INTEGER PRIMARY KEY
                );

                CREATE TABLE IF NOT EXISTS event_log (
                    id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    created_at    TEXT NOT NULL,
                    device        TEXT NOT NULL,
                    source        TEXT NOT NULL,
                    event         TEXT NOT NULL,
                    numeric_value REAL,
                    value         TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_event_log_created_at
                    ON event_log(created_at);
            """);

            // Версію БД не підвищуємо: попередній реліз не відкриває базу з новішою версією
            if (!ColumnExists(conn, "products", "base_unit"))
                conn.Execute("ALTER TABLE products ADD COLUMN base_unit TEXT;");

            conn.Execute("""
                CREATE VIRTUAL TABLE IF NOT EXISTS products_fts
                USING fts5(name, barcode, prefix = '2 3 4 5 6 8');

                CREATE TRIGGER IF NOT EXISTS products_fts_insert AFTER INSERT ON products BEGIN
                    INSERT INTO products_fts(rowid, name, barcode)
                    VALUES (new.id, new.name, new.barcode);
                END;

                CREATE TRIGGER IF NOT EXISTS products_fts_delete AFTER DELETE ON products BEGIN
                    DELETE FROM products_fts WHERE rowid = old.id;
                END;

                CREATE TRIGGER IF NOT EXISTS products_fts_update AFTER UPDATE OF name, barcode ON products BEGIN
                    DELETE FROM products_fts WHERE rowid = old.id;
                    INSERT INTO products_fts(rowid, name, barcode)
                    VALUES (new.id, new.name, new.barcode);
                END;
            """);

            ApplyMigrations(conn);
        }

        private void ApplyMigrations(IDbConnection conn)
        {
            var versionString = conn.QuerySingleOrDefault<string>(
                "SELECT value FROM sync_meta WHERE key = 'db_version';");

            // Якщо db_version відсутній — це стара БД версії 1
            int version = int.TryParse(versionString, out var v) ? v : 1;

            // v1 -> v2
            if (version < 3)
            {
                using var tx = conn.BeginTransaction();

                try
                {
                    if (!ColumnExists(conn, "t_bar", "price"))
                    {
                        conn.Execute("""
                    ALTER TABLE t_bar ADD COLUMN price REAL;
                """, transaction: tx);
                    }

                    conn.Execute("""
                INSERT INTO sync_meta (key, value)
                VALUES ('db_version', '3')
                ON CONFLICT(key) DO UPDATE
                SET value = excluded.value;
            """, transaction: tx);

                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }

                version = 3;
            }

            if (version < 4)
            {
                using var tx = conn.BeginTransaction();
                try
                {
                    conn.Execute("DELETE FROM products_fts;", transaction: tx);
                    conn.Execute("""
                        INSERT INTO products_fts(rowid, name, barcode)
                        SELECT id, name, barcode FROM products;
                    """, transaction: tx);
                    conn.Execute("""
                        INSERT INTO sync_meta (key, value)
                        VALUES ('db_version', '4')
                        ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                    """, transaction: tx);
                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }

                version = 4;
            }

            if (version < 5)
            {
                conn.Execute("""
                    INSERT INTO sync_meta (key, value)
                    VALUES ('db_version', '5')
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """);
                version = 5;
            }

            if (version < 6)
            {
                conn.Execute("DROP TABLE IF EXISTS stores;");
                SetDbVersion(conn, 6);
                version = 6;
            }

            if (version != CurrentDbVersion)
            {
                throw new InvalidOperationException(
                    $"Непідтримувана версія локальної БД: {version}. " +
                    $"Очікується: {CurrentDbVersion}.");
            }
        }

        private static bool ColumnExists(IDbConnection conn, string tableName, string columnName)
        {
            return conn.ExecuteScalar<long>(
                """
                SELECT COUNT(*)
                FROM pragma_table_info(@TableName)
                WHERE name = @ColumnName;
                """,
                new { TableName = tableName, ColumnName = columnName }) > 0;
        }

        private static void SetDbVersion(IDbConnection conn, int version)
        {
            conn.Execute("""
        INSERT INTO sync_meta (key, value)
        VALUES ('db_version', @Version)
        ON CONFLICT(key) DO UPDATE
        SET value = excluded.value;
    """, new { Version = version });
        }

        public SqliteConnection OpenConnection()
        {
            var conn = new SqliteConnection(_connectionString);
            conn.Open();
            conn.Execute("PRAGMA busy_timeout=30000;");
            return conn;
        }

        // Код цінника: "артикул;...", "артикулж..." або "артикул$...".
        // Решта кодів, зокрема "дата;серія;", шукається як звичайний штрихкод.
        public Product? FindByScannedCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return null;

            var separators = new[] { ';', 'ж', '$' };
            if (code.IndexOfAny(separators) >= 0)
            {
                var firstPart = code
                    .Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault();
                if (int.TryParse(firstPart, NumberStyles.None, CultureInfo.InvariantCulture, out var article))
                    return FindByArticle(article);
            }

            return FindByBarcode(code);
        }

        // Ціна за одиницю — найдешевший запис (упаковки дорожчі).
        // Уцінка та нецифрові коди (марки) не враховуються.
        private Product? FindByArticle(int article)
        {
            using var conn = OpenConnection();

            var product = conn.QueryFirstOrDefault<Product>(
                """
        SELECT
            p.id AS Id,
            tb.id_article AS Article,
            tb.bar AS Barcode,
            p.name AS Name,
            tb.price AS Price,
            p.price AS PriceOld,
            tb.memo AS Memo,
            p.category AS Category,
            p.country AS Country,
            p.brand AS Brand,
            p.product_type AS ProductType,
            CAST(p.stock_qty AS REAL) AS StockQty,
            p.base_unit AS BaseUnit,
            EXISTS (SELECT 1 FROM national_cashback nc WHERE nc.article = tb.id_article) AS NationalCashback,
            p.image_path AS ImagePath,
            p.updated_at AS UpdatedAt
        FROM t_bar tb
        INNER JOIN products p
            ON p.barcode = CAST(tb.id_article AS TEXT)
        WHERE tb.id_article = @article
          AND tb.price > 0
          AND tb.bar NOT GLOB '*[^0-9]*'
          AND COALESCE(tb.memo, '') NOT LIKE '%Manufacturing_disc=%'
          AND COALESCE(tb.memo, '') NOT LIKE '%RPS=%'
          AND COALESCE(tb.memo, '') NOT LIKE '%RPSM=%'
        ORDER BY tb.price, tb.id_bar
        LIMIT 1
        """,
                new { article });

            return ApplyPromotion(product);
        }

        public Product? FindByBarcode(string barcode)
        {
            if (string.IsNullOrWhiteSpace(barcode))
                return null;

            barcode = barcode.Trim();

            // Спочатку повний код: на 29 починаються і звичайні штрихкоди
            var product = FindByExactBarcode(barcode);
            if (product != null || !barcode.StartsWith("29") || barcode.Length < 7)
                return product;

            product = FindByExactBarcode(barcode.Substring(2, 5));

            // Ваговий код: 29 + код товару (5) + вага в грамах (5) + контрольна цифра
            if (product != null && barcode.Length == 13 &&
                int.TryParse(barcode.AsSpan(7, 5), NumberStyles.None, CultureInfo.InvariantCulture, out var grams) &&
                grams > 0)
            {
                product.Barcode = barcode;
                ApplyWeight(product, grams);
            }

            return product;
        }

        private static void ApplyWeight(Product product, int grams)
        {
            var weight = grams / 1000m;
            product.Weight = weight;
            product.Price = PriceForWeight(product.Price, weight);
            product.PriceOld = PriceForWeight(product.PriceOld, weight);
        }

        // SetValue=вага упаковки в грамах; у штучних товарів завжди 1000
        private static Product? ApplyPackageWeight(Product? product)
        {
            var match = System.Text.RegularExpressions.Regex.Match(product?.Memo ?? "", @"\$SetValue=(\d+);");
            if (product != null && match.Success &&
                int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var grams) &&
                grams > 0 && (grams != 1000 || product.BaseUnit == "кг."))
            {
                ApplyWeight(product, grams);
            }

            return product;
        }

        private static double PriceForWeight(double price, decimal weight)
            => (double)Math.Round((decimal)price * weight, 2, MidpointRounding.AwayFromZero);

        private Product? FindByExactBarcode(string barcode)
        {
            using var conn = OpenConnection();

            var product = conn.QueryFirstOrDefault<Product>(
                """
        SELECT
            p.id AS Id,
            tb.id_article AS Article,
            tb.bar AS Barcode,
            p.name AS Name,
            tb.price AS Price,
            p.price AS PriceOld,
            tb.memo AS Memo,
            p.category AS Category,
            p.country AS Country,
            p.brand AS Brand,
            p.product_type AS ProductType,
            CAST(p.stock_qty AS REAL) AS StockQty,
            p.base_unit AS BaseUnit,
            EXISTS (SELECT 1 FROM national_cashback nc WHERE nc.article = tb.id_article) AS NationalCashback,
            p.image_path AS ImagePath,
            p.updated_at AS UpdatedAt
        FROM t_bar tb
        LEFT JOIN products p
            ON tb.id_article = p.barcode
        WHERE tb.bar = @barcode COLLATE NOCASE
        LIMIT 1
        """,
                new { barcode });

            return ApplyPackageWeight(ApplyPromotion(product));
        }

        public List<Product> SearchProducts(string query, int limit = 30)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2)
                return new List<Product>();

            query = query.Trim();
            var terms = System.Text.RegularExpressions.Regex
                .Matches(query, @"[\p{L}\p{N}]+")
                .Select(match => match.Value)
                .ToArray();
            if (terms.Length == 0)
                return new List<Product>();

            var ftsQuery = string.Join(" AND ", terms.Select(term => $"\"{term.Replace("\"", "\"\"")}\"*"));
            var barcodePattern = EscapeLikePattern(query) + "%";
            return ExecuteReadRetry(() =>
            {
                using var conn = OpenConnection();

                var products = conn.Query<Product>("""
                SELECT
                    p.id AS Id,
                    tb.id_article AS Article,
                    COALESCE(tb.bar, '') AS Barcode,
                    p.name AS Name,
                    COALESCE(tb.price, p.price) AS Price,
                    p.price AS PriceOld,
                    tb.memo AS Memo,
                    p.category AS Category,
                    p.country AS Country,
                    p.brand AS Brand,
                    p.product_type AS ProductType,
                    CAST(p.stock_qty AS REAL) AS StockQty,
                    p.base_unit AS BaseUnit,
                    EXISTS (SELECT 1 FROM national_cashback nc
                            WHERE nc.article = CAST(p.barcode AS INTEGER)) AS NationalCashback,
                    p.image_path AS ImagePath,
                    p.updated_at AS UpdatedAt
                FROM (
                    SELECT rowid AS product_id
                    FROM products_fts
                    WHERE products_fts MATCH @FtsQuery

                    UNION

                    SELECT id AS product_id
                    FROM products
                    WHERE barcode LIKE @BarcodePattern ESCAPE '\'

                    UNION

                    SELECT p.id AS product_id
                    FROM t_bar barcode
                    INNER JOIN products p ON p.barcode = barcode.id_article
                    WHERE barcode.bar LIKE @BarcodePattern ESCAPE '\'
                ) matches
                CROSS JOIN products p ON p.id = matches.product_id
                -- CROSS JOIN: без ціни й артикула не показуємо, а порядок таблиць фіксований (інакше вдвічі повільніше)
                CROSS JOIN t_bar tb ON tb.id_bar = (
                    SELECT candidate.id_bar
                    FROM t_bar candidate
                    WHERE candidate.id_article = p.barcode
                      AND candidate.price > 0
                      AND candidate.bar NOT GLOB '*[^0-9]*'
                      AND COALESCE(candidate.memo, '') NOT LIKE '%Manufacturing_disc=%'
                      AND COALESCE(candidate.memo, '') NOT LIKE '%RPS=%'
                      AND COALESCE(candidate.memo, '') NOT LIKE '%RPSM=%'
                    ORDER BY candidate.price, candidate.id_bar
                    LIMIT 1
                )
                ORDER BY
                    CASE WHEN p.barcode = @Query THEN 0
                         WHEN p.barcode LIKE @BarcodePattern ESCAPE '\' THEN 1
                         ELSE 2 END,
                    p.name COLLATE NOCASE
                LIMIT @Limit;
            """, new
            {
                Query = query,
                FtsQuery = ftsQuery,
                BarcodePattern = barcodePattern,
                Limit = Math.Clamp(limit, 1, 100)
                    }).AsList();

                    return products.Select(ApplyPromotion).Where(product => product != null).Cast<Product>().ToList();
                });
            }

            private static List<Product> ExecuteReadRetry(Func<List<Product>> action)
            {
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        return action();
                    }
                    catch (SqliteException ex) when (
                        ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6)
                    {
                        if (attempt == 9) throw;
                        Thread.Sleep(50 * (attempt + 1));
                    }
                }

                throw new InvalidOperationException("Не вдалося виконати читання після повторних спроб.");
            }

        private static string EscapeLikePattern(string value)
            => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

        private static Product? ApplyPromotion(Product? product)
        {
            if (product == null)
                return null;

            var promotion = PromotionInfo.Parse(product.Memo);
            if (promotion.IsActive && promotion.Day != 0)
            {
                product.PriceOld = product.Price;
                product.Price = promotion.Day > 0
                    ? promotion.Day
                    : Math.Round(product.Price * (100 + promotion.Day) / 100, 2);
            }

            return product;
        }

        public DateTime GetLastSyncTime()
        {
            using var conn = OpenConnection();
            var val = conn.QueryFirstOrDefault<string>(
                "SELECT value FROM sync_meta WHERE key = 'last_sync'");
            return DateTime.TryParse(
                val,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var lastSync)
                ? lastSync
                : DateTime.MinValue;
        }

        // Generic settings access (stored in sync_meta)
        public string? GetSetting(string key)
        {
            using var conn = OpenConnection();
            return conn.QueryFirstOrDefault<string>(
                "SELECT value FROM sync_meta WHERE key = @key", new { key });
        }

        public void SetSetting(string key, string value)
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Execute("""
                    INSERT INTO sync_meta(key, value) VALUES(@key, @val)
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value
                """, new { key, val = value });
            });
        }

        private static void ExecuteWriteRetry(Action action)
        {
            lock (WriteGate)
            {
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        action();
                        return;
                    }
                    catch (SqliteException ex) when (
                        ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6)
                    {
                        if (attempt == 9) throw;
                        Thread.Sleep(50 * (attempt + 1));
                    }
                }
            }
        }

        // Convenience helpers
        public string GetMasterPgConnectionString()
            => GetSetting("master_pg_conn") ?? string.Empty;

        public void SetMasterPgConnectionString(string connStr)
            => SetSetting("master_pg_conn", connStr);

        public string GetPrintTypeDefault()
            => GetSetting("print_type") ?? "32"; // default to "32"

        public void SetPrintTypeDefault(string printType)
            => SetSetting("print_type", printType);

        public string GetShopName()
            => GetSetting("shop_name") ?? string.Empty;

        public int GetShopId()
        {
            var v = GetSetting("shop_id");
            return int.TryParse(v, out var id) ? id : 0;
        }

        // Зміна магазину: ціни, залишки та IP майстра попереднього магазину очищуються
        public void SetShop(int id, string name)
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                var previousId = conn.QueryFirstOrDefault<string>(
                    "SELECT value FROM sync_meta WHERE key = 'shop_id';", transaction: tx);
                if (previousId != id.ToString(CultureInfo.InvariantCulture))
                {
                    conn.Execute("""
                        DELETE FROM t_bar;
                        DELETE FROM stock_archive;
                        UPDATE products SET stock_qty = 0 WHERE stock_qty <> 0;
                        DELETE FROM sync_meta WHERE key IN ('master_ip', 'stock_updates_from');
                    """, transaction: tx);
                }

                conn.Execute("""
                    INSERT INTO sync_meta(key, value) VALUES('shop_id', @id)
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value
                """, new { id = id.ToString(CultureInfo.InvariantCulture) }, tx);
                conn.Execute("""
                    INSERT INTO sync_meta(key, value) VALUES('shop_name', @name)
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value
                """, new { name }, tx);
                tx.Commit();
            });
        }

        public void SetLastSyncTime(DateTime time)
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Execute("""
                    INSERT INTO sync_meta(key, value) VALUES('last_sync', @val)
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value
                """, new { val = time.ToString("O") });
            });
        }

        // isFullFile: товари, яких немає у повному файлі, прибираються, залишок стає 0
        public int UpsertStockRecords(IReadOnlyCollection<StockArchiveRecord> records, bool isFullFile = false)
        {
            var changedCount = 0;
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                conn.Open();
                using var tx = conn.BeginTransaction();

                try
                {
                    foreach (var record in records)
                    {
                        var lastModified = record.LastModified.ToString("O", CultureInfo.InvariantCulture);
                        var changed = conn.Execute("""
                            INSERT INTO stock_archive (article, quantity, last_modified)
                            VALUES (@Article, @Quantity, @LastModified)
                            ON CONFLICT(article) DO UPDATE SET
                                quantity = excluded.quantity,
                                last_modified = excluded.last_modified
                            WHERE stock_archive.quantity <> excluded.quantity
                               OR stock_archive.last_modified <> excluded.last_modified;
                        """, new
                        {
                            record.Article,
                            record.Quantity,
                            LastModified = lastModified
                        }, tx);

                        changedCount += changed;
                        conn.Execute("""
                            UPDATE products
                            SET stock_qty = @Quantity
                            WHERE barcode = @ArticleCode;
                        """, new
                        {
                            record.Quantity,
                            ArticleCode = record.Article.ToString(CultureInfo.InvariantCulture)
                        }, tx);
                    }

                    if (isFullFile)
                    {
                        var missing = conn.Query<int>("SELECT article FROM stock_archive;", transaction: tx)
                            .Except(records.Select(record => record.Article));

                        foreach (var article in missing)
                        {
                            changedCount += conn.Execute(
                                "DELETE FROM stock_archive WHERE article = @article;", new { article }, tx);
                            conn.Execute(
                                "UPDATE products SET stock_qty = 0 WHERE barcode = @code;",
                                new { code = article.ToString(CultureInfo.InvariantCulture) }, tx);
                        }
                    }

                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
            });

            return changedCount;
        }

        public void ReplaceNationalCashback(IEnumerable<int> articles)
        {
            ExecuteWriteRetry(() =>
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                conn.Execute("DELETE FROM national_cashback;", transaction: tx);
                conn.Execute(
                    "INSERT OR IGNORE INTO national_cashback (article) VALUES (@article);",
                    articles.Select(article => new { article }), tx);
                tx.Commit();
            });
        }

        public DateTime? GetLatestStockLastModified()
        {
            using var conn = OpenConnection();
            var value = conn.QueryFirstOrDefault<string>(
                "SELECT MAX(last_modified) FROM stock_archive;");
            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
                ? date
                : null;
        }

        public List<StockArchiveRecord> GetStockRecordsModifiedAfter(DateTime lastModified, int limit = 5000)
        {
            using var conn = OpenConnection();
            return conn.Query<StockArchiveRecord>("""
                SELECT article AS Article, quantity AS Quantity, last_modified AS LastModified
                FROM stock_archive
                WHERE last_modified > @LastModified
                ORDER BY last_modified, article
                LIMIT @Limit;
            """, new
            {
                LastModified = lastModified.ToString("O", CultureInfo.InvariantCulture),
                Limit = Math.Clamp(limit, 1, 100000)
            }).AsList();
        }

        public void UpsertProducts(IEnumerable<Product> products)
        {
            ExecuteWriteRetry(() => UpsertProductsCore(products));
        }

        private void UpsertProductsCore(IEnumerable<Product> products)
        {
            using var conn = OpenConnection();
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                foreach (var p in products)
                {
                    var param = new
                    {
                        p.Barcode,
                        p.Name,
                        p.Price,
                        p.Category,
                        p.Country,
                        p.Brand,
                        ProductType = p.ProductType,
                        StockQty = p.StockQty,
                        p.BaseUnit,
                        ImagePath = p.ImagePath,
                        UpdatedAt = p.UpdatedAt
                    };

                    conn.Execute("""
                        INSERT INTO products
                            (barcode, name, price, category, country, brand,
                             product_type, stock_qty, base_unit, image_path, updated_at)
                        VALUES
                            (@Barcode, @Name, @Price, @Category, @Country, @Brand,
                             @ProductType,
                             COALESCE((SELECT quantity FROM stock_archive
                                       WHERE article = CAST(@Barcode AS INTEGER)), @StockQty),
                             @BaseUnit, @ImagePath, @UpdatedAt)
                        ON CONFLICT(barcode) DO UPDATE SET
                            name         = excluded.name,
                            price        = excluded.price,
                            category     = excluded.category,
                            country      = excluded.country,
                            brand        = excluded.brand,
                            product_type = excluded.product_type,
                            stock_qty    = excluded.stock_qty,
                            base_unit    = excluded.base_unit,
                            image_path   = excluded.image_path,
                            updated_at   = excluded.updated_at
                    """, param, tx);
                }
                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        public void UpsertBars(IEnumerable<t_bar> bars)
        {
            ExecuteWriteRetry(() => UpsertBarsCore(bars, replaceAll: false));
        }

        // Повна заміна: штрихкоди, яких більше немає на майстрі, видаляються
        public void ReplaceBars(IEnumerable<t_bar> bars)
        {
            ExecuteWriteRetry(() => UpsertBarsCore(bars, replaceAll: true));
        }

        private void UpsertBarsCore(IEnumerable<t_bar> bars, bool replaceAll)
        {
            using var conn = OpenConnection();
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                if (replaceAll)
                    conn.Execute("DELETE FROM t_bar;", transaction: tx);

                foreach (var b in bars)
                {
                    conn.Execute("""
                        INSERT INTO t_bar
                            (id_bar, id_article, id_measure, bar, dtype, memo, price)
                        VALUES
                            (@id_bar, @id_article, @id_measure, @bar, @dtype, @memo, @price)
                        ON CONFLICT(id_bar) DO UPDATE SET
                            id_article = excluded.id_article,
                            id_measure = excluded.id_measure,
                            bar        = excluded.bar,
                            dtype      = excluded.dtype,
                            memo       = excluded.memo,
                            price       = excluded.price
                    """, b, tx);
                }
                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }
}
