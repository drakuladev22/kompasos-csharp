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
                last_error     TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_pending_status
                ON pending_operations(synced_at) WHERE synced_at IS NULL;
        ";
        cmd.ExecuteNonQuery();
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
            cmd.CommandText = "UPDATE pending_operations SET attempt_count=attempt_count+1, last_error=$err WHERE id=$id";
            cmd.Parameters.AddWithValue("$err", error);
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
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
