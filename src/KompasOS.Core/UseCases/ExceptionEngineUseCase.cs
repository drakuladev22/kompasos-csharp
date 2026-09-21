using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Exceptions;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Exceptions;

/// <summary>
/// SPEC Faza 3 — Vahid İstisna Motoru (Python <c>exception_engine.py</c> kompakt köçürməsi).
/// <para>
/// <b>DEDUPE:</b> planlaşdırılmış aşkarlama eyni tapıntıyı hər gecə görəcək —
/// <see cref="IExceptionRepository.FindByDedupeKeyAsync"/> onu YENİDƏN yaratmır.
/// </para>
/// <para>
/// <b>İstisna cəriməyə çevrilmir</b> — sadəcə «buna insan baxsın» siqnalı. Rədd (Dismiss)
/// və Reviewed ayrı statusdur: rədd insan qərarıdır, cavabsız qalmış isə heç kimin qərarı deyil.
/// </para>
/// </summary>
public sealed class ExceptionEngineUseCase
{
    private readonly IExceptionRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly Domain.Policies.ISystemLimits _limits;
    private readonly IPermissionService _permissions;

    /// <param name="limits">
    /// Y-34 — <c>EXCEPTION_MAX_FINDINGS_PER_RULE</c> həddi. Bu port olmadan qayda icrası
    /// hədsiz olardı: səhv konfiqurasiya edilmiş bir qayda minlərlə tapıntı verib inbox-u
    /// və bildiriş kanalını boğardı.
    /// </param>
    /// <param name="permissions">
    /// Y-34 — <c>can_view_exceptions</c> qapısı. Əvvəl inbox HEÇ BİR icazə yoxlaması
    /// olmadan oxunurdu, yəni flag kataloqda vardı və heç nə etmirdi.
    /// </param>
    public ExceptionEngineUseCase(
        IExceptionRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        Domain.Policies.ISystemLimits limits,
        IPermissionService permissions)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>Yeni istisna tapıntısı — dedupe açarı ilə eyni sətir mövcuddursa YENİDƏN yaratmır.</summary>
    public async Task<ExceptionRaiseResult> RaiseAsync(
        Guid tenantId, string source, Guid employeeId, Guid storeId, string detail,
        ExceptionSeverity severity = ExceptionSeverity.Medium,
        IReadOnlyDictionary<string, object>? context = null,
        string? dedupeKey = null,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ExceptionRaiseResult(ExceptionEngineOutcome.UntrustedClock, null, Deduped: false);

        // Dedupe: eyni açar → əvvəlki sətir qaytarılır, yeni yaradılmır.
        if (!string.IsNullOrEmpty(dedupeKey))
        {
            var existing = await _repo.FindByDedupeKeyAsync(tenantId, source, dedupeKey!, ct).ConfigureAwait(false);
            if (existing is not null)
                return new ExceptionRaiseResult(ExceptionEngineOutcome.Ok, existing, Deduped: true);
        }

        ExceptionRecord record;
        try
        {
            record = new ExceptionRecord(
                exceptionId: Guid.NewGuid(), tenantId: tenantId,
                source: source, employeeId: employeeId, storeId: storeId,
                detail: detail, createdAt: now,
                context: context, severity: severity, dedupeKey: dedupeKey);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("exception.raise.invalid", null, auditScope, ct).ConfigureAwait(false);
            return new ExceptionRaiseResult(ExceptionEngineOutcome.InvalidInput, null, Deduped: false);
        }

        await _repo.SaveAsync(record, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(record.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"exception.raise.{source}", null, auditScope, ct).ConfigureAwait(false);
        return new ExceptionRaiseResult(ExceptionEngineOutcome.Ok, record, Deduped: false);
    }

    public async Task<ExceptionReviewResult> MarkReviewedAsync(
        Guid tenantId, Guid exceptionId, Guid reviewedBy, string? note = null, int minNoteLength = ExceptionRecord.DefaultMinReviewNoteLength,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ExceptionReviewResult(ExceptionEngineOutcome.UntrustedClock, null);

        var record = await _repo.GetByIdAsync(tenantId, exceptionId, ct).ConfigureAwait(false);
        if (record is null) return new ExceptionReviewResult(ExceptionEngineOutcome.NotFound, null);

        try { record.MarkReviewed(reviewedBy, now, note, minNoteLength); }
        catch (InvalidOperationException)
        {
            return new ExceptionReviewResult(ExceptionEngineOutcome.InvalidState, record);
        }

        await _repo.SaveAsync(record, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(record.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("exception.reviewed", reviewedBy, auditScope, ct).ConfigureAwait(false);
        return new ExceptionReviewResult(ExceptionEngineOutcome.Ok, record);
    }

    public async Task<ExceptionReviewResult> DismissAsync(
        Guid tenantId, Guid exceptionId, Guid reviewedBy, string note,
        int minNoteLength = ExceptionRecord.DefaultMinReviewNoteLength,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ExceptionReviewResult(ExceptionEngineOutcome.UntrustedClock, null);

        var record = await _repo.GetByIdAsync(tenantId, exceptionId, ct).ConfigureAwait(false);
        if (record is null) return new ExceptionReviewResult(ExceptionEngineOutcome.NotFound, null);

        try { record.Dismiss(reviewedBy, now, note, minNoteLength); }
        catch (InvalidOperationException)
        {
            return new ExceptionReviewResult(ExceptionEngineOutcome.InvalidState, record);
        }

        await _repo.SaveAsync(record, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(record.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("exception.dismissed", reviewedBy, auditScope, ct).ConfigureAwait(false);
        return new ExceptionReviewResult(ExceptionEngineOutcome.Ok, record);
    }

    public async Task<IReadOnlyList<ExceptionRecord>> ListInboxAsync(
        Guid tenantId, ExceptionSeverity minSeverity, int pageSize,
        Guid actorId,
        CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);

        // Y-34 — İCAZƏ QAPISI. Əvvəl inbox heç bir yoxlama olmadan oxunurdu: istisna
        // sətirləri konkret işçinin adı, filialı və davranış təfərrüatını daşıyır, yəni
        // icazəsiz baxış HR məlumatına açıq giriş demək idi.
        if (!await _permissions
                .HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(Permission.CanViewExceptions), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("exception.inbox.denied", actorId, scope, ct).ConfigureAwait(false);
            return Array.Empty<ExceptionRecord>();
        }

        return await _repo.ListOpenAsync(tenantId, minSeverity, pageSize, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// FAZA 6 / Y-34 — QAYDA REYESTRİNİ icra edir və tapıntıları istisnaya çevirir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> motor AŞKARLAMIRDI — yalnız «əl ilə istisna yaz» metodu vardı.
    /// Qayda reyestri, icra hesabatı və tapıntı həddi ümumiyyətlə yox idi.
    /// </para>
    ///
    /// <para>
    /// <b>Hər tapıntı adi <see cref="RaiseAsync"/> yolundan keçir</b> — yəni dedupe, audit
    /// və hadisə yayımı avtomatik tapıntılara da eyni cür tətbiq olunur. Ayrı «sürətli»
    /// yol yazsaydıq, planlaşdırılmış aşkarlama hər gecə eyni sətri təkrar yaradardı.
    /// </para>
    /// </summary>
    /// <returns>
    /// İcra hesabatı — hansı qayda neçə tapıntı verdi, hansı kəsildi, hansı çökdü.
    /// Planlayıcı bunu loglayır; «tapıntı yoxdur» ilə «qayda çökdü» qarışmamalıdır.
    /// </returns>
    public async Task<EngineRunReport> RunRulesAsync<TFacts>(
        Guid tenantId,
        ExceptionRuleRegistry<TFacts> registry,
        TFacts facts,
        CancellationToken ct = default)
    {
        if (registry is null) throw new ArgumentNullException(nameof(registry));

        var scope = TenantScope.Create(tenantId);

        int maxPerRule;
        try
        {
            maxPerRule = await _limits
                .GetIntAsync(scope, Domain.Policies.SystemLimitKey.ExceptionMaxFindingsPerRule, ct)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Hədd oxuna bilmirsə İCRA DAYANIR. «Oxunmadı, deməli hədsiz» qərarı məhz
            // qorunmaq istədiyimiz halı (inbox-un dolması) yaradardı.
            //
            // ═══ AKTOR `null`-dur, `Guid.Empty` DEYİL (2026-09-21) ═══
            //
            // NƏ SINMIŞDI: buraya `Guid.Empty` ötürülürdü. `audit_logs.actor_id` sütununda
            // `employees(id)` üzərinə xarici açar var və belə işçi YOXDUR — hər çağırış
            // `23503 foreign key violation` ilə dayanırdı.
            //
            // Nəticə ən pisi idi: audit yazısı İSTİSNA UDMUR (qəsdən), ona görə FK xətası
            // aşağıdakı `throw`-dan ƏVVƏL yuxarı qalxırdı və ƏSL səbəbi — həddin niyə
            // oxunmadığını — TAMAMİLƏ gizlədirdi. Jurnalda hər 15 dəqiqədən bir
            // `EXCEPTION_DETECTION_TENANT_FAILED` + FK izi görünürdü, əsl nasazlıq isə
            // heç yerdə yazılmırdı.
            //
            // Sütun onsuz da NULL qəbul edir və «sistem əməliyyatı, insan aktoru yoxdur»
            // məhz NULL ilə ifadə olunur (bax `SupabaseAuditLog` başlığı).
            await _audit.WriteAsync("exception.run.limits_unavailable", null, scope, ct).ConfigureAwait(false);
            throw;
        }

        var (report, findings) = registry.Evaluate(facts, maxPerRule);

        foreach (var (source, finding) in findings)
        {
            await RaiseAsync(
                tenantId, source, finding.EmployeeId, finding.StoreId, finding.Detail,
                finding.Severity, finding.Context, finding.DedupeKey, ct).ConfigureAwait(false);
        }

        // AKTOR `null` — yuxarıdakı eyni səbəb. Bu sətir UĞUR yolundadır və düzəliş
        // ilk dəfə YALNIZ xəta yoluna tətbiq edilmişdi: nəticədə mühərrik qaydaları
        // qiymətləndirib bitirir, sonuncu audit yazısında isə FK pozuntusu ilə dayanırdı.
        // Yəni hər 15 dəqiqədə bir bütün qaçış itirdi və jurnalda yenə eyni FK izi
        // görünürdü — düzəliş «işləmədi» kimi oxunurdu, halbuki yarısı düzəlmişdi.
        await _audit.WriteAsync(
            $"EXCEPTION_ENGINE_RUN:rules={report.RulesRun}:accepted={report.TotalAccepted}:failed={report.RulesFailed}",
            null, scope, ct).ConfigureAwait(false);

        return report;
    }
}

public enum ExceptionEngineOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
}

public sealed record ExceptionRaiseResult(
    ExceptionEngineOutcome Outcome, ExceptionRecord? Record, bool Deduped);

public sealed record ExceptionReviewResult(
    ExceptionEngineOutcome Outcome, ExceptionRecord? Record);
