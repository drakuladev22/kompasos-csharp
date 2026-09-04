using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// Y-39 — vendor API-nin ƏLÇATMAZ olduğu müddətin YERLİ, DAVAMLI sayğacı.
///
/// <para>
/// <b>Problem:</b> <see cref="MTlsVendorLicenseClient"/> hər şəbəkə xətasında
/// <c>TenantSubscriptionStatus.Grace</c> qaytarırdı və heç yerdə «nə vaxtdan bəri əlçatmazdır»
/// yazılmırdı. Yəni vendor API əbədi əlçatmaz olsa (DNS bloku, firewall, hosts faylı)
/// tətbiq SONSUZ Grace-də işləyirdi — lisenziya tətbiqi faktiki olaraq söndürülmüş olurdu.
/// </para>
///
/// <para>
/// <b>Niyə YERLİ fayl, DB deyil:</b> sayğac məhz DB/şəbəkə əlçatmaz olduğu halda lazımdır.
/// Vəziyyəti Postgres-də saxlasaydıq, offline halda oxuya bilməzdik.
/// </para>
///
/// <para>
/// <b>Niyə şifrəli:</b> fayl açıq JSON olsaydı, istifadəçi <c>first_unreachable_utc</c> sahəsini
/// notepad-lə irəli çəkib grace-i sonsuz uzada bilərdi. <see cref="SecretCipher"/> (AES-256-GCM,
/// açar DPAPI ilə wrap olunmuş) həm gizlilik, həm də AUTENTİKLİK verir: dəyişdirilmiş fayl
/// deşifrə olunmur və «pozulmuş vəziyyət» kimi qeyd olunur.
/// </para>
///
/// <para>
/// <b>Pozulmuş/silinmiş fayl fail-closed oxunur:</b> vəziyyət yoxdursa sayğac SIFIRDAN
/// başlamır — o zaman faylı silmək grace-i yeniləmək üçün kifayət edərdi. Əvəzinə həmin an
/// «ilk əlçatmazlıq» kimi yazılır və səbəb <c>LogWarning</c> ilə görünür; yəni faylı silmək
/// yalnız bir dəfə, bir grace pəncərəsi qazandırır və izi qalır.
/// </para>
///
/// <para>
/// <b>Konkurrensiya:</b> yazı <see cref="SemaphoreSlim"/> ilə seriallaşdırılır (tək-yazıcı
/// intizamı) və fayl atomik əvəzləmə ilə yazılır — yarımçıq yazı bütün vəziyyəti itirərdi.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EncryptedLicenseStateStore : IVendorLicenseStateStore, IDisposable
{
    public const string FileName = "license-state.dat";

    private readonly string _path;
    private readonly SecretCipher _cipher;
    private readonly ILogger<EncryptedLicenseStateStore> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public EncryptedLicenseStateStore(SecretCipher cipher, ILogger<EncryptedLicenseStateStore> log, string? path = null)
    {
        _cipher = cipher ?? throw new ArgumentNullException(nameof(cipher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS", FileName);
    }

    public async Task<VendorLicenseOfflineState> ReadAsync(Guid tenantId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = ReadAllUnsafe();
            return all.TryGetValue(Key(tenantId), out var entry)
                ? entry.ToState()
                : VendorLicenseOfflineState.Empty;
        }
        finally { _gate.Release(); }
    }

    public async Task<VendorLicenseOfflineState> RecordSuccessAsync(
        Guid tenantId, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = ReadAllUnsafe();
            // Uğur sayğacı SIFIRLAYIR — grace pəncərəsi yalnız fasiləsiz əlçatmazlığı ölçür.
            var entry = new Entry
            {
                LastSuccessUtc = atUtc,
                FirstUnreachableUtc = null,
                ConsecutiveFailures = 0,
            };
            all[Key(tenantId)] = entry;
            WriteAllUnsafe(all);
            return entry.ToState();
        }
        finally { _gate.Release(); }
    }

    public async Task<VendorLicenseOfflineState> RecordUnreachableAsync(
        Guid tenantId, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = ReadAllUnsafe();
            var key = Key(tenantId);
            all.TryGetValue(key, out var existing);

            var anchor = existing?.FirstUnreachableUtc;
            if (anchor is null)
            {
                anchor = atUtc;
            }
            else if (atUtc < anchor)
            {
                // Saat GERİ çəkilib: mövcud lövbər saxlanılır. Lövbəri «indi»yə çəksəydik,
                // saatı geri atmaq grace-i sonsuz uzatmağın hazır resepti olardı.
                _log.LogWarning(
                    "LICENSE_STATE_CLOCK_ROLLBACK tenant={Tenant} anchor={Anchor:o} now={Now:o} — " +
                    "lövbər dəyişdirilmir.", tenantId, anchor.Value, atUtc);
            }

            var entry = new Entry
            {
                LastSuccessUtc = existing?.LastSuccessUtc,
                FirstUnreachableUtc = anchor,
                ConsecutiveFailures = (existing?.ConsecutiveFailures ?? 0) + 1,
            };
            all[key] = entry;
            WriteAllUnsafe(all);
            return entry.ToState();
        }
        finally { _gate.Release(); }
    }

    public void Dispose() => _gate.Dispose();

    // ───────────────────────────── fayl ─────────────────────────────

    private static string Key(Guid tenantId) => tenantId.ToString("D");

    /// <summary>Qıfıl ALTINDA çağırılır. Oxunmayan fayl boş lüğət kimi qaytarılır — səbəb loglanır.</summary>
    private Dictionary<string, Entry> ReadAllUnsafe()
    {
        if (!File.Exists(_path)) return new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            var json = _cipher.Decrypt(File.ReadAllText(_path));
            return JsonSerializer.Deserialize<Dictionary<string, Entry>>(json)
                   ?? new Dictionary<string, Entry>(StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            // Deşifrə/parse xətası = ya açar rotasiyası, ya da FAYLA ƏL GƏZDİRİLİB.
            // Hər iki halda vəziyyət etibarsızdır və sıfırdan başlayır, LAKİN səbəb görünür.
            _log.LogWarning("LICENSE_STATE_UNREADABLE error={ExType} — vəziyyət sıfırdan qurulur.",
                ex.GetType().Name);
            return new Dictionary<string, Entry>(StringComparer.Ordinal);
        }
    }

    /// <summary>Qıfıl ALTINDA çağırılır. Atomik: müvəqqəti fayl → <see cref="File.Move(string,string,bool)"/>.</summary>
    private void WriteAllUnsafe(Dictionary<string, Entry> all)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var payload = _cipher.Encrypt(JsonSerializer.Serialize(all));
        var temp = _path + ".tmp";
        File.WriteAllText(temp, payload);
        File.Move(temp, _path, overwrite: true);
    }

    private sealed class Entry
    {
        public DateTimeOffset? LastSuccessUtc { get; set; }
        public DateTimeOffset? FirstUnreachableUtc { get; set; }
        public int ConsecutiveFailures { get; set; }

        public VendorLicenseOfflineState ToState() =>
            new(LastSuccessUtc, FirstUnreachableUtc, ConsecutiveFailures);
    }
}
