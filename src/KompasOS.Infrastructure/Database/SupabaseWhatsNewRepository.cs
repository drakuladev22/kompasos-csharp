using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.WhatsNew;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.WhatsNew;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// #61 — <see cref="IWhatsNewRepository"/>-nin Postgres implementasiyası.
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> portun heç bir implementasiyası yox idi.
/// <c>WhatsNewUseCase</c> tam yazılmışdı, <c>whats_new_entries</c> cədvəli canlı sxemdə vardı,
/// <c>can_publish_whats_new</c> / <c>can_view_whats_new</c> bayraqları kataloqda idi — lakin
/// nə anbar, nə DI qeydiyyatı, nə də ekran mövcud idi. Yəni Root versiya qeydi yaza bilmirdi
/// və heç kim onu görmürdü.
/// </para>
///
/// <para>
/// <b>Sxem əlavələri 006 miqrasiyasındadır:</b> aqreqatın tələb etdiyi <c>target_roles</c>
/// sütunu və <c>whats_new_dismissals</c> cədvəli canlı bazada YOX idi.
/// <b>Cədvəl yoxdursa anbar SÜKUTLA boş qaytarmır</b> — açıq
/// <see cref="NotSupportedException"/> atır, çünki boş nəticə «qeyd yoxdur» kimi oxunardı və
/// operator miqrasiyanın tətbiq edilmədiyini heç vaxt bilməzdi.
/// </para>
///
/// <para>
/// <b>Rollar <c>text[]</c> kimi saxlanılır:</b> enum-un rəqəm dəyəri yazılsaydı,
/// <see cref="SystemRole"/>-a yeni rol əlavə edəndə köhnə sətirlər səssizcə BAŞQA rola
/// sürüşərdi. Ad ilə saxlama bu sürüşməni struktur olaraq imkansız edir; tanınmayan ad isə
/// oxuma zamanı ATILIR (siyahı açılmalıdır, bir səhv ad bütün qeydi gizlətməməlidir).
/// </para>
/// </summary>
public sealed class SupabaseWhatsNewRepository : TenantScopedRepositoryBase, IWhatsNewRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseWhatsNewRepository> _log;

    public SupabaseWhatsNewRepository(IConfigManager config, ILogger<SupabaseWhatsNewRepository> log)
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

    internal const string EntryColumns =
        @"SELECT e.id, e.tenant_id, e.created_by, e.version_label, e.title_az, e.body_az,
                 e.target_roles, e.created_at, e.is_active
            FROM kompasos.whats_new_entries e";

    /// <summary>
    /// <c>version_label</c>, <c>created_by</c> və <c>created_at</c> <b>ON CONFLICT-də
    /// YENİLƏNMİR</b>: nəşrin «kim, nə vaxt, hansı versiya» faktı dəyişməzdir. Yalnız mətn,
    /// hədəf və aktivlik yenilənə bilər (Root mətni düzəldə və qeydi arxivləşdirə bilər).
    /// </summary>
    internal const string SaveEntrySql =
        @"INSERT INTO kompasos.whats_new_entries
              (id, tenant_id, created_by, version_label, title_az, body_az,
               target_roles, created_at, is_active)
          VALUES (@id, @tenantId, @createdBy, @versionLabel, @titleAz, @bodyAz,
                  @targetRoles, @createdAt, @isActive)
          ON CONFLICT (id) DO UPDATE SET
              title_az     = EXCLUDED.title_az,
              body_az      = EXCLUDED.body_az,
              target_roles = EXCLUDED.target_roles,
              is_active    = EXCLUDED.is_active";

    // ─────────────────────────── oxu ───────────────────────────

    public async Task<WhatsNewEntry?> GetByIdAsync(
        Guid tenantId, Guid entryId, CancellationToken cancellationToken = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            EntryColumns + " WHERE e.id = @id AND (@t::uuid IS NULL OR e.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entryId;
        AddTenant(cmd, scope);

        try
        {
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadEntry(r) : null;
        }
        catch (PostgresException ex) when (IsMissingSchema(ex))
        {
            throw MissingSchema(ex);
        }
    }

    public async Task<IReadOnlyList<WhatsNewEntry>> ListActiveAsync(
        Guid tenantId, CancellationToken cancellationToken = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // Boş nəticə SƏSSİZ deyil — istifadəçi «qeyd yoxdur» görəndə səbəbin
            // konfiqurasiya olduğunu jurnaldan tapa bilməlidir.
            _log.LogWarning("WHATS_NEW_LIST_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<WhatsNewEntry>();
        }

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            EntryColumns +
            @" WHERE e.is_active
                 AND (@t::uuid IS NULL OR e.tenant_id = @t)
               ORDER BY e.created_at DESC",
            session.Connection);
        AddTenant(cmd, scope);

        var rows = new List<WhatsNewEntry>();
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(ReadEntry(r));
        }
        catch (PostgresException ex) when (IsMissingSchema(ex))
        {
            throw MissingSchema(ex);
        }

        return rows;
    }

    public async Task<IReadOnlySet<Guid>> GetDismissedEntryIdsAsync(
        Guid tenantId, Guid employeeId, CancellationToken cancellationToken = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return new HashSet<Guid>();

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT entry_id
                FROM kompasos.whats_new_dismissals
               WHERE employee_id = @e AND (@t::uuid IS NULL OR tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);

        var ids = new HashSet<Guid>();
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false)) ids.Add(r.GetGuid(0));
        }
        catch (PostgresException ex) when (IsMissingSchema(ex))
        {
            throw MissingSchema(ex);
        }

        return ids;
    }

    // ─────────────────────────── yazı ───────────────────────────

    public async Task SaveAsync(WhatsNewEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));

        var scope = Wave3ScopeHelper.ToScope(entry.TenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — versiya qeydi yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SaveEntrySql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entry.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = entry.TenantId;
        cmd.Parameters.Add("@createdBy", NpgsqlDbType.Uuid).Value = entry.PublishedBy;
        cmd.Parameters.Add("@versionLabel", NpgsqlDbType.Text).Value = entry.VersionLabel;
        cmd.Parameters.Add("@titleAz", NpgsqlDbType.Text).Value = entry.TitleAz;
        cmd.Parameters.Add("@bodyAz", NpgsqlDbType.Text).Value = entry.BodyAz;
        cmd.Parameters.Add("@targetRoles", NpgsqlDbType.Array | NpgsqlDbType.Text).Value =
            entry.TargetRoles.Select(r => r.ToString()).ToArray();
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = entry.PublishedAt;
        cmd.Parameters.Add("@isActive", NpgsqlDbType.Boolean).Value = entry.IsActive;

        try
        {
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (IsMissingSchema(ex))
        {
            throw MissingSchema(ex);
        }
    }

    /// <summary>
    /// Rədd sətri idempotentdir (<c>ON CONFLICT DO NOTHING</c>): işçi eyni qeydi iki dəfə
    /// bağlasa ikinci cəhd xəta verməməlidir — bu, istifadəçi üçün heç bir məna daşımayan
    /// uğursuzluq olardı.
    /// </summary>
    public async Task SaveDismissalAsync(
        Guid tenantId, Guid entryId, Guid employeeId, DateTimeOffset dismissedAt,
        CancellationToken cancellationToken = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — rədd sətri yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.whats_new_dismissals (tenant_id, entry_id, employee_id, dismissed_at)
              VALUES (@tenantId, @entryId, @employeeId, @dismissedAt)
              ON CONFLICT (tenant_id, entry_id, employee_id) DO NOTHING",
            session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@entryId", NpgsqlDbType.Uuid).Value = entryId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@dismissedAt", NpgsqlDbType.TimestampTz).Value = dismissedAt;

        try
        {
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (IsMissingSchema(ex))
        {
            throw MissingSchema(ex);
        }
    }

    // ─────────────────────────── xəritələmə ───────────────────────────

    /// <summary><c>42P01</c> = cədvəl yoxdur, <c>42703</c> = sütun yoxdur.</summary>
    private static bool IsMissingSchema(PostgresException ex) =>
        ex.SqlState is "42P01" or "42703";

    private static NotSupportedException MissingSchema(PostgresException inner) =>
        new("«Nə Yeni?» sxemi tətbiq olunmayıb — `installer/migrations/006-whats-new-targeting.sql` " +
            "icra edilməlidir.", inner);

    private static WhatsNewEntry ReadEntry(NpgsqlDataReader r) => new(
        entryId: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        publishedBy: r.GetGuid(2),
        versionLabel: r.GetString(3),
        titleAz: r.GetString(4),
        bodyAz: r.GetString(5),
        targetRoles: ParseRoles(r.IsDBNull(6) ? Array.Empty<string>() : r.GetFieldValue<string[]>(6)),
        // Aqreqat UTC tələb edir; Npgsql `timestamptz`-i lokal ofsetlə qaytara bilər.
        publishedAt: r.GetFieldValue<DateTimeOffset>(7).ToUniversalTime(),
        isActive: !r.IsDBNull(8) && r.GetBoolean(8));

    /// <summary>
    /// Tanınmayan rol adı ATILIR, istisna atmır: <see cref="SystemRole"/> daralsa (rol
    /// silinsə) köhnə qeyd bütövlükdə oxunmaz olardı və jurnal boş görünərdi. Atılan ad
    /// «hədəf yoxdur» halına gətirib çıxara bilər — bu, qeydin DAHA GENİŞ görünməsi
    /// deməkdir, gizlənməsi yox (fail-open QƏSDƏNdir: dəyişiklik jurnalı sirr deyil).
    /// </summary>
    internal static IReadOnlyCollection<SystemRole> ParseRoles(string[] raw)
    {
        var roles = new List<SystemRole>(raw.Length);
        foreach (var name in raw)
        {
            if (Enum.TryParse<SystemRole>(name, ignoreCase: true, out var role)) roles.Add(role);
        }
        return roles;
    }
}
