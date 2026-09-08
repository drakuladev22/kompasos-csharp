using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// KPI kataloqunu <c>system_limits.PERFORMANCE_REVIEW_KPI_CATALOG</c>-dan oxuyur.
///
/// <para>
/// <b>Nə sınmışdı:</b> açar elan olunmuşdu, <see cref="DefaultLimits"/>-də dəyəri vardı, həm
/// aqreqatın, həm use-case-in şərhində «Root konfiqurasiyalıdır» yazılırdı — LAKİN yeganə
/// implementasiya <c>InMemoryKpiCatalogProvider</c> idi və o, kodda sabit DÖRD KPI qaytarırdı.
/// Yəni müştəri öz göstəricilərini təyin edə bilmirdi; Root paneldə dəyər yazılırdı və
/// performans formasında heç nə dəyişmirdi.
/// </para>
///
/// <para>
/// <b>Format:</b> <c>KOD:Etiket;KOD2:Etiket2</c>. Nöqtəli vergül seçilib, çünki etiketdə
/// vergül təbii işlənir («İş keyfiyyəti, dəqiqlik»). Kod BÖYÜK hərfə çevrilir — aqreqat
/// bal lüğətini <c>StringComparer.Ordinal</c> ilə saxlayır, yəni «quality» və «QUALITY»
/// iki ayrı KPI kimi yazılardı.
/// </para>
///
/// <para>
/// <b>Boş/pozuq dəyər SÜKUTLA boş kataloqa çevrilmir:</b> boş kataloq
/// <see cref="PerformanceReviewsUseCase.SubmitReviewAsync"/>-i «heç bir tanınan KPI
/// göndərilməyib» istisnası ilə dayandırardı — yəni səhv yazılmış bir parametr bütün
/// qiymətləndirməni bloklayardı. Belə halda fallback tətbiq olunur və səbəb loglanır.
/// </para>
/// </summary>
public sealed class SystemLimitsKpiCatalogProvider : IKpiCatalogProvider
{
    /// <summary>
    /// Parametr oxunmadıqda işlədilən universal dəst (SPEC Faza 8 nümunəsi).
    /// <b>FALLBACK</b> — həqiqi mənbə <c>PERFORMANCE_REVIEW_KPI_CATALOG</c>.
    /// </summary>
    public static readonly IReadOnlyList<KpiDefinition> Fallback = new List<KpiDefinition>
    {
        new("QUALITY", "İş keyfiyyəti"),
        new("PUNCTUALITY", "Punktuallıq"),
        new("TEAMWORK", "Komanda işi"),
        new("INITIATIVE", "Təşəbbüs"),
    };

    /// <summary>
    /// Bir formada göstərilə bilən maksimum KPI. <b>Root parametri DEYİL</b> — ekran
    /// erqonomikasıdır: 30-dan çox sətir formanı qiymətləndirilməz uzunluğa çıxarardı.
    /// </summary>
    public const int MaxKpis = 30;

    private readonly ISystemLimits _limits;
    private readonly ILogger<SystemLimitsKpiCatalogProvider> _log;

    public SystemLimitsKpiCatalogProvider(
        ISystemLimits limits, ILogger<SystemLimitsKpiCatalogProvider> log)
    {
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<IReadOnlyList<KpiDefinition>> GetKpiCatalogAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        try
        {
            var scope = tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId);
            var raw = await _limits
                .GetStringAsync(scope, SystemLimitKey.PerformanceReviewKpiCatalog, ct)
                .ConfigureAwait(false);

            var parsed = Parse(raw);
            if (parsed.Count > 0) return parsed;

            _log.LogWarning(
                "KPI_CATALOG_UNPARSABLE value={Value} — fallback dəst tətbiq olunur.", raw);
            return Fallback;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Oxu alınmasa qiymətləndirmə DAYANMAMALIDIR — fallback dəst işləyir.
            _log.LogWarning(ex, "KPI_CATALOG_READ_FAILED — fallback dəst tətbiq olunur.");
            return Fallback;
        }
    }

    /// <summary>
    /// <c>KOD:Etiket;KOD2:Etiket2</c> formatını oxuyur. Təkrar kodlar ATILIR (ilk qalır) —
    /// eyni kod iki dəfə göndərilsəydi aqreqatın bal lüğəti onu üstələyərdi və hansı balın
    /// yazıldığı bilinməz olardı.
    /// </summary>
    internal static IReadOnlyList<KpiDefinition> Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<KpiDefinition>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<KpiDefinition>();

        foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(':', 2);
            var code = parts[0].Trim().ToUpperInvariant();
            if (code.Length == 0) continue;

            // Etiket verilməyibsə kodun özü göstərilir — boş etiket forma sətrini adsız qoyardı.
            var label = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : code;

            if (!seen.Add(code)) continue;
            result.Add(new KpiDefinition(code, label));
            if (result.Count >= MaxKpis) break;
        }

        return result;
    }
}
