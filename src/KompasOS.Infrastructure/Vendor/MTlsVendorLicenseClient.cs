using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// SPEC bölmə 2, 8 — Vendor mərkəzi API-yə mTLS ilə çağırış.
/// <para>
/// <b>Sertifikat mənbəyi:</b> <c>%PROGRAMDATA%\KompasOS\vendor-client.pfx</c> — fayl DPAPI ilə
/// <c>LocalMachine</c> scope-da wrap olunub (parol da faylın içindəki blob-un bir hissəsidir).
/// Plain-text parol config-də saxlanılmır. Fayl mövcud deyilsə <see cref="InvalidOperationException"/>
/// — «tələb edilir, çünki yoxsa mTLS mümkün deyil» şəffaf mesajı ilə (sükutla HTTP-ə düşmək
/// TƏHLÜKƏSIZDIR).
/// </para>
/// <para>
/// <b>Server sertifikat pinning — FAIL-CLOSED (Y-40):</b> vendor serverinin SHA-256 leaf
/// thumbprint-i env var <c>VENDOR_SERVER_CERT_PIN</c>-də verilir. Əvvəl pin verilməyəndə
/// yalnız <c>LogWarning</c> yazılır və klient pinning SÖNDÜRÜLMÜŞ halda qurulurdu — yəni
/// production maşınında env dəyişəni unudulsa MITM səthi açıq qalırdı və bunu heç kim görmürdü
/// (xəbərdarlıq bir dəfə, açılışda, log axınının içində itir). İndi pin olmadan klient
/// ÜMUMİYYƏTLƏ qurulmur.
/// </para>
/// <para>
/// <b>Dev üçün açıq qapı, gizli deyil:</b> pinsiz işləmək YALNIZ
/// <c>VENDOR_SERVER_CERT_PIN_DISABLED</c> env dəyişəni məhz
/// <see cref="PinDisableAcknowledgement"/> dəyəri ilə qoyulduqda mümkündür və bu halda hər
/// handshake üçün <c>LogError</c> yazılır. Yəni «söndürülüb» vəziyyəti jurnalda susmur.
/// </para>
/// <para>
/// <b>Retry siyasəti QƏSDƏN BURADA DEYIL:</b> Exponential backoff (30s → 2dq → 10dq) daha
/// yuxarı — <c>LicenseStatusUseCase</c>-də və offline grace məntiqi orada tətbiq olunur.
/// Bu client YALNIZ bir cəhd edir və <see cref="TenantSubscriptionStatus.Expired"/> (əl çatmayan
/// hal üçün) qaytarır. Səbəb: retry siyasəti dəyişəndə HTTP layer-i deyil, use case yenilənməlidir
/// (Root Toggle-da bu dəyərlər var — kliyent onlarla bağlanarsa dəyişməsi kodabağlı olardı).
/// </para>
/// <para>
/// <b>Kill-switch cavabı:</b> <c>403 Forbidden</c> + <c>X-KillSwitch: Delivered</c> header
/// olduqda status <see cref="TenantSubscriptionStatus.KillSwitched"/> qaytarılır.
/// (INTERFACE UYĞUNSUZLUĞU: mövcud <see cref="VendorLicenseVerification"/> tipində
/// «delivery confirmed» boolean sahəsi YOXDUR — Core interface bu sinyalı bilmir.
/// Header-in mövcudluğu Serilog-a WARN kimi log-lanır, tenant tərəf status-a əsaslanır.)
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MTlsVendorLicenseClient : IVendorLicenseClient, IDisposable
{
    public const string CertificateFileName = "vendor-client.pfx";
    public const string ServerPinEnvVar = "VENDOR_SERVER_CERT_PIN";
    public const string ApiBaseEnvVar = "VENDOR_API_BASE";
    public const string KillSwitchHeader = "X-KillSwitch";
    public const string KillSwitchHeaderValue = "Delivered";

    /// <summary>Pinning-i söndürməyin YEGANƏ yolu — «təsadüfən boş qalmış env» ilə qarışmasın deyə
    /// dəyər açıq şəkildə riski qəbul etməyi bildirir.</summary>
    public const string PinDisableEnvVar = "VENDOR_SERVER_CERT_PIN_DISABLED";

    /// <inheritdoc cref="PinDisableEnvVar"/>
    public const string PinDisableAcknowledgement = "I_ACCEPT_MITM_RISK";

    private readonly ILogger<MTlsVendorLicenseClient> _log;
    private readonly HttpClient _http;
    private readonly Uri _baseAddress;
    private readonly string? _serverPin;
    private readonly bool _pinningExplicitlyDisabled;
    private readonly HttpClientHandler _handler;
    private readonly IVendorLicenseStateStore _state;
    private readonly TimeSpan _maxOfflineGrace;

    /// <param name="state">
    /// Offline grace sayğacı (Y-39). <c>null</c> ötürülməsi QADAĞANDIR — sayğac olmadan
    /// «əlçatmaz vendor» halı sonsuz Grace deməkdir, yəni lisenziya tətbiqi faktiki sönür.
    /// </param>
    /// <param name="maxOfflineGrace">
    /// Vendor API-yə SON UĞURLU çağırışdan sonra Grace-in davam edə biləcəyi maksimum müddət.
    /// Bu həddi aşdıqda status <see cref="TenantSubscriptionStatus.Expired"/> olur (fail-closed).
    /// </param>
    public MTlsVendorLicenseClient(
        ILogger<MTlsVendorLicenseClient> log,
        IVendorLicenseStateStore state,
        TimeSpan maxOfflineGrace)
    {
        _log = log;
        _state = state ?? throw new ArgumentNullException(nameof(state));
        if (maxOfflineGrace <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxOfflineGrace),
                "Offline grace həddi müsbət olmalıdır — sıfır/mənfi hədd bütün offline halları dərhal Expired edərdi.");
        _maxOfflineGrace = maxOfflineGrace;

        var baseAddress = Environment.GetEnvironmentVariable(ApiBaseEnvVar);
        if (string.IsNullOrWhiteSpace(baseAddress))
            throw new InvalidOperationException(
                $"{ApiBaseEnvVar} mühit dəyişəni verilməyib — vendor API ünvanı olmadan mTLS quraşdırıla bilməz.");
        _baseAddress = new Uri(baseAddress, UriKind.Absolute);

        _serverPin = Environment.GetEnvironmentVariable(ServerPinEnvVar)?.Trim().ToUpperInvariant();
        _pinningExplicitlyDisabled = string.Equals(
            Environment.GetEnvironmentVariable(PinDisableEnvVar)?.Trim(),
            PinDisableAcknowledgement, StringComparison.Ordinal);

        if (string.IsNullOrEmpty(_serverPin))
        {
            if (!_pinningExplicitlyDisabled)
                // FAIL-CLOSED: xəbərdarlıqla davam etmək «heç kim görmür» halıdır. Mesaj
                // operatorun NƏ ETMƏLİ olduğunu birbaşa deyir.
                throw new InvalidOperationException(
                    $"{ServerPinEnvVar} mühit dəyişəni verilməyib — vendor serverinin SHA-256 leaf " +
                    "thumbprint-i olmadan sertifikat pinning tətbiq edilə bilməz və MITM səthi açıq qalar. " +
                    $"Ya {ServerPinEnvVar}-i təyin edin, ya da riski açıq qəbul edərək " +
                    $"{PinDisableEnvVar}={PinDisableAcknowledgement} qoyun (yalnız dev mühiti üçün).");

            _log.LogError(
                "VENDOR_PINNING_DISABLED {Env}={Ack} — vendor server sertifikat pinning SÖNDÜRÜLÜB. " +
                "Bu, yalnız dev mühiti üçündür; production-da MITM səthi açıqdır (SPEC bölmə 2).",
                PinDisableEnvVar, PinDisableAcknowledgement);
        }

        _handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ClientCertificateOptions = ClientCertificateOption.Manual,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
            CheckCertificateRevocationList = true,
            ServerCertificateCustomValidationCallback = ValidateServerCertificate,
        };
        _handler.ClientCertificates.Add(LoadClientCertificate());

        _http = new HttpClient(_handler, disposeHandler: true)
        {
            BaseAddress = _baseAddress,
            Timeout = TimeSpan.FromSeconds(30),
        };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KompasOS-Client", "1.0"));
    }

    /// <summary>
    /// Y-39/Y-41 — offline grace həddini <c>system_limits</c>-dən oxuyub klienti qurur.
    ///
    /// <para>
    /// <b>Niyə ayrıca fabrik:</b> hədd DB-dən gəlir (async), konstruktor isə sinxrondur;
    /// konstruktorda <c>.Result</c> gözləmək məhz köhnə Python versiyasını çökdürən
    /// «sync-over-async» sinfindəndir və qadağandır (CLAUDE.md konkurrensiya bəndi).
    /// </para>
    ///
    /// <para>
    /// <b>Sıxma (clamp):</b> <c>LICENSE_DEFAULT_OFFLINE_GRACE_DAYS</c> dəyəri
    /// <c>LICENSE_MIN_OFFLINE_GRACE_DAYS</c> … <c>LICENSE_MAX_OFFLINE_GRACE_DAYS</c> arasına
    /// sıxılır. Səbəb: Root panelə «99999» yazmaq grace-i praktiki olaraq sonsuz edərdi, «0»
    /// isə ilk şəbəkə kəsintisində bütün quraşdırmanı bloklayardı. Hər sıxma loglanır.
    /// </para>
    /// </summary>
    public static async Task<MTlsVendorLicenseClient> CreateAsync(
        ILogger<MTlsVendorLicenseClient> log,
        IVendorLicenseStateStore state,
        ISystemLimits limits,
        TenantScope tenantScope,
        CancellationToken ct = default)
    {
        if (log is null) throw new ArgumentNullException(nameof(log));
        if (limits is null) throw new ArgumentNullException(nameof(limits));

        var grace = await ResolveOfflineGraceAsync(log, limits, tenantScope, ct).ConfigureAwait(false);
        return new MTlsVendorLicenseClient(log, state, grace);
    }

    internal static async Task<TimeSpan> ResolveOfflineGraceAsync(
        ILogger log, ISystemLimits limits, TenantScope tenantScope, CancellationToken ct)
    {
        var min = await limits.GetIntAsync(tenantScope, SystemLimitKey.LicenseMinOfflineGraceDays, ct).ConfigureAwait(false);
        var max = await limits.GetIntAsync(tenantScope, SystemLimitKey.LicenseMaxOfflineGraceDays, ct).ConfigureAwait(false);
        var wanted = await limits.GetIntAsync(tenantScope, SystemLimitKey.LicenseDefaultOfflineGraceDays, ct).ConfigureAwait(false);

        // Sərhədlərin özü mənasızdırsa (0 və ya tərs sıra) DefaultLimits-ə düşürük — əks halda
        // «hər ikisi 0» halı bütün offline sessiyaları dərhal Expired edərdi.
        if (min <= 0 || max <= 0 || max < min)
        {
            log.LogWarning(
                "VENDOR_LICENSE_GRACE_BOUNDS_INVALID min={Min} max={Max} — DefaultLimits dəyərləri işlədilir.",
                min, max);
            min = FallbackDays(SystemLimitKey.LicenseMinOfflineGraceDays, 7);
            max = FallbackDays(SystemLimitKey.LicenseMaxOfflineGraceDays, 14);
        }

        var clamped = Math.Clamp(wanted <= 0 ? min : wanted, min, max);
        if (clamped != wanted)
            log.LogWarning(
                "VENDOR_LICENSE_GRACE_CLAMPED requested={Requested} applied={Applied} min={Min} max={Max}",
                wanted, clamped, min, max);

        return TimeSpan.FromDays(clamped);
    }

    private static int FallbackDays(SystemLimitKey key, int ifUnparsable) =>
        int.TryParse(DefaultLimits.Get(key), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : ifUnparsable;

    public async Task<VendorLicenseVerification> VerifyLicenseAsync(
        Guid tenantId, string licenseKey, CancellationToken ct = default)
    {
        try
        {
            var payload = new { tenant_id = tenantId, license_key = licenseKey };
            using var resp = await _http.PostAsJsonAsync("license/verify", payload, ct).ConfigureAwait(false);

            // Kill-switch xüsusi cavabı — 403 + header birgə olmalıdır.
            if (resp.StatusCode == HttpStatusCode.Forbidden &&
                resp.Headers.TryGetValues(KillSwitchHeader, out var values))
            {
                var confirmed = false;
                foreach (var v in values)
                    if (string.Equals(v, KillSwitchHeaderValue, StringComparison.Ordinal))
                    { confirmed = true; break; }
                if (confirmed)
                {
                    _log.LogWarning("Vendor kill-switch cavabı çatdırıldı: tenant {Tenant}. Delivery confirmation server tərəfli audit-də saxlanır.", tenantId);
                    return new VendorLicenseVerification(
                        Status: TenantSubscriptionStatus.KillSwitched,
                        NextCheckAt: DateTimeOffset.UtcNow.AddDays(1),
                        GraceDays: 0);
                }
            }

            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("Vendor license verify HTTP {Code} — məhdud offline grace tətbiq edilir.", (int)resp.StatusCode);
                // Unreachable statusu Core enum-unda yoxdur — grace istifadə edirik ki, caller
                // (LicenseStatusUseCase) öz retry siyasətini işə salsın. LAKİN grace SONSUZ
                // deyil: hədd aşılanda Expired qaytarılır (Y-39).
                return await UnreachableAsync(tenantId, $"http_{(int)resp.StatusCode}", ct).ConfigureAwait(false);
            }

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var body = await JsonSerializer.DeserializeAsync<VerifyResponse>(stream, JsonOpts, ct).ConfigureAwait(false);
            if (body is null)
                return await UnreachableAsync(tenantId, "empty_body", ct).ConfigureAwait(false);

            // Cavab oxundu → vendor ƏLÇATANDIR: offline lövbəri sıfırlanır.
            await _state.RecordSuccessAsync(tenantId, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);

            var status = body.status?.ToUpperInvariant() switch
            {
                "ACTIVE" => TenantSubscriptionStatus.Active,
                "GRACE" => TenantSubscriptionStatus.Grace,
                "EXPIRED" => TenantSubscriptionStatus.Expired,
                "BLOCKED" => TenantSubscriptionStatus.Blocked,
                "KILL_SWITCHED" => TenantSubscriptionStatus.KillSwitched,
                _ => TenantSubscriptionStatus.Grace,
            };
            var nextCheck = body.next_check_at == default
                ? DateTimeOffset.UtcNow.AddHours(1) : body.next_check_at;
            return new VendorLicenseVerification(status, nextCheck, body.grace_days);
        }
        catch (HttpRequestException ex)
        {
            _log.LogWarning(ex, "Vendor license verify uğursuz — tenant {Tenant}. Məhdud grace-ə düşür.", tenantId);
            return await UnreachableAsync(tenantId, ex.GetType().Name, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            // Öz taymautumuz — çağıranın ləğvi DEYİL (o, filtrdən keçib yuxarı qalxır).
            return await UnreachableAsync(tenantId, "timeout", ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Y-39 — «vendor əlçatmazdır» halının YEGANƏ çıxış nöqtəsi.
    ///
    /// <para>
    /// Əvvəl bu hal harada yaransa <c>Grace + NextCheckAt=+2dq</c> qaytarırdı və heç yerdə
    /// «nə vaxtdan bəri» yazılmırdı — yəni DNS bloku ilə lisenziya yoxlaması ƏBƏDİ olaraq
    /// yan keçilə bilərdi. İndi <see cref="IVendorLicenseStateStore"/> fasiləsiz əlçatmazlıq
    /// müddətini şifrəli saxlayır və <see cref="_maxOfflineGrace"/> aşılanda status
    /// <see cref="TenantSubscriptionStatus.Expired"/> olur (fail-closed).
    /// </para>
    ///
    /// <para>
    /// <b>Vəziyyət yazıla bilməsə:</b> istisna udulmur — o zaman sayğac işləməzdi və qüsur
    /// yenidən qayıdardı. Yazı uğursuzluğu <c>Expired</c> ilə cavablanır və səbəb loglanır.
    /// </para>
    /// </summary>
    private async Task<VendorLicenseVerification> UnreachableAsync(Guid tenantId, string reason, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        VendorLicenseOfflineState state;
        try
        {
            state = await _state.RecordUnreachableAsync(tenantId, now, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "VENDOR_LICENSE_STATE_WRITE_FAILED tenant={Tenant} reason={Reason} — " +
                "offline sayğacı saxlanıla bilmədi, fail-closed Expired qaytarılır.", tenantId, reason);
            return new VendorLicenseVerification(TenantSubscriptionStatus.Expired, now.AddMinutes(2), 0);
        }

        var offlineFor = state.OfflineFor(now);
        var remaining = _maxOfflineGrace - offlineFor;
        if (remaining <= TimeSpan.Zero)
        {
            _log.LogError(
                "VENDOR_LICENSE_GRACE_EXHAUSTED tenant={Tenant} reason={Reason} offline_hours={Hours:F1} " +
                "limit_hours={Limit:F1} — lisenziya yoxlaması bərpa olunana qədər Expired.",
                tenantId, reason, offlineFor.TotalHours, _maxOfflineGrace.TotalHours);
            return new VendorLicenseVerification(TenantSubscriptionStatus.Expired, now.AddMinutes(2), 0);
        }

        _log.LogWarning(
            "VENDOR_LICENSE_GRACE tenant={Tenant} reason={Reason} offline_hours={Hours:F1} " +
            "remaining_hours={Remaining:F1} failures={Failures}",
            tenantId, reason, offlineFor.TotalHours, remaining.TotalHours, state.ConsecutiveFailures);

        // GraceDays = QALAN gün (yuxarı yuvarlaqlaşdırma) — ekran «neçə gün qaldı» göstərə bilsin.
        var graceDays = (int)Math.Ceiling(remaining.TotalDays);
        return new VendorLicenseVerification(TenantSubscriptionStatus.Grace, now.AddMinutes(2), Math.Max(0, graceDays));
    }

    public async Task ReportTelemetryAsync(VendorTelemetry telemetry, CancellationToken ct = default)
    {
        if (telemetry is null) throw new ArgumentNullException(nameof(telemetry));
        // NB: telemetriya aqreqatı PII qəbul etmir (aqreqat başlığı) — bu channel də təmizdir.
        var payload = new
        {
            id = telemetry.Id,
            tenant_id = telemetry.TenantId,
            period_start = telemetry.PeriodStart,
            period_end = telemetry.PeriodEnd,
            daily_active_users = telemetry.DailyActiveUsers,
            total_fines_issued = telemetry.TotalFinesIssued,
            sync_conflicts = telemetry.SyncConflicts,
            crash_count = telemetry.CrashCount,
            app_version = telemetry.AppVersion,
        };
        using var resp = await _http.PostAsJsonAsync("telemetry/report", payload, ct).ConfigureAwait(false);
        // Uğursuzluq audit-lə yuxarıda tutulur — bu client silent DEYIL, exception atır.
        resp.EnsureSuccessStatusCode();
    }

    public async Task<VendorBroadcastEnvelope> CheckForBroadcastAsync(Guid tenantId, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync($"broadcasts/pending?tenant_id={tenantId}", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new VendorBroadcastEnvelope(null, false, null, null);

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var body = await JsonSerializer.DeserializeAsync<BroadcastEnvelopeResponse>(stream, JsonOpts, ct)
                .ConfigureAwait(false);
            if (body is null)
                return new VendorBroadcastEnvelope(null, false, null, null);

            UpdateBroadcast? update = null;
            if (body.update is not null)
                update = new UpdateBroadcast(body.update.id, body.update.tenant_id, body.update.target_version,
                    body.update.issued_at, body.update.force_restart_at, body.update.issued_by);

            return new VendorBroadcastEnvelope(
                PendingUpdate: update,
                KillSwitchPending: body.kill_switch_pending,
                KillSwitchEffectiveAt: body.kill_switch_effective_at,
                DataExportUrl: body.data_export_url);
        }
        catch (HttpRequestException ex)
        {
            // Boş zərf «yayım yoxdur» ilə eyni görünür — səbəb yazılmasa kill-switch/update
            // yayımının şəbəkə səbəbindən ÇATMADIĞI heç yerdə bilinməzdi.
            _log.LogWarning("VENDOR_BROADCAST_UNREACHABLE tenant={Tenant} error={ExType}", tenantId, ex.GetType().Name);
            return new VendorBroadcastEnvelope(null, false, null, null);
        }
    }

    private X509Certificate2 LoadClientCertificate()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var path = Path.Combine(programData, "KompasOS", CertificateFileName);
        if (!File.Exists(path))
            throw new InvalidOperationException(
                $"mTLS client sertifikatı tapılmadı: {path}. Vendor sertifikatını DPAPI wrap-ilə " +
                "bu yola yerləşdir — mTLS olmadan vendor API-yə çıxış qadağandır.");

        // PFX blob-u DPAPI wrap-də saxlanır: [DPAPI wrap-i UNWRAP → PFX bayt] → X509
        // (parol PFX-in özündə yoxdur; DPAPI həm blob-u həm də parolu qoruyur).
        var wrapped = File.ReadAllBytes(path);
        var pfxBytes = ProtectedData.Unprotect(wrapped, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);

        return new X509Certificate2(
            pfxBytes,
            password: (string?)null,
            keyStorageFlags: X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.MachineKeySet);
    }

    private bool ValidateServerCertificate(HttpRequestMessage req, X509Certificate2? cert,
        X509Chain? chain, System.Net.Security.SslPolicyErrors errors)
    {
        if (cert is null)
        {
            _log.LogError("Vendor server sertifikat təqdim etmədi.");
            return false;
        }

        if (errors != System.Net.Security.SslPolicyErrors.None)
        {
            _log.LogError("Vendor server sertifikat chain xətası: {Errors}", errors);
            return false;
        }

        if (string.IsNullOrEmpty(_serverPin))
        {
            // Konstruktor bu vəziyyətə YALNIZ açıq razılıq env-i ilə icazə verir. Hər handshake
            // üçün yazırıq: bir dəfəlik açılış xəbərdarlığı jurnalın içində itir, sonra isə
            // «pinning işləyir» zənn edilir.
            _log.LogError("VENDOR_PINNING_SKIPPED — {Env} açıq şəkildə söndürülüb, sertifikat pin yoxlanılmadı.",
                PinDisableEnvVar);
        }
        else
        {
            var leafThumbprint = ComputeSha256Thumbprint(cert);
            if (!string.Equals(leafThumbprint, _serverPin, StringComparison.Ordinal))
            {
                _log.LogError("Vendor server pinning uğursuz. Gözlənilən {Expected}, gələn {Actual}.",
                    _serverPin, leafThumbprint);
                return false;
            }
        }
        return true;
    }

    internal static string ComputeSha256Thumbprint(X509Certificate2 cert)
    {
        var hash = SHA256.HashData(cert.RawData);
        return Convert.ToHexString(hash);
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class VerifyResponse
    {
        public string? status { get; set; }
        public DateTimeOffset next_check_at { get; set; }
        public int grace_days { get; set; }
        public string? reason { get; set; }
    }

    private sealed class BroadcastResponse
    {
        public Guid id { get; set; }
        public Guid tenant_id { get; set; }
        public string target_version { get; set; } = string.Empty;
        public DateTimeOffset issued_at { get; set; }
        public DateTimeOffset force_restart_at { get; set; }
        public Guid issued_by { get; set; }
    }

    private sealed class BroadcastEnvelopeResponse
    {
        public BroadcastResponse? update { get; set; }
        public bool kill_switch_pending { get; set; }
        public DateTimeOffset? kill_switch_effective_at { get; set; }
        public string? data_export_url { get; set; }
    }

    public void Dispose() => _http.Dispose();
}
