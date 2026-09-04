using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// Dual-Control Deadlock Guard (SPEC bölmə 3, Faza 2.4) — Python <c>dual_control_guard.py</c> köçürməsi.
/// <para>
/// <b>PROBLEM (spesifikasiyadan):</b> «Tenant setup zamanı (və istifadəçi silinərkən/rolu
/// dəyişərkən) sistem yoxlayır ki, ikinci-təsdiq üçün lazım olan HR_Admin/CEO rolunda ən azı bir
/// aktiv istifadəçi mövcuddur. Əks halda «[Diqqət: Manual override təsdiqi üçün ikinci istifadəçi
/// tapılmadı]» xəbərdarlığı göstərilir ki, gözləyən override-lar sonsuza qədər təsdiqsiz
/// qalmasın (bu, real mağazada iş dayanmasına və təcili dəstək zənginə səbəb ola bilər).»
/// </para>
/// <para>
/// <b>TERMİN QEYDİ:</b> yuxarıdakı sitat spesifikasiyanın HƏRFİ mətnidir və olduğu kimi saxlanılır.
/// Faktiki interfeys mətni (<see cref="WarningTitleAz"/>) isə tam Azərbaycanca terminologiyadadır —
/// «manual override» əvəzinə «manual vaxt düzəlişi». Sitatı dəyişmək spesifikasiyaya istinadı
/// yalanlayardı.
/// </para>
/// <para>
/// <b>DAVRANIŞ QƏRARI:</b> bu guard əməliyyatı BLOKLAMIR, XƏBƏRDARLIQ verir. Səbəb: tenant
/// qurulmasının ilk anında (birinci istifadəçi yaradılarkən) təsdiqçi hələ mövcud olmur — sərt
/// bloklama quraşdırmanı tamamilə mümkünsüz edərdi. Lakin xəbərdarlıq SÜKUTLA keçmir: audit
/// jurnalına yazılır və bildiriş kanalına düşür.
/// </para>
/// </summary>
public sealed class DualControlDeadlockGuardUseCase
{
    public const string WarningTitleAz =
        "Diqqət: manual vaxt düzəlişinin təsdiqi üçün ikinci istifadəçi tapılmadı";

    public const string WarningBodyAz =
        "Hazırda `can_approve_dual_control_override` səlahiyyətinə malik aktiv " +
        "istifadəçi yoxdur. 30 dəqiqədən çox fərq yaradan manual vaxt düzəlişləri " +
        "təsdiqsiz qalacaq və mağazada iş dayana bilər. Ən azı bir HR_Admin və ya " +
        "CEO hesabı aktivləşdirin.";

    // Hadisə tipləri LİTERAL saxlanılır — mövcud audit sorğuları və bildiriş auditoriyası
    // məhz bu açarlara bağlıdır; dəyişsə, bağlar SÜKUTLA qırılardı.
    public const string EventDualControlDeadlockRisk = "DUAL_CONTROL_DEADLOCK_RISK";
    public const string EventPermissionCoverageGap = "PERMISSION_COVERAGE_GAP";
    public const string EventDualControlLastApproverRemoved = "DUAL_CONTROL_LAST_APPROVER_REMOVED";
    public const string EventPermissionLastHolderRemoved = "PERMISSION_LAST_HOLDER_REMOVED";

    private readonly IFlagHolderCounter _employees;
    private readonly IDeadlockGuardNotifier? _notifier;
    private readonly ISecurityEventRecorder? _securityEvents;
    private readonly IAuditLog _audit;

    /// <param name="employees">Aktiv flag daşıyıcılarını sayan port.</param>
    /// <param name="audit">Xəbərdarlıq izi — SÜKUTLA keçməməsinin birinci qatı.</param>
    /// <param name="notifier">Bildiriş kanalı (yoxdursa bildiriş göndərilmir, yoxlama işləyir).</param>
    /// <param name="securityEvents">
    /// <c>notifier</c> İLƏ EYNİ NAXIŞ (SEC-7) — bu sinfin çağırışları HƏMİŞƏ REAL vəziyyət
    /// yoxlamasıdır (<c>PermissionGuard</c>-dakı kimi UI-probe DUALLIĞI YOXDUR), ona görə
    /// <see cref="CheckAsync"/> içində QEYD-ŞƏRTSİZ yazılır — <c>notifier</c>in ÖZÜ də elə çağırılır.
    /// </param>
    public DualControlDeadlockGuardUseCase(
        IFlagHolderCounter employees,
        IAuditLog audit,
        IDeadlockGuardNotifier? notifier = null,
        ISecurityEventRecorder? securityEvents = null)
    {
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _notifier = notifier;
        _securityEvents = securityEvents;
    }

