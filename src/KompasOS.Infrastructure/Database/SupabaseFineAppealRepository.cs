using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// K-18 — <see cref="IFineAppealRepository"/> canlı <c>kompasos.fine_appeals</c> cədvəli üzərində.
///
/// <para>
/// <b>YENİ DDL YOXDUR.</b> Cədvəl sxemdə artıq mövcuddur (Python tərəfi ilə paylaşılır,
/// CLAUDE.md §7). Sütunlar sxem snapshot-una görə birə-bir:
/// <c>id, tenant_id, fine_id, employee_id, reason, status, decided_by, decision_note,
/// decided_at, new_amount, created_at, sync_status, document_ref</c>.
/// </para>
///
/// <para>
/// <b><c>fine_id</c> UNIQUE-dir</b> — ikinci etiraz DB səviyyəsində rədd olunur. Use case
/// onsuz da əvvəlcədən yoxlayır; burada unikal indeks pozuntusu xam Npgsql istisnası kimi
/// yuxarı SIZMIR, izahlı <see cref="InvalidOperationException"/>-a çevrilir (naxış:
/// <c>SupabaseFineRepository</c>-nin <c>23505</c> emalı).
/// </para>
///
/// <para>
/// <b>DSN yoxdursa SÜKUTLA KEÇİLMİR:</b> etiraz audit-kritikdir — «yazıldı» görünüb heç yerə
/// düşməməsi işçinin 72 saatlıq hüququnu itirməsi deməkdir. Oxu yollarında isə boş siyahı
/// deyil, izahlı istisna atılır (port müqaviləsi).
/// </para>
/// </summary>
public sealed class SupabaseFineAppealRepository : TenantScopedRepositoryBase, IFineAppealRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFineAppealRepository> _log;

    public SupabaseFineAppealRepository(IConfigManager config, ILogger<SupabaseFineAppealRepository> log)
    {
        _config = config;
        _log = log;
    }

    private const string SelectColumns = @"
        SELECT fa.id, fa.tenant_id, fa.fine_id, fa.employee_id, fa.reason,
               fa.status::text, fa.decided_by, fa.decision_note, fa.decided_at,
               fa.new_amount, fa.created_at, fa.document_ref
        FROM kompasos.fine_appeals fa";

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(string operation, CancellationToken ct)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        return src ?? throw new InvalidOperationException(
            $"Postgres bağlantısı konfiqurasiya olunmayıb — cərimə etirazı «{operation}» əməliyyatı " +
            "icra edilə bilmədi. Etiraz audit-kritikdir, sükutla atlanmır.");
    }

    public async Task<FineAppeal?> GetByFineAsync(
        TenantScope tenantScope, Guid fineId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await RequireSourceAsync("oxu", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE fa.fine_id = @fine AND (@t::uuid IS NULL OR fa.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@fine", NpgsqlDbType.Uuid).Value = fineId;
        AddTenant(cmd, tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    public async Task<FineAppeal?> GetByIdAsync(
        TenantScope tenantScope, Guid appealId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await RequireSourceAsync("oxu", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE fa.id = @id AND (@t::uuid IS NULL OR fa.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = appealId;
        AddTenant(cmd, tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    /// <summary>PENDING + EXPIRED — M-6: müddətin bitməsi qərar deyil.
    /// Ən köhnədən sıralanır: ən uzun gözləyən işçi birinci cavab alır.</summary>
    public async Task<IReadOnlyList<FineAppeal>> ListUndecidedAsync(
        TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<FineAppeal>();
        var src = await RequireSourceAsync("növbə", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE fa.status::text IN ('PENDING', 'EXPIRED')
                                 AND (@t::uuid IS NULL OR fa.tenant_id = @t)
                               ORDER BY fa.created_at", session.Connection);
        AddTenant(cmd, tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    public async Task<IReadOnlyList<FineAppeal>> ListForEmployeeAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<FineAppeal>();
        var src = await RequireSourceAsync("işçi siyahısı", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE fa.employee_id = @emp
                                 AND (@t::uuid IS NULL OR fa.tenant_id = @t)
                               ORDER BY fa.created_at DESC", session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    /// <summary>
    /// <c>INSERT … ON CONFLICT (id) DO UPDATE</c> — YALNIZ qərar sahələri yenilənir.
    /// <c>reason</c>, <c>employee_id</c>, <c>created_at</c> UPDATE siyahısında YOXDUR:
    /// işçinin göndərdiyi mətn dəyişməzdir, onu yenilənə bilən etmək HR-a etirazın
    /// mətnini sonradan «düzəltmək» yolu açardı.
    /// </summary>
    public async Task SaveAsync(TenantScope tenantScope, FineAppeal appeal, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(appeal);
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, appeal.TenantId, "fine_appeal.save");

        var src = await RequireSourceAsync("yazı", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.fine_appeals
                (id, tenant_id, fine_id, employee_id, reason, status,
                 decided_by, decision_note, decided_at, new_amount, created_at, document_ref)
            VALUES
                (@id, @t, @fine, @emp, @reason, @status::kompasos.appeal_status,
                 @decidedBy, @note, @decidedAt, @newAmount, @createdAt, @doc)
            ON CONFLICT (id) DO UPDATE SET
                status        = EXCLUDED.status,
                decided_by    = EXCLUDED.decided_by,
                decision_note = EXCLUDED.decision_note,
                decided_at    = EXCLUDED.decided_at,
                new_amount    = EXCLUDED.new_amount,
                document_ref  = EXCLUDED.document_ref", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = appeal.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = appeal.TenantId;
        cmd.Parameters.Add("@fine", NpgsqlDbType.Uuid).Value = appeal.FineId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = appeal.EmployeeId;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = appeal.Reason;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(appeal.Status);
        cmd.Parameters.Add("@decidedBy", NpgsqlDbType.Uuid).Value = (object?)appeal.DecidedBy ?? DBNull.Value;
        cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = (object?)appeal.DecisionNote ?? DBNull.Value;
        cmd.Parameters.Add("@decidedAt", NpgsqlDbType.TimestampTz).Value = (object?)appeal.DecidedAt ?? DBNull.Value;
        cmd.Parameters.Add("@newAmount", NpgsqlDbType.Numeric).Value =
            appeal.NewAmount is Money m ? m.Amount : (object)DBNull.Value;
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = appeal.CreatedAt;
        cmd.Parameters.Add("@doc", NpgsqlDbType.Text).Value = (object?)appeal.DocumentReference ?? DBNull.Value;

        try
        {
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            // `fine_appeals_fine_id_key` — bu cəriməyə artıq etiraz var. Xam DB istisnası
            // istifadəçiyə çıxmır: use case-in mesajı ilə eyni dildə izah verilir.
            _log.LogWarning(ex, "FINE_APPEAL_DUPLICATE fine={Fine}", appeal.FineId);
            throw new InvalidOperationException(
                "Bu cəriməyə artıq etiraz göndərilib — ikinci etiraz qəbul edilmir.", ex);
        }
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static FineAppeal Read(NpgsqlDataReader r) =>
        FineAppeal.Reconstitute(
            appealId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            fineId: r.GetGuid(2),
            employeeId: r.GetGuid(3),
            reason: r.GetString(4),
            createdAt: r.GetFieldValue<DateTimeOffset>(10).ToUniversalTime(),
            status: StatusFromDb(r.GetString(5)),
            decidedBy: r.IsDBNull(6) ? null : r.GetGuid(6),
            decisionNote: r.IsDBNull(7) ? null : r.GetString(7),
            decidedAt: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8).ToUniversalTime(),
            newAmount: r.IsDBNull(9) ? null : new Money(r.GetDecimal(9)),
            documentReference: r.IsDBNull(11) ? null : r.GetString(11));

    private static string StatusToDb(AppealStatus s) => s switch
    {
        AppealStatus.Pending => "PENDING",
        AppealStatus.Approved => "APPROVED",
        AppealStatus.Rejected => "REJECTED",
        AppealStatus.Expired => "EXPIRED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum etiraz statusu."),
    };

    private static AppealStatus StatusFromDb(string s) => s switch
    {
        "PENDING" => AppealStatus.Pending,
        "APPROVED" => AppealStatus.Approved,
        "REJECTED" => AppealStatus.Rejected,
        "EXPIRED" => AppealStatus.Expired,
        // Naməlum dəyəri «Pending»ə map etmək cavabı verilmiş etirazı yenidən növbəyə
        // salardı; fail-loud daha təhlükəsizdir.
        _ => throw new InvalidOperationException($"Naməlum `appeal_status` dəyəri: {s}"),
    };
}
