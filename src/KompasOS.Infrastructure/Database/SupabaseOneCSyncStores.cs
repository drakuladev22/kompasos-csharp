using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// FAZA 6 / Y-44 — <c>kompasos.sales_transactions</c> İDEMPOTENT yazıcısı.
///
/// <para>
/// <b>Nə sınmışdı:</b> 1C sinxronizasiyası ümumiyyətlə yox idi, ona görə bu cədvəl yalnız
/// əl ilə doldurula bilirdi. Cədvəlin <c>UNIQUE (server_id, one_c_document_id)</c> indeksi
/// canlı sxemdə HAZIR idi — istifadəsiz qalırdı.
/// </para>
///
/// <para>
/// <b><c>ON CONFLICT DO NOTHING</c>, <c>DO UPDATE</c> DEYİL:</b> təkrar gələn sənədin
/// üstünə yazsaydıq, HR-in artıq əl ilə etdiyi təyinatı (<c>MANUAL_MATCH</c>) sistemin
/// təxmini SİLƏRDİ — insan qərarı maşın qərarı ilə əvəzlənərdi.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SupabaseSalesTransactionRepository
    : TenantScopedRepositoryBase, ISalesTransactionRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSalesTransactionRepository> _log;

    public SupabaseSalesTransactionRepository(
        IConfigManager config, ILogger<SupabaseSalesTransactionRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<int> InsertBatchAsync(
        TenantScope scope, Guid serverId, IReadOnlyList<MatchedSale> sales, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        ArgumentNullException.ThrowIfNull(sales);
        if (sales.Count == 0) return 0;

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — 1C satışları yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // Bütün partiya BİR tranzaksiyadadır: yarımçıq yazılmış partiya kursoru irəli
        // sürməzdi (kursor yazmadan SONRA gedir), lakin növbəti dövr eyni sənədləri
        // yenidən gətirib qismən yazardı — audit oxunuşu qarışardı.
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        var inserted = 0;
        foreach (var sale in sales)
        {
            ct.ThrowIfCancellationRequested();

            await using var cmd = new NpgsqlCommand(@"
                INSERT INTO kompasos.sales_transactions
                    (tenant_id, server_id, one_c_seller_id, one_c_seller_name, one_c_store_code,
                     one_c_document_id, employee_id, store_id, gross_amount, transaction_date,
                     confidence, match_reason)
                VALUES
                    (@t, @server, @seller, @sellerName, @storeCode,
                     @doc, @employee, @store, @amount, @date,
                     @confidence::kompasos.match_confidence, @reason)
                ON CONFLICT (server_id, one_c_document_id) DO NOTHING",
                session.Connection, tx);

            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = RequireTenant(scope);
            cmd.Parameters.Add("@server", NpgsqlDbType.Uuid).Value = serverId;
            // `one_c_seller_id` NOT NULL-dur: kod boşdursa boş sətir yazılır (sənəd satıcısız
            // gələ bilər) — sətir «Təyin olunmayıb» növbəsində onsuz da görünür.
            cmd.Parameters.Add("@seller", NpgsqlDbType.Text).Value = sale.Record.SellerCode ?? string.Empty;
            cmd.Parameters.Add("@sellerName", NpgsqlDbType.Text).Value =
                (object?)sale.Record.SellerName ?? DBNull.Value;
            cmd.Parameters.Add("@storeCode", NpgsqlDbType.Text).Value = sale.Record.StoreCode;
            cmd.Parameters.Add("@doc", NpgsqlDbType.Text).Value = sale.Record.DocumentId;
            cmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value =
                (object?)sale.EmployeeId ?? DBNull.Value;
            cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = (object?)sale.StoreId ?? DBNull.Value;
            cmd.Parameters.Add("@amount", NpgsqlDbType.Numeric).Value = sale.Record.GrossAmount;
            cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value =
                DateOnly.FromDateTime(sale.Record.DocumentAt.UtcDateTime);
            cmd.Parameters.Add("@confidence", NpgsqlDbType.Text).Value = ConfidenceToDb(sale.Confidence);
            cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = sale.Reason;

            inserted += await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);

        if (inserted < sales.Count)
            // Təkrar XƏTA DEYİL, lakin GÖRÜNMƏLİDİR: davamlı yüksək təkrar nisbəti kursorun
            // irəliləmədiyini bildirir və o, dövrü sonsuz döngəyə salardı.
            _log.LogInformation(
                "ONEC_SALES_DUPLICATES server={Server} batch={Batch} inserted={Inserted} " +
                "— fərq artıq mövcud sənədlərdir (idempotentlik işlədi).",
                serverId, sales.Count, inserted);

        return inserted;
    }

    /// <summary>DB enum-u (<c>kompasos.match_confidence</c>) ilə eyni etiketlər.</summary>
    internal static string ConfidenceToDb(MatchConfidence confidence) => confidence switch
    {
        MatchConfidence.ExactMatch => "EXACT_MATCH",
        MatchConfidence.LowConfidenceMatch => "LOW_CONFIDENCE_MATCH",
        MatchConfidence.ManualMatch => "MANUAL_MATCH",
        MatchConfidence.Unassigned => "UNASSIGNED",
        _ => throw new ArgumentOutOfRangeException(
            nameof(confidence), confidence, "Naməlum uyğunlaşma səviyyəsi."),
    };

    private static Guid RequireTenant(TenantScope scope)
        => scope.IsRoot
            // Satış sətri KONKRET şirkətə aiddir — Root ilə yazsaydıq `tenant_id` seçilə
            // bilməzdi və sətir heç kimə görünməzdi.
            ? throw new InvalidOperationException(
                "1C satışları Root scope ilə yazıla bilməz — konkret kirayəçi tələb olunur.")
            : scope.TenantId;
}

