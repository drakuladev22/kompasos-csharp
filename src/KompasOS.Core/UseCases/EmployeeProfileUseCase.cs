using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC v2 Faza 2.8 — İşçi Detal Paneli giriş nəzarəti (Python <c>employee_profile.py</c> köçürməsi).
/// <para>
/// Panel tətbiqin İSTƏNİLƏN yerindən açıla bilir (Cərimələrim, Camera Dashboard,
/// lider-lövhə, Aylıq Cərimə İcmalı…). Ona görə icazə yoxlaması BİR yerdə olmalıdır —
/// hər çağırış nöqtəsində təkrar yazılsaydı, biri gec-tez unudulardı.
/// </para>
/// <para>
/// <b>Qayda:</b>
/// <list type="bullet">
/// <item>öz profili → HƏMİŞƏ açıqdır, flag TƏLƏB OLUNMUR;</item>
/// <item>başqasının profili → <c>can_view_employee_reports</c> TƏLƏB OLUNUR;</item>
/// <item>Mağaza Meneceri → flag var, LAKİN yalnız ÖZ mağazasının işçiləri;</item>
/// <item>Kamera Nəzarətçisi / Satıcı → defolt flag YOX → yalnız özünü görür.</item>
/// </list>
/// </para>
/// <para>
/// <b>Niyə UI-da gizlətmək kifayət deyil:</b> <see cref="EmployeeProfileView.DateOfBirth"/>
/// həssas PII-dir. Yalnız UI-da gizlədilsəydi, panelin sorğusu onu yenə şəbəkə üzərindən
/// göndərərdi. Ona görə SƏHİFƏ deyil, MƏLUMAT süzülür — icazəsiz sahələr
/// ÜMUMİYYƏTLƏ doldurulmur.
/// </para>
/// </summary>
public sealed class EmployeeProfileUseCase
{
    /// <summary>Bu rollar flag-ə sahib olsalar da yalnız öz mağazalarını görürlər.</summary>
    private static readonly IReadOnlySet<SystemRole> StoreScopedRoles =
        new HashSet<SystemRole> { SystemRole.StoreManager };

    private readonly IServerClock _clock;

    public EmployeeProfileUseCase(IServerClock clock)
    {
        _clock = clock;
    }

    public async Task<bool> CanViewAsync(Employee viewer, Employee subject, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        return CanView(viewer, subject, now);
    }

    /// <summary>Panelin məzmununu qurur. İcazə yoxdursa <see cref="UnauthorizedAccessException"/>.</summary>
    public async Task<EmployeeProfileView> BuildViewAsync(
        Employee viewer, Employee subject, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (!CanView(viewer, subject, now))
            throw new UnauthorizedAccessException(
                $"İşçi profilinə giriş rədd edildi (viewer={viewer.Id}, subject={subject.Id}).");

        var isSelf = viewer.Id == subject.Id;

        // HESAB ADI (login) — öz profilində VƏ hesabları idarə edən rola görünür.
        //
        // Niyə hər profil baxanına YOX: login girişin yarısıdır (parol/PIN ikinci yarı).
        // Profilə baxmaq icazəsi (`can_view_employee_reports`, məs. mağaza meneceri)
        // hesabları idarə etmək demək deyil — «görmək = səlahiyyət» qaydası. İdarə edən
        // (`can_manage_employees`: HR, Admin, CEO) isə hesabı onsuz da yaradır/sıfırlayır;
        // adı bilmədən şikayətə («daxil ola bilmirəm») baxa bilmir.
        var canSeeAccount = isSelf || viewer.HasPermission(Permission.CanManageEmployees, now);

        return new EmployeeProfileView(
            EmployeeId: subject.Id,
            FullName: subject.FullName,
            RoleCode: subject.Position.Code,
            RoleNameAz: subject.Position.NameAz,
            StoreId: subject.StoreId,
            ProfilePhotoUrl: subject.ProfilePhotoUrl,
            IsActive: subject.IsActive,
            HireDate: subject.HireDate,
            DateOfBirth: subject.DateOfBirth,
            NotificationEmail: isSelf ? subject.NotificationEmail : null,
            IsSelf: isSelf,
            Username: canSeeAccount ? subject.Username : null,
            CanSeeAccount: canSeeAccount);
    }

