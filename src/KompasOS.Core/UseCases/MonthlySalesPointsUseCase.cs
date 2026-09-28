using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// Aylıq satış xallarının təsdiqi — 1C satışından hesablanan xal işçiyə YALNIZ təsdiqlə yazılır.
///
/// <para>
/// <b>Sahibin qaydası (2026-09-28):</b> «1C üzərindən bağlantı qurduqdan sonra KPI balları aylıq
/// satışa uyğun bal sistemi ilə hesablanacaq»; «bu satışların təsdiqində Root parametri olsun ki,
/// təyin edə bilək kim bu satışları və balları təsdiq edəcək; bu ballar Root parametri olmalıdır —
/// tutaq ki 1000 AZN satış 1 baldır». Buna görə:
/// </para>
/// <list type="bullet">
/// <item><b>KİM təsdiqləyir</b> — <c>can_approve_sales_points</c> flag-i. Defolt CEO; Root onu
///   vəzifə matrisində istənilən rola açır (<see cref="PermissionCatalog.IsAdjustableOnSystemRoles"/>).</item>
/// <item><b>NƏ QƏDƏR</b> — <c>SALES_POINTS_CURRENCY_PER_POINT</c> Root parametri, TƏSDİQ ANINDA oxunur:
///   Root dərəcəni dəyişəndə növbəti təsdiq yeni dərəcə ilə yazır, artıq verilmiş xala toxunulmur.</item>
/// </list>
///
/// <para>
/// <b>Niyə avtomatik yazılmır:</b> 1C sinxronu ad oxşarlığı ilə uyğunlaşdırır və səhv satıcıya
/// bağlanmış sənəd ola bilər («Şübhəli satışlar» növbəsi). Xal isə hədiyyəyə çevrilən dəyərdir —
/// yazılmazdan əvvəl bir adamın «bu rəqəmlər doğrudur» deməsi lazımdır.
/// </para>
///
/// <para>
/// <b>Ekranın rəqəminə etibar edilmir:</b> <see cref="ApproveAsync"/> satış cəmini və artıq verilmiş
/// xalı YENİDƏN oxuyur. Önizləmə ilə təsdiq arasında gələn 1C sənədi və ya başqa təsdiqləyənin
/// yazdığı xal belə nəzərə alınır; yazı isə «artıq verilmiş hələ də X-dirsə» şərti ilə olur —
/// iki nəfər eyni anda basanda xal iki dəfə yazılmır.
/// </para>
///
/// <para>
/// <b>Öz xalını təsdiqləmək olmaz:</b> təsdiqləyən özü də satış edə bilər (məs. mağaza müdiri).
/// Bu, flag-in sistem rolunda açılmasının şərtidir — vəzifə ayrılığı domendə saxlanılır.
/// </para>
/// </summary>
public sealed class MonthlySalesPointsUseCase
{
    private readonly IMonthlySalesPointsSource _source;
    private readonly ISystemLimits _limits;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly IDomainEventDispatcher _events;

