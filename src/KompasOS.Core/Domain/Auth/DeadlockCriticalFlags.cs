using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Auth;

/// <summary>Bir kritik flag və onun İTİRİLMƏSİNİN nəticəsi (Python <c>DEADLOCK_CRITICAL_FLAGS</c> sətri).</summary>
/// <param name="FlagCode">DB açarı (<see cref="PermissionCatalog.ByDbKey"/> ilə eynidir).</param>
/// <param name="ImpactAz">Flag itiriləndə NƏ dayanır — istifadəçiyə göstərilən mətn.</param>
public sealed record DeadlockCriticalFlag(string FlagCode, string ImpactAz);

/// <summary>
/// İTİRİLMƏSİ İŞ AXININI ƏBƏDİ DAYANDIRAN flaglar (AF-1) — Python
/// <c>domain/value_objects/authorization.DEADLOCK_CRITICAL_FLAGS</c> köçürməsi.
/// <para>
/// <b>NİYƏ SİYAHI, NİYƏ TƏK FLAG DEYİL:</b> <see cref="KompasOS.Core.UseCases.DualControlDeadlockGuardUseCase"/>
/// əvvəl yalnız <c>can_approve_dual_control_override</c> sayğacına baxırdı. Halbuki eyni struktur
/// boşluq DİGƏR qapılarda da var: aşağı pilləli admin bir flagın son daşıyıcısını (a) fərdi DENY
/// override-ı ilə, (b) rol dəstindən çıxarmaqla itirə bilər — hər ikisi Self-Escalation Guard-dan
/// AZADDIR, çünki o, yalnız səlahiyyət ARTIRMAĞI kəsir. Nəticə sükutlu deadlock-dur.
/// </para>
/// <para>
/// <b>SİYAHI UYDURULMUR — MEYAR BUDUR:</b> bura YALNIZ o flag düşür ki, (1) bir iş axınının YEGANƏ
/// qapısı olsun və (2) daşıyıcısı qalmayanda həmin axın ÖZ-ÖZÜNƏ bağlana bilməsin — yəni gözləyən
/// sətirlər başqa yolla son hala çatmasın. <c>can_manage_employees</c> BURADA YOXDUR: onun
/// itirilməsi əməliyyatı çətinləşdirir, lakin GÖZLƏYƏN sətir yaratmır.
/// <c>can_approve_transfer_request</c> də QƏSDƏN DÜŞMÜR — işçi öz köçürmə sorğusunu ÖZÜ geri çəkə
/// bilir (<c>withdraw()</c>), sətir <c>WITHDRAWN</c> halına keçərək son hala çatır. Gələcəkdə yeni
/// təsdiq flag-i əlavə edən şəxs ƏVVƏLCƏ soruşmalıdır: «sorğunu YARADAN tərəf onu ləğv edə
/// bilirmi?» Cavab "bəli"dirsə, flag BURAYA DÜŞMÜR.
/// </para>
/// <para>
/// <b>SIRA SABİTDİR:</b> audit və ekran sətirləri hər icrada eyni ardıcıllıqda görünsün deyə
/// <see cref="Ordered"/> siyahısı Python lüğətinin insertion-order-ini hərfən saxlayır.
/// <see cref="FrozenDictionary{TKey,TValue}"/> sıra zəmanəti VERMİR — ona görə axtarış üçün
/// ayrıca <see cref="ByFlagCode"/>, iterasiya üçün <see cref="Ordered"/> var.
/// </para>
/// </summary>
public static class DeadlockCriticalFlags
{
    /// <summary>Dual-control təsdiq flag-i — Python <c>DUAL_CONTROL_APPROVAL_FLAG</c>.</summary>
    public const string DualControlApprovalFlag = "can_approve_dual_control_override";

    private static readonly DeadlockCriticalFlag[] _ordered =
    {
        new(DualControlApprovalFlag,
            "30 dəqiqədən çox fərq yaradan manual vaxt düzəlişləri təsdiqsiz qalacaq"),
        new("can_approve_leave_appeal",
            "cərimə etirazları qərarsız qalacaq və həmin cərimələr hesabata düşməyəcək"),
        new("can_publish_fines",
            "aylıq icmal keçirilə bilməyəcək — cərimələr nəşr olunmayacaq və işçi onları görməyəcək"),
        new("can_verify_returns",
            "icazədən qayıdışlar təsdiqlənməyəcək və sorğular açıq qalacaq"),
        new("can_approve_shift_swap",
            "növbə dəyişmə sorğuları qərarsız qalacaq, işçi öz standart növbəsinə çıxmağa məcbur qalacaq"),
        new("can_approve_task_evidence",
            "yüklənmiş tapşırıq sübutları təsdiqsiz qalacaq — o cümlədən öz-düzəliş sorğuları (Faza 4.2) HEÇ VAXT qərara bağlanmayacaq"),
    };

    /// <summary>Kritik flaglar — Python lüğətinin SIRASI ilə (dəyişdirilməməlidir).</summary>
    public static IReadOnlyList<DeadlockCriticalFlag> Ordered => _ordered;

    /// <summary>Flag koduna görə axtarış (sıra zəmanəti YOXDUR — iterasiya üçün <see cref="Ordered"/>).</summary>
    public static readonly FrozenDictionary<string, DeadlockCriticalFlag> ByFlagCode =
        _ordered.ToDictionary(f => f.FlagCode, StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Verilmiş flag kodunun kritik siyahıda olub-olmaması.</summary>
    public static bool Contains(string flagCode) =>
        flagCode is not null && ByFlagCode.ContainsKey(flagCode);
}
