using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Notifications;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Notifications;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// #31 — <c>kompasos.smtp_config</c> portu (miqrasiya 007).
///
/// <para>
/// <b>Bir sinif, İKİ port:</b> <see cref="ISmtpSettingsSource"/> ekran üçündür (parol
/// QAYTARMIR), <see cref="ISmtpCredentialsSource"/> isə göndərici üçün (parolu deşifrə
/// edir). Eyni sətri iki dəfə oxumaq əvəzinə tək anbar hər iki suala cavab verir; sirrin
/// hansı yolla çıxdığı isə İMZA ilə ayrılıb, şərtlə yox.
/// </para>
///
/// <para>
/// <b>Cədvəl yoxdursa fail-loud:</b> sükutla «SMTP quraşdırılmayıb» demək operatoru
/// miqrasiyanın tətbiq edilmədiyindən xəbərsiz qoyardı — o, ekranda ayarı yazar, «yadda
/// saxlanıldı» görər və məktub yenə getməzdi. Çağıran tərəf (göndərici dekoratoru) bu
/// istisnanı BİR DƏFƏ loglayıb xatırlatma zəncirini davam etdirir.
/// </para>
/// </summary>
// Encrypt/Decrypt DPAPI ilə wrap olunmuş master açardan istifadə edir — Windows-only elan
// edirik ki, cross-platform çağırış xəbərdarlığı (CA1416) yaranmasın.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SupabaseSmtpConfigRepository
    : TenantScopedRepositoryBase, ISmtpSettingsSource, ISmtpCredentialsSource
{
    /// <summary>
    /// Ekran sorğusu — <b>şifrəli parol SEÇİLMİR</b>, yalnız «varmı» bayrağı. Sütunu
    /// seçib sonra atmaq eyni nəticəni verərdi, LAKİN sirr onda şəbəkədən keçər və
    /// sorğu jurnalında görünərdi.
    /// </summary>
    internal const string SelectSettingsSql = @"
        SELECT host, port, use_starttls, from_address, from_name, username,
               COALESCE(password_encrypted, '') <> '' AS password_configured,
               is_active, updated_by, updated_at
          FROM kompasos.smtp_config WHERE tenant_id = @t";

    /// <summary>Göndəriş sorğusu — parolun şifrəli formasını da gətirir.</summary>
    internal const string SelectCredentialsSql = @"
        SELECT host, port, use_starttls, from_address, from_name, username,
               password_encrypted, is_active
          FROM kompasos.smtp_config WHERE tenant_id = @t";

    /// <summary>
    /// <c>password_encrypted = COALESCE(EXCLUDED..., mövcud)</c>: <c>@pwd</c> NULL olanda
    /// MÖVCUD parol qorunur. Əks halda operator yalnız portu dəyişəndə parol sükutla
    /// silinər və göndəriş növbəti turda dayanardı.
    /// </summary>
    internal const string UpsertSql = @"
        INSERT INTO kompasos.smtp_config
            (tenant_id, host, port, use_starttls, from_address, from_name, username,
             password_encrypted, is_active, updated_by, updated_at)
        VALUES (@t, @host, @port, @tls, @from, @fromName, @user, @pwd, @active, @by, @at)
        ON CONFLICT (tenant_id) DO UPDATE SET
            host               = EXCLUDED.host,
            port               = EXCLUDED.port,
            use_starttls       = EXCLUDED.use_starttls,
            from_address       = EXCLUDED.from_address,
            from_name          = EXCLUDED.from_name,
            username           = EXCLUDED.username,
            password_encrypted = COALESCE(EXCLUDED.password_encrypted, kompasos.smtp_config.password_encrypted),
            is_active          = EXCLUDED.is_active,
            updated_by         = EXCLUDED.updated_by,
            updated_at         = EXCLUDED.updated_at";

    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseSmtpConfigRepository> _log;
    private bool? _tableExists;

    public SupabaseSmtpConfigRepository(
        IConfigManager config, SecretCipher cipher, ILogger<SupabaseSmtpConfigRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _cipher = cipher ?? throw new ArgumentNullException(nameof(cipher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    // ─────────────────────────── ekran portu ───────────────────────────

    public async Task<SmtpSettings?> GetAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        var tenantId = RequireTenant(tenantScope);
        var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false);
        if (session is null) return null;

        await using (session)
        {
            await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SelectSettingsSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

            return new SmtpSettings(
                TenantId: tenantId,
                Host: r.GetString(0),
                Port: r.GetInt32(1),
                UseStartTls: r.GetBoolean(2),
                FromAddress: r.GetString(3),
                FromName: r.IsDBNull(4) ? null : r.GetString(4),
                Username: r.IsDBNull(5) ? null : r.GetString(5),
                PasswordConfigured: !r.IsDBNull(6) && r.GetBoolean(6),
                IsActive: r.GetBoolean(7),
                UpdatedBy: r.IsDBNull(8) ? (Guid?)null : r.GetGuid(8),
                UpdatedAt: r.IsDBNull(9) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(9));
        }
    }

    public async Task SaveAsync(
        TenantScope tenantScope, SmtpSettings settings, string? newPassword,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        if (settings is null) throw new ArgumentNullException(nameof(settings));
        var tenantId = RequireTenant(tenantScope);
        AssertTenantMatch(tenantScope, settings.TenantId, "smtp_config.save");

        if (string.IsNullOrWhiteSpace(settings.Host))
            throw new InvalidOperationException("SMTP server ünvanı boş ola bilməz.");
        if (settings.Port is <= 0 or > 65535)
            throw new InvalidOperationException("SMTP portu 1–65535 aralığında olmalıdır.");
        if (string.IsNullOrWhiteSpace(settings.FromAddress))
            throw new InvalidOperationException("Göndərən e-poçt ünvanı boş ola bilməz.");

        var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false);
        if (session is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — SMTP ayarı yazıla bilmədi.");

        await using (session)
        {
            await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(UpsertSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            cmd.Parameters.Add("@host", NpgsqlDbType.Text).Value = settings.Host.Trim();
            cmd.Parameters.Add("@port", NpgsqlDbType.Integer).Value = settings.Port;
            cmd.Parameters.Add("@tls", NpgsqlDbType.Boolean).Value = settings.UseStartTls;
            cmd.Parameters.Add("@from", NpgsqlDbType.Text).Value = settings.FromAddress.Trim();
            cmd.Parameters.Add("@fromName", NpgsqlDbType.Text).Value =
                string.IsNullOrWhiteSpace(settings.FromName) ? DBNull.Value : settings.FromName.Trim();
            cmd.Parameters.Add("@user", NpgsqlDbType.Text).Value =
                string.IsNullOrWhiteSpace(settings.Username) ? DBNull.Value : settings.Username.Trim();

            // null = toxunma; boş sətir = parolu SİL (autentifikasiyasız relay).
            cmd.Parameters.Add("@pwd", NpgsqlDbType.Text).Value = newPassword switch
            {
                null => DBNull.Value,
                { Length: 0 } => (object)string.Empty,
                _ => _cipher.Encrypt(newPassword),
            };

            cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = settings.IsActive;
            cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = updatedBy;
            cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = atUtc.ToUniversalTime();
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Sirr YOX, yalnız fakt: kim, nə vaxt, hansı hosta yönləndirdi.
        _log.LogInformation(
            "SMTP_CONFIG_SAVED tenant={TenantId} host={Host} port={Port} active={Active} by={ActorId}",
            tenantId, settings.Host, settings.Port, settings.IsActive, updatedBy);
    }

    // ─────────────────────────── göndərici portu ───────────────────────────

    public async Task<SmtpSendCredentials?> GetSendCredentialsAsync(
        TenantScope tenantScope, CancellationToken ct = default)
    {
        var tenantId = RequireTenant(tenantScope);
        var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false);
        if (session is null) return null;

        await using (session)
        {
            await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SelectCredentialsSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

            string? password = null;
            if (!r.IsDBNull(6))
            {
                var enc = r.GetString(6);
                if (enc.Length > 0)
                {
                    try { password = _cipher.Decrypt(enc); }
                    catch (Exception ex)
                    {
                        // Açar rotasiyası və ya zədələnmiş sətir. Parolsuz DAVAM ETMİRİK:
                        // autentifikasiya tələb edən serverə parolsuz qoşulmaq «relay denied»
                        // verər və səbəb gizli qalardı.
                        _log.LogError(ex, "SMTP_PASSWORD_DECRYPT_FAILED tenant={TenantId}", tenantId);
                        throw new InvalidOperationException(
                            "SMTP parolu deşifrə edilmədi (master açar dəyişib?) — ayarı yenidən yazın.", ex);
                    }
                }
            }

            return new SmtpSendCredentials(
                Host: r.GetString(0),
                Port: r.GetInt32(1),
                UseStartTls: r.GetBoolean(2),
                FromAddress: r.GetString(3),
                FromName: r.IsDBNull(4) ? null : r.GetString(4),
                Username: r.IsDBNull(5) ? null : r.GetString(5),
                Password: password,
                IsActive: r.GetBoolean(7));
        }
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    /// <summary>
    /// SMTP quraşdırması PER-TENANT-dır: Root sessiyasında «hansı şirkətin poçtu» sualının
    /// cavabı yoxdur. Sükutla ilk sətri götürmək çox-kirayəçili serverdə BAŞQA şirkətin
    /// poçt hesabından məktub göndərərdi.
    /// </summary>
    private static Guid RequireTenant(TenantScope scope)
    {
        AssertTenantScope(scope);
        if (scope.IsRoot)
            throw new InvalidOperationException(
                "SMTP quraşdırması bir şirkətə aiddir — Root sessiyasında oxuna/yazıla bilməz.");
        return scope.TenantId;
    }

    private async Task<TenantScopedNpgsqlSession?> OpenAsync(TenantScope scope, CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema = 'kompasos' AND table_name = 'smtp_config')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;

        if (_tableExists == false)
            throw new NotSupportedException(
                "kompasos.smtp_config cədvəli canlı sxemdə mövcud deyil — e-poçt göndərişi "
                + "quraşdırıla bilməz. Miqrasiya 007-smtp-delivery.sql tətbiq edilməlidir "
                + "(CLAUDE.md §7).");
    }
}