    public MonthlySalesPointsUseCase(
        IMonthlySalesPointsSource source, ISystemLimits limits, IPermissionService permissions,
        IServerClock clock, IAuditLog audit, IDomainEventDispatcher events)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    /// <summary>Ayın önizləməsi: hər işçinin satışı, hesablanan xal və bu təsdiqdə veriləcək delta.</summary>
    public async Task<MonthlySalesPreview> PreviewAsync(
        Guid tenantId, Guid actorId, StoreScope actorStoreScope, DateOnly month, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actorStoreScope);
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "points.monthly.preview", ct).ConfigureAwait(false);
        var (monthStart, isCurrent) = await ResolveMonthAsync(month, ct).ConfigureAwait(false);

        var rate = await RateAsync(scope, ct).ConfigureAwait(false);
        var snapshot = await _source.ListAsync(scope, monthStart, ct).ConfigureAwait(false);

        var rows = Visible(snapshot.Rows, actorStoreScope)
            .Select(r =>
            {
                var computed = MonthlySalesPoints.PointsFor(r.SalesTotal, rate);
                return new MonthlySalesPreviewRow(
                    r, computed, MonthlySalesPoints.DeltaToAward(computed, r.AlreadyAwarded), IsSelf: r.EmployeeId == actorId);
            })
            .OrderByDescending(r => r.Source.SalesTotal)
            .ThenBy(r => r.Source.EmployeeName, StringComparer.CurrentCulture)
            .ToList();

        return new MonthlySalesPreview(monthStart, isCurrent, rate, rows, snapshot.ReviewQueueCount, snapshot.ReviewQueueTotal);
    }

    /// <summary>
    /// Seçilmiş işçilərə ayın xalını yazır. Hər işçi AYRICA yazılır: birinin toqquşması
    /// (başqası qabaqladı) digərlərini dayandırmır.
    /// </summary>
    public async Task<MonthlyApprovalResult> ApproveAsync(
        Guid tenantId, Guid actorId, StoreScope actorStoreScope, DateOnly month,
        IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actorStoreScope);
        ArgumentNullException.ThrowIfNull(employeeIds);
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "points.monthly.approve", ct).ConfigureAwait(false);
        var (monthStart, _) = await ResolveMonthAsync(month, ct).ConfigureAwait(false);

        var rate = await RateAsync(scope, ct).ConfigureAwait(false);
        if (rate <= 0m)
            throw new InvalidOperationException(
                "Satış xalı dərəcəsi (neçə AZN = 1 xal) düzgün deyil — Root panelində «Satış xalları» bölməsini yoxlayın.");

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var snapshot = await _source.ListAsync(scope, monthStart, ct).ConfigureAwait(false);
        var wanted = employeeIds.ToHashSet();
        // Görünməyən (başqa filialın) işçi seçilə bilməz — ekranı yan keçən çağırış da.
        var rows = Visible(snapshot.Rows, actorStoreScope).Where(r => wanted.Contains(r.EmployeeId)).ToList();

        var awarded = 0;
        var pointsTotal = 0;
        var selfBlocked = 0;
        var nothingToAward = 0;
        var conflicts = 0;
        var events = new List<IDomainEvent>();

        foreach (var row in rows)
        {
            if (row.EmployeeId == actorId)
            {
                selfBlocked++;
                await _audit.WriteAsync("points.monthly.self_blocked", actorId, scope, row.EmployeeId,
                    MonthlySalesPoints.ReasonPrefix(monthStart), ct).ConfigureAwait(false);
                continue;
            }

            var computed = MonthlySalesPoints.PointsFor(row.SalesTotal, rate);
            var delta = MonthlySalesPoints.DeltaToAward(computed, row.AlreadyAwarded);
            if (delta <= 0) { nothingToAward++; continue; }

            var reason = LedgerReason(monthStart, row.SalesTotal, rate, computed);
            var written = await _source
                .TryAwardAsync(scope, row.EmployeeId, monthStart, delta, row.AlreadyAwarded, reason, ct)
                .ConfigureAwait(false);
            if (!written) { conflicts++; continue; }

            awarded++;
            pointsTotal += delta;
            await _audit.WriteAsync("points.monthly.awarded", actorId, scope, row.EmployeeId,
                $"{reason} · +{delta.ToString(CultureInfo.InvariantCulture)}", ct).ConfigureAwait(false);
            events.Add(new MonthlySalesPointsAwardedEvent(tenantId, row.EmployeeId, monthStart, delta, row.SalesTotal, now));
        }

        // Bildirişlər YAZIDAN SONRA — yazılmayan xal barədə işçiyə «+N xal» getməsin.
        if (events.Count > 0) await _events.DispatchAllAsync(events, ct).ConfigureAwait(false);

        // Seçilib, lakin artıq görünməyən (işdən çıxıb, satışı silinib) işçilər də sayılır —
        // «5 seçdim, 4 yazıldı» fərqi səbəbsiz qalmasın.
        var missing = wanted.Count - rows.Count;
        return new MonthlyApprovalResult(awarded, pointsTotal, selfBlocked, nothingToAward, conflicts + missing);
    }

    /// <summary>
    /// Ledger sətrinin səbəbi: başlıq (təkrar təsdiqdə axtarılır) + hesablamanın izi. Dərəcə sətrə
    /// yazılır, çünki Root onu sonra dəyişə bilər — «niyə 12 xal?» sualı həmin anın dərəcəsi ilə
    /// cavablanmalıdır.
    /// </summary>
    internal static string LedgerReason(DateOnly monthStart, decimal sales, decimal rate, int computed)
        => string.Create(CultureInfo.InvariantCulture,
            $"{MonthlySalesPoints.ReasonPrefix(monthStart)} · {sales:0.00} AZN / {rate:0.##} = {computed} xal");

    private static IEnumerable<MonthlySalesRow> Visible(IEnumerable<MonthlySalesRow> rows, StoreScope storeScope)
        => storeScope.Category == StoreScopeCategory.AllStores
            ? rows
            : rows.Where(r => r.StoreId is { } s && storeScope.CoversStore(s));

    /// <summary>Gələcək ay üçün xal təsdiqlənmir; cari ay təsdiqlənə bilər (qalanı ay sonunda delta ilə gəlir).</summary>
    private async Task<(DateOnly MonthStart, bool IsCurrent)> ResolveMonthAsync(DateOnly month, CancellationToken ct)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var current = MonthlySalesPoints.MonthStart(DateOnly.FromDateTime(now.UtcDateTime));
        var monthStart = MonthlySalesPoints.MonthStart(month);
        if (monthStart > current)
            throw new ArgumentException("Gələcək ay üçün satış xalı təsdiqlənə bilməz.", nameof(month));
        return (monthStart, monthStart == current);
    }

    private async Task<decimal> RateAsync(TenantScope scope, CancellationToken ct)
        => await _limits.GetDecimalAsync(scope, SystemLimitKey.SalesPointsCurrencyPerPoint, ct).ConfigureAwait(false);

    private async Task RequireAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanApproveSalesPoints, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("Aylıq satış xallarını təsdiqləmək səlahiyyətiniz yoxdur.");
    }
}

