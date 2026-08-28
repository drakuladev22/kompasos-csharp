using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.BreakGlass;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC v2 Faza 5.4 — Fövqəladə giriş sətirlərinin repository portu.
/// <para>
/// <b>Trustee reyestri AYRICA yoxlanır:</b> sorğu vermək istəyən şəxsin trustee kimi
/// təyin edildiyini <see cref="FindActiveTrusteeAsync"/> qaytarır. Reyestrə əlavə etmək
/// <c>can_manage_break_glass</c> (yalnız Root) səlahiyyəti tələb edir.
/// </para>
/// </summary>
public interface IBreakGlassRepository
{
    /// <summary>İşçi bu tenant üçün aktiv ehtiyat-admin siyahısındadır?</summary>
    Task<BreakGlassTrustee?> FindActiveTrusteeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    /// <summary>Aylıq tavan yoxlaması üçün: verilmiş ayda TƏSDİQLƏNMİŞ sayğac.</summary>
    Task<int> CountApprovedGrantsInMonthAsync(Guid tenantId, Guid employeeId, int year, int month, CancellationToken ct = default);

    Task<BreakGlassGrant?> GetGrantAsync(Guid tenantId, Guid grantId, CancellationToken ct = default);

    /// <summary>Aktiv (approve olunmuş, vaxtı çatmamış) səlahiyyəti tap.</summary>
    Task<BreakGlassGrant?> FindActiveGrantAsync(Guid tenantId, Guid employeeId, DateTimeOffset now, CancellationToken ct = default);

    Task SaveGrantAsync(BreakGlassGrant grant, CancellationToken ct = default);
    Task SaveTrusteeAsync(BreakGlassTrustee trustee, CancellationToken ct = default);
}
