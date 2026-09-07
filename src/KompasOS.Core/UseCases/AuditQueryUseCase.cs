using KompasOS.Core.Domain.Policies;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 8, Faza 6.3 — Audit Log Viewer arxa tərəfi.
/// <para>
/// «Baxış özü də audit-lənir» qaydası: audit-ə çıxışı olan şəxs eyni zamanda ən çox
/// məlumat toplaya bilən şəxsdir; kimin nə vaxt hansı süzgəclə baxdığı sonradan
/// sual oluna bilər. Sətir yüngüldür — yalnız süzgəc parametrləri və nəticə sayı.
/// </para>
/// </summary>
public sealed class AuditQueryUseCase
{
    /// <summary>Səhifə tavanı — fallback (həqiqi mənbə system_limits.AUDIT_LOG_MAX_PAGE_SIZE).</summary>
    public const int DefaultMaxPageSize = 500;

    /// <summary>Ümumi defolt səhifə ölçüsü — fallback (system_limits.AUDIT_LOG_DEFAULT_PAGE_SIZE).</summary>
    public const int DefaultPageSize = 50;

    private readonly IAuditLogReader _reader;
    private readonly IAuditLog _audit;
    private readonly IServerClock _clock;
    private readonly IPermissionService _permissions;

    private readonly ISystemLimits? _limits;

    /// <param name="limits">
    /// <c>AUDIT_LOG_DEFAULT_PAGE_SIZE</c> / <c>AUDIT_LOG_MAX_PAGE_SIZE</c> mənbəyi.
    /// Opsionaldır — verilməsə sinif sabitləri FALLBACK kimi işləyir.
    /// </param>
    public AuditQueryUseCase(
        IAuditLogReader reader, IAuditLog audit,
        IServerClock clock, IPermissionService permissions,
        ISystemLimits? limits = null)
    {
        _reader = reader;
        _audit = audit;
        _clock = clock;
        _permissions = permissions;
        _limits = limits;
    }

    /// <summary>
    /// Səhifə ölçülərini <c>system_limits</c>-dən oxuyur (#81).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> metod override parametrlərini QƏBUL EDİRDİ, lakin ekran onları
    /// ötürmürdü və üstəlik ÖZ sabitini (`Math.Min(500, …)`) tətbiq edirdi. DB defoltu isə
    /// koddakından FƏRQLİ idi (100 ≠ 50) — yəni eyni parametrin iki fərqli «həqiqəti» vardı.
    /// </para>
    /// </summary>
    private async Task<(int Default, int Max)> ResolvePageSizesAsync(
        TenantScope scope, CancellationToken ct)
    {
        if (_limits is null) return (DefaultPageSize, DefaultMaxPageSize);

        var def = await _limits.GetIntAsync(scope, SystemLimitKey.AuditLogDefaultPageSize, ct)
            .ConfigureAwait(false);
        var max = await _limits.GetIntAsync(scope, SystemLimitKey.AuditLogMaxPageSize, ct)
            .ConfigureAwait(false);

        if (def <= 0) def = DefaultPageSize;
        if (max <= 0) max = DefaultMaxPageSize;

        // Defolt maksimumu keçə bilməz — əks halda ilk sorğu öz həddini pozardı.
        return (Math.Min(def, max), max);
    }

    /// <summary>Süzülmüş audit səhifəsi qaytarır; baxış audit-lənir.
    /// <para>
    /// <b>Wave 7 audit tenant izolyasiyası:</b> <paramref name="scope"/> imzaya əlavə edildi —
    /// baxış/rədd sətirləri əvvəl Root ilə yazılırdı (<c>tenant_id = NULL</c>) və A şirkətinin
    /// audit baxış izi B şirkətininkindən ayrılmırdı.
    /// </para></summary>
    public async Task<AuditQueryResult> SearchAsync(
        TenantScope scope,
        Guid actorId,
        AuditFilter? filters = null,
        int? maxPageSizeOverride = null,
        int? defaultPageSizeOverride = null,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("audit.view.untrusted_clock", actorId, scope, ct).ConfigureAwait(false);
            return new AuditQueryResult(AuditQueryOutcome.UntrustedClock, null);
        }

        // Y-05: icazə yoxlaması AKTORUN ÖZ scope-u ilə aparılır. Əvvəl burada sabit
        // `TenantScope.Root` vardı — yəni `v_effective_permissions` üzərindəki tenant filtri
        // düşürdü və A şirkətinin istifadəçisinin icazəsi cross-tenant qiymətləndirilirdi.
        if (!await _permissions.HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(Permission.CanViewAuditLogs), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("audit.view.denied", actorId, scope, ct).ConfigureAwait(false);
            return new AuditQueryResult(AuditQueryOutcome.Denied, null);
        }

        // #81 — override verilməyibsə dəyər `system_limits`-dən gəlir. Əvvəl sinif
        // sabitinə düşürdü və ekran öz müstəqil `Math.Min(500, …)` həddini tətbiq edirdi.
        var (limitDefault, limitMax) = await ResolvePageSizesAsync(scope, ct).ConfigureAwait(false);
        var maxPage = maxPageSizeOverride ?? limitMax;
        var defPage = defaultPageSizeOverride ?? limitDefault;

