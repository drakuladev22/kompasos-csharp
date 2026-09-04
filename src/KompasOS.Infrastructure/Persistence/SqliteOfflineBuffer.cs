using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// Python `infrastructure/offline/sync.py::OfflineBufferStore` C# portu — Microsoft.Data.Sqlite
/// üzərindən WAL rejimində, tək-writer + çox-reader.
///
/// **Fayl yeri:** `%ProgramData%\KompasOS\offline.db` (config qovluğu ilə eyni yer).
/// Şifrəli deyil — payload-lar sənədin tenant içərisi qeyd olunur, açıq mətn OK
/// (sirr olmayan iş jurnalı). Şifrəli olmalıdırsa production-da SQLCipher-a keçilə bilər.
/// </summary>
public sealed class SqliteOfflineBuffer : IOfflineBuffer
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteOfflineBuffer> _log;
    private readonly SemaphoreSlim _writeGate = new(1, 1); // sqlite tək-writer

    public SqliteOfflineBuffer(ILogger<SqliteOfflineBuffer> log, string? dbPath = null)
    {
        _log = log;
        var path = dbPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "KompasOS", "offline.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        // WAL — reader-lər writer-i bloklamır (kiosk axını üçün kritik)
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS pending_operations (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                tenant_id      TEXT NOT NULL,
                operation_type TEXT NOT NULL,
                payload_json   TEXT NOT NULL,
                enqueued_at    TEXT NOT NULL,
                synced_at      TEXT,
                attempt_count  INTEGER NOT NULL DEFAULT 0,
                last_error     TEXT,
                -- Y-47: novbeti cehde icaze verilen en erken an (ISO-8601 roundtrip formati).
                -- NULL = derhal (yeni setir, hec vaxt cehd edilmeyib).
                next_attempt_at TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_pending_status
                ON pending_operations(synced_at) WHERE synced_at IS NULL;
        ";
        cmd.ExecuteNonQuery();

        // Y-47 — MİQRASİYA: mövcud quraşdırmalarda cədvəl artıq var və
        // `CREATE TABLE IF NOT EXISTS` sütunu ƏLAVƏ ETMİR. SQLite `ADD COLUMN IF NOT
        // EXISTS` dəstəkləmir, ona görə cəhd edilir və "duplicate column" xətası udulur —
        // əks halda hər açılışda çökərdi.
        try
        {
            using var migrate = conn.CreateCommand();
            migrate.CommandText = "ALTER TABLE pending_operations ADD COLUMN next_attempt_at TEXT";
            migrate.ExecuteNonQuery();
            _log.LogInformation("SqliteOfflineBuffer: `next_attempt_at` sütunu əlavə edildi (Y-47).");
        }
        catch (SqliteException ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase))
        {
            // Sütun artıq var — normal hal.
        }
        _log.LogInformation("SqliteOfflineBuffer initialized at {Path}", _connectionString);
    }

    public async Task<long> EnqueueAsync(Guid tenantId, string operationType, string payloadJson, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO pending_operations (tenant_id, operation_type, payload_json, enqueued_at)
                VALUES ($t, $op, $p, $at)
                RETURNING id";
            cmd.Parameters.AddWithValue("$t", tenantId.ToString());
            cmd.Parameters.AddWithValue("$op", operationType);
            cmd.Parameters.AddWithValue("$p", payloadJson);
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            var idObj = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return Convert.ToInt64(idObj);
        }
        finally { _writeGate.Release(); }
    }

    /// <summary>
    /// Bu qədər uğursuz cəhddən sonra sətir "poison" sayılır və növbədən çıxarılır.
    /// <see cref="OfflineBufferDrainService"/>-dəki eyni hədd ilə uzlaşdırılıb.
    /// </summary>
    public const int PoisonAttemptThreshold = 10;

    /// <summary>
    /// Y-47 — eksponensial backoff-un BAZA addımı.
    /// <para>
    /// <b>Nə sınmışdı:</b> uğursuz sətir DƏRHAL yenidən cəhd edilirdi. Serverin qısa
    /// kəsintisində drain dövrəsi eyni sətri saniyələrlə döyəcəkləyir, `attempt_count`
    /// bir neçə saniyəyə 10-a çatır və sətir «poison» sayılıb növbədən çıxarılırdı —
    /// halbuki server 30 saniyədən sonra qayıdacaqdı. Yəni kəsinti uzunluğundan ASILI
    /// OLMAYARAQ audit sətirləri itirdi.
    /// </para>
    /// </summary>
    public static readonly TimeSpan BackoffBase = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Backoff tavanı. Tavan olmasaydı 10-cu cəhd 5×2^9 ≈ 42 dəqiqəyə çıxardı və sətir
    /// server qayıtsa belə uzun müddət gözləyərdi.
    /// </summary>
    public static readonly TimeSpan BackoffCap = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Növbəti cəhdə qədər gözləmə: <c>BackoffBase × 2^(attempt-1)</c>, tavanla kəsilir.
    /// <para>
    /// <b>Saf funksiya</b> — hər sərhəd halı test edilə bilər. Jitter ƏLAVƏ EDİLMİR:
    /// bufer TƏK prosesdədir (bir kiosk), yəni «thundering herd» probleminin əsası yoxdur;
    /// təsadüfilik isə davranışı testə dayanıqsız edərdi.
    /// </para>
    /// </summary>
    public static TimeSpan BackoffFor(int attemptCount)
    {
        if (attemptCount <= 0) return TimeSpan.Zero;
        // 2^30-dan sonra `double` dəqiqliyi itər; onsuz da tavan çoxdan tətbiq olunub.
        var shift = Math.Min(attemptCount - 1, 30);
        var delay = TimeSpan.FromTicks(BackoffBase.Ticks * (1L << shift));
        return delay > BackoffCap ? BackoffCap : delay;
    }

    public async Task<IReadOnlyList<BufferedOperation>> ListPendingAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var list = new List<BufferedOperation>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        // FIX (növbə bloklanması): əvvəl `attempt_count` süzgəci YOX idi. `ORDER BY id LIMIT 100`
        // ilə birlikdə bu o demək idi ki, 100 ədəd davamlı uğursuz olan ("poison") sətir
        // növbənin BAŞINI ƏBƏDİ tutur və ondan sonra gələn yeni hadisələr heç vaxt
        // sinxronlaşmır. İndi poison sətirlər süzülür — onlar itmir (bazada qalır və
        // CRITICAL log-a düşür), sadəcə növbəni bloklamırlar.
        cmd.CommandText = @"
            SELECT id, tenant_id, operation_type, payload_json, enqueued_at, attempt_count, last_error
            FROM pending_operations
            WHERE synced_at IS NULL
              AND attempt_count < $maxAttempts
              -- Y-47: backoff. Vaxtı hələ çatmamış sətir növbədə QALIR, lakin bu dövrədə
              -- GÖTÜRÜLMÜR — əks halda eyni sətir saniyələrlə döyəcəklənib bir neçə
              -- saniyəyə «poison» həddinə çatardı.
              AND (next_attempt_at IS NULL OR next_attempt_at <= $now)
            ORDER BY id
            LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", limit);
        cmd.Parameters.AddWithValue("$maxAttempts", PoisonAttemptThreshold);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new BufferedOperation(
                Id: r.GetInt64(0),
                TenantId: Guid.Parse(r.GetString(1)),
                OperationType: r.GetString(2),
                PayloadJson: r.GetString(3),
                // FIX: `DateTimeOffset.Parse(s)` cari mədəniyyətdən asılıdır — `ar-SA` kimi
                // lokalda (Hicri təqvim) bu, `FormatException` atır və drain tamamilə dayanır.
                // Dəyər `ToString("O")` ilə yazılır, ona görə eyni formatla, invariant
                // mədəniyyətdə geri oxunur.
                EnqueuedAtUtc: DateTimeOffset.ParseExact(
                    r.GetString(4), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                AttemptCount: r.GetInt32(5),
                LastError: r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return list;
    }

    /// <summary>
    /// Poison sətirlər (<see cref="PoisonAttemptThreshold"/> dəfə uğursuz olanlar) — əl ilə
    /// araşdırma üçün. Bunlar <see cref="ListPendingAsync"/>-dən süzülür, amma İTMİR.
    /// </summary>
    public async Task<IReadOnlyList<BufferedOperation>> ListPoisonAsync(
        int limit = 100, CancellationToken cancellationToken = default)
    {
        var list = new List<BufferedOperation>();
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, tenant_id, operation_type, payload_json, enqueued_at, attempt_count, last_error
            FROM pending_operations
            WHERE synced_at IS NULL
              AND attempt_count >= $maxAttempts
            ORDER BY id
            LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", limit);
        cmd.Parameters.AddWithValue("$maxAttempts", PoisonAttemptThreshold);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new BufferedOperation(
                Id: r.GetInt64(0),
                TenantId: Guid.Parse(r.GetString(1)),
                OperationType: r.GetString(2),
                PayloadJson: r.GetString(3),
                EnqueuedAtUtc: DateTimeOffset.ParseExact(
                    r.GetString(4), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                AttemptCount: r.GetInt32(5),
                LastError: r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return list;
    }

    public async Task MarkSyncedAsync(long id, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE pending_operations SET synced_at=$at WHERE id=$id";
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    public async Task MarkFailedAsync(long id, string error, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            // Y-47 — backoff SQL-in İÇİNDƏ hesablanır ki, `attempt_count`-un yeni dəyəri
            // ilə uzlaşsın. Əvvəlcə oxuyub sonra yazsaydıq, iki paralel drain dövrəsi eyni
            // köhnə sayı oxuyub eyni gecikməni yazardı (oxu-yaz yarışı).
            cmd.CommandText = @"
                UPDATE pending_operations
                   SET attempt_count   = attempt_count + 1,
                       last_error      = $err,
                       next_attempt_at = $nextAttempt
                 WHERE id = $id";
            cmd.Parameters.AddWithValue("$err", error);
            cmd.Parameters.AddWithValue("$id", id);

            // Cari sayı oxumaq əvəzinə gözləmə həmin sətir üçün ayrıca sorğu ilə tapılır —
            // SQLite `UPDATE`-də hesablanmış dəyəri ifadə kimi qaytara bilmədiyi üçün.
            var attempts = await ReadAttemptCountAsync(conn, id, cancellationToken).ConfigureAwait(false) + 1;
            cmd.Parameters.AddWithValue(
                "$nextAttempt",
                DateTimeOffset.UtcNow.Add(BackoffFor(attempts)).ToString("O", CultureInfo.InvariantCulture));

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    /// <summary>Y-47 — backoff hesablaması üçün cari cəhd sayı.</summary>
    private static async Task<int> ReadAttemptCountAsync(
        SqliteConnection conn, long id, CancellationToken ct)
    {
        await using var read = conn.CreateCommand();
        read.CommandText = "SELECT attempt_count FROM pending_operations WHERE id=$id";
        read.Parameters.AddWithValue("$id", id);
        var value = await read.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    public async Task<OfflineBufferStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT
              COUNT(*) FILTER (WHERE synced_at IS NULL),
              COUNT(*) FILTER (WHERE synced_at IS NULL AND attempt_count > 0),
              MIN(enqueued_at) FILTER (WHERE synced_at IS NULL)
            FROM pending_operations";
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var pending = r.IsDBNull(0) ? 0 : (int)r.GetInt64(0);
            var failed = r.IsDBNull(1) ? 0 : (int)r.GetInt64(1);
            // Eyni mədəniyyət-asılılığı fix-i (bax ListPendingAsync): "O" formatı invariant oxunur.
            DateTimeOffset? oldest = r.IsDBNull(2)
                ? null
                : DateTimeOffset.ParseExact(
                    r.GetString(2), "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            return new OfflineBufferStats(pending, failed, oldest);
        }
        return new OfflineBufferStats(0, 0, null);
    }
}