    // ─────────────────────────── YOXLAMA ─────────────────────────── //

    /// <summary>
    /// BÜTÜN kritik flagların örtüyünü yoxlayır və boşluq üçün xəbərdarlıq verir.
    /// <para>
    /// <b>AF-1 — NİYƏ BİR FLAGDAN SİYAHIYA:</b> əvvəl yalnız
    /// <c>can_approve_dual_control_override</c> sayılırdı. Boşluq MEXANİZMDƏ deyil, GİRİŞDƏ idi:
    /// eyni sükutlu deadlock digər qapılarda da mümkündür (bax <see cref="DeadlockCriticalFlags"/>)
    /// və heç biri Self-Escalation Guard-la tutulmurdu — o, yalnız səlahiyyət ARTIRMAĞI kəsir.
    /// </para>
    /// <para>
    /// <b>DUAL-CONTROL YOLU HƏRFƏN QORUNUR:</b> eyni audit açarı, eyni <c>security_events</c> tipi,
    /// eyni bildiriş kateqoriyası və eyni mətn (<see cref="WarningBodyAz"/>). Yalnız YENİ flaglar
    /// üçün ümumi açar işlədilir.
    /// </para>
    /// </summary>
    public async Task<DeadlockCheckResult> CheckAsync(
        TenantScope tenantScope, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var coverages = await CoveragesAsync(tenantScope, ct).ConfigureAwait(false);
        var approverCount = coverages
            .FirstOrDefault(item => item.FlagCode == DeadlockCriticalFlags.DualControlApprovalFlag)
            ?.HolderCount ?? 0;

        var missing = coverages.Where(item => !item.IsHealthy).ToList();
        foreach (var item in missing)
            await RecordGapAsync(tenantScope, item, ct).ConfigureAwait(false);
        await NotifyGapsAsync(tenantScope, missing, ct).ConfigureAwait(false);

        if (approverCount > 0)
            return new DeadlockCheckResult(approverCount, IsHealthy: true) { Coverages = coverages };

        return new DeadlockCheckResult(0, IsHealthy: false, WarningAz: WarningBodyAz) { Coverages = coverages };
    }

    /// <summary>
    /// Subyektin DAŞIDIĞI kritik flaglar itirilməzdən ƏVVƏL yoxlayır (AF-1/AF-8).
    /// <para>
    /// <see cref="CheckBeforeChangeAsync"/> ROL-a görə tək bir sual verirdi («təsdiqçini
    /// itiririkmi?»). Bu metod isə FLAG siyahısı alır — deməli custom rol da düzgün sayılır
    /// (AF-8: custom rol prioritetə xəritələnsə də, ROLUN KODU heç vaxt <c>HR_ADMIN</c> olmur və
    /// köhnə yoxlama onu görmürdü).
    /// </para>
    /// <para><b>BLOKLAMIR</b> — sinif başlığındakı qərar dəyişməyib: xəbərdarlıq verilir, qərarı insan verir.</para>
    /// </summary>
    /// <param name="losingFlags">
    /// Dəyişiklikdən SONRA subyektin daşımayacağı kritik flaglar (adətən onun HAZIRDA daşıdıqları).
    /// </param>
    public async Task<DeadlockCheckResult> CheckBeforeFlagLossAsync(
        TenantScope tenantScope, IReadOnlyCollection<string> losingFlags, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (losingFlags is null) throw new ArgumentNullException(nameof(losingFlags));

        var result = await CheckAsync(tenantScope, ct).ConfigureAwait(false);
        var losing = losingFlags
            .Where(DeadlockCriticalFlags.Contains)
            .ToHashSet(StringComparer.Ordinal);
        if (losing.Count == 0) return result;

        var emptied = new List<FlagCoverage>();
        foreach (var item in result.Coverages)
        {
            if (!losing.Contains(item.FlagCode) || item.HolderCount > 1) continue;
            // Bu dəyişiklikdən SONRA sıfır daşıyıcı qalacaq.
            emptied.Add(new FlagCoverage(item.FlagCode, 0, item.ImpactAz));
            await RaiseLastHolderAsync(tenantScope, item, ct).ConfigureAwait(false);
        }

        if (emptied.Count == 0) return result;

        var drained = emptied.Select(item => item.FlagCode).ToHashSet(StringComparer.Ordinal);
        var after = result.Coverages
            .Select(item => drained.Contains(item.FlagCode)
                ? new FlagCoverage(item.FlagCode, 0, item.ImpactAz)
                : item)
            .ToList();
        var dualLost = drained.Contains(DeadlockCriticalFlags.DualControlApprovalFlag);

        return new DeadlockCheckResult(
            ApproverCount: dualLost ? 0 : result.ApproverCount,
            IsHealthy: false,
            WarningAz: dualLost ? WarningBodyAz : emptied[0].WarningAz())
        {
            Coverages = after,
        };
    }

