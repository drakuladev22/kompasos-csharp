using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Exports;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// kompas1.md Faza 8 — pre-export doğrulama, düzəliş, müqayisə, rol filtri.
/// <para>
/// <b>Doğrulama BLOKLAMIR — son qərar HR-dədir:</b> şübhəli sətirlər findings-də
/// qayıdır və istifadəçi «[Təsdiqlə və Export Et]» ilə davam edir.
/// </para>
/// <para>
/// <b>Düzəliş sətirlərə tətbiq olunur, mənbə cədvəlinə YAZILMIR:</b> attendance_records
/// KAMERA-TƏSDİQLİ FAKTdır; HR-in bir kliklə onu dəyişməsi həmin təsdiqin dəyərini
/// sıfırlayardı. Model: fakt qalır, düzəliş onun ÜSTÜNDƏ AYRICA sətirdir, export
/// anında tətbiq olunur, hər iki rəqəm həmişə görünür, düzəlişin müəllifi/səbəbi audit-də.
/// </para>
/// </summary>
public sealed class ExportPreflightUseCase
{
    /// <summary>
    /// Faza 8 — səbəb minimum uzunluğu. DB CHECK-inin (>=10) güzgüsüdür və
    /// Root parametri deyil (Root onu aşağı endirsə bazanın rədd edəcəyi dəyər
    /// yazmağa icazə vermək olardı).
    /// </summary>
    public const int MinReasonLength = 10;

    private readonly IExportCorrectionRepository _corrections;
    private readonly IAuditLog _audit;
    private readonly IServerClock _clock;
    private readonly IPermissionService _permissions;

    public ExportPreflightUseCase(
        IExportCorrectionRepository corrections,
        IAuditLog audit,
        IServerClock clock,
        IPermissionService permissions)
    {
        _corrections = corrections;
        _audit = audit;
        _clock = clock;
        _permissions = permissions;
    }

    /// <summary>
    /// Manual düzəliş yazır (bənd D). Səbəb məcburidir və minimum uzunluq döşəməsi var.
    /// </summary>
    public async Task<ExportCorrectionResult> RecordCorrectionAsync(
        Guid tenantId, Guid actorId,
        Guid employeeId, DateOnly targetDate, string fieldCode,
        string? oldValue, string? newValue, string reason,
        string exportType = "attendance",
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ExportCorrectionResult(ExportCorrectionOutcome.UntrustedClock, null);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId,
                PermissionCatalog.DbKey(Permission.CanManageExportCorrections), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("export.correction.denied", actorId, auditScope, ct).ConfigureAwait(false);
            return new ExportCorrectionResult(ExportCorrectionOutcome.Denied, null);
        }

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            return new ExportCorrectionResult(ExportCorrectionOutcome.ReasonTooShort, null);

        var entry = new ExportCorrection(
            CorrectionId: Guid.NewGuid(),
            TenantId: tenantId,
            ExportType: exportType,
            EmployeeId: employeeId,
            TargetDate: targetDate,
            Field: fieldCode,
            OldValue: oldValue,
            NewValue: newValue,
            Reason: cleaned,
            CorrectedBy: actorId,
            CorrectedAt: now);

