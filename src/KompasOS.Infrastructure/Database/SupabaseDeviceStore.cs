using System;
using System.Collections.Generic;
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
    /// <summary>
    /// Aparat izi üzrə mövcud cihaz. Qeydiyyatın idempotentliyi buna dayanır — bax
    /// <see cref="IDeviceStore.FindIdByFingerprintAsync"/>.
    /// </summary>
    public async Task<Guid?> FindIdByFingerprintAsync(
        string fingerprint, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return null;

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false);
        if (tenantId is null) return null;

        var scope = TenantScope.Create(tenantId.Value);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id FROM kompasos.registered_devices
               WHERE tenant_id = @t AND hardware_fingerprint = @fp
               LIMIT 1", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId.Value;
        cmd.Parameters.Add("@fp", NpgsqlDbType.Text).Value = fingerprint;

        var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : (Guid)value;
    }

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

    // ══════════════════ #43 — idarəetmə səthi ══════════════════
    //
    // Hər üç yazma əməliyyatı EYNİ naxışdadır: tenant süzgəci SQL-dədir (RLS-ə ƏLAVƏ qat),
    // dəyişmiş sətir sayı sıfırdırsa açıq `false` qaytarılır və səbəb loglanır. Səssiz `true`
    // qaytarmaq ekranda «bloklandı» yazardı, cihaz isə işləməyə davam edərdi.

    /// <summary>
    /// Kirayəçinin cihaz reyestri. <c>ORDER BY</c> status prioriteti ilədir: təsdiq gözləyənlər
    /// ƏN ÜSTDƏ — ekranın yeganə TƏCİLİ işi odur; siyahının dibində qalsaydı yeni kassa PC-si
    /// günlərlə gözləyə bilərdi.
    /// </summary>
    public async Task<IReadOnlyList<DeviceListRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<DeviceListRow>();   // oxu yolu — DSN yoxdursa boş normaldır.

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false);
        var scope = tenantId is Guid t ? TenantScope.Create(t) : TenantScope.Root;

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, short_code, machine_name, device_name, device_type, status,
                   store_id, registered_at, last_seen_at, block_reason,
                   (pending_fingerprint IS NOT NULL AND pending_fingerprint <> '') AS has_pending
              FROM kompasos.registered_devices
             WHERE (@t::uuid IS NULL OR tenant_id = @t)
             ORDER BY CASE status
                        WHEN 'PENDING_APPROVAL' THEN 0
                        WHEN 'BLOCKED'          THEN 1
                        ELSE 2
                      END,
                      registered_at DESC", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;

        var rows = new List<DeviceListRow>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new DeviceListRow(
                Id: reader.GetGuid(0),
                ShortCode: reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                MachineName: reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                DeviceName: reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                DeviceType: reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                Status: reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                StoreId: reader.IsDBNull(6) ? null : reader.GetGuid(6),
                RegisteredAt: reader.GetFieldValue<DateTimeOffset>(7),
                LastSeenAt: reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                BlockReason: reader.IsDBNull(9) ? string.Empty : reader.GetString(9),
                HasPendingFingerprint: !reader.IsDBNull(10) && reader.GetBoolean(10)));
        }

        // DİAQNOSTİKA: ekran «Qeydiyyatdan keçmiş cihaz yoxdur» göstərəndə səbəbi
        // ayırd etmək üçün — sorğu HƏQİQƏTƏN boş qayıtdı, yoxsa siyahı yuxarıda itdi.
        // Bazada sətir olduğu halda bu sətrin `rows=0` yazması sorğu/RLS tərəfini,
        // `rows=1` yazması isə UI tərəfini göstərir.
        _log.LogInformation(
            "DEVICE_LIST tenant={Tenant} rows={Rows}",
            tenantId?.ToString() ?? "(config-də yoxdur → Root scope)", rows.Count);

        return rows;
    }

    /// <summary>
    /// Bloklama. <c>store_id</c> QƏSDƏN saxlanılır: cihaz bərpa olunanda hansı filiala aid
    /// olduğu bilinməlidir, əks halda admin onu yenidən əl ilə tapmalı olardı.
    /// </summary>
    public async Task<bool> BlockAsync(
        Guid deviceId, string reason, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — cihaz bloklaması yazıla bilmədi.");

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false);
        var scope = tenantId is Guid t ? TenantScope.Create(t) : TenantScope.Root;

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.registered_devices
               SET status       = 'BLOCKED',
                   block_reason = @reason,
                   updated_at   = now()
             WHERE id      = @id
               AND status <> 'BLOCKED'
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = deviceId;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = reason ?? string.Empty;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;

        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
            _log.LogWarning("DEVICE_BLOCK_NOOP id={Id} — cihaz yoxdur və ya artıq bloklanıb.", deviceId);
        return affected > 0;
    }

    /// <summary>
    /// Bərpa. Hədəf status <b>şərtlidir</b>: filialı olan cihaz <c>ACTIVE</c>, olmayan isə
    /// <c>PENDING_APPROVAL</c> olur — DB CHECK-i (<c>status &lt;&gt; 'ACTIVE' OR store_id IS NOT NULL</c>)
    /// əks halda UPDATE-i rədd edərdi və admin izahsız xəta görərdi.
    /// </summary>
    public async Task<bool> ReactivateAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — cihaz bərpası yazıla bilmədi.");

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false);
        var scope = tenantId is Guid t ? TenantScope.Create(t) : TenantScope.Root;

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.registered_devices
               SET status       = CASE WHEN store_id IS NULL THEN 'PENDING_APPROVAL' ELSE 'ACTIVE' END,
                   block_reason = '',
                   updated_at   = now()
             WHERE id     = @id
               AND status = 'BLOCKED'
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = deviceId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;

        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
            _log.LogWarning("DEVICE_REACTIVATE_NOOP id={Id} — cihaz yoxdur və ya bloklanmayıb.", deviceId);
        return affected > 0;
    }

    /// <summary>
    /// DEVICE-1 — müşahidə olunan yeni aparat izini əsas izə köçürür. Cihaz bu axında
    /// BLOKLANMIR (bax <c>RegisteredDevice</c> başlığı): yanlış xəbərdarlıq əbədi qalmasın deyə
    /// qərarı admin verir.
    /// </summary>
    public async Task<bool> AcceptFingerprintAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — aparat izi qəbulu yazıla bilmədi.");

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false);
        var scope = tenantId is Guid t ? TenantScope.Create(t) : TenantScope.Root;

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.registered_devices
               SET hardware_fingerprint = pending_fingerprint,
                   pending_fingerprint  = NULL,
                   updated_at           = now()
             WHERE id = @id
               AND pending_fingerprint IS NOT NULL
               AND pending_fingerprint <> ''
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = deviceId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;

        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
            _log.LogWarning("DEVICE_FINGERPRINT_ACCEPT_NOOP id={Id} — gözləyən iz yoxdur.", deviceId);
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
