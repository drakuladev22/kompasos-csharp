using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Offboarding;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// #26 — <see cref="IOffboardingChecklistRepository"/>-nin Postgres implementasiyası.
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> portun heç bir implementasiyası yox idi.
/// <c>OffboardingChecklistUseCase</c> tam yazılmışdı (bloklayıcı bəndlərin qapısı, hadisə
/// yayımı, audit) və hər iki cədvəl canlı sxemdə vardı — lakin nə anbar, nə DI qeydiyyatı,
/// nə də ekran mövcud idi. Yəni «işdən çıxan işçidən avadanlığı geri al, hesabı bağla»
/// prosesi proqramda ÜMUMİYYƏTLƏ izlənmirdi.
/// </para>
///
/// <para>
/// <b>Bəndlər AYRICA sorğu ilə oxunur, JOIN ilə YOX:</b> JOIN valideyn sətri bənd sayı
/// qədər təkrarlayardı. <see cref="ListOpenAsync"/> isə bəndləri HEÇ oxumur — siyahı ekranı
/// yalnız «neçə bənd, neçəsi bloklayıcı» sayğacını göstərir və o, alt-sorğu ilə gəlir.
/// </para>
///
/// <para>
/// <b>Kateqoriya DB-də <c>text</c>-dir:</b> enum-un rəqəm dəyəri yazılsaydı,
/// <see cref="ChecklistItemCategory"/> genişlənəndə köhnə sətirlər səssizcə BAŞQA
/// kateqoriyaya sürüşərdi. Naməlum ad oxunuşda AÇIQ istisna atır — sxem sürüşməsi
/// dərhal görünməlidir.
/// </para>
/// </summary>
public sealed class SupabaseOffboardingChecklistRepository
    : TenantScopedRepositoryBase, IOffboardingChecklistRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseOffboardingChecklistRepository> _log;

    public SupabaseOffboardingChecklistRepository(
        IConfigManager config, ILogger<SupabaseOffboardingChecklistRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct) =>
        await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    // ─────────────────────────── SQL ───────────────────────────

    internal const string ChecklistColumns =
        @"SELECT c.id, c.tenant_id, c.employee_id, c.initiated_by, c.status,
                 c.completed_by, c.completed_at, c.created_at, c.updated_at
            FROM kompasos.employee_offboarding_checklists c";

    internal const string ItemColumns =
        @"SELECT i.id, i.tenant_id, i.checklist_id, i.position_no, i.category, i.item_text,
                 i.passed, i.is_blocking, i.notes, i.created_at, i.updated_at
            FROM kompasos.employee_offboarding_checklist_items i";

    /// <summary>
    /// <c>employee_id</c>, <c>initiated_by</c> və <c>created_at</c> <b>ON CONFLICT-də
    /// YENİLƏNMİR</b>: onlar prosesin başlanğıc faktlarıdır — «kim, kimə, nə vaxt başladı»
    /// sualı audit-kritikdir.
    /// </summary>
    internal const string SaveChecklistSql =
        @"INSERT INTO kompasos.employee_offboarding_checklists
              (id, tenant_id, employee_id, initiated_by, status, completed_by, completed_at,
               created_at, updated_at)
          VALUES (@id, @tenantId, @employeeId, @initiatedBy, @status, @completedBy, @completedAt,
                  @createdAt, @updatedAt)
          ON CONFLICT (id) DO UPDATE SET
              status       = EXCLUDED.status,
              completed_by = EXCLUDED.completed_by,
              completed_at = EXCLUDED.completed_at,
              updated_at   = EXCLUDED.updated_at";

    /// <summary><c>item_text</c>/<c>is_blocking</c> şablonun faktıdır — yenilənmir.</summary>
    internal const string SaveItemSql =
        @"INSERT INTO kompasos.employee_offboarding_checklist_items
              (id, tenant_id, checklist_id, position_no, category, item_text, passed,
               is_blocking, notes, created_at, updated_at)
          VALUES (@id, @tenantId, @checklistId, @positionNo, @category, @itemText, @passed,
                  @isBlocking, @notes, @createdAt, @updatedAt)
          ON CONFLICT (id) DO UPDATE SET
              passed     = EXCLUDED.passed,
              notes      = EXCLUDED.notes,
              updated_at = EXCLUDED.updated_at";

    // ─────────────────────────── oxu ───────────────────────────

    public Task<EmployeeOffboardingChecklist?> GetByIdAsync(
        Guid tenantId, Guid checklistId, CancellationToken ct = default) =>
        LoadOneAsync(tenantId, " WHERE c.id = @id AND (@t::uuid IS NULL OR c.tenant_id = @t)",
            cmd => cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = checklistId, ct);

    /// <summary>AÇIQ = <c>IN_PROGRESS</c>. Tamamlanmış checklist «açıq» deyil.</summary>
    public Task<EmployeeOffboardingChecklist?> FindOpenForEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        LoadOneAsync(tenantId,
            @" WHERE c.employee_id = @e AND c.status = 'IN_PROGRESS'
                 AND (@t::uuid IS NULL OR c.tenant_id = @t)
               ORDER BY c.created_at DESC
               LIMIT 1",
            cmd => cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId, ct);

    /// <summary>
    /// #26 — ekran siyahısı. Bəndlər OXUNMUR; yalnız sayğaclar (bax sinif başlığı).
    /// </summary>
    public async Task<IReadOnlyList<OffboardingSummary>> ListOpenAsync(
        Guid tenantId, bool includeCompleted = false, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("OFFBOARDING_LIST_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<OffboardingSummary>();
        }

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            // Ad BURADA həll olunur: `employees` ilə LEFT JOIN `is_active`-ə BAXMIR.
            // Ekran adı əvvəl `ListActiveAsync`-dən götürürdü və deaktiv işçi — yəni
            // offboarding-in bütün subyektləri — adsız qalırdı.
            @"SELECT c.id, c.employee_id,
                     COALESCE(NULLIF(TRIM(CONCAT_WS(' ', e.first_name, e.last_name)), ''), '—'),
                     c.status, c.created_at, c.completed_at,
                     (SELECT count(*) FROM kompasos.employee_offboarding_checklist_items i
                       WHERE i.checklist_id = c.id),
                     (SELECT count(*) FROM kompasos.employee_offboarding_checklist_items i
                       WHERE i.checklist_id = c.id AND i.passed IS NULL),
                     (SELECT count(*) FROM kompasos.employee_offboarding_checklist_items i
                       WHERE i.checklist_id = c.id AND i.is_blocking AND i.passed IS DISTINCT FROM true)
                FROM kompasos.employee_offboarding_checklists c
                LEFT JOIN kompasos.employees e ON e.id = c.employee_id
               WHERE (@t::uuid IS NULL OR c.tenant_id = @t)
                 AND (@all = true OR c.status = 'IN_PROGRESS')
               ORDER BY c.created_at DESC", session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@all", NpgsqlDbType.Boolean).Value = includeCompleted;

        var rows = new List<OffboardingSummary>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new OffboardingSummary(
                ChecklistId: r.GetGuid(0),
                EmployeeId: r.GetGuid(1),
                EmployeeName: r.GetString(2),
                Status: StatusFromDb(r.GetString(3)),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(4).ToUniversalTime(),
                CompletedAt: r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5).ToUniversalTime(),
                TotalItems: (int)r.GetInt64(6),
                UnansweredItems: (int)r.GetInt64(7),
                OpenBlockingItems: (int)r.GetInt64(8)));
        }

        return rows;
    }

    /// <summary>
    /// Deaktiv edilmiş, lakin checklist-i OLMAYAN işçilər.
    ///
    /// <para>
    /// <c>NOT EXISTS</c> hər hansı statusda checklist-i olanı kənarlaşdırır — tamamlanmışı
    /// da. Yalnız açıq olanları süzsəydik, tamamlanmış proses siyahıda yenidən peyda olar
    /// və HR ikinci dəfə başlatmağa çalışardı (use-case bunu rədd edərdi, lakin səbəbi
    /// ekranda görünməzdi).
    /// </para>
    ///
    /// <para>
    /// Anonimləşdirilmiş sətirlər (<c>data_anonymized_at</c>) siyahıya düşmür: onların adı
    /// onsuz da silinib və proses geriyə dönməz şəkildə bağlanıb.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<OffboardingCandidate>> ListAwaitingOffboardingAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            // Fail-loud: boş siyahı «hamısının prosesi başlayıb» kimi oxunardı.
            throw new InvalidOperationException(
                "Postgres bağlantısı yoxdur — işdən çıxmış işçilər siyahısı oxuna bilmir.");
        }

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT e.id,
                     COALESCE(NULLIF(TRIM(CONCAT_WS(' ', e.first_name, e.last_name)), ''), '—'),
                     e.deactivated_at
                FROM kompasos.employees e
               WHERE (@t::uuid IS NULL OR e.tenant_id = @t)
                 AND e.is_active = FALSE
                 AND e.data_anonymized_at IS NULL
                 AND NOT EXISTS (
                       SELECT 1 FROM kompasos.employee_offboarding_checklists c
                        WHERE c.employee_id = e.id
                          AND (@t::uuid IS NULL OR c.tenant_id = @t))
               ORDER BY e.deactivated_at NULLS LAST", session.Connection);
        AddTenant(cmd, scope);

        var rows = new List<OffboardingCandidate>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new OffboardingCandidate(
                EmployeeId: r.GetGuid(0),
                FullName: r.GetString(1),
                DeactivatedAt: r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2).ToUniversalTime()));
        }

        _log.LogInformation("OFFBOARDING_AWAITING tenant={Tenant} rows={Rows}", tenantId, rows.Count);
        return rows;
    }

    private async Task<EmployeeOffboardingChecklist?> LoadOneAsync(
        Guid tenantId, string whereClause, Action<NpgsqlCommand> bind, CancellationToken ct)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        ChecklistRow? row = null;
        await using (var cmd = new NpgsqlCommand(ChecklistColumns + whereClause, session.Connection))
        {
            bind(cmd);
            AddTenant(cmd, scope);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false)) row = ReadChecklist(r);
        }

        if (row is null) return null;

        var items = new List<OffboardingChecklistItem>();
        await using (var cmd = new NpgsqlCommand(
            ItemColumns + " WHERE i.checklist_id = @c AND (@t::uuid IS NULL OR i.tenant_id = @t)" +
            " ORDER BY i.position_no", session.Connection))
        {
            cmd.Parameters.Add("@c", NpgsqlDbType.Uuid).Value = row.Id;
            AddTenant(cmd, scope);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) items.Add(ReadItem(r));
        }

        return row.ToAggregate(items);
    }

    // ─────────────────────────── yazı ───────────────────────────

    public async Task SaveAsync(EmployeeOffboardingChecklist checklist, CancellationToken ct = default)
    {
        if (checklist is null) throw new ArgumentNullException(nameof(checklist));

        var scope = Wave3ScopeHelper.ToScope(checklist.TenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — checklist yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // Valideyn və bəndlər BİR tranzaksiyada: yarımçıq yazılmış checklist «bloklayıcı bənd
        // yoxdur» görüntüsü verərdi və tamamlama qapısı boşa çıxardı.
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(SaveChecklistSql, session.Connection, tx))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = checklist.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = checklist.TenantId;
            cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = checklist.EmployeeId;
            cmd.Parameters.Add("@initiatedBy", NpgsqlDbType.Uuid).Value = checklist.InitiatedBy;
            cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(checklist.Status);
            cmd.Parameters.Add("@completedBy", NpgsqlDbType.Uuid).Value = (object?)checklist.CompletedBy ?? DBNull.Value;
            cmd.Parameters.Add("@completedAt", NpgsqlDbType.TimestampTz).Value = (object?)checklist.CompletedAt ?? DBNull.Value;
            cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = checklist.CreatedAt;
            cmd.Parameters.Add("@updatedAt", NpgsqlDbType.TimestampTz).Value = checklist.UpdatedAt;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var item in checklist.Items)
        {
            await using var cmd = new NpgsqlCommand(SaveItemSql, session.Connection, tx);
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = item.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = item.TenantId;
            cmd.Parameters.Add("@checklistId", NpgsqlDbType.Uuid).Value = item.ChecklistId;
            cmd.Parameters.Add("@positionNo", NpgsqlDbType.Smallint).Value = (short)item.PositionNo;
            cmd.Parameters.Add("@category", NpgsqlDbType.Text).Value = CategoryToDb(item.Category);
            cmd.Parameters.Add("@itemText", NpgsqlDbType.Text).Value = item.ItemText;
            cmd.Parameters.Add("@passed", NpgsqlDbType.Boolean).Value = (object?)item.Passed ?? DBNull.Value;
            cmd.Parameters.Add("@isBlocking", NpgsqlDbType.Boolean).Value = item.IsBlocking;
            cmd.Parameters.Add("@notes", NpgsqlDbType.Text).Value = (object?)item.Notes ?? DBNull.Value;
            cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = item.CreatedAt;
            cmd.Parameters.Add("@updatedAt", NpgsqlDbType.TimestampTz).Value = item.UpdatedAt;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    // ─────────────────────────── xəritələmə ───────────────────────────

    internal static string StatusToDb(OffboardingStatus s) => s switch
    {
        OffboardingStatus.InProgress => "IN_PROGRESS",
        OffboardingStatus.Completed => "COMPLETED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum offboarding statusu."),
    };

    /// <summary>Naməlum dəyər SÜKUTLA <c>InProgress</c>-ə çevrilmir — bağlanmış proses
    /// yenidən «açıq» görünərdi və HR onu təkrar işləməyə başlayardı.</summary>
    internal static OffboardingStatus StatusFromDb(string raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "IN_PROGRESS" => OffboardingStatus.InProgress,
        "COMPLETED" => OffboardingStatus.Completed,
        _ => throw new InvalidOperationException(
            $"`employee_offboarding_checklists.status` üçün naməlum dəyər: '{raw}'."),
    };

    internal static string CategoryToDb(ChecklistItemCategory c) => c switch
    {
        ChecklistItemCategory.Equipment => "EQUIPMENT",
        ChecklistItemCategory.Settlement => "SETTLEMENT",
        ChecklistItemCategory.ExitInterview => "EXIT_INTERVIEW",
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "Naməlum checklist kateqoriyası."),
    };

    internal static ChecklistItemCategory CategoryFromDb(string raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "EQUIPMENT" => ChecklistItemCategory.Equipment,
        "SETTLEMENT" => ChecklistItemCategory.Settlement,
        "EXIT_INTERVIEW" => ChecklistItemCategory.ExitInterview,
        _ => throw new InvalidOperationException(
            $"`employee_offboarding_checklist_items.category` üçün naməlum dəyər: '{raw}'."),
    };

    private static ChecklistRow ReadChecklist(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        TenantId: r.GetGuid(1),
        EmployeeId: r.GetGuid(2),
        InitiatedBy: r.GetGuid(3),
        Status: StatusFromDb(r.GetString(4)),
        CompletedBy: r.IsDBNull(5) ? null : r.GetGuid(5),
        CompletedAt: r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(7),
        UpdatedAt: r.GetFieldValue<DateTimeOffset>(8));

    private static OffboardingChecklistItem ReadItem(NpgsqlDataReader r) => new(
        itemId: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        checklistId: r.GetGuid(2),
        positionNo: r.GetInt16(3),
        category: CategoryFromDb(r.GetString(4)),
        itemText: r.GetString(5),
        // Aqreqat UTC tələb edir; Npgsql `timestamptz`-i lokal ofsetlə qaytara bilər.
        createdAt: r.GetFieldValue<DateTimeOffset>(9).ToUniversalTime(),
        updatedAt: r.GetFieldValue<DateTimeOffset>(10).ToUniversalTime(),
        passed: r.IsDBNull(6) ? null : r.GetBoolean(6),
        isBlocking: !r.IsDBNull(7) && r.GetBoolean(7),
        notes: r.IsDBNull(8) ? null : r.GetString(8));

    /// <summary>Xam valideyn sətri — bəndlər ayrıca sorğudan gəldiyi üçün aqreqat sonra qurulur.</summary>
    private sealed record ChecklistRow(
        Guid Id, Guid TenantId, Guid EmployeeId, Guid InitiatedBy, OffboardingStatus Status,
        Guid? CompletedBy, DateTimeOffset? CompletedAt,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
    {
        public EmployeeOffboardingChecklist ToAggregate(IReadOnlyList<OffboardingChecklistItem> items) => new(
            checklistId: Id, tenantId: TenantId, employeeId: EmployeeId, initiatedBy: InitiatedBy,
            createdAt: CreatedAt.ToUniversalTime(), updatedAt: UpdatedAt.ToUniversalTime(),
            items: items, status: Status,
            completedBy: CompletedBy, completedAt: CompletedAt?.ToUniversalTime());
    }
}
