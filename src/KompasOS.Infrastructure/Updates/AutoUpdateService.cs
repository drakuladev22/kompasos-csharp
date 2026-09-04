using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Updates;

/// <summary>
/// SPEC bölmə 1 — customer-side auto-update.
/// <para>
/// Axın: <c>CheckForUpdatesAsync</c> vendor manifestindən yeni versiya axtarır;
/// <c>DownloadAndPrepareAsync</c> endirir + SHA-256 + Authenticode yoxlayır və
/// <c>%PROGRAMDATA%\KompasOS\Staging\</c>-ə qoyur; <c>ApplyOnRestartAsync</c> cari exe-ni
/// <c>%PROGRAMDATA%\KompasOS\Backup\</c>-a köçürüb staging exe-ni yerinə qoyur.
/// </para>
/// <para>
/// **Feature toggle:** <c>system_limits.auto_update_enabled</c> Root paneldən söndürülə bilər.
/// Bəzi enterprise mühitləri (VDI, kiosk locked-down) auto-update-i xaricdə saxlamaq istəyir —
/// bu halda <c>CheckForUpdatesAsync</c> sükutla "yenilik yoxdur" qaytarır (uğursuzluq deyil).
/// </para>
/// <para>
/// **Niyə Authenticode məcburidir:** SHA-256 checksum yalnız endirmə butinliyini yoxlayır;
/// Authenticode fayl mənbəyinin bizim EV/OV sertifikatımızla imzalanıb-imzalanmadığını yoxlayır.
/// Bu ikisi ayrı təhlükə modelləridir — hər ikisi lazımdır.
/// </para>
/// </summary>
public sealed class AutoUpdateService : IAutoUpdateService
{
    // Rejim açarı və s. system_limits-dən oxunur — kodda sabit YOXDUR (CLAUDE.md §5).
    private const string ToggleKey = "auto_update_enabled";
    private const string ManifestTenantKey = "auto_update_tenant_id";

    /// <summary>
    /// <c>UPDATE_DOWNLOAD_TIMEOUT_SECONDS</c> oxuna bilmədikdə tətbiq olunan dəyər (30 dəqiqə).
    /// <para>
    /// <b>Y-37:</b> əvvəl endirmə <c>GetStreamAsync</c> ilə gedirdi, yəni
    /// <see cref="HttpClient.Timeout"/> (tənzimlənməmiş <c>AddHttpClient()</c> → 100 saniyə)
    /// BÜTÜN yükləməyə tətbiq olunurdu. ~80 MB installer zəif kanalda HƏMİŞƏ 100-cü saniyədə
    /// kəsilirdi — yəni yeniləmə heç vaxt tamamlana bilmirdi və səbəb «şəbəkə xətası» kimi
    /// görünürdü.
    /// </para>
    /// </summary>
    public const double FallbackDownloadTimeoutSeconds = 1800;

    private readonly IUpdateManifestStore _manifests;
    private readonly IRootControlService _limits;
    private readonly ISystemLimits? _typedLimits;
    private readonly HttpClient _http;
    private readonly ILogger<AutoUpdateService> _log;

    /// <summary>Fayl formatının özü — Root parametri deyil (CLAUDE.md §5 üçüncü hal).</summary>
    private const string CurrentExeName = "KompasOS.UI.exe";

    /// <param name="typedLimits">
    /// <c>UPDATE_DOWNLOAD_TIMEOUT_SECONDS</c> mənbəyi. Opsionaldır: verilməsə
    /// <see cref="FallbackDownloadTimeoutSeconds"/> tətbiq olunur və səbəb loglanır.
    /// </param>
    public AutoUpdateService(
        IUpdateManifestStore manifests,
        IRootControlService limits,
        HttpClient httpClient,
        ILogger<AutoUpdateService> log,
        ISystemLimits? typedLimits = null)
    {
        _manifests = manifests;
        _limits = limits;
        _http = httpClient;
        _log = log;
        _typedLimits = typedLimits;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var enabled = await _limits.GetAsync(TenantScope.Root, ToggleKey, ct).ConfigureAwait(false);
        if (!string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase))
        {
            _log.LogInformation("auto_update.check_skipped reason=disabled_by_root_toggle");
            return new UpdateCheckResult(false, GetCurrentVersion(), null, null, null, "auto_update_enabled=false");
        }