/// <summary>
/// FAZA 6 / Y-44 — satış sənədinin işçi/mağazaya bağlanması üçün axtarışlar.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SupabaseOneCMatchDirectory : TenantScopedRepositoryBase, IOneCMatchDirectory
{
    private readonly IConfigManager _config;

    public SupabaseOneCMatchDirectory(IConfigManager config)
        => _config = config ?? throw new ArgumentNullException(nameof(config));

    public async Task<Guid?> StoreForAsync(
        TenantScope scope, Guid serverId, string storeCode, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        if (string.IsNullOrWhiteSpace(storeCode)) return null;

        await using var session = await OpenAsync(scope, "mağaza xəritələməsinin oxunması", ct)
            .ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT store_id
              FROM kompasos.store_server_mapping
             WHERE server_id = @server AND one_c_store_code = @code", session.Connection);
        cmd.Parameters.Add("@server", NpgsqlDbType.Uuid).Value = serverId;
        cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = storeCode.Trim();

        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    public async Task<Guid?> EmployeeBySellerCodeAsync(
        TenantScope scope, Guid storeId, string sellerCode, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        if (string.IsNullOrWhiteSpace(sellerCode)) return null;

        await using var session = await OpenAsync(scope, "satıcı ID uyğunluğunun oxunması", ct)
            .ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT id
              FROM kompasos.employees
             WHERE store_id = @store
               AND one_c_seller_id = @seller
               AND is_active = TRUE
               AND (@t::uuid IS NULL OR tenant_id = @t)
             LIMIT 1", session.Connection);
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@seller", NpgsqlDbType.Text).Value = sellerCode.Trim();
        AddTenant(cmd, scope);

        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    public async Task<IReadOnlyList<(Guid EmployeeId, string FullName)>> EmployeesInStoreAsync(
        TenantScope scope, Guid storeId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        await using var session = await OpenAsync(scope, "mağaza işçilərinin oxunması", ct)
            .ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, TRIM(COALESCE(first_name,'') || ' ' || COALESCE(last_name,''))
              FROM kompasos.employees
             WHERE store_id = @store
               AND is_active = TRUE
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
        AddTenant(cmd, scope);

        var rows = new List<(Guid, string)>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            rows.Add((r.GetGuid(0), r.IsDBNull(1) ? string.Empty : r.GetString(1)));
        return rows;
    }

    private async Task<TenantScopedNpgsqlSession> OpenAsync(TenantScope scope, string operation, CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Postgres bağlantısı konfiqurasiya olunmayıb — {operation} mümkün olmadı.");
        return await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;
}

/// <summary>
/// FAZA 6 / Y-44 — sinxronizasiya kursorunun <c>erp_servers</c> sətrində saxlanması.
///
/// <para>
/// <c>sync_cursor_at</c> və <c>sync_cursor_document_ids</c> sütunları canlı sxemdə HAZIR
/// idi — C# portu onları heç vaxt yazmırdı, ona görə hər dövr «ilk dövr» kimi başlayardı.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SupabaseErpSyncCursorStore : TenantScopedRepositoryBase, IErpSyncCursorStore
{
    private readonly IConfigManager _config;

    public SupabaseErpSyncCursorStore(IConfigManager config)
        => _config = config ?? throw new ArgumentNullException(nameof(config));

    public async Task<SyncCursor> LoadAsync(
        TenantScope scope, Guid serverId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        await using var session = await OpenAsync(scope, "kursorun oxunması", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT sync_cursor_at, sync_cursor_document_ids
              FROM kompasos.erp_servers
             WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
            // Sətir yoxdursa BOŞ kursor QAYTARMIRIQ: o, «ilk dövr» kimi oxunub bütün tarixi
            // çəkərdi. Server yoxdursa sinxron ümumiyyətlə başlamamalıdır.
            throw new InvalidOperationException(
                $"1C serveri tapılmadı ({serverId}) — kursor oxuna bilmədi.");

        if (r.IsDBNull(0)) return SyncCursor.Initial;

        var ids = r.IsDBNull(1) ? Array.Empty<string>() : r.GetFieldValue<string[]>(1);
        return new SyncCursor
        {
            LastDocumentAt = r.GetFieldValue<DateTimeOffset>(0).ToUniversalTime(),
            BoundaryDocumentIds = ids.ToImmutableHashSetSafe(),
        };
    }

    public async Task SaveAsync(
        TenantScope scope, Guid serverId, SyncCursor cursor, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        ArgumentNullException.ThrowIfNull(cursor);

        await using var session = await OpenAsync(scope, "kursorun yazılması", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.erp_servers
               SET sync_cursor_at           = @at,
                   sync_cursor_document_ids = @ids,
                   updated_at               = now()
             WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value =
            (object?)cursor.LastDocumentAt?.UtcDateTime ?? DBNull.Value;
        cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Text).Value =
            cursor.BoundaryDocumentIds.ToArray();
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
        AddTenant(cmd, scope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            // Sükutla keçsəydik kursor irəliləməz, növbəti dövr eyni sənədləri yenidən
            // gətirər və sinxron sonsuz döngəyə düşərdi.
            throw new InvalidOperationException(
                $"Kursor yazılmadı: 1C serveri ({serverId}) bu kirayəçidə tapılmadı.");
    }

    public async Task MarkSuccessAsync(
        TenantScope scope, Guid serverId, DateTimeOffset at, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        await using var session = await OpenAsync(scope, "uğurlu dövrün qeydi", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.erp_servers
               SET last_successful_sync = @at,
                   last_error           = NULL,
                   last_error_at        = NULL,
                   consecutive_failures = 0,
                   updated_at           = now()
             WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = at.UtcDateTime;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
        AddTenant(cmd, scope);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task MarkFailureAsync(
        TenantScope scope, Guid serverId, string error, DateTimeOffset at, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        await using var session = await OpenAsync(scope, "uğursuz dövrün qeydi", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.erp_servers
               SET last_error           = @err,
                   last_error_at        = @at,
                   consecutive_failures = consecutive_failures + 1,
                   updated_at           = now()
             WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        // Mətn kəsilir: 1C bəzən bütöv stack trace qaytarır və o, ekranda oxunmaz olur.
        cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value =
            error.Length <= 500 ? error : error[..500];
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = at.UtcDateTime;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
        AddTenant(cmd, scope);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<TenantScopedNpgsqlSession> OpenAsync(TenantScope scope, string operation, CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Postgres bağlantısı konfiqurasiya olunmayıb — {operation} mümkün olmadı.");
        return await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;
}

internal static class ImmutableSetExtensions
{
    public static System.Collections.Immutable.ImmutableHashSet<string> ToImmutableHashSetSafe(
        this string[]? values)
        => values is null || values.Length == 0
            ? System.Collections.Immutable.ImmutableHashSet<string>.Empty
            : System.Collections.Immutable.ImmutableHashSet.CreateRange(values);
}
