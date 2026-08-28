using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Exports;

/// <summary>
/// Bir export sətrinin doğrulama girişi — hesabat mühərriki NƏ hesabladısa, doğrulama
/// eyni rəqəmə baxmalıdır. Manual düzəliş EYNİ obyektdə "corrected_value" olaraq görünür
/// (fakt qalır, düzəliş onun üstündə ayrıca sətirdir).
/// </summary>
public sealed record ExportRowFacts(
    Guid EmployeeId,
    Guid? StoreId,
    string PositionCode,
    int AbsenceDays,
    int WorkedDays,
    bool IsActive);

/// <summary>
/// kompas1.md Faza 8, bənd A — pre-export invariant siqnalı.
/// <para>
/// Şübhəli sətir <b>bloklamır</b> — HR «[Təsdiqlə və Export Et]» ilə davam edə bilər.
/// Siqnal yalnız görünür və audit-lənir; qərar insana verilir.
/// </para>
/// </summary>
public sealed record ExportValidationFinding(
    string Code,
    string MessageAz,
    Guid? EmployeeId = null,
    Guid? StoreId = null);

/// <summary>Doğrulamanın Root parametrləri (fallback — real mənbə system_limits).</summary>
public sealed record ExportValidationThresholds(
    decimal StoreAbsencePct = 0.30m,
    int StoreMinEmployees = 3);

/// <summary>Rol filtri (bənd G) — ad yox, KOD üzrə (ad Root-dan dəyişdirilə bilər).</summary>
public sealed record RoleOption(string Code, string NameAz);

/// <summary>Bir metrikin dövr-üzrə fərqi (bənd F).</summary>
public sealed record MetricDelta(
    string MetricKey,
    string LabelAz,
    int Current,
    int Previous,
    bool HasBaseline = true,
    bool IsSignificant = false)
{
    public int Delta => Current - Previous;

    /// <summary>«+3» / «−1» / «—» (baza yoxdursa) — hazır mətn.</summary>
    public string DeltaTextAz()
    {
        if (!HasBaseline) return "—";
        var v = Delta;
        if (v == 0) return "0";
        // Tipoqrafik minus (`−`) — ekranda `+3` / `−1` cütü eyni eni tutur, sütun sürüşmür.
        return v > 0 ? $"+{v}" : $"−{Math.Abs(v)}";
    }
}