/// <param name="Computed">Ayın bütün satışından hesablanan xal (dərəcə ilə, aşağı yuvarlaqlaşdırılmış).</param>
/// <param name="ToAward">Bu təsdiqdə veriləcək — hesablanan − artıq verilmiş.</param>
/// <param name="IsSelf">Təsdiqləyənin öz sətri — təsdiqlənə bilməz, ekran bunu göstərir.</param>
public sealed record MonthlySalesPreviewRow(MonthlySalesRow Source, int Computed, int ToAward, bool IsSelf);

/// <param name="IsCurrentMonth">Ay hələ bitməyib — təsdiq qismən olur, qalanı sonra delta ilə gəlir.</param>
/// <param name="Rate">Neçə AZN = 1 xal (Root parametri, bu anın dəyəri).</param>
/// <param name="ReviewQueueCount">«Şübhəli satışlar» növbəsində gözləyən sənəd — hələ heç kimə xal vermir.</param>
public sealed record MonthlySalesPreview(
    DateOnly MonthStart, bool IsCurrentMonth, decimal Rate, IReadOnlyList<MonthlySalesPreviewRow> Rows,
    int ReviewQueueCount, decimal ReviewQueueTotal);

/// <param name="NotWritten">Başqası eyni anda yazdı və ya işçi artıq siyahıda deyil — yeniləyib təkrar baxmaq lazımdır.</param>
public sealed record MonthlyApprovalResult(
    int EmployeesAwarded, int PointsAwarded, int SelfBlocked, int NothingToAward, int NotWritten);
