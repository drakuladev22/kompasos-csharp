using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// <see cref="ITenantLicenseWriter"/> — vendor panelindən MÜŞTƏRİNİN öz bazasına yazır.
///
/// <para>
/// <b>İki baza, iki bağlantı.</b> Vendor bazası (<see cref="VendorDataSource"/>) ünvan
/// reyestrini və outbox-u saxlayır; müştəri bazasına isə HƏR əməliyyatda qısa ömürlü,
/// ayrıca <see cref="NpgsqlConnection"/> açılır və dərhal bağlanır. Hovuz QURULMUR: bir
/// vendor maşını onlarla müştəriyə bağlana bilər və hər biri üçün açıq hovuz saxlamaq
/// həm resurs, həm də «hansı bağlantı hansı müştəridədir?» qarışıqlığı yaradardı.
/// </para>
///
/// <para>
/// <b>Niyə sahib (owner) DSN-i tələb olunur.</b> Müştəri bazasında
/// <c>kompasos.license_tenants</c> üzərində RLS aktivdir və <b>UPDATE siyasəti YOXDUR</b> —
/// bu, QƏSDƏNdir: müştərinin öz tətbiq rolu (<c>kompasos_app</c>) lisenziyasını dəyişə
/// bilməməlidir, əks halda bloklanan müştəri özünü açardı. Deməli vendor yazısı cədvəlin
/// SAHİBİ olan rolla getməlidir (RLS sahibə tətbiq olunmur, çünki <c>FORCE</c> qoyulmayıb).
/// Səhv rol qeyd olunsa UPDATE 0 sətir toxunur — bu hal SÜKUTLA «oldu» sayılmır, açıq
/// <see cref="TenantLicensePushOutcome.Rejected"/> qaytarılır.
/// </para>
///
/// <para>
/// <b>Outbox niyə var.</b> Müştəri serveri hər an əlçatan olmaya bilər. Növbə olmasa panel
/// «bloklandı» deyər, müştəri isə işləməyə davam edərdi — panel yalan danışardı. İndi
/// sifariş <c>vendor.tenant_license_outbox</c>-da qalır, <see cref="DrainPendingAsync"/>
/// onu təkrar cəhd edir və nəticə paneldə görünür.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SupabaseTenantLicenseWriter : ITenantLicenseWriter, ITenantUpdatePublisher
{
    /// <summary>
    /// Müştəri bazasına bağlantı taymautu. Panel istifadəçisi bunu GÖZLƏYİR — uzun taymaut
    /// «proqram dondu» kimi hiss olunur, halbuki əlçatmaz müştəri normal haldır və cavabı
    /// «növbəyə qoyuldu» olmalıdır.
    /// </summary>
    private const int CustomerTimeoutSeconds = 8;

    /// <summary>
    /// Bir drain turunda maksimum sifariş. Limitsiz olsaydı, uzun növbə fon işçisini
    /// dəqiqələrlə tutar və yeni əməliyyatlar gecikərdi.
    /// </summary>
    private const int DrainBatchSize = 25;

    /// <summary>Müştəri bazasındakı `app_releases_sha256_check` ilə EYNİ qayda.</summary>
    private static readonly System.Text.RegularExpressions.Regex Sha256Pattern =
        new("^[0-9a-f]{64}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private readonly VendorDataSource _vendorDb;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseTenantLicenseWriter> _log;

    public SupabaseTenantLicenseWriter(
        VendorDataSource vendorDb, SecretCipher cipher, ILogger<SupabaseTenantLicenseWriter> log)
    {
        _vendorDb = vendorDb ?? throw new ArgumentNullException(nameof(vendorDb));
        _cipher = cipher ?? throw new ArgumentNullException(nameof(cipher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    // ─────────────────────────── ÜNVAN REYESTRİ ─────────────────────────── //

    public async Task<TenantEndpointRegistration> RegisterEndpointAsync(
        Guid tenantId, string postgresDsn, Guid masterActorId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(postgresDsn))
            throw new ArgumentException("DSN boş ola bilməz.", nameof(postgresDsn));

        // Host ipucu DSN-dən BURADA çıxarılır: sonrakı hər oxu şifrəli sətri açmalı olsaydı,
        // sadəcə siyahı göstərmək üçün bütün müştəri parolları yaddaşa düşərdi.
        var hostHint = HostHintOf(postgresDsn);
        var encrypted = _cipher.Encrypt(postgresDsn.Trim());

        var src = await _vendorDb.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        int revoked;
        await using (var cmd = new NpgsqlCommand(@"
            UPDATE vendor.tenant_endpoints
               SET revoked_at = now()
             WHERE tenant_id = @t AND revoked_at IS NULL", conn, tx))
        {
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            revoked = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var cmd = new NpgsqlCommand(@"
            INSERT INTO vendor.tenant_endpoints (tenant_id, dsn_encrypted, host_hint, created_by)
            VALUES (@t, @dsn, @host, @by)", conn, tx))
        {
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            cmd.Parameters.Add("@dsn", NpgsqlDbType.Text).Value = encrypted;
            cmd.Parameters.Add("@host", NpgsqlDbType.Text).Value = hostHint;
            cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = masterActorId;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);

        // Yalnız host loglanır — DSN heç vaxt.
        _log.LogInformation("TENANT_ENDPOINT_REGISTERED tenant={Tenant} host={Host} replaced={Replaced}",
            tenantId, hostHint, revoked > 0);

        return new TenantEndpointRegistration(hostHint, revoked > 0);
    }

    // ─────────────────────────── PUSH ─────────────────────────── //

    public async Task<TenantLicensePushResult> PushAsync(TenantLicensePush push, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(push);

        var src = await _vendorDb.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);

        var endpoint = await ReadEndpointAsync(conn, push.TenantId, ct).ConfigureAwait(false);
        if (endpoint is null)
        {
            // Növbəyə qoymağın MƏNASI YOXDUR — hara yazacağımız bilinmir. Sükutla növbədə
            // saxlasaydıq, operator «göndərildi» sanıb gözləyərdi.
            _log.LogWarning("TENANT_ENDPOINT_MISSING tenant={Tenant}", push.TenantId);
            return new TenantLicensePushResult(
                TenantLicensePushOutcome.NoEndpoint,
                "Bu müştəri üçün baza ünvanı qeyd olunmayıb — əvvəlcə «Müştəri bazası» sahəsini doldurun.");
        }

        // Sifariş ƏVVƏLCƏ növbəyə yazılır, sonra cəhd edilir. Tərsi olsaydı, yazı ilə
        // qeydiyyat arasında proses çöksə əməliyyat izsiz itərdi.
        var outboxId = await EnqueueAsync(conn, push, ct).ConfigureAwait(false);

        var attempt = await TryDeliverAsync(push, endpoint.Value.Dsn, ct).ConfigureAwait(false);
        await RecordAttemptAsync(conn, outboxId, endpoint.Value.EndpointId, attempt, ct).ConfigureAwait(false);

        return attempt.Outcome switch
        {
            TenantLicensePushOutcome.Delivered => new TenantLicensePushResult(
                TenantLicensePushOutcome.Delivered,
                $"Müştəri bazasına yazıldı ({endpoint.Value.HostHint}).", outboxId),

            TenantLicensePushOutcome.Rejected => new TenantLicensePushResult(
                TenantLicensePushOutcome.Rejected, attempt.MessageAz, outboxId),

            _ => new TenantLicensePushResult(
                TenantLicensePushOutcome.Queued,
                $"Müştəri bazası əlçatan deyil ({endpoint.Value.HostHint}) — sifariş NÖVBƏDƏDİR, " +
                "fon işçisi təkrar cəhd edəcək. Səbəb: " + attempt.MessageAz, outboxId),
        };
    }

    // ─────────────────────────── DRAIN (fon işçisi) ─────────────────────────── //

    public async Task<int> DrainPendingAsync(CancellationToken ct = default)
    {
        var src = await _vendorDb.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);

        var pending = new List<(Guid OutboxId, TenantLicensePush Push)>();

        // Geometrik gecikmə SQL-də: `attempts` artdıqca növbəti cəhd gecikir. Sabit
        // intervalla sonsuz təkrar edən sətir əlçatmaz müştəri üçün hər dəqiqə şəbəkəyə
        // çıxardı və jurnalı doldurardı.
        await using (var cmd = new NpgsqlCommand(@"
            SELECT id, tenant_id, desired_status, expires_at, grace_days, reason, actor_id
              FROM vendor.tenant_license_outbox
             WHERE delivered_at IS NULL
               AND (last_attempt_at IS NULL
                    OR last_attempt_at < now() - (least(attempts, 10) * interval '2 minutes'))
             ORDER BY created_at
             LIMIT @lim", conn))
        {
            cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = DrainBatchSize;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                pending.Add((
                    r.GetGuid(0),
                    new TenantLicensePush(
                        r.GetGuid(1),
                        StateFromDb(r.GetString(2)),
                        r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
                        r.GetInt32(4),
                        r.GetString(5),
                        r.GetGuid(6))));
            }
        }

        if (pending.Count == 0) return 0;

        var delivered = 0;
        foreach (var (outboxId, push) in pending)
        {
            ct.ThrowIfCancellationRequested();

            var endpoint = await ReadEndpointAsync(conn, push.TenantId, ct).ConfigureAwait(false);
            if (endpoint is null)
            {
                await RecordAttemptAsync(conn, outboxId, null,
                    new DeliveryAttempt(TenantLicensePushOutcome.NoEndpoint, "Ünvan qeyd olunmayıb."),
                    ct).ConfigureAwait(false);
                continue;
            }

            var attempt = await TryDeliverAsync(push, endpoint.Value.Dsn, ct).ConfigureAwait(false);
            await RecordAttemptAsync(conn, outboxId, endpoint.Value.EndpointId, attempt, ct).ConfigureAwait(false);
            if (attempt.Outcome == TenantLicensePushOutcome.Delivered) delivered++;
        }

        if (delivered > 0)
            _log.LogInformation("LICENSE_OUTBOX_DRAINED delivered={Delivered} of={Total}", delivered, pending.Count);

        return delivered;
    }

    // ─────────────────────────── TARİXÇƏ ─────────────────────────── //

    public async Task<IReadOnlyList<TenantLicenseDelivery>> ListDeliveriesAsync(
        Guid tenantId, int limit = 20, CancellationToken ct = default)
    {
        var src = await _vendorDb.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT created_at, desired_status, attempts, delivered_at, last_error
              FROM vendor.tenant_license_outbox
             WHERE tenant_id = @t
             ORDER BY created_at DESC
             LIMIT @lim", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = Math.Clamp(limit, 1, 200);

        var list = new List<TenantLicenseDelivery>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new TenantLicenseDelivery(
                r.GetFieldValue<DateTimeOffset>(0),
                StateFromDb(r.GetString(1)),
                r.GetInt32(2),
                r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
                r.IsDBNull(4) ? null : r.GetString(4)));
        }
        return list;
    }

    // ─────────────────────────── BURAXILIŞ YAYIMI ─────────────────────────── //

    /// <summary>
    /// <inheritdoc cref="ITenantUpdatePublisher.PublishAsync"/>
    ///
    /// <para>
    /// Eyni ünvan reyestrini işlədir: müştərinin DSN-i onsuz da burada, şifrəli saxlanılır.
    /// Ayrı port, EYNİ implementasiya — iki fərqli məsuliyyət (lisenziya / buraxılış), bir
    /// bağlantı infrastrukturu.
    /// </para>
    /// </summary>
    public async Task<TenantUpdatePublishResult> PublishAsync(
        TenantUpdatePublication publication, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(publication);

        // Format səhvi DB-yə çatmadan tutulur: müştəri bazasındakı CHECK məhdudiyyəti
        // eyni qaydanı tələb edir, lakin onun mesajı operator üçün oxunmazdır.
        if (!Sha256Pattern.IsMatch(publication.Sha256))
        {
            return new TenantUpdatePublishResult(TenantLicensePushOutcome.Rejected,
                "SHA-256 formatı yanlışdır — 64 simvol kiçik hex gözlənilir.");
        }

        if (!publication.DownloadUrl.IsAbsoluteUri ||
            !string.Equals(publication.DownloadUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            // `AutoUpdateService` onsuz da http:// ünvanını rədd edir — səhvi YAYIM anında
            // tutmaq operatoru «niyə heç bir maşın yenilənmir?» axtarışından xilas edir.
            return new TenantUpdatePublishResult(TenantLicensePushOutcome.Rejected,
                "Endirmə ünvanı HTTPS olmalıdır — müştəri tərəfi http:// linkini qəbul etmir.");
        }

        var src = await _vendorDb.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);

        var endpoint = await ReadEndpointAsync(conn, publication.TenantId, ct).ConfigureAwait(false);
        if (endpoint is null)
        {
            return new TenantUpdatePublishResult(TenantLicensePushOutcome.NoEndpoint,
                "Bu müştəri üçün baza ünvanı qeyd olunmayıb — yayım göndərilə bilmədi.");
        }

        var attempt = await TryPublishAsync(publication, endpoint.Value.Dsn, ct).ConfigureAwait(false);
        await RecordAttemptOnEndpointAsync(conn, endpoint.Value.EndpointId, attempt, ct).ConfigureAwait(false);

        return attempt.Outcome switch
        {
            TenantLicensePushOutcome.Delivered => new TenantUpdatePublishResult(
                TenantLicensePushOutcome.Delivered,
                $"Versiya {publication.Version} müştəri bazasına yazıldı ({endpoint.Value.HostHint})."),
            TenantLicensePushOutcome.Rejected => new TenantUpdatePublishResult(
                TenantLicensePushOutcome.Rejected, attempt.MessageAz),
            _ => new TenantUpdatePublishResult(TenantLicensePushOutcome.Queued,
                $"Müştəri əlçatan deyil ({endpoint.Value.HostHint}) — yayım GETMƏDİ, "
                + "sonra yenidən cəhd edin. Səbəb: " + attempt.MessageAz),
        };
    }

    /// <summary>Müştəri bazasında manifest sətrini yaradır və tenant-i ona hədəfləyir.</summary>
    private async Task<DeliveryAttempt> TryPublishAsync(
        TenantUpdatePublication publication, string dsn, CancellationToken ct)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(DsnConverter.ToNpgsql(dsn))
            {
                Timeout = CustomerTimeoutSeconds,
                CommandTimeout = CustomerTimeoutSeconds,
            };
        }
        catch (Exception ex)
        {
            return new DeliveryAttempt(TenantLicensePushOutcome.Rejected,
                $"Qeyd olunmuş DSN oxunmur ({ex.GetType().Name}) — ünvanı yenidən qeyd edin.");
        }

        try
        {
            await using var conn = new NpgsqlConnection(builder.ConnectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            // İKİ yazı BİR tranzaksiyada: manifest sətri yaranıb hədəf sətri yaranmasa,
            // müştəri versiyanı GÖRMƏZDİ, panel isə «yayıldı» deyərdi.
            await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            Guid versionId;
            await using (var cmd = new NpgsqlCommand(@"
                INSERT INTO kompasos.app_versions
                    (version_number, channel, storage_path, sha256_hash, published_at, is_mandatory)
                VALUES (@v, 'STABLE', @url, @sha, now(), @mandatory)
                ON CONFLICT (version_number, channel) DO UPDATE SET
                    storage_path = EXCLUDED.storage_path,
                    sha256_hash  = EXCLUDED.sha256_hash,
                    published_at = EXCLUDED.published_at,
                    is_mandatory = EXCLUDED.is_mandatory
                RETURNING id", conn, tx))
            {
                cmd.Parameters.Add("@v", NpgsqlDbType.Text).Value = publication.Version;
                cmd.Parameters.Add("@url", NpgsqlDbType.Text).Value = publication.DownloadUrl.ToString();
                cmd.Parameters.Add("@sha", NpgsqlDbType.Text).Value = publication.Sha256;
                cmd.Parameters.Add("@mandatory", NpgsqlDbType.Boolean).Value = publication.Mandatory;
                versionId = (Guid)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            }

            await using (var cmd = new NpgsqlCommand(@"
                INSERT INTO kompasos.app_version_tenant_targets
                    (tenant_id, target_version_id, reason, set_by)
                VALUES (@t, @vid, @reason, @by)", conn, tx))
            {
                cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = publication.TenantId;
                cmd.Parameters.Add("@vid", NpgsqlDbType.Uuid).Value = versionId;
                cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = publication.Reason;
                cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = publication.ActorId;
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            _log.LogInformation("UPDATE_PUBLISHED tenant={Tenant} version={Version}",
                publication.TenantId, publication.Version);
            return new DeliveryAttempt(TenantLicensePushOutcome.Delivered, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PostgresException ex)
        {
            var hint = ex.SqlState switch
            {
                "42P01" => "Müştəri bazasında `kompasos.app_versions` yoxdur — miqrasiyalar tətbiq olunmayıb.",
                "42501" => "Qeyd olunmuş rolun bu cədvələ yazma icazəsi yoxdur.",
                "23514" => "Müştəri bazası dəyəri rədd etdi (SHA-256 və ya kanal formatı).",
                _ => $"Postgres xətası (SQLSTATE {ex.SqlState}).",
            };
            _log.LogWarning("UPDATE_PUBLISH_PG_ERROR tenant={Tenant} sqlstate={SqlState}",
                publication.TenantId, ex.SqlState);
            return new DeliveryAttempt(TenantLicensePushOutcome.Rejected, hint);
        }
        catch (Exception ex)
        {
            _log.LogInformation("UPDATE_PUBLISH_UNREACHABLE tenant={Tenant} type={Type}",
                publication.TenantId, ex.GetType().Name);
            return new DeliveryAttempt(TenantLicensePushOutcome.Queued, ex.GetType().Name);
        }
    }

    // ─────────────────────────── daxili ─────────────────────────── //

    private readonly record struct Endpoint(Guid EndpointId, string Dsn, string HostHint);

    private async Task<Endpoint?> ReadEndpointAsync(NpgsqlConnection conn, Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, dsn_encrypted, host_hint
              FROM vendor.tenant_endpoints
             WHERE tenant_id = @t AND revoked_at IS NULL", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

        return new Endpoint(r.GetGuid(0), _cipher.Decrypt(r.GetString(1)), r.GetString(2));
    }

    private static async Task<Guid> EnqueueAsync(
        NpgsqlConnection conn, TenantLicensePush push, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO vendor.tenant_license_outbox
                (tenant_id, desired_status, expires_at, grace_days, reason, actor_id)
            VALUES (@t, @status, @expires, @grace, @reason, @actor)
            RETURNING id", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = push.TenantId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StateToDb(push.DesiredStatus);
        cmd.Parameters.Add("@expires", NpgsqlDbType.TimestampTz).Value =
            (object?)push.ExpiresAt ?? DBNull.Value;
        cmd.Parameters.Add("@grace", NpgsqlDbType.Integer).Value = Math.Clamp(push.GraceDays, 0, 365);
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = push.Reason;
        cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = push.ActorId;

        return (Guid)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private static async Task RecordAttemptAsync(
        NpgsqlConnection conn, Guid outboxId, Guid? endpointId, DeliveryAttempt attempt, CancellationToken ct)
    {
        var ok = attempt.Outcome == TenantLicensePushOutcome.Delivered;

        await using (var cmd = new NpgsqlCommand(@"
            UPDATE vendor.tenant_license_outbox
               SET attempts        = attempts + 1,
                   last_attempt_at = now(),
                   last_error      = @err,
                   delivered_at    = CASE WHEN @ok THEN now() ELSE delivered_at END
             WHERE id = @id", conn))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = outboxId;
            cmd.Parameters.Add("@ok", NpgsqlDbType.Boolean).Value = ok;
            cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value = ok ? DBNull.Value : attempt.MessageAz;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (endpointId is null) return;
        await RecordAttemptOnEndpointAsync(conn, endpointId.Value, attempt, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ünvan sətrinin son cəhd/uğur izini yeniləyir. Lisenziya yazısı da, buraxılış yayımı
    /// da eyni ünvandan keçir — «bu müştəriyə ən son nə vaxt çata bildik?» sualının cavabı
    /// BİR yerdə olmalıdır.
    /// </summary>
    private static async Task RecordAttemptOnEndpointAsync(
        NpgsqlConnection conn, Guid endpointId, DeliveryAttempt attempt, CancellationToken ct)
    {
        var ok = attempt.Outcome == TenantLicensePushOutcome.Delivered;
        await using var cmd = new NpgsqlCommand(@"
            UPDATE vendor.tenant_endpoints
               SET last_attempt_at = now(),
                   last_success_at = CASE WHEN @ok THEN now() ELSE last_success_at END,
                   last_error      = @err
             WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = endpointId;
        cmd.Parameters.Add("@ok", NpgsqlDbType.Boolean).Value = ok;
        cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value = ok ? DBNull.Value : attempt.MessageAz;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private readonly record struct DeliveryAttempt(TenantLicensePushOutcome Outcome, string MessageAz);

    /// <summary>
    /// Müştəri bazasına BİR cəhd. İstisna YUXARI BURAXILMIR — əlçatmaz müştəri xəta deyil,
    /// gözlənilən haldır və nəticəsi «növbədədir» olmalıdır.
    /// </summary>
    private async Task<DeliveryAttempt> TryDeliverAsync(
        TenantLicensePush push, string dsn, CancellationToken ct)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(DsnConverter.ToNpgsql(dsn))
            {
                Timeout = CustomerTimeoutSeconds,
                CommandTimeout = CustomerTimeoutSeconds,
            };
        }
        catch (Exception ex)
        {
            // Format səhvi TƏKRAR CƏHDLƏ düzəlməz — operator müdaxiləsi lazımdır.
            return new DeliveryAttempt(TenantLicensePushOutcome.Rejected,
                $"Qeyd olunmuş DSN oxunmur ({ex.GetType().Name}) — ünvanı yenidən qeyd edin.");
        }

        try
        {
            await using var conn = new NpgsqlConnection(builder.ConnectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            await using var cmd = new NpgsqlCommand(@"
                UPDATE kompasos.license_tenants
                   SET status              = @status::kompasos.license_status,
                       expires_at          = COALESCE(@expires, expires_at),
                       grace_period_days   = @grace,
                       deactivation_reason = CASE WHEN @status = 'DEAKTIV' THEN @reason ELSE NULL END,
                       deactivated_at      = CASE WHEN @status = 'DEAKTIV' THEN now() ELSE NULL END
                 WHERE tenant_id = @t", conn);

            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = push.TenantId;
            cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StateToDb(push.DesiredStatus);
            cmd.Parameters.Add("@expires", NpgsqlDbType.TimestampTz).Value =
                (object?)push.ExpiresAt ?? DBNull.Value;
            // Sütun `smallint`-dir — `Integer` ötürsək Npgsql 22003 ilə düşərdi.
            cmd.Parameters.Add("@grace", NpgsqlDbType.Smallint).Value =
                (short)Math.Clamp(push.GraceDays, 0, 365);
            cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = push.Reason;

            var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (rows > 0)
                return new DeliveryAttempt(TenantLicensePushOutcome.Delivered, string.Empty);

            // 0 sətir — İKİ mümkün səbəb, hər ikisi operator müdaxiləsi tələb edir:
            // (a) tenant sətri müştəri bazasında yoxdur; (b) qeyd olunmuş rol cədvəlin
            // sahibi deyil və RLS UPDATE-i görünməz edir (UPDATE siyasəti QƏSDƏN yoxdur —
            // müştəri özünü açmasın deyə). Sükutla «oldu» demək panelin yalanı olardı.
            return new DeliveryAttempt(TenantLicensePushOutcome.Rejected,
                "Sətir yenilənmədi: ya bu tenant müştəri bazasında yoxdur, ya da qeyd olunmuş " +
                "rol `kompasos.license_tenants` sahibi deyil (RLS UPDATE-i bloklayır). " +
                "Ünvanı sahib rolu ilə yenidən qeyd edin.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PostgresException ex)
        {
            var hint = ex.SqlState switch
            {
                "42P01" => "Müştəri bazasında `kompasos.license_tenants` yoxdur — miqrasiyalar tətbiq olunmayıb.",
                "28P01" => "Qeyd olunmuş istifadəçi adı/parol səhvdir.",
                "42501" => "Qeyd olunmuş rolun bu cədvələ yazma icazəsi yoxdur.",
                _ => $"Postgres xətası (SQLSTATE {ex.SqlState}).",
            };
            _log.LogWarning("LICENSE_PUSH_PG_ERROR tenant={Tenant} sqlstate={SqlState}",
                push.TenantId, ex.SqlState);
            // Bunlar təkrar cəhdlə düzəlməz — `Rejected`.
            return new DeliveryAttempt(TenantLicensePushOutcome.Rejected, hint);
        }
        catch (Exception ex)
        {
            // Şəbəkə/taymaut — GÖZLƏNİLƏN hal. Mətn DSN-i əks etdirə bilər, ona görə yalnız tip.
            _log.LogInformation("LICENSE_PUSH_UNREACHABLE tenant={Tenant} type={Type}",
                push.TenantId, ex.GetType().Name);
            return new DeliveryAttempt(TenantLicensePushOutcome.Queued, ex.GetType().Name);
        }
    }

    // ─────────────────────────── xəritələmə ─────────────────────────── //

    /// <summary>
    /// Kod enum-u → müştəri bazasındakı <c>kompasos.license_status</c> dəyəri.
    /// Xəritə BİR yerdədir; sətir literalları kod boyu səpələnsəydi bir yazı səhvi
    /// müştərini səhv statusda qoyardı.
    /// </summary>
    internal static string StateToDb(TenantLicenseState state) => state switch
    {
        TenantLicenseState.Active => "AKTIV",
        TenantLicenseState.PaymentPending => "ODENIS_GOZLENILIR",
        TenantLicenseState.Deactivated => "DEAKTIV",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Naməlum lisenziya vəziyyəti."),
    };

    internal static TenantLicenseState StateFromDb(string raw) => raw switch
    {
        "AKTIV" => TenantLicenseState.Active,
        "ODENIS_GOZLENILIR" => TenantLicenseState.PaymentPending,
        "DEAKTIV" => TenantLicenseState.Deactivated,
        // Naməlum dəyər fail-closed oxunur: bilinməyən statusu «aktiv» saymaq bloklanmış
        // müştərini işlək göstərərdi.
        _ => TenantLicenseState.Deactivated,
    };

    /// <summary>
    /// DSN-dən YALNIZ <c>host:port</c>. İstifadəçi adı və parol GÖTÜRÜLMÜR — bu sətir
    /// paneldə göstərilir və skrinşota düşə bilər.
    /// </summary>
    internal static string HostHintOf(string dsn)
    {
        try
        {
            if (dsn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
                || dsn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(dsn);
                return $"{uri.Host}:{(uri.Port > 0 ? uri.Port : 5432)}";
            }

            var b = new NpgsqlConnectionStringBuilder(dsn);
            if (!string.IsNullOrWhiteSpace(b.Host))
                return $"{b.Host}:{(b.Port == 0 ? 5432 : b.Port)}";
        }
        catch (Exception ex)
        {
            // Format tanınmadı — ipucu diaqnostikadır, kritik yol deyil.
            System.Diagnostics.Trace.WriteLine($"[TenantLicenseWriter.HostHint] {ex.GetType().Name}");
        }

        return "(naməlum host)";
    }
}