        // HƏR SORĞUDA yenidən oxunur — Root tavanı endirən kimi növbəti səhifə yeni hədlə gəlməlidir.
        filters ??= new AuditFilter(Limit: defPage);
        var applied = filters.Normalized(maxPage);

        // Y-05: scope oxucuya ÖTÜRÜLÜR — sorğu həm `app.tenant_id` GUC-u ilə, həm də SQL
        // tərəfindəki `tenant_id = @tenantId` filtri ilə kirayəçiyə bağlanır.
        var (entries, total) = await _reader.QueryPageAsync(scope, applied, ct).ConfigureAwait(false);

        await _audit.WriteAsync($"AUDIT_LOG_VIEWED:{applied.ToAuditStateJson(entries.Count)}", actorId, scope, ct).ConfigureAwait(false);

        return new AuditQueryResult(
            AuditQueryOutcome.Ok,
            new AuditPage(entries, total, applied));
    }

    /// <summary>
    /// Süzgəc dropdown-u üçün mövcud action adları — baxış hüququ eynidir.
    /// <para>
    /// <b>Y-05:</b> siyahının ÖZÜ də kirayəçi məlumatıdır — «hansı əməliyyat tipləri baş
    /// verib» sualı başqa şirkətin iş axını haqqında məlumat verir. Ona görə scope məcburidir.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<string>> AvailableActionsAsync(
        TenantScope scope, Guid actorId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (!await _permissions.HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(Permission.CanViewAuditLogs), ct)
                .ConfigureAwait(false))
            return Array.Empty<string>();
        return await _reader.DistinctActionsAsync(scope, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Köhnə, TENANT-SIZ imza. Saxlanılır ki, hələ köçürülməmiş çağıranlar (UI) qurulsun —
    /// lakin <b>işləmir</b>: tenant kontekstsiz audit oxusu Y-05-in özüdür.
    /// </summary>
    [Obsolete("Y-05: TenantScope overload istifadə et — AvailableActionsAsync(scope, actorId, ct).")]
    public Task<IReadOnlyList<string>> AvailableActionsAsync(Guid actorId, CancellationToken ct = default) =>
        throw new InvalidOperationException(
            "Audit action siyahısı tenant kontekstsiz oxuna bilməz (Y-05). " +
            "AvailableActionsAsync(ICurrentActorContext.CurrentScope, actorId) çağırın.");
}

public enum AuditQueryOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    Denied = 2,
}

public sealed record AuditQueryResult(AuditQueryOutcome Outcome, AuditPage? Page);

/// <summary>
/// audit_logs oxuma portu. Yazma portundan (<see cref="IAuditLog"/>) AYRIDIR:
/// yazma hər use case-də lazımdır, oxuma yalnız bir ekranda.
/// </summary>
public interface IAuditLogReader
{
    /// <summary>Bir sorğuda həm səhifə, həm ümumi say (PERF-5: iki gediş-gəliş bir birləşir).</summary>
    [Obsolete("Y-05: tenant scope məcburidir — TenantScope overload-una keç.")]
    Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        AuditFilter filters, CancellationToken cancellationToken = default);

    /// <summary>Dropdown-u doldurmaq üçün distinct action adları.</summary>
    [Obsolete("Y-05: tenant scope məcburidir — TenantScope overload-una keç.")]
    Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Y-05 — TENANT-SCOPE-LU audit oxusu.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> köhnə imzada tenant parametri ÜMUMİYYƏTLƏ yox idi. Postgres
    /// adapteri bağlantını <c>OpenConnectionAsync</c> ilə açırdı (<c>OpenScopedAsync</c>
    /// DEYİL), yəni <c>app.tenant_id</c> GUC-u qurulmurdu və RLS policy-si üçün kontekst
    /// mövcud deyildi; SQL isə <c>WHERE 1=1</c> ilə başlayıb heç bir süzgəcdə <c>tenant_id</c>
    /// işlətmirdi. Nəticədə audit ekranı — RLS-in konfiqurasiyasından asılı olaraq — ya SIFIR,
    /// ya da BÜTÜN kirayəçilərin sətirlərini qaytarırdı. CLAUDE.md-də audit izi həm
    /// dəyişməz, həm də kirayəçiyə bağlı sayılır; bu, qırmızı xətdir.
    /// </para>
    ///
    /// <para>
    /// <b>Defolt implementasiya</b> köhnə imzaya düşür ki, in-memory/test adapterləri
    /// dəyişməsin. Həqiqi DB adapteri (<c>SupabaseAuditLogReader</c>) bu metodu override edir
    /// VƏ köhnə imzanı bloklayır — beləliklə real bazaya tenant-siz sorğu getmək fiziki
    /// olaraq mümkün olmur.
    /// </para>
    /// </summary>
    Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        TenantScope tenantScope, AuditFilter filters, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return QueryPageAsync(filters, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>Y-05 — dropdown action adları, tenant-scope-lu.</summary>
    Task<IReadOnlyList<string>> DistinctActionsAsync(
        TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return DistinctActionsAsync(cancellationToken);
#pragma warning restore CS0618
    }
}
