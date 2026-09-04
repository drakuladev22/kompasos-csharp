using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 6 — <see cref="IDeviceStore"/> → <c>kompasos.registered_devices</c>.
/// <para>
/// <b>DB statusu <c>'ACTIVE'</c>-dir, <c>'APPROVED'</c> DEYİL:</b>
/// <see cref="InMemoryDeviceStore"/> RAM-da <c>"APPROVED"</c> sətri işlədirdi, amma canlı sxem
/// (və <c>RegisteredDevice</c>/<see cref="Core.Domain.Devices.DeviceStatus"/> domeni)
/// <c>PENDING_APPROVAL → ACTIVE → BLOCKED</c> ardıcıllığındadır. Burada DB dəyəri əsasdır —
/// <c>'APPROVED'</c> yazsaydıq, DB CHECK-i (<c>status &lt;&gt; 'ACTIVE' OR store_id IS NOT NULL</c>)
/// heç vaxt işə düşməzdi və lisenziya sayğacı HƏMİŞƏ sıfır qaytarardı.
/// </para>
/// <para>
/// <b>Tenant mənbəyi <c>kompasos.config</c>-dur:</b> <see cref="IDeviceStore"/> imzasında tenant
/// parametri yoxdur, <c>registered_devices.tenant_id</c> isə <c>NOT NULL</c>-dur — dəyər
/// <see cref="KompasConfig.TenantId"/>-dən (Python <c>ApplicationContext.tenant_id</c>
/// ekvivalenti) oxunur. Konfiqurasiyada tenant yoxdursa YAZMA əməliyyatı açıq istisna ilə dayanır.
/// </para>
/// </summary>
public sealed class SupabaseDeviceStore : TenantScopedRepositoryBase, IDeviceStore
{
    /// <summary>Python <c>SHORT_CODE_ALPHABET</c> ilə HƏRFƏN eyni: oxunuşda qarışan
    /// simvollar (0/O, 1/I/L, 2/Z, 5/S, 8/B) QƏSDƏN yoxdur — kod telefonla söylənilir.</summary>
    private const string ShortCodeAlphabet = "34679ACDEFGHJKMNPQRTUVWXY";
    private const int ShortCodeLength = 6;
    /// <summary><c>(tenant_id, short_code)</c> unikal indeksinə toqquşma halında cəhd sayı —
    /// Python <c>_unique_short_code</c> ilə eyni «yenidən yarat» naxışı.</summary>
    private const int ShortCodeAttempts = 5;

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseDeviceStore> _log;

    public SupabaseDeviceStore(IConfigManager config, ILogger<SupabaseDeviceStore> log)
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

    private async Task<Guid?> GetConfiguredTenantAsync(CancellationToken ct)
    {
        var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
        return cfg?.TenantId;
    }

    /// <summary>
    /// Lisenziya sayğacı — YALNIZ <c>ACTIVE</c> sətirlər (təsdiq gözləyən cihaz limiti
    /// tükəndirən hücum səthi olardı, bax <c>RegisteredDevice.CountsTowardLicense</c>).
    /// <para>
    /// Konfiqurasiyada tenant yoxdursa süzgəc TƏTBİQ EDİLMİR və nəticə BÜTÜN tenant-ların
    /// cəmidir. Bu, bilərəkdən seçilmiş fail-closed istiqamətdir: ARTIQ saymaq qeydiyyatı
    /// dayandırır (təhlükəsiz), AZ saymaq isə lisenziya limitini keçirərdi.
    /// </para>
    /// </summary>
    public async Task<int> CountActiveAsync(CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return 0;   // oxu yolu — DSN yoxdursa sıfır normaldır.

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false);
        if (tenantId is null)
            _log.LogWarning("DEVICE_COUNT_NO_TENANT — kompasos.config-də TenantId yoxdur, " +
                            "sayğac bütün tenant-ları toplayır (fail-closed).");

        var scope = tenantId is Guid t ? TenantScope.Create(t) : TenantScope.Root;
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT count(*)
              FROM kompasos.registered_devices
             WHERE status = 'ACTIVE'
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;