    /// <summary>
    /// İstifadəçi silinərkən/rolu dəyişərkən çağırılır (bölmə 3).
    /// <para>
    /// <b>QEYD — <c>Coverages</c> qəsdən BOŞ qalır:</b> son-təsdiqçi budağında Python da
    /// <c>coverages</c>-siz nəticə qaytarır. Boş siyahı «genişləndirilmiş yoxlama aparılmayıb»
    /// deməkdir, «hamısı sağlamdır» DEYİL — flag siyahısı lazımdırsa
    /// <see cref="CheckBeforeFlagLossAsync"/> çağırılmalıdır.
    /// </para>
    /// </summary>
    /// <param name="removingApprover">Dəyişiklik bir təsdiqçini itirəcəkmi.</param>
    public async Task<DeadlockCheckResult> CheckBeforeChangeAsync(
        TenantScope tenantScope, bool removingApprover, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var result = await CheckAsync(tenantScope, ct).ConfigureAwait(false);
        if (!removingApprover) return result;
        if (result.ApproverCount > 1) return result;

        // Bu dəyişiklikdən SONRA sıfır təsdiqçi qalacaq.
        var remaining = Math.Max(0, result.ApproverCount - 1);
        await _audit.WriteAsync(
            $"deadlock_guard.{EventDualControlLastApproverRemoved}:remaining={remaining}",
            null, tenantScope, ct).ConfigureAwait(false);

        if (_securityEvents is not null)
        {
            await _securityEvents.RecordAsync(
                tenantScope,
                EventDualControlLastApproverRemoved,
                new Dictionary<string, object?> { ["remaining_after_change"] = remaining },
                ct).ConfigureAwait(false);
        }

        return new DeadlockCheckResult(remaining, IsHealthy: false, WarningAz: WarningBodyAz);
    }

    // ─────────────────────────── KÖMƏKÇİLƏR ─────────────────────────── //

