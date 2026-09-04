using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.ShiftHandoff;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC v2 Faza 5.3 — <see cref="IShiftHandoffNoteRepository"/> →
/// <c>kompasos.shift_handoff_notes</c>. Kiosk «Növbə təhvili qeydləri» kartının mənbəyi.
/// <para>
/// <b>Sorğu <c>idx_handoff_unacknowledged</c> qismən indeksinin DƏQİQ formasıdır</b>
/// (<c>tenant_id, store_id, created_at DESC</c> + <c>acknowledged_at IS NULL</c>) — şərtlərin
/// sırası və predikatı indekslə uyğunlaşdırılıb, əks halda mağazanın bütün tarixçəsi taranardı.
/// </para>
/// <para>
/// <b>Görünmə pəncərəsi (<c>SHIFT_HANDOFF_VISIBILITY_HOURS</c>) SQL-ə SALINMIR</b> — Root
/// parametridir və hər oxunuşda yenidən tətbiq olunmalıdır ki, hədd dəyişəndə köhnə qeydlər
/// dərhal yeni qaydaya tabe olsun. Süzgəci <see cref="ShiftHandoffNote.IsVisibleAt"/> tətbiq
/// edir (Python <c>ShiftHandoffUseCase.pending_for_employee</c> ilə eyni bölgü). SQL-ə
/// köçürülsəydi eyni qayda İKİ yerdə yaşayardı.
/// </para>
/// </summary>
public sealed class SupabaseShiftHandoffNoteRepository : TenantScopedRepositoryBase, IShiftHandoffNoteRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseShiftHandoffNoteRepository> _log;

    public SupabaseShiftHandoffNoteRepository(
        IConfigManager config, ILogger<SupabaseShiftHandoffNoteRepository> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    internal const string SelectColumns = @"
        SELECT n.id, n.tenant_id, n.store_id, n.author_employee_id, n.note,
               n.work_date, n.acknowledged_by, n.acknowledged_at, n.created_at
        FROM kompasos.shift_handoff_notes n";

    /// <summary>Kiosk «Növbə təhvili qeydləri» kartının sorğusu — forması testlə kilidlənir
    /// (tenant + mağaza süzgəci, yalnız qəbul edilməmişlər, parametrləşdirilmiş <c>LIMIT</c>).</summary>
    internal static readonly string ListOpenForStoreSql = SelectColumns + @"
        WHERE n.store_id = @store
          AND n.acknowledged_at IS NULL
          AND (@t::uuid IS NULL OR n.tenant_id = @t)
        ORDER BY n.created_at DESC
        LIMIT @limit";

    public async Task<IReadOnlyList<ShiftHandoffNote>> ListOpenForStoreAsync(
        TenantScope tenantScope, Guid storeId, int limit, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var list = new List<ShiftHandoffNote>();
        if (limit <= 0) return list;

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            // Boş siyahı «təhvil qeydi yoxdur» kimi oxunardı — halbuki qeyd tez-tez kassa
            // vəziyyəti barədə xəbərdarlıqdır. Kart istisnanı tutub səbəbi göstərir.
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — növbə təhvili qeydləri oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListOpenForStoreSql, session.Connection);
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = limit;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadNote(r));
        return list;
    }

    /// <summary>Tək qeyd — qəbul edilmişi də qaytarır (bax port başlığı).</summary>
    internal static readonly string GetByIdSql = SelectColumns + @"
        WHERE n.id = @id
          AND (@t::uuid IS NULL OR n.tenant_id = @t)";

    public async Task<ShiftHandoffNote?> GetByIdAsync(
        TenantScope tenantScope, Guid noteId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await RequireSourceAsync("növbə təhvili qeydi oxuna bilmədi", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(GetByIdSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = noteId;
        AddTenantParameter(cmd, tenantScope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadNote(r) : null;
    }

    /// <summary>
    /// YALNIZ INSERT — <c>ON CONFLICT DO UPDATE</c> QƏSDƏN YOXDUR: qəbul faktının üzərinə
    /// yazılması audit-kritik məlumatda last-write-wins olardı (CLAUDE.md).
    /// <para>
    /// <c>sync_status</c> sütunu SİYAHIDA YOXDUR — DB defoltu (<c>'SYNCED'</c>) tətbiq olunur;
    /// onu buradan yazmaq offline buferin sahəsinə girmək olardı.
    /// </para>
    /// </summary>
    internal const string InsertSql = @"
        INSERT INTO kompasos.shift_handoff_notes
            (id, tenant_id, store_id, author_employee_id, note, work_date, created_at)
        VALUES
            (@id, @t, @store, @author, @note, @workDate, @createdAt)";

    public async Task InsertAsync(ShiftHandoffNote note, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(note);
        var scope = TenantScope.Create(note.TenantId);
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("növbə təhvili qeydi yazıla bilmədi", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(InsertSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = note.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = note.TenantId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = note.StoreId;
        cmd.Parameters.Add("@author", NpgsqlDbType.Uuid).Value = note.AuthorEmployeeId;
        cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = note.Note;
        cmd.Parameters.Add("@workDate", NpgsqlDbType.Date).Value = note.WorkDate;
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = note.CreatedAt;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Şərti UPDATE — yarışın həqiqi qapağı.
    /// <list type="bullet">
    /// <item><c>acknowledged_at IS NULL</c> — ikinci qəbul birincinin üzərinə YAZMIR
    /// (audit-kritik sətirdə last-write-wins qadağandır).</item>
    /// <item><c>author_employee_id &lt;&gt; @emp</c> — «öz qeydini özü qəbul edə bilməz»
    /// qaydasının DB güzgüsü. Qayda aqreqatdadır; bu sətir onu DB tərəfində də bağlayır ki,
    /// portu birbaşa çağıran gələcək kod qaydanı yan keçə bilməsin.</item>
    /// </list>
    /// </summary>
    internal const string AcknowledgeSql = @"
        UPDATE kompasos.shift_handoff_notes
           SET acknowledged_by = @emp,
               acknowledged_at = @at
         WHERE id = @id
           AND acknowledged_at IS NULL
           AND author_employee_id <> @emp
           AND (@t::uuid IS NULL OR tenant_id = @t)";

    public async Task<bool> TryAcknowledgeAsync(
        TenantScope tenantScope, Guid noteId, Guid employeeId, DateTimeOffset acknowledgedAt,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await RequireSourceAsync("növbə təhvili qəbul edilə bilmədi", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(AcknowledgeSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = noteId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = acknowledgedAt;
        AddTenantParameter(cmd, tenantScope);

        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>Root scope-da tenant süzgəci <c>NULL</c>-la söndürülür (siyahı sorğusu ilə
    /// eyni davranış) — vendor cross-tenant baxışı üçün.</summary>
    private static void AddTenantParameter(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    /// <summary>Bağlantı yoxdursa AÇIQ istisna — sükutla «edildi» qaytarmaq təhvil zəncirini
    /// yalançı edərdi.</summary>
    private async Task<NpgsqlDataSource> RequireSourceAsync(string what, CancellationToken ct) =>
        await GetSourceAsync(ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"Postgres bağlantısı konfiqurasiya olunmayıb — {what}.");

    private static ShiftHandoffNote ReadNote(NpgsqlDataReader r) =>
        ShiftHandoffNote.Reconstitute(
            noteId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            storeId: r.GetGuid(2),
            authorEmployeeId: r.GetGuid(3),
            note: r.GetString(4),
            workDate: r.GetFieldValue<DateOnly>(5),
            createdAt: r.GetFieldValue<DateTimeOffset>(8).ToUniversalTime(),
            acknowledgedBy: r.IsDBNull(6) ? null : r.GetGuid(6),
            acknowledgedAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7).ToUniversalTime());
}