        var count = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(count ?? 0);
    }

    /// <summary>
    /// Yeni cihazı <c>PENDING_APPROVAL</c> ilə yazır. <c>short_code</c> burada yaradılır,
    /// çünki port onu qəbul etmir — toqquşma halında (unikal indeks pozuntusu, SqlState 23505)
    /// yeni kod ilə təkrar cəhd edilir. <c>hardware_fingerprint</c> = port-un ötürdüyü
    /// <c>deviceUuid</c> (config-dəki cihaz kimliyi).
    /// </summary>
    public async Task<Guid> CreatePendingAsync(
        string deviceUuid, string deviceName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceUuid))
            throw new ArgumentException("Cihaz kimliyi boş ola bilməz.", nameof(deviceUuid));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — cihaz qeydiyyatı yazıla bilmədi.");

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "kompasos.config-də TenantId yoxdur — cihaz hansı tenant-a yazılacağı məlum deyil " +
                "(registered_devices.tenant_id NOT NULL). Quraşdırma sihirbazı tamamlanmalıdır.");

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var cmd = new NpgsqlCommand(@"
                    INSERT INTO kompasos.registered_devices
                        (id, tenant_id, hardware_fingerprint, short_code, device_name,
                         status, registered_at, updated_at)
                    VALUES
                        (gen_random_uuid(), @t, @fp, @code, @name,
                         'PENDING_APPROVAL', now(), now())
                    RETURNING id", session.Connection);
                cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
                cmd.Parameters.Add("@fp", NpgsqlDbType.Text).Value = deviceUuid;
                cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = GenerateShortCode();
                cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = deviceName ?? string.Empty;

                var id = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return (Guid)id!;
            }
            catch (PostgresException ex) when (ex.SqlState == "23505" && attempt < ShortCodeAttempts)
            {
                // Unikal pozuntu — praktik olaraq həmişə `short_code`-dur (6 simvol, 25 hərfli
                // əlifba). Yeni kod ilə təkrar cəhd; cəhdlər bitəndə istisna yuxarı çıxır.
                _log.LogWarning(ex, "DEVICE_SHORT_CODE_COLLISION attempt={Attempt} — yeni kod ilə təkrar.", attempt);
            }
        }
    }

    /// <summary>
    /// <c>PENDING_APPROVAL → ACTIVE</c>. Şərt <c>status = 'PENDING_APPROVAL'</c> idempotentliyi
    /// verir: iki admin paralel təsdiqləsə ikincisi 0 sətir toxunur və <c>false</c> alır.
    /// <para>
    /// <b><c>approved_by</c> NULL qalır:</b> <see cref="IDeviceStore.ApproveAsync"/> imzasında
    /// admin ID-si YOXDUR (<c>DeviceRegistrationUseCase</c> onu yalnız audit sətrinə yazır).
    /// Sütunu uydurulmuş dəyərlə doldurmaq audit izini yalanlaşdırardı — bax hesabat.
    /// </para>
    /// </summary>
    public async Task<bool> ApproveAsync(
        Guid deviceId, Guid storeId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — cihaz təsdiqi yazıla bilmədi.");

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false);
        var scope = tenantId is Guid t ? TenantScope.Create(t) : TenantScope.Root;

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.registered_devices
               SET status      = 'ACTIVE',
                   store_id    = @store,
                   approved_at = now(),
                   last_seen_at = now(),
                   updated_at  = now()
             WHERE id     = @id
               AND status = 'PENDING_APPROVAL'
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = deviceId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;

        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
            _log.LogWarning("DEVICE_APPROVE_NOOP id={Id} — cihaz yoxdur və ya artıq təsdiqlənib/bloklanıb.", deviceId);
        return affected > 0;
    }

    /// <summary><see cref="RandomNumberGenerator"/> istifadə olunur, <c>Random</c> YOX:
    /// kod təsdiq axınının bir hissəsidir və təxmin edilə bilən ardıcıllıq admini
    /// başqasının cihazını təsdiqləməyə yönləndirməyə imkan verərdi (Python-dakı
    /// <c>secrets.SystemRandom</c> qərarı ilə eyni).</summary>
    private static string GenerateShortCode()
    {
        var chars = new char[ShortCodeLength];
        for (var i = 0; i < ShortCodeLength; i++)
            chars[i] = ShortCodeAlphabet[RandomNumberGenerator.GetInt32(ShortCodeAlphabet.Length)];
        return new string(chars);
    }
}
