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
/// <b>Server sertifikat pinning:</b> vendor serverinin SHA-256 leaf thumbprint-i env var
/// <c>VENDOR_SERVER_CERT_PIN</c>-də verilir. Yoxdursa handshake sistem trust chain-ə güvənir,
/// AMMA production-da PIN VACIBDIR (SPEC bölmə 2 tələbi) — konstruktor pin verilməmiş halı
/// log-da xəbərdarlıq edir.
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

    private readonly ILogger<MTlsVendorLicenseClient> _log;
    private readonly HttpClient _http;
    private readonly Uri _baseAddress;
    private readonly string? _serverPin;
    private readonly HttpClientHandler _handler;

    public MTlsVendorLicenseClient(ILogger<MTlsVendorLicenseClient> log)
    {
        _log = log;

        var baseAddress = Environment.GetEnvironmentVariable(ApiBaseEnvVar);
        if (string.IsNullOrWhiteSpace(baseAddress))
            throw new InvalidOperationException(
                $"{ApiBaseEnvVar} mühit dəyişəni verilməyib — vendor API ünvanı olmadan mTLS quraşdırıla bilməz.");
        _baseAddress = new Uri(baseAddress, UriKind.Absolute);

        _serverPin = Environment.GetEnvironmentVariable(ServerPinEnvVar)?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(_serverPin))
            _log.LogWarning("{Env} verilməyib — vendor server sertifikat pinning söndürülmüş halda işləyir (SPEC bölmə 2 tələbi POZULUB, yalnız dev üçün qəbul edilir).", ServerPinEnvVar);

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
                _log.LogWarning("Vendor license verify HTTP {Code} — offline grace məntiqi caller-da tətbiq edilməlidir.", (int)resp.StatusCode);
                // Unreachable statusu Core enum-unda yoxdur — grace istifadə edirik ki, caller
                // (LicenseStatusUseCase) öz retry siyasətini işə salsın.
                return new VendorLicenseVerification(
                    Status: TenantSubscriptionStatus.Grace,
                    NextCheckAt: DateTimeOffset.UtcNow.AddMinutes(2),
                    GraceDays: 0);
            }

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var body = await JsonSerializer.DeserializeAsync<VerifyResponse>(stream, JsonOpts, ct).ConfigureAwait(false);
            if (body is null)
                return new VendorLicenseVerification(TenantSubscriptionStatus.Grace, DateTimeOffset.UtcNow.AddMinutes(2), 0);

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
            _log.LogWarning(ex, "Vendor license verify uğursuz — tenant {Tenant}. Grace-ə düşür.", tenantId);
            return new VendorLicenseVerification(TenantSubscriptionStatus.Grace, DateTimeOffset.UtcNow.AddMinutes(2), 0);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new VendorLicenseVerification(TenantSubscriptionStatus.Grace, DateTimeOffset.UtcNow.AddMinutes(2), 0);
        }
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
        catch (HttpRequestException)
        {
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

        if (!string.IsNullOrEmpty(_serverPin))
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
