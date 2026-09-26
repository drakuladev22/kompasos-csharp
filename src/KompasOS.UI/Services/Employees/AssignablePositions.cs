using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.UI.Services.Employees;

/// <summary>
/// Aktorun təyin edə biləcəyi vəzifələr — BAZADAKI sətirlərdən.
///
/// <para>
/// <b>Nə sınmışdı (2026-09-25 jurnalı, <c>23503 employees_position_id_fkey</c>):</b>
/// «Vəzifə dəyişdir» və toplu «Vəzifə dəyişikliyi» seçilən rol üçün
/// <c>Position.CreateSystemRole(role)</c> çağırırdı. O fabrik YADDAŞDA yeni vəzifə qurur və
/// ona TƏSADÜFİ <c>Guid.NewGuid()</c> verir — həmin ID <c>kompasos.positions</c>-da yoxdur,
/// ona görə baza <c>employees.position_id</c> yazısını xarici açarla rədd edirdi və heç bir
/// vəzifə dəyişikliyi baş tutmurdu. Həmin fabrik yalnız İCAZƏ yoxlaması üçün sintetik aktor
/// qurmağa yarayır; yazıya gedən vəzifə HƏMİŞƏ bazadakı sətir olmalıdır.
/// </para>
///
/// <para>
/// <b>Süzgəc — <c>RoleGuard</c>-ın ekran güzgüsü:</b> yalnız aktiv və aktordan CİDDİ aşağı
/// pillədəki vəzifələr («görmək = səlahiyyət»). Həqiqi qapı
/// <c>UserManagementUseCase.AssertMayAssignPosition</c>-dadır. Root vəzifəsi heç vaxt
/// təklif olunmur: o, təchizatçı pilləsidir və müştəri işçisinə verilmir.
/// </para>
/// </summary>
public static class AssignablePositions
{
    public static IReadOnlyList<Position> For(SystemRole actorRole, IEnumerable<Position> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        return all
            .Where(p => p.IsActive)
            .Where(p => p.EffectiveSystemRole != SystemRole.Root)
            .Where(p => RolePriority.Outranks(actorRole, p.EffectiveSystemRole))
            .OrderBy(p => p.Priority)
            .ThenBy(p => p.NameAz, StringComparer.CurrentCulture)
            .ToList();
    }

    /// <summary>
    /// Açılan siyahıdakı ad.
    ///
    /// <para>
    /// <b>Sistem vəzifəsi</b> — <see cref="RoleDisplayName"/>-dən (işçi cədvəli ilə EYNİ ad).
    /// Bazadakı <c>name_az</c> sistem sətirlərində kod kimidir: real hesabla sınaqda siyahı
    /// «HR_Admin» göstərirdi, yanındakı cədvəl isə «HR Admini» — eyni vəzifə iki adla.
    /// </para>
    /// <para>
    /// <b>Xüsusi vəzifə</b> — öz adı; sistem rolundan fərqlənirsə pillə mötərizədə yazılır ki,
    /// «Kassir»in hansı səlahiyyət pilləsində olduğu görünsün.
    /// </para>
    /// </summary>
    public static string Label(Position p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var tier = RoleDisplayName.For(p.EffectiveSystemRole);
        if (p.IsSystem) return tier;
        return string.Equals(p.NameAz, tier, StringComparison.CurrentCultureIgnoreCase)
            ? p.NameAz
            : $"{p.NameAz} ({tier})";
    }
}