        await _corrections.SaveAsync(TenantScope.Create(tenantId), entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            $"EXPORT_CORRECTION_RECORDED:{entry.CorrectionId}:{fieldCode}", actorId, auditScope, ct).ConfigureAwait(false);
        return new ExportCorrectionResult(ExportCorrectionOutcome.Ok, entry);
    }

    /// <summary>
    /// EYNİ UZUNLUQDA əvvəlki aralıq (bax modul başlığı). 1–15 aprelin martın tamamı
    /// ilə müqayisəsi «icazəsiz qayıb iki dəfə az oldu» kimi yalan verərdi.
    /// </summary>
    public static (DateOnly Start, DateOnly End) PreviousRange(DateOnly rangeStart, int dayCount)
    {
        if (dayCount < 1) throw new ArgumentOutOfRangeException(nameof(dayCount));
        var end = rangeStart.AddDays(-1);
        var start = end.AddDays(-(dayCount - 1));
        return (start, end);
    }

    /// <summary>
    /// Rol filtri (bənd G). Boş kod → süzgəc yoxdur; kadr sətri tapılmayan işçi filtr
    /// aktiv olduqda düşür (əks halda «yalnız Satıcı» seçimi naməlum rollu adamları da gətirərdi).
    /// </summary>
    public static IReadOnlyList<ExportRowFacts> FilterByRole(
        IEnumerable<ExportRowFacts> rows, string? roleCode)
    {
        var wanted = (roleCode ?? string.Empty).Trim();
        if (wanted.Length == 0) return rows.ToArray();
        return rows.Where(r => string.Equals(r.PositionCode, wanted, StringComparison.OrdinalIgnoreCase))
                   .ToArray();
    }

    /// <summary>
    /// Bənd A — invariant yoxlamaları (mağazanın kritik qayıb faizini keçdiyi hallar).
    /// Bloklamır; yalnız findings yaradır.
    /// </summary>
    public static IReadOnlyList<ExportValidationFinding> Validate(
        IEnumerable<ExportRowFacts> rows,
        int rangeDayCount,
        ExportValidationThresholds thresholds)
    {
        if (rangeDayCount < 1) throw new ArgumentOutOfRangeException(nameof(rangeDayCount));
        var findings = new List<ExportValidationFinding>();

        // Neqativ dəyər Root konfiqurasiya səhvi olardı — həmin halda tavan/döşəmə saxlanılır.
        var pct = thresholds.StoreAbsencePct > 0 ? thresholds.StoreAbsencePct : 0.30m;
        var minEmployees = thresholds.StoreMinEmployees > 0 ? thresholds.StoreMinEmployees : 3;

        foreach (var group in rows.GroupBy(r => r.StoreId))
        {
            var list = group.Where(r => r.IsActive).ToArray();
            if (list.Length < minEmployees) continue;
            var totalAbsence = list.Sum(r => (long)r.AbsenceDays);
            var totalWorked = list.Sum(r => (long)r.WorkedDays);
            var denominator = (decimal)(totalAbsence + totalWorked);
            if (denominator <= 0) continue;
            var actual = (decimal)totalAbsence / denominator;
            if (actual > pct)
            {
                findings.Add(new ExportValidationFinding(
                    Code: "STORE_ABSENCE_ANOMALY",
                    MessageAz: $"Mağazanın icazəsiz qayıb payı {actual:P0} — hədd {pct:P0}.",
                    StoreId: group.Key));
            }
        }

        // Ayrı-ayrı sətirlərdəki qeyri-adi mənfi növbələr:
        foreach (var r in rows)
        {
            if (r.AbsenceDays > rangeDayCount)
                findings.Add(new ExportValidationFinding(
                    Code: "ABSENCE_EXCEEDS_RANGE",
                    MessageAz: $"İşçinin qayıb sayı ({r.AbsenceDays}) aralığın gün sayından ({rangeDayCount}) böyükdür.",
                    EmployeeId: r.EmployeeId,
                    StoreId: r.StoreId));
        }
        return findings;
    }

    /// <summary>Aralığın düzəlişlərini oxu — review-dən ayrı, daha ucuz yol.</summary>
    public Task<IReadOnlyList<ExportCorrection>> ListCorrectionsAsync(
        Guid tenantId, DateOnly start, DateOnly end,
        string exportType = "attendance",
        CancellationToken ct = default) =>
        _corrections.ListForRangeAsync(TenantScope.Create(tenantId), exportType, start, end, ct);
}

public enum ExportCorrectionOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    Denied = 2,
    ReasonTooShort = 3,
}

public sealed record ExportCorrectionResult(ExportCorrectionOutcome Outcome, ExportCorrection? Correction);

/// <summary>Manual düzəliş sətri (export_manual_corrections).</summary>
public sealed record ExportCorrection(
    Guid CorrectionId,
    Guid TenantId,
    string ExportType,
    Guid EmployeeId,
    DateOnly TargetDate,
    string Field,
    string? OldValue,
    string? NewValue,
    string Reason,
    Guid CorrectedBy,
    DateTimeOffset CorrectedAt);

/// <summary>export_manual_corrections repo portu.</summary>
public interface IExportCorrectionRepository
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(ExportCorrection entry, CancellationToken cancellationToken = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(
        Guid tenantId, string exportType, DateOnly start, DateOnly end,
        CancellationToken cancellationToken = default);

    /// <summary>Tenant-scope-lu append-only yazma — <c>AssertTenantMatch</c> cross-tenant fail-closed.</summary>
    Task SaveAsync(TenantScope tenantScope, ExportCorrection entry, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return SaveAsync(entry, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu range oxu — Root scope halında bütün tenant-lər.</summary>
    Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(
        TenantScope tenantScope, string exportType, DateOnly start, DateOnly end,
        CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListForRangeAsync(tid, exportType, start, end, cancellationToken);
#pragma warning restore CS0618
    }
}
