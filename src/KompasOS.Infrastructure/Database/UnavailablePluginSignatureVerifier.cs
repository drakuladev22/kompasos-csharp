using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Plugins;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Plugin imza açarının konfiqurasiya adı — sirr MƏNBƏDƏ deyil, mühitdədir.
/// </summary>
public static class PluginSignatureKey
{
    /// <summary>
    /// HMAC paylaşılan açarı buradan oxunur. <b>Niyə mühit dəyişəni:</b> açar sirrdir və
    /// CLAUDE.md §5-ə görə mənbədə, XAML-də və commit olunan konfiqurasiyada ola bilməz.
    /// Vendor onu quraşdırma zamanı maşına yazır.
    /// </summary>
    public const string EnvVar = "KOMPASOS_PLUGIN_SIGNING_KEY";
}

/// <summary>
/// İmza açarı qurulmayanda işə düşən <b>FAIL-CLOSED</b> yoxlayıcı — hər paketi RƏDD edir.
///
/// <para>
/// <b>Nə sınmışdı:</b> istehsalat konteynerində <c>InMemoryPluginSignatureVerifier</c>
/// qeydiyyatlı idi. O, paket faylının MÖVCUD olmasını yoxlayıb HƏMİŞƏ
/// <c>Verified=true</c> qaytarır — öz sənədi «test/dev üçündür» deyir. Plugin isə
/// quraşdırma sihirbazının öz bannerinin dediyi kimi «sistemin ROOT icazələri ilə
/// işləyəcək». Yəni imzasız, istənilən mənşəli paket qəbul olunurdu və imza sahəsi
/// yalnız bəzək idi.
/// </para>
///
/// <para>
/// <b>Niyə «doğrulandı» demək əvəzinə RƏDD:</b> imza yoxlaması ya işləyir, ya da qapı
/// bağlı olmalıdır. Üçüncü variant — «yoxlaya bilmirəm, ona görə buraxıram» — imzanın
/// mövcud olma səbəbini tamamilə silir. Operator səbəbi AÇIQ görür (mesajda hansı
/// dəyişənin qurulacağı yazılıb), yəni bu, sükutlu blok deyil.
/// </para>
/// </summary>
public sealed class UnavailablePluginSignatureVerifier : IPluginSignatureVerifier
{
    internal const string ReasonAz =
        "Plugin imza açarı qurulmayıb — paket yoxlanıla bilmir və ona görə RƏDD edildi. "
        + "Açar " + PluginSignatureKey.EnvVar + " mühit dəyişənində verilməlidir.";

    private readonly ILogger<UnavailablePluginSignatureVerifier> _log;
    private bool _warned;

    public UnavailablePluginSignatureVerifier(ILogger<UnavailablePluginSignatureVerifier> log)
        => _log = log ?? throw new ArgumentNullException(nameof(log));

    public Task<PluginSignatureResult> VerifyAsync(
        string packagePath, PluginManifest manifest, string signatureHex,
        CancellationToken ct = default)
    {
        // Xəbərdarlıq BİR DƏFƏ: operator siyahını açanda hər sətir üçün təkrarlansaydı
        // jurnal dolar və real xətalar onların arasında itərdi.
        if (!_warned)
        {
            _warned = true;
            _log.LogWarning("PLUGIN_SIGNATURE_KEY_MISSING — {Reason}", ReasonAz);
        }

        return Task.FromResult(new PluginSignatureResult(false, string.Empty, ReasonAz));
    }
}