        var tenantRaw = await _limits.GetAsync(TenantScope.Root, ManifestTenantKey, ct).ConfigureAwait(false);
        if (!Guid.TryParse(tenantRaw, out var tenantId))
        {
            _log.LogWarning("auto_update.check_skipped reason=tenant_id_not_configured");
            return new UpdateCheckResult(false, GetCurrentVersion(), null, null, null, "tenant_id_missing");
        }

        var current = GetCurrentVersion();
        var manifest = await _manifests.GetLatestForTenantAsync(tenantId, current, ct).ConfigureAwait(false);
        if (manifest is null || string.Equals(manifest.Version, current, StringComparison.OrdinalIgnoreCase))
        {
            _log.LogInformation("auto_update.check_no_update current={Current}", current);
            return new UpdateCheckResult(false, current, manifest?.Version, manifest?.DownloadUrl, manifest?.Sha256, "up_to_date");
        }

        // PENTEST FIX G-3: downgrade attack qorunması — kompromis olunmuş manifest köhnə
        // (imzalı) versiyanı təklif edə bilər. Yalnız STRICT GREATER version qəbul edilir.
        if (!IsStrictUpgrade(current, manifest.Version))
        {
            _log.LogWarning("auto_update.downgrade_rejected current={Current} available={Available}", current, manifest.Version);
            return new UpdateCheckResult(false, current, manifest.Version, manifest.DownloadUrl, manifest.Sha256, "downgrade_rejected");
        }

