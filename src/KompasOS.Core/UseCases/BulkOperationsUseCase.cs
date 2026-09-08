using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Employees;

/// <summary>
/// Toplu işçi əməliyyatları (#29-un C# davamı) — köçürmə, maaş dəyişikliyi, rol dəyişikliyi.
/// Python <c>bulk_operations.py</c>-nin CSV idxal hissəsindən FƏRQLİDİR: bu, MÖVCUD işçilər
/// üzərində admin-icra edilən toplu redaktədir (yeni işçi yaratmır).
/// <para>
/// <b>QIRMIZI XƏTT — HƏR SƏTİR ÖZ QORUMASINDAN KEÇİR:</b> tək bir "toplu icazə" yoxlaması
/// kifayət etməz, çünki 50 işçilik siyahıda BİR sətir HR_Admin-dən yüksək rütbəli ("Root")
/// ola bilər — StrictHierarchyGuard bunu YALNIZ sətir-sətir tuta bilər (Python modulunun
/// eyni "QIRMIZI XƏTT" qeydi, `create_employee()`-i sətir-sətir çağırma səbəbi).
/// </para>
/// <para>
/// <b>QİSMƏN İCRA QƏSDƏNDİR:</b> 50 sətirdən birinin rədd olunması qalan 49-u DAYANDIRMIR —
/// hər sətir öz nəticəsini yazır, yekunda <see cref="BulkOperationResult"/> uğurlu/uğursuz
/// sayını və rədd səbəblərini qaytarır (Python modulunun "QİSMƏN İDXAL QƏSDƏNDİR" qeydi ilə
/// eyni fəlsəfə).
/// </para>
/// <para>
/// <b>AQREQAT AUDİT SƏTRİ, N SƏTIR YOX:</b> əməliyyatın yekunu BİR audit sətri ilə yazılır
/// (`bulk.completed`) — CLAUDE.md-in "attrition_risk.py naxışı" prinsipi. İSTİSNA: rol
/// dəyişikliyi override-ları SİLİRSƏ (SPEC §3 anti-fraud), bu, TƏHLÜKƏSİZLİK hadisəsidir və
/// AYRICA sətirlə yazılır — aqreqasiya bu detalı itirə bilməz.
/// </para>
/// </summary>
public sealed class BulkOperationsUseCase
{
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeCompensationStore _compensation;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public BulkOperationsUseCase(
        IEmployeeRepository employees,
        IEmployeeCompensationStore compensation,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog audit,
        IPermissionService permissions)
    {
        _employees = employees;
        _compensation = compensation;
        _clock = clock;
        _events = events;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>
    /// #61 — <c>can_perform_bulk_operations</c> qapısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> bayraq kataloqda vardı, kod ona heç vaxt baxmırdı. Yeganə qapılar
    /// Self-Escalation və Strict Hierarchy Guard idi — onlar «KİMƏ» sualına cavab verir,
    /// «kim ümumiyyətlə toplu əməliyyat apara bilər» sualı isə cavabsız qalırdı. Nəticədə
    /// hər hansı yuxarı pilləli aktor 500 işçinin maaşını bir çağırışla dəyişə bilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>İki qat birlikdə qalır:</b> bayraq girişi, iyerarxiya isə hər SƏTRİ qoruyur.
    /// Yalnız bayraq qalsaydı, icazəli aktor özündən yuxarını da dəyişə bilərdi.
    /// </para>
    /// </summary>
    private readonly IPermissionService _permissions;

    public async Task<BulkOperationResult> ExecuteAsync(
        Guid tenantId, Guid actorId, IReadOnlyList<BulkOperationItem> items,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        // Qapı hər şeydən ƏVVƏL: icazəsi olmayan aktor sətirlərin sayını da öyrənməməlidir.
        if (!await _permissions
            .HasPermissionAsync(auditScope, actorId, Permission.CanPerformBulkOperations, ct)
            .ConfigureAwait(false))
        {
            await _audit.WriteAsync("bulk.denied", actorId, auditScope, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException(
                "Toplu əməliyyat üçün `can_perform_bulk_operations` icazəsi tələb olunur.");
        }

        if (items.Count == 0)
            throw new InvalidOperationException("Toplu əməliyyat üçün ən azı bir sətir lazımdır.");

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("bulk.untrusted_clock", actorId, auditScope, ct).ConfigureAwait(false);
            return AllFailed(items, "Server vaxtı doğrulanmayıb — toplu əməliyyat dayandırıldı.");
        }

        var actor = await _employees.GetByIdAsync(tenantId, actorId, ct).ConfigureAwait(false);
        if (actor is null)
            throw new UnauthorizedAccessException("Aktor tapılmadı — toplu əməliyyat rədd edildi.");

        var failures = new List<BulkOperationFailure>();
        var pendingEvents = new List<IDomainEvent>();
        var successCount = 0;

        foreach (var item in items)
        {
            try
            {
                var target = await _employees.GetByIdAsync(tenantId, item.EmployeeId, ct).ConfigureAwait(false);
                if (target is null)
                {
                    failures.Add(new BulkOperationFailure(item.EmployeeId, "İşçi tapılmadı."));
                    continue;
                }

                // Self-Escalation Guard + Strict Hierarchy Guard — HƏR sətir üçün AYRICA
                // (bir dəfə əvvəldən yoxlamaq kifayət etməz, bax modul başlığı "QIRMIZI XƏTT").
                if (RoleGuard.IsSelfEscalation(actorId, item.EmployeeId))
                {
                    failures.Add(new BulkOperationFailure(item.EmployeeId,
                        "Aktor öz-özü üzərində toplu əməliyyat apara bilməz."));
                    continue;
                }
                if (!RoleGuard.CanActOn(actor.Position.EffectiveSystemRole, target.Position.EffectiveSystemRole))
                {
                    failures.Add(new BulkOperationFailure(item.EmployeeId,
                        "Strict Hierarchy Guard: aktor hədəfdən strict yuxarı pillədə deyil."));
                    continue;
                }

                await ApplyAsync(auditScope, actor, target, item, actorId, ct).ConfigureAwait(false);
                pendingEvents.AddRange(target.CollectEvents());
                await _employees.SaveAsync(target, ct).ConfigureAwait(false);
                successCount++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add(new BulkOperationFailure(item.EmployeeId, ex.Message));
            }
        }

        // Save-dən SONRA dispatch (AggregateRoot naxışı) — rollback yoxdursa da, ardıcıllıq qorunur.
        await _events.DispatchAllAsync(pendingEvents, ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            $"bulk.completed:{items.Count}:{successCount}:{failures.Count}", actorId, auditScope, ct).ConfigureAwait(false);

        return new BulkOperationResult(items.Count, successCount, failures.Count, failures);
    }

    // Wave 7 audit tenant izolyasiyası: auditScope çağıran ExecuteAsync-dən ötürülür —
    // daxili metodda tenant əlçatan deyildi və audit sətri tenant_id NULL düşürdü.
    private async Task ApplyAsync(
        TenantScope auditScope,
        Employee actor, Employee target, BulkOperationItem item, Guid actorId, CancellationToken ct)
    {
        switch (item.Type)
        {
            case BulkOperationType.Transfer:
                if (item.NewStoreId is null)
                    throw new InvalidOperationException("Köçürmə üçün yeni mağaza göstərilməlidir.");
                target.ChangeStore(item.NewStoreId);
                break;

            case BulkOperationType.RoleChange:
                if (item.NewPosition is null)
                    throw new InvalidOperationException("Rol dəyişikliyi üçün yeni rol göstərilməlidir.");
                // Aktor YENİ rola görə də strict yuxarı pillədə olmalıdır — əks halda HR_Admin
                // özündən yüksək rütbəli rol təyin edərək iyerarxiyanı toplu yolla keçə bilərdi.
                if (!RoleGuard.CanActOn(actor.Position.EffectiveSystemRole, item.NewPosition.EffectiveSystemRole))
                    throw new UnauthorizedAccessException(
                        "Strict Hierarchy Guard: aktor yeni roldan strict yuxarı pillədə deyil.");
                var removed = target.ChangePosition(item.NewPosition);
                if (removed.Count > 0)
                {
                    // Anti-fraud (SPEC §3): yeni rolda qadağan olan override-lar silindi.
                    // Bu, TƏHLÜKƏSİZLİK hadisəsidir — aqreqasiya edilən yekun sətirinə həll olunmur.
                    await _audit.WriteAsync(
                        $"bulk.rolechange.overrides_removed:{target.Id}:{removed.Count}", actorId, auditScope, ct)
                        .ConfigureAwait(false);
                }
                break;

            case BulkOperationType.SalaryChange:
                if (item.NewSalary is null)
                    throw new InvalidOperationException("Maaş dəyişikliyi üçün yeni məbləğ göstərilməlidir.");
                await _compensation.UpdateMonthlyAsync(target.Id, item.NewSalary.Value, ct).ConfigureAwait(false);
                break;

            default:
                throw new InvalidOperationException($"Naməlum toplu əməliyyat növü: {item.Type}.");
        }
    }

    private static BulkOperationResult AllFailed(IReadOnlyList<BulkOperationItem> items, string reason)
    {
        var failures = new List<BulkOperationFailure>(items.Count);
        foreach (var item in items)
            failures.Add(new BulkOperationFailure(item.EmployeeId, reason));
        return new BulkOperationResult(items.Count, 0, failures.Count, failures);
    }
}

/// <summary>Bir sətrin tələb etdiyi toplu əməliyyat növü.</summary>
public enum BulkOperationType
{
    Transfer = 0,
    SalaryChange = 1,
    RoleChange = 2,
}

/// <summary>
/// Bir sətrin girişi. <see cref="NewPosition"/> çağıran tərəfindən ƏVVƏLCƏDƏN həll edilmiş
/// domen obyektidir (kod → Position uyğunlaşdırması Core-un IO-suz qalması üçün çağırana aiddir).
/// </summary>
public sealed record BulkOperationItem(
    Guid EmployeeId,
    BulkOperationType Type,
    Guid? NewStoreId = null,
    Money? NewSalary = null,
    Position? NewPosition = null);

/// <summary>Bir sətrin RƏDD SƏBƏBİ — Python <c>CsvRowError</c> ilə eyni fəlsəfə.</summary>
public sealed record BulkOperationFailure(Guid EmployeeId, string Reason);

/// <summary><see cref="BulkOperationsUseCase.ExecuteAsync"/>-in yekun hesabatı.</summary>
public sealed record BulkOperationResult(
    int TotalCount,
    int SuccessCount,
    int FailureCount,
    IReadOnlyList<BulkOperationFailure> Failures);

/// <summary>
/// İşçinin cari aylıq maaşını yazan port. <see cref="Employee"/> aqreqatı maaş sahəsi
/// SAXLAMIR (maaş HƏMİŞƏ ayrıca
/// store-dan oxunub/yazılıb, PayslipData-nın BaseSalary-si ilə eyni qərar) — buna görə
/// toplu maaş dəyişikliyi Employee-ni deyil, birbaşa bu portu çağırır.
/// </summary>
public interface IEmployeeCompensationStore
{
    Task UpdateMonthlyAsync(Guid employeeId, Money newSalary, CancellationToken cancellationToken = default);
}