    /// <summary>Siyahı görünüşlərində kliklənə bilən ID-lər (əvvəlcədən süzgəc).</summary>
    public IReadOnlyList<Guid> VisibleEmployeeIds(
        Employee viewer, IEnumerable<Employee> candidates, DateTimeOffset nowUtc)
    {
        var result = new List<Guid>();
        var hasReports = viewer.HasPermission(Permission.CanViewEmployeeReports, nowUtc);
        var scoped = StoreScopedRoles.Contains(viewer.Position.EffectiveSystemRole);
        foreach (var candidate in candidates)
        {
            if (candidate.Id == viewer.Id) { result.Add(candidate.Id); continue; }
            if (!hasReports) continue;
            if (scoped)
            {
                if (viewer.StoreId is not null && candidate.StoreId == viewer.StoreId)
                    result.Add(candidate.Id);
            }
            else
            {
                result.Add(candidate.Id);
            }
        }
        return result;
    }

    private static bool CanView(Employee viewer, Employee subject, DateTimeOffset now)
    {
        if (viewer.Id == subject.Id) return true;
        if (!viewer.HasPermission(Permission.CanViewEmployeeReports, now)) return false;
        if (StoreScopedRoles.Contains(viewer.Position.EffectiveSystemRole))
        {
            // Mağaza meneceri şirkət-üzrə siyahılarda başqa mağazanın işçisinin adını GÖRƏ bilər —
            // amma PROFİLİNİ açmamalıdır.
            return viewer.StoreId is not null
                   && subject.StoreId is not null
                   && viewer.StoreId == subject.StoreId;
        }
        return true;
    }
}

/// <summary>
/// Panelin göstərdiyi məlumat. <see cref="DateOfBirth"/> icazə süzgəcinin YAZILI izidir —
/// gələcəkdə əlavə həssas sahələr (məs. ünvan) buraya daxil olarsa, süzgəc kodda tək yerdə tətbiq olunur.
///
/// <para>
/// <see cref="NotificationEmail"/> YALNIZ öz profilində doldurulur, başqasının profilində
/// həmişə <c>null</c>-dur. Səbəb eyni süzgəc prinsipidir: e-poçt şəxsi əlaqə məlumatıdır və
/// onu görmək profilə baxmaq icazəsi ilə eyni şey deyil. Redaktə qapısı da buna söykənir —
/// işçi yalnız ÖZ ünvanını dəyişir (<c>UserManagementUseCase.UpdateOwnContactAsync</c>).
/// </para>
///
/// <para>
/// <see cref="Username"/> — eyni süzgəc: öz profilində və <c>can_manage_employees</c>
/// daşıyana doldurulur, qalanlarına <c>null</c> (bax <see cref="EmployeeProfileUseCase.BuildViewAsync"/>).
/// </para>
/// </summary>
public sealed record EmployeeProfileView(
    Guid EmployeeId,
    string FullName,
    string RoleCode,
    string RoleNameAz,
    Guid? StoreId,
    string? ProfilePhotoUrl,
    bool IsActive,
    DateOnly? HireDate,
    DateOnly? DateOfBirth,
    string? NotificationEmail,
    bool IsSelf,
    string? Username = null,
    bool CanSeeAccount = false)
{
    /// <summary>
    /// Hesab adı sətrinin mətni: login varsa özü, yoxdursa «yalnız PIN». <c>null</c> —
    /// baxanın hesabı görmək səlahiyyəti yoxdur və sətir ÜMUMİYYƏTLƏ göstərilmir
    /// («hesab yoxdur» yazmaq da məlumat sızdırardı).
    /// </summary>
    public string? AccountText => !CanSeeAccount
        ? null
        : string.IsNullOrWhiteSpace(Username) ? "Hesab yoxdur — yalnız PIN ilə daxil olur" : Username;
}