    /// <summary>
    /// Hər kritik flag üçün aktiv daşıyıcı sayı — SIRA SABİTDİR.
    /// <para>
    /// <see cref="DeadlockCriticalFlags.Ordered"/> sırası ilə gedilir ki, audit və ekran sətirləri
    /// hər icrada eyni ardıcıllıqda görünsün.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<FlagCoverage>> CoveragesAsync(
        TenantScope tenantScope, CancellationToken ct)
    {
        var result = new List<FlagCoverage>(DeadlockCriticalFlags.Ordered.Count);
        // ARDICIL gedilir, Task.WhenAll YOX: sıra sabitliyi bir yana, port-un arxasında paylaşılan
        // DB sessiyası dura bilər — Python-dakı stabillik problemlərini geri gətirməmək üçün bu
        // qatda paralellik QƏSDƏN yoxdur (CLAUDE.md concurrency qeydi).
        foreach (var flag in DeadlockCriticalFlags.Ordered)
        {
            var count = await _employees
                .CountActiveWithFlagAsync(tenantScope, flag.FlagCode, ct)
                .ConfigureAwait(false);
            result.Add(new FlagCoverage(flag.FlagCode, count, flag.ImpactAz));
        }
        return result;
    }

    /// <summary>
    /// Daşıyıcısı OLMAYAN flag üçün İZ — bildiriş BURADA GÖNDƏRİLMİR.
    /// <para>
    /// Audit və <c>security_events</c> HƏR flag üçün AYRICA yazılır (onlar sübutdur və
    /// birləşdirilsəydi «hansı flag nə vaxt boşaldı?» sualı cavabsız qalardı), bildiriş isə
    /// <see cref="NotifyGapsAsync"/>-də TOPLANIR.
    /// </para>
    /// </summary>
    private async Task RecordGapAsync(TenantScope tenantScope, FlagCoverage item, CancellationToken ct)
    {
        var isDual = item.FlagCode == DeadlockCriticalFlags.DualControlApprovalFlag;
        var eventType = isDual ? EventDualControlDeadlockRisk : EventPermissionCoverageGap;

        await _audit.WriteAsync(
            $"deadlock_guard.{eventType}:{item.FlagCode}", null, tenantScope, ct).ConfigureAwait(false);

        if (_securityEvents is null) return;
        await _securityEvents.RecordAsync(
            tenantScope,
            eventType,
            new Dictionary<string, object?>
            {
                ["flag"] = item.FlagCode,
                ["impact"] = item.ImpactAz,
            },
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// ƏN ÇOX İKİ bildiriş: dual-control (köhnə sətir) + qalanların TOPLUSU.
    /// <para>
    /// <b>NİYƏ HƏR FLAG ÜÇÜN AYRICA BİLDİRİŞ YOX:</b> yeni kirayəçinin ilk anında bütün flagların
    /// daşıyıcısı yoxdur — hər biri üçün ayrıca kritik bildiriş göndərsəydik, quraşdırma sihirbazı
    /// işləyərkən panel eyni məzmunlu xəbərdarlıqlarla dolardı və məhz bildiriş auditoriyası
    /// qaydasının qadağan etdiyi hal yaranardı («həqiqi bildirişləri səs-küydə itirmək»).
    /// </para>
    /// <para>
    /// <b>DUAL-CONTROL AYRICA QALIR:</b> onun kateqoriyası, başlığı və mətni mövcud çağıranların
    /// gözlədiyi ilə HƏRFƏN eynidir (ekran, audit sorğusu, auditoriya cədvəli) — toplu sətrə
    /// qatsaydıq həmin bağlar sükutla qırılardı.
    /// </para>
    /// </summary>
    private async Task NotifyGapsAsync(
        TenantScope tenantScope, IReadOnlyList<FlagCoverage> missing, CancellationToken ct)
    {
        if (_notifier is null || missing.Count == 0) return;

        var others = missing
            .Where(item => item.FlagCode != DeadlockCriticalFlags.DualControlApprovalFlag)
            .ToList();

        if (others.Count < missing.Count)
        {
            await _notifier.NotifyAsync(
                tenantScope,
                recipientId: null, // icazə paylaya bilən rollar (auditoriya cədvəli)
                category: EventDualControlDeadlockRisk,
                titleAz: WarningTitleAz,
                bodyAz: WarningBodyAz,
                isCritical: true,
                ct).ConfigureAwait(false);
        }

        if (others.Count == 0) return;

        var lines = string.Join("\n", others.Select(item => $"• {item.FlagCode} — {item.ImpactAz}"));
        await _notifier.NotifyAsync(
            tenantScope,
            recipientId: null,
            category: EventPermissionCoverageGap,
            titleAz: "Diqqət: kritik səlahiyyətlərin daşıyıcısı qalmayıb",
            bodyAz: $"Aşağıdakı səlahiyyətlərə malik aktiv istifadəçi yoxdur:\n{lines}\n" +
                    "Ən azı bir hesaba hər bir səlahiyyəti verin.",
            isCritical: true,
            ct).ConfigureAwait(false);
    }

    /// <summary>SON daşıyıcı itirilir — dəyişiklik hələ BAŞ VERMƏYİB.</summary>
    private async Task RaiseLastHolderAsync(TenantScope tenantScope, FlagCoverage item, CancellationToken ct)
    {
        var isDual = item.FlagCode == DeadlockCriticalFlags.DualControlApprovalFlag;
        var eventType = isDual ? EventDualControlLastApproverRemoved : EventPermissionLastHolderRemoved;

        await _audit.WriteAsync(
            $"deadlock_guard.{eventType}:{item.FlagCode}", null, tenantScope, ct).ConfigureAwait(false);

        if (_securityEvents is null) return;
        await _securityEvents.RecordAsync(
            tenantScope,
            eventType,
            new Dictionary<string, object?>
            {
                ["flag"] = item.FlagCode,
                ["remaining_after_change"] = 0,
            },
            ct).ConfigureAwait(false);
    }
}

/// <summary>
/// BİR kritik flagın tenant-dakı örtüyü (AF-1).
/// <para>
/// <see cref="DeadlockCheckResult"/>-a ƏLAVƏDİR, onu əvəz ETMİR: mövcud çağıranlar
/// <c>ApproverCount</c>/<c>IsHealthy</c> oxumağa davam edir, bu tip isə «hansı flag, neçə
/// daşıyıcı, nəticəsi nədir» sualına cavab verir.
/// </para>
/// </summary>
/// <param name="ImpactAz">
/// Flag itirildikdə NƏ dayanır — <see cref="DeadlockCriticalFlags"/>-dan gəlir, burada TƏKRAR
/// YAZILMIR (ikinci ad məkanı yaranmasın).
/// </param>
public sealed record FlagCoverage(string FlagCode, int HolderCount, string ImpactAz)
{
    public bool IsHealthy => HolderCount > 0;

    /// <summary>İstifadəçiyə göstərilən xəbərdarlıq mətni.</summary>
    public string WarningAz() =>
        $"Hazırda «{FlagCode}» səlahiyyətinə malik aktiv istifadəçi yoxdur — " +
        $"{ImpactAz}. Ən azı bir hesaba bu səlahiyyəti verin.";
}

/// <summary>
/// Yoxlamanın nəticəsi.
/// <para>
/// <see cref="ApproverCount"/>/<see cref="IsHealthy"/> DUAL-CONTROL flagına aiddir və MƏNASI
/// DƏYİŞMƏYİB — AF-1 genişlənməsi onları olduğu kimi saxladı, çünki mövcud çağıranlar
/// (istifadəçi idarəetməsi, audit <c>after_state</c>, ekran) məhz həmin sayğacı oxuyur. Digər
/// kritik flaglar <see cref="Coverages"/>-dədir.
/// </para>
/// </summary>
public sealed record DeadlockCheckResult(int ApproverCount, bool IsHealthy, string? WarningAz = null)
{
    /// <summary>
    /// BÜTÜN kritik flagların örtüyü (AF-1). Boş siyahı = genişləndirilmiş yoxlama aparılmayıb
    /// (köhnə çağırış yolu) — «hamısı sağlamdır» DEYİL.
    /// </summary>
    public IReadOnlyList<FlagCoverage> Coverages { get; init; } = Array.Empty<FlagCoverage>();

    public bool IsDeadlocked => !IsHealthy;

    /// <summary>Daşıyıcısı QALMAYAN kritik flaglar (dual-control DAXİL).</summary>
    public IReadOnlyList<string> MissingFlags =>
        Coverages.Where(item => !item.IsHealthy).Select(item => item.FlagCode).ToList();
}

/// <summary>
/// Aktiv flag daşıyıcılarını sayan port — Python <c>EmployeeRepository.count_active_with_flag</c>.
/// <para>
/// Ayrıca port kimi saxlanılır (<see cref="KompasOS.Core.Interfaces.IEmployeeRepository"/>-yə
/// əlavə edilmir): guard işçi aqreqatını OXUMUR, yalnız sayğac soruşur — dar port test
/// double-larını sadələşdirir və SQL tərəfdə <c>COUNT(*)</c> sorğusuna birbaşa uyğun gəlir.
/// </para>
/// </summary>
public interface IFlagHolderCounter
{
    /// <summary>Verilmiş flag-i daşıyan AKTİV işçilərin sayı (tenant daxilində).</summary>
    Task<int> CountActiveWithFlagAsync(
        TenantScope tenantScope, string flagCode, CancellationToken cancellationToken = default);
}

/// <summary>Deadlock xəbərdarlıqlarının bildiriş portu — Python <c>Notifier.notify</c>.</summary>
public interface IDeadlockGuardNotifier
{
    /// <param name="recipientId">
    /// <c>null</c> = konkret alıcı yoxdur; bildiriş icazə paylaya bilən rollara (auditoriya
    /// cədvəlinə) gedir.
    /// </param>
    Task NotifyAsync(
        TenantScope tenantScope,
        Guid? recipientId,
        string category,
        string titleAz,
        string bodyAz,
        bool isCritical,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// <c>security_events</c> yazıcısı (SEC-7) — Python <c>SecurityEventRepository.record</c>.
/// <para>
/// <b>FAIL-SOFT olmalıdır:</b> <see cref="IAuditLog"/>-dan fərqli olaraq bu sink-in uğursuzluğu
/// əməliyyatı geri qaytarmır. Kompozisiya kökündə fail-soft sarğı bağlanmalıdır; xam
/// implementasiya BİRBAŞA use case-ə verilməməlidir.
/// </para>
/// </summary>
public interface ISecurityEventRecorder
{
    Task RecordAsync(
        TenantScope tenantScope,
        string eventType,
        IReadOnlyDictionary<string, object?> details,
        CancellationToken cancellationToken = default);
}