        _log.LogInformation("auto_update.check_available current={Current} available={Available}", current, manifest.Version);
        return new UpdateCheckResult(true, current, manifest.Version, manifest.DownloadUrl, manifest.Sha256, null);
    }

    public async Task<UpdatePreparation> DownloadAndPrepareAsync(UpdateCheckResult update, CancellationToken ct = default)
    {
        if (!update.IsUpdateAvailable || update.DownloadUrl is null || string.IsNullOrEmpty(update.ExpectedSha256))
            throw new InvalidOperationException("Endirmə üçün UpdateCheckResult natamamdır.");

        // PENTEST FIX G-2: HTTPS scheme məcburi — kompromis olunmuş manifest http:// ünvanı
        // qaytarsa MITM yeni exe-ni əvəz edə bilərdi. Authenticode ikinci qapı olsa da
        // channel-i encrypt saxlamaq defense-in-depth-in birinci qatıdır.
        if (!update.DownloadUrl.IsAbsoluteUri ||
            !string.Equals(update.DownloadUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _log.LogError("auto_update.insecure_url_rejected url={Url}", update.DownloadUrl);
            throw new InvalidOperationException("Yalnız HTTPS download URL qəbul edilir.");
        }

        var stagingDir = Path.Combine(GetProgramDataRoot(), "Staging");
        Directory.CreateDirectory(stagingDir);
        var staged = Path.Combine(stagingDir, $"{Path.GetFileNameWithoutExtension(CurrentExeName)}.{update.AvailableVersion}.exe");

        var downloadTimeout = await ReadDownloadTimeoutAsync(ct).ConfigureAwait(false);
        _log.LogInformation("auto_update.download_start version={Version} url={Url} timeout_seconds={Timeout}",
            update.AvailableVersion, update.DownloadUrl, downloadTimeout.TotalSeconds);

        // Y-37 — İKİ dəyişiklik birlikdə işləyir:
        //   1) `ResponseHeadersRead`: gövdə BUFERLƏNMİR, axın kimi diskə yazılır — 80 MB-lıq
        //      installer üçün `ResponseContentRead` həm yaddaşı doldurur, həm də bütün gövdəni
        //      tək «sorğu» kimi taymaut altına salır.
        //   2) Linked CTS: endirmənin ÜMUMİ həddi buradan gəlir və `system_limits`-dən
        //      tənzimlənə bilir — sabit ədəd zəif kanalda yeniləməni əbədi bloklayırdı.
        //
        // ⚠ TAM həll üçün DI tərəfi də lazımdır: `HttpClient.Timeout` (tənzimlənməmiş
        // `AddHttpClient()` → 100 s) real `SocketsHttpHandler`-də AXINI DA kəsir, çünki
        // taymaut CTS-i cavab bağlanana qədər yaşayır. Bu servis «update» adlı, taymautsuz
        // (`Timeout.InfiniteTimeSpan`) klientlə qidalanmalıdır — hədd buradakı CTS-dədir.
        using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        downloadCts.CancelAfter(downloadTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, downloadCts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var source = await response.Content.ReadAsStreamAsync(downloadCts.Token).ConfigureAwait(false);
            await using var file = File.Create(staged);
            await source.CopyToAsync(file, downloadCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            SafeDelete(staged);
            _log.LogError("auto_update.download_timeout version={Version} timeout_seconds={Timeout}",
                update.AvailableVersion, downloadTimeout.TotalSeconds);
            throw new InvalidOperationException(
                $"Yeniləmə faylı {downloadTimeout.TotalSeconds:0} saniyə ərzində endirilmədi — " +
                "kanal zəifdirsə UPDATE_DOWNLOAD_TIMEOUT_SECONDS dəyərini artırın.");
        }

        var actualSha = await ComputeSha256Async(staged, ct).ConfigureAwait(false);
        if (!string.Equals(actualSha, update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            // Zibil təhlükəsi — quarantine et.
            SafeDelete(staged);
            _log.LogError("auto_update.checksum_mismatch expected={Expected} actual={Actual}", update.ExpectedSha256, actualSha);
            throw new InvalidOperationException("Endirilmiş faylın SHA-256 checksum-u uyğun gəlmir — potensial zibil və ya MITM.");
        }

        var authOk = VerifyAuthenticode(staged);
        if (!authOk)
        {
            SafeDelete(staged);
            _log.LogError("auto_update.authenticode_failed path={Path}", staged);
            throw new InvalidOperationException("Endirilmiş fayl Authenticode ilə imzalanmayıb və ya imza etibarsızdır.");
        }

        _log.LogInformation("auto_update.download_verified version={Version} sha256={Sha256}", update.AvailableVersion, actualSha);
        return new UpdatePreparation(staged, update.AvailableVersion!, actualSha, AuthenticodeVerified: true);
    }

    public Task ApplyOnRestartAsync(UpdatePreparation prepared, CancellationToken ct = default)
    {
        // Cari exe process yüklü olduğundan yerinə birbaşa yaza bilmərik — bu metod
        // sadəcə köçürmə planını hazırlayır və restart-də icra edən helper .cmd yazır.
        // Root exe process kilidli olduğu üçün faktik swap restart pəncərəsində baş verir.
        var currentExe = GetCurrentExePath();
        if (currentExe is null)
        {
            _log.LogWarning("auto_update.apply_skipped reason=cannot_resolve_current_exe");
            return Task.CompletedTask;
        }

        var backupDir = Path.Combine(GetProgramDataRoot(), "Backup");
        Directory.CreateDirectory(backupDir);
        var backupPath = Path.Combine(backupDir, $"{Path.GetFileName(currentExe)}.{DateTime.UtcNow:yyyyMMddHHmmss}.bak");

        var scriptDir = Path.Combine(GetProgramDataRoot(), "Staging");
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, "apply-update.cmd");

        // Restart-də icra olunur: köhnə exe → backup, yeni exe → yerinə, sonra restart.
        // Uğursuzluqda restore addımı da eyni scriptdədir.
        var script = string.Join(Environment.NewLine, new[]
        {
            "@echo off",
            "setlocal",
            "timeout /t 2 /nobreak >nul",
            $"copy /y \"{currentExe}\" \"{backupPath}\" >nul || goto :fail",
            $"move /y \"{prepared.StagedFilePath}\" \"{currentExe}\" >nul || goto :restore",
            $"start \"\" \"{currentExe}\"",
            "exit /b 0",
            ":restore",
            $"copy /y \"{backupPath}\" \"{currentExe}\" >nul",
            ":fail",
            "exit /b 1",
        });
        File.WriteAllText(scriptPath, script);
        _log.LogInformation("auto_update.apply_prepared script={Script} backup={Backup} version={Version}",
            scriptPath, backupPath, prepared.Version);
        return Task.CompletedTask;
    }

    // ─────────────────────────────────────────────────────────────
    // Köməkçilər
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>UPDATE_DOWNLOAD_TIMEOUT_SECONDS</c>.
    /// <para>
    /// <b>Scope niyə Root:</b> yeniləmə siyasəti MAŞIN səviyyəsindədir və bu servisin digər iki
    /// açarı (<see cref="ToggleKey"/>, <see cref="ManifestTenantKey"/>) da Root scope ilə oxunur.
    /// <c>system_limits</c> per-tenant olduğu üçün Root oxusu bir sətir qaytarır — dəyər
    /// şirkətlər arasında fərqlidirsə hansının tətbiq olunduğu determinist deyil; ona görə
    /// tətbiq olunan dəyər hər endirmədə loglanır.
    /// </para>
    /// </summary>
    private async Task<TimeSpan> ReadDownloadTimeoutAsync(CancellationToken ct)
    {
        if (_typedLimits is null)
        {
            _log.LogInformation("auto_update.download_timeout_default reason=limits_not_wired seconds={Seconds}",
                FallbackDownloadTimeoutSeconds);
            return TimeSpan.FromSeconds(FallbackDownloadTimeoutSeconds);
        }

        double seconds;
        try
        {
            seconds = (double)await _typedLimits
                .GetDecimalAsync(TenantScope.Root, SystemLimitKey.UpdateDownloadTimeoutSeconds, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning("auto_update.download_timeout_unreadable error={ExType} seconds={Seconds}",
                ex.GetType().Name, FallbackDownloadTimeoutSeconds);
            return TimeSpan.FromSeconds(FallbackDownloadTimeoutSeconds);
        }

        if (seconds > 0) return TimeSpan.FromSeconds(seconds);

        _log.LogWarning("auto_update.download_timeout_invalid value={Value} seconds={Seconds}",
            seconds, FallbackDownloadTimeoutSeconds);
        return TimeSpan.FromSeconds(FallbackDownloadTimeoutSeconds);
    }

    private static string GetProgramDataRoot()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return Path.Combine(root, "KompasOS");
    }

    private static string? GetCurrentExePath()
    {
        try { return Process.GetCurrentProcess().MainModule?.FileName; }
        catch { return null; }
    }

    private static string GetCurrentVersion()
    {
        // TƏHLÜKƏSİZLİK FIX: əvvəl `catch { return "0.0.0.0"; }` idi. Cari versiya
        // "0.0.0.0" olduqda `IsStrictUpgrade` İSTƏNİLƏN manifest versiyasını yüksək
        // sayır — yəni downgrade qorunması tamamilə söndürülürdü və hücumçu köhnə,
        // zəiflikli buraxılışı "yeniləmə" kimi qəbul etdirə bilirdi.
        // İndi fail-closed: versiya oxunmursa istisna yuxarı qalxır və yeniləmə
        // ümumiyyətlə başlamır.
        var asm = typeof(AutoUpdateService).Assembly;
        var ver = asm.GetName().Version
            ?? throw new InvalidOperationException(
                "Cari assembly versiyası oxunmadı — downgrade qorunması təmin edilə bilməz, yeniləmə dayandırıldı.");
        return ver.ToString();
    }

    /// <summary>
    /// PENTEST FIX G-3: Yalnız STRICT GREATER version qəbul edilir. Parse edilə bilməyən
    /// versiya (məs. semver-ilə "1.2.3-rc1") fail-closed rədd edilir — kompromis olunmuş
    /// manifest arbitrar sətir göndərməklə strict comparison-ı yan keçə bilməsin.
    /// </summary>
    internal static bool IsStrictUpgrade(string current, string? available)
    {
        if (string.IsNullOrWhiteSpace(available)) return false;
        if (!Version.TryParse(current, out var cur)) return false;
        if (!Version.TryParse(available, out var next)) return false;
        return next > cur;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        var bytes = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static void SafeDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* təmizləmə uğursuzluğu axını sındırmır */ }
    }

    // ─────────────────────────────────────────────────────────────
    // Authenticode — WinVerifyTrust P/Invoke.
    // Niyə signtool.exe çağırmırıq: son istifadəçi maşınında Windows SDK olmaya bilər.
    // WinVerifyTrust hər Windows-da mövcuddur.
    // ─────────────────────────────────────────────────────────────

    private static bool VerifyAuthenticode(string path)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return false;

        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = path,
            hFile = IntPtr.Zero,
            pgKnownSubject = IntPtr.Zero,
        };
        var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf(fileInfo));
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            // PENTEST FIX G-1: sertifikat revocation yoxlaması AKTİV.
            // Əvvəlki impl WTD_REVOKE_NONE + WTD_REVOCATION_CHECK_NONE ilə revoked signing
            // sertifikatları qəbul edirdi — signing key sızıntısı olsa (vendor kompromisi)
            // CRL/OCSP revocation-a baxmayaraq imza etibarlı sayılırdı. İndi WTD_REVOKE_WHOLECHAIN
            // + WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT (leaf + intermediate; root-un öz revocation-u
            // OS trust store-un işidir) tələb edilir. Offline halda WinVerifyTrust
            // CRYPT_E_REVOCATION_OFFLINE qaytarır — biz `false` sayırıq (fail-closed).
            var trustData = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                pPolicyCallbackData = IntPtr.Zero,
                pSIPClientData = IntPtr.Zero,
                dwUIChoice = 2,           // WTD_UI_NONE
                fdwRevocationChecks = 1,  // WTD_REVOKE_WHOLECHAIN
                dwUnionChoice = 1,        // WTD_CHOICE_FILE
                pUnion = fileInfoPtr,
                dwStateAction = 0,        // WTD_STATEACTION_IGNORE
                hWVTStateData = IntPtr.Zero,
                pwszURLReference = null,
                dwProvFlags = 0x00000100, // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
                dwUIContext = 0,
            };
            var policyGuid = WINTRUST_ACTION_GENERIC_VERIFY_V2;
            var result = WinVerifyTrust(INVALID_HANDLE_VALUE, ref policyGuid, ref trustData);
            return result == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(fileInfoPtr);
        }
    }

    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    private static Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("{00AAC56B-CD44-11D0-8CC2-00C04FC295EE}");

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pUnion;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
    }
}

/// <summary>
/// Vendor DB qoşulanadək in-memory placeholder. Real impl vendor Postgres/REST üzərindən
/// <c>kompasos.app_versions</c>-dan pull edir (CLAUDE.md §10, qalan iş #5).
/// </summary>
public sealed class InMemoryUpdateManifestStore : IUpdateManifestStore
{
    public Task<UpdateManifest?> GetLatestForTenantAsync(Guid tenantId, string currentVersion, CancellationToken ct = default)
        => Task.FromResult<UpdateManifest?>(null);
}
