using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Application.OpenShifts;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services.Kiosk;

/// <summary>
/// K-17 — işçi ana ekranının YAZMA əməliyyatları.
///
/// <para>
/// <b>PROBLEM:</b> <see cref="EmployeeHomeDataLoader"/> səkkiz kartın MƏLUMATINI yükləyirdi,
/// lakin ekranda cəmi İKİ əmr vardı (fasilə, çıxış). Python-un <c>EmployeeHomeScreen</c>-i
/// isə <b>13 siqnal</b> yayır. Yəni işçi məlumatı GÖRÜRDÜ, amma onunla HEÇ NƏ edə bilmirdi:
/// açıq növbəni götürə, məzuniyyət istəyə, tapşırıq sübutu göndərə bilmirdi.
/// </para>
///
/// <para>
/// <b>NİYƏ AYRICA SİNİF:</b> <see cref="KompasOS.UI.ViewModels.Kiosk.EmployeeHomeViewModel"/>
/// qəsdən DI-siz qurulur (<c>MyDayViewModel</c> onu birbaşa <c>new</c> ilə yaradır),
/// ona görə use case-ləri VM-in konstruktoruna yeritmək mövcud dizaynı sındırardı. Bu sinif
/// <see cref="EmployeeHomeDataLoader"/> ilə EYNİ naxışdır: shell onu servis provayderindən
/// alıb VM-ə ötürür.
/// </para>
///
/// <para>
/// <b>SƏLAHİYYƏT VƏ QAYDA YOXLAMALARI BURADA DEYİL.</b> Hər metod birbaşa öz use case-inə
/// ötürür; mağaza sərhədi (<see cref="StoreScope"/>) və biznes qaydaları orada tətbiq olunur.
/// Bu sinif yalnız nəticəni istifadəçinin oxuya biləcəyi mətnə çevirir — ekranı yan keçən
/// hər hansı çağırış eyni qapılardan keçir.
/// </para>
/// </summary>
/// <summary>
/// <see cref="EmployeeSelfServiceActions"/>-in portu.
///
/// <para>
/// <b>Niyə interfeys:</b> konkret sinif use case-lərə, onlar isə repozitoriyalara bağlıdır —
/// yəni ViewModel-in qabığını (guard, ləğv, busy, yenidən yükləmə) yoxlamaq üçün canlı baza
/// lazım gələrdi. Port həmin qabığı DB-siz test etməyə imkan verir; use case-lərin ÖZ
/// davranışı isə Core testlərində yoxlanılır.
/// </para>
/// </summary>
public interface IEmployeeSelfServiceActions
{
    Task<string> RequestAnnualLeaveAsync(
        TenantScope tenant, Guid storeId, Guid employeeId,
        DateOnly start, DateOnly end, CancellationToken ct = default);

    Task<string> ClaimOpenShiftAsync(
        TenantScope tenant, Guid storeId, Guid postingId, Guid employeeId, CancellationToken ct = default);

    Task<string> ReleaseOpenShiftAsync(
        TenantScope tenant, Guid storeId, Guid postingId, Guid employeeId, string reason,
        CancellationToken ct = default);

    Task<string> SubmitTaskEvidenceAsync(
        TenantScope tenant, Guid storeId, Guid taskId, Guid employeeId, string evidence,
        CancellationToken ct = default);

    Task<string> WithdrawTransferAsync(
        TenantScope tenant, Guid storeId, Guid requestId, Guid employeeId, string reason,
        CancellationToken ct = default);

    /// <summary>Hədəf filial seçimi üçün siyahı — işçinin ÖZ filialı istisna olunur.</summary>
    Task<IReadOnlyList<(Guid Id, string Name)>> ListTransferDestinationsAsync(
        TenantScope tenant, Guid currentStoreId, CancellationToken ct = default);

    Task<string> RequestTransferAsync(
        TenantScope tenant, Guid fromStoreId, Guid toStoreId, Guid employeeId, string reason,
        CancellationToken ct = default);

    /// <summary>İşçinin ÖZ xal sətirləri — «bu xallar haradan gəldi?» sualının cavabı.</summary>
    Task<IReadOnlyList<PointsDetailRow>> ListOwnPointsAsync(
        TenantScope tenant, Guid employeeId, CancellationToken ct = default);

    /// <summary>Növbəni bitirən işçi təhvil qeydi qoyur (istəyə bağlı addım).</summary>
    Task<string> LeaveHandoffNoteAsync(
        TenantScope tenant, Guid storeId, Guid employeeId, string note, CancellationToken ct = default);

    /// <summary>Növbəti işçi KONKRET təhvil qeydini qəbul edir — <b>toplu qəbul YOXDUR</b>,
    /// çünki təhvil-qəbul hər sətir üçün ayrıca faktdır.</summary>
    Task<string> AcknowledgeHandoffNoteAsync(
        TenantScope tenant, Guid storeId, Guid noteId, Guid employeeId, CancellationToken ct = default);

    /// <summary>
    /// Hədiyyə görünüşü — indi xərclənə bilən xal, seçilə bilən hədiyyələr, öz sorğuları.
    /// Default impl ATIR: boş siyahı «hədiyyə yoxdur» kimi oxunardı.
    /// </summary>
    Task<MyRewardsView> GetMyRewardsAsync(TenantScope tenant, Guid employeeId, CancellationToken ct = default)
        => throw new NotSupportedException($"{GetType().Name} hədiyyə görünüşünü dəstəkləmir.");

    /// <summary>İşçi hədiyyə istəyir — xal bloklanır, sorğu «Gözləyir» olur.</summary>
    Task<string> RequestRewardAsync(TenantScope tenant, Guid employeeId, Guid rewardId, CancellationToken ct = default)
        => throw new NotSupportedException($"{GetType().Name} hədiyyə sorğusunu dəstəkləmir.");
}

/// <summary>Xal detalının bir sətri — göstərilməyə hazır formada.</summary>
public sealed record PointsDetailRow(string DateLabel, string DeltaLabel, string Reason, string StatusLabel);

public sealed class EmployeeSelfServiceActions : IEmployeeSelfServiceActions
{
    private readonly AnnualLeaveUseCase _annualLeave;
    private readonly OpenShiftMarketUseCase _openShifts;
    private readonly TaskWorkflowUseCase _tasks;
    private readonly EmployeeTransferUseCase _transfers;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly IPointsEntryRepository _points;
    private readonly IServerClock _clock;
    private readonly ShiftHandoffUseCase _handoffs;
    private readonly ILogger<EmployeeSelfServiceActions> _log;
    private readonly RewardRedemptionUseCase? _rewards;

    /// <param name="stores">
    /// Filial siyahısının YEGANƏ mövcud oxu yolu — ayrıca «store directory» portu yoxdur
    /// (eyni mülahizə <c>MonthlyReportsViewModel</c>-də də var). Say DATADAN gəlir, hardcode
    /// deyil.
    /// </param>
    public EmployeeSelfServiceActions(
        AnnualLeaveUseCase annualLeave,
        OpenShiftMarketUseCase openShifts,
        TaskWorkflowUseCase tasks,
        EmployeeTransferUseCase transfers,
        IBenchmarkMetricProvider stores,
        IPointsEntryRepository points,
        IServerClock clock,
        ShiftHandoffUseCase handoffs,
        ILogger<EmployeeSelfServiceActions> log,
        RewardRedemptionUseCase? rewards = null)
    {
        _rewards = rewards;
        _annualLeave = annualLeave;
        _openShifts = openShifts;
        _tasks = tasks;
        _transfers = transfers;
        _stores = stores;
        _points = points;
        _clock = clock;
        _handoffs = handoffs;
        _log = log;
    }

    /// <summary>
    /// Kiosk terminalının mağaza sahəsi.
    /// <para>
    /// Terminal FİZİKİ olaraq bir mağazadadır, ona görə self-service əməliyyatları
    /// <see cref="StoreScope.SingleStore"/> ilə aparılır. Bu, use case-lərdəki mağaza
    /// sərhədi assertion-larının işçinin öz filialı ilə məhdudlaşdığını təmin edir:
    /// kioskdan başqa filialın açıq növbəsi götürülə bilməz.
    /// </para>
    /// </summary>
    private static StoreScope ScopeFor(TenantScope tenant, Guid storeId) =>
        StoreScope.SingleStore(tenant, storeId);

    /// <summary>
    /// Filiala bağlı OLMAYAN işçi üçün scope.
    ///
    /// <para>
    /// CEO, HR və Admin heç bir filiala bağlı deyil, yəni <see cref="ScopeFor"/> onlara
    /// tətbiq oluna bilmir (<see cref="StoreScope.SingleStore"/> boş ID qəbul etmir).
    /// Onların əhatəsi təbiətən şəbəkə səviyyəlidir — <see cref="StoreScope.AllStores"/>.
    /// </para>
    ///
    /// <para>
    /// <b>Bu, səlahiyyət genişlənməsi DEYİL:</b> scope yalnız MAĞAZA sərhədini təsvir edir;
    /// əməliyyatın özü use-case-də ayrıca icazə yoxlamasından keçir. Satıcının filialı var,
    /// yəni o, heç vaxt bu yola düşmür.
    /// </para>
    /// </summary>
    private static StoreScope ScopeForStoreless(TenantScope tenant) =>
        StoreScope.AllStores(tenant);

    /// <summary>İllik məzuniyyət sorğusu — işçi öz adına.</summary>
    public async Task<string> RequestAnnualLeaveAsync(
        TenantScope tenant, Guid storeId, Guid employeeId,
        DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        // FİLİALSIZ İŞÇİ DƏ MƏZUNİYYƏT İSTƏYİR. CEO, HR və Admin heç bir filiala bağlı
        // deyil; əvvəl bu yol `Guid.Empty` ilə `StoreScope.SingleStore`-a düşüb sınırdı,
        // yəni həmin rollar öz məzuniyyətini ümumiyyətlə istəyə bilmirdi. Sahibin qərarı
        // (2026-09-22): sorğu verilə bilməlidir — təsdiq onsuz da HR-dadır.
        var scope = storeId == Guid.Empty ? ScopeForStoreless(tenant) : ScopeFor(tenant, storeId);

        var result = await _annualLeave
            .SubmitAsync(scope, storeId, tenant.TenantId, employeeId, start, end, ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_ANNUAL_LEAVE emp={Emp} {Start}→{End} outcome={Outcome}",
            employeeId, start, end, result.Outcome);
        return DescribeAnnualLeave(result.Outcome);
    }

    /// <summary>Açıq növbəni götür.</summary>
    public async Task<string> ClaimOpenShiftAsync(
        TenantScope tenant, Guid storeId, Guid postingId, Guid employeeId, CancellationToken ct = default)
    {
        var result = await _openShifts
            .ClaimAsync(ScopeFor(tenant, storeId), tenant.TenantId, postingId, employeeId, ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_OPENSHIFT_CLAIM emp={Emp} posting={Posting} outcome={Outcome}",
            employeeId, postingId, result.Outcome);
        return DescribeOpenShift(result.Outcome, claimed: true);
    }

    /// <summary>Götürülmüş növbəni burax — səbəb məcburidir.</summary>
    public async Task<string> ReleaseOpenShiftAsync(
        TenantScope tenant, Guid storeId, Guid postingId, Guid employeeId, string reason,
        CancellationToken ct = default)
    {
        var result = await _openShifts
            .ReleaseAsync(ScopeFor(tenant, storeId), tenant.TenantId, postingId, employeeId, reason, ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_OPENSHIFT_RELEASE emp={Emp} posting={Posting} outcome={Outcome}",
            employeeId, postingId, result.Outcome);
        return DescribeOpenShift(result.Outcome, claimed: false);
    }

    /// <summary>Tapşırıq üçün sübut göndər.</summary>
    public async Task<string> SubmitTaskEvidenceAsync(
        TenantScope tenant, Guid storeId, Guid taskId, Guid employeeId, string evidence,
        CancellationToken ct = default)
    {
        var result = await _tasks
            .SubmitEvidenceAsync(ScopeFor(tenant, storeId), tenant.TenantId, taskId, employeeId,
                new[] { evidence }, ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_TASK_EVIDENCE emp={Emp} task={Task} outcome={Outcome}",
            employeeId, taskId, result.Outcome);
        return DescribeTask(result.Outcome);
    }

    /// <summary>
    /// Öz köçürmə sorğusundan əl çək.
    /// <para>
    /// <b>Niyə bu mümkündür, sorğu YARATMAQ isə yox:</b> <c>WithdrawAsync</c> scope-u yalnız
    /// MƏNBƏ mağaza üçün yoxlayır (işçinin öz filialı), <c>SubmitAsync</c> isə həm mənbə,
    /// həm HƏDƏF üçün — kiosk işçisinin tək-mağaza scope-u ikincidə struktur olaraq düşür.
    /// </para>
    /// </summary>
    public async Task<string> WithdrawTransferAsync(
        TenantScope tenant, Guid storeId, Guid requestId, Guid employeeId, string reason,
        CancellationToken ct = default)
    {
        var result = await _transfers
            .WithdrawAsync(ScopeFor(tenant, storeId), tenant.TenantId, requestId, employeeId, reason, ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_TRANSFER_WITHDRAW emp={Emp} request={Request} outcome={Outcome}",
            employeeId, requestId, result.Outcome);
        return DescribeTransfer(result.Outcome);
    }

    /// <summary>
    /// Hədəf filial namizədləri. İşçinin CARİ filialı siyahıdan çıxarılır — «öz filialına
    /// köçürmə» mənasız sorğudur və istifadəçini çaşdırardı.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, string Name)>> ListTransferDestinationsAsync(
        TenantScope tenant, Guid currentStoreId, CancellationToken ct = default)
    {
        var all = await _stores.ActiveStoresAsync(tenant, ct).ConfigureAwait(false);
        var destinations = all
            .Where(kv => kv.Key != currentStoreId)
            .OrderBy(kv => kv.Value, StringComparer.CurrentCulture)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();

        // Say JURNALA yazılır: «köçürmə işləmir» şikayətinin ən adi səbəbi şirkətdə başqa
        // aktiv filialın olmamasıdır və əvvəl bu, heç bir izi olmayan ekran mətni idi.
        _log.LogInformation("SELF_SERVICE_TRANSFER_DESTINATIONS from={From} active={Active} offered={Offered}",
            currentStoreId, all.Count, destinations.Count);
        return destinations;
    }

    /// <summary>
    /// SELF-SERVICE köçürmə sorğusu — işçi öz adına başqa filiala keçmək istəyir.
    /// <para>
    /// <see cref="EmployeeTransferUseCase.SubmitOwnAsync"/> çağırılır (menecer yolu olan
    /// <c>SubmitAsync</c> DEYİL): işçi hədəf filial üzərində qərar vermir, ora keçməyi
    /// xahiş edir. Qərar mərhələsində HR hər iki filial üzərində səlahiyyət tələb edir.
    /// </para>
    /// </summary>
    public async Task<string> RequestTransferAsync(
        TenantScope tenant, Guid fromStoreId, Guid toStoreId, Guid employeeId, string reason,
        CancellationToken ct = default)
    {
        var result = await _transfers
            .SubmitOwnAsync(ScopeFor(tenant, fromStoreId), tenant.TenantId,
                requesterId: employeeId, employeeId: employeeId,
                fromStoreId: fromStoreId, toStoreId: toStoreId, reason: reason, ct: ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_TRANSFER_REQUEST emp={Emp} to={To} outcome={Outcome}",
            employeeId, toStoreId, result.Outcome);
        return DescribeTransferSubmit(result.Outcome);
    }

    /// <summary>
    /// İşçinin cari dövrdəki öz xal sətirləri.
    /// <para>
    /// Dövr başlanğıcı SERVER saatından hesablanır — lokal saat işlədilsəydi, saatı
    /// dəyişdirilmiş terminal başqa dövrün sətirlərini göstərərdi.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<PointsDetailRow>> ListOwnPointsAsync(
        TenantScope tenant, Guid employeeId, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var entries = await _points
            .ListForEmployeeAsync(tenant, employeeId, PointsPeriod.Containing(today).Start, limit: 50, ct)
            .ConfigureAwait(false);

        return entries.Select(e => new PointsDetailRow(
            DateLabel: e.AwardedAt.ToLocalTime().ToString("dd.MM.yyyy"),
            // İşarə AÇIQ göstərilir: «+12» ilə «12» arasındakı fərq işçi üçün mühümdür.
            DeltaLabel: e.Points > 0 ? $"+{e.Points}" : e.Points.ToString(),
            Reason: DescribePointsSource(e),
            StatusLabel: DescribePointsStatus(e))).ToList();
    }

    public async Task<MyRewardsView> GetMyRewardsAsync(TenantScope tenant, Guid employeeId, CancellationToken ct = default)
        => await Rewards().GetMyRewardsAsync(tenant.TenantId, employeeId, ct).ConfigureAwait(false);

    public async Task<string> RequestRewardAsync(TenantScope tenant, Guid employeeId, Guid rewardId, CancellationToken ct = default)
    {
        var result = await Rewards().RequestAsync(tenant.TenantId, employeeId, rewardId, ct).ConfigureAwait(false);
        return result.Outcome switch
        {
            RedemptionRequestOutcome.Requested =>
                $"«{result.Redemption!.RewardName}» istəndi — vəziyyət: Gözləyir. {result.Redemption.PointsSpent} xal bloklandı.",
            RedemptionRequestOutcome.InsufficientPoints =>
                "Xalınız bu hədiyyə üçün çatmır (gözləyən sorğularınızın xalı artıq bloklanıb).",
            _ => "Bu hədiyyə hazırda istənilə bilməz — stoku bitib, qiyməti dəyişib və ya passivləşdirilib. Siyahı yeniləndi.",
        };
    }

    /// <summary>Hədiyyə use-case-i DI-dan gəlir; testdə qurulan köhnə konstruktorda yoxdur — açıq deyilir.</summary>
    private RewardRedemptionUseCase Rewards()
        => _rewards ?? throw new InvalidOperationException("Hədiyyə bölməsi bu quraşdırmada qoşulmayıb.");

    /// <summary>
    /// Xalın mənbəyi. Uydurma izah yazılmır: aylıq satış xalı öz səbəb başlığından
    /// (<see cref="MonthlySalesPoints.TryParseMonth"/>) tanınır, qalanı satış əməliyyatına
    /// bağlıdırsa «Satış əməliyyatı», deyilsə «Əl ilə verilib».
    /// </summary>
    internal static string DescribePointsSource(PointsEntry e)
    {
        if (MonthlySalesPoints.TryParseMonth(e.LedgerReason, out var month))
            return $"Aylıq satış — {MonthlySalesPoints.MonthLabel(month)}";
        return e.SalesTransactionId is null ? "Əl ilə verilib" : "Satış əməliyyatı";
    }

    /// <summary>
    /// Sətrin vəziyyəti. Etiraz AYRI sahədədir (<c>AppealStatus</c>), status enum-unda
    /// deyil — ona görə etiraz gözləyən sətir «Qüvvədə» yox, «Etiraz edilib» kimi göstərilir:
    /// işçi üçün ən vacib məlumat məhz odur.
    /// </summary>
    private static string DescribePointsStatus(PointsEntry e)
    {
        if (e.AppealStatus == PointsAppealStatus.Pending) return "Etiraza baxılır";

        return e.Status switch
        {
            PointsEntryStatus.Active => "Qüvvədə",
            PointsEntryStatus.Corrected => "Düzəldilib",
            PointsEntryStatus.Reversed => "Ləğv edilib",
            _ => e.Status.ToString(),
        };
    }

    /// <summary>
    /// Növbə təhvili qeydi yaz.
    /// <para>
    /// Uzunluq həddi (<c>SHIFT_HANDOFF_NOTE_MAX_CHARS</c>) BURADA yoxlanılmır — Root
    /// parametridir və use case-dən gəlir. UI-da təkrar yazılsaydı, hədd dəyişəndə ekran
    /// sükutla köhnə rəqəmi göstərərdi.
    /// </para>
    /// </summary>
    public async Task<string> LeaveHandoffNoteAsync(
        TenantScope tenant, Guid storeId, Guid employeeId, string note, CancellationToken ct = default)
    {
        var result = await _handoffs
            .LeaveNoteAsync(ScopeFor(tenant, storeId), tenant.TenantId, storeId, employeeId, note, ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_HANDOFF_NOTE emp={Emp} store={Store} len={Len} outcome={Outcome}",
            employeeId, storeId, note?.Trim().Length ?? 0, result.Outcome);
        return DescribeHandoff(result, left: true);
    }

    /// <summary>Konkret təhvil qeydini qəbul et.</summary>
    public async Task<string> AcknowledgeHandoffNoteAsync(
        TenantScope tenant, Guid storeId, Guid noteId, Guid employeeId, CancellationToken ct = default)
    {
        var result = await _handoffs
            .AcknowledgeAsync(ScopeFor(tenant, storeId), tenant.TenantId, noteId, employeeId, ct)
            .ConfigureAwait(false);

        _log.LogInformation("SELF_SERVICE_HANDOFF_ACK emp={Emp} note={Note} outcome={Outcome}",
            employeeId, noteId, result.Outcome);
        return DescribeHandoff(result, left: false);
    }

    // ─────────────────── nəticə → istifadəçi mətni ───────────────────
    //
    // Enum adı ekranda GÖSTƏRİLMİR. «NotFound» işçiyə heç nə demir; «Bu növbə artıq
    // mövcud deyil» isə nə baş verdiyini və növbəti addımı deyir.

    /// <summary>
    /// Təhvil qeydi nəticəsinin mətni.
    /// <para>
    /// «Çox uzundur» mesajı CARİ həddi göstərir (<see cref="ShiftHandoffResult.MaxNoteLength"/>) —
    /// işçi neçə simvola qədər qısaltmalı olduğunu bilmədən yenidən cəhd etməli olardı.
    /// </para>
    /// </summary>
    private static string DescribeHandoff(ShiftHandoffResult result, bool left) => result.Outcome switch
    {
        ShiftHandoffOutcome.Ok => left
            ? "Təhvil qeydiniz növbəti işçiyə göstəriləcək."
            : "Təhvili qəbul etdiniz.",
        ShiftHandoffOutcome.EmptyNote => "Qeyd boş ola bilməz.",
        ShiftHandoffOutcome.NoteTooLong =>
            $"Qeyd çox uzundur — maksimum {result.MaxNoteLength} simvol.",
        ShiftHandoffOutcome.NotFound => "Bu təhvil qeydi tapılmadı — siyahını yeniləyin.",
        // İki fərqli hal, iki fərqli mətn: biri başqasının işidir, digəri strukturdur.
        ShiftHandoffOutcome.AlreadyAcknowledged => "Bu təhvil qeydini başqa işçi artıq qəbul edib.",
        ShiftHandoffOutcome.SelfAcknowledge => "Öz yazdığınız təhvil qeydini qəbul edə bilməzsiniz.",
        // Görünmə pəncərəsi və qəbul faktı zaman damğasına söykənir — saxta saatla yazılan
        // qeyd növbəti işçiyə HEÇ GÖRÜNMƏYƏ bilər (sükutla itən qeyd).
        ShiftHandoffOutcome.UntrustedClock => "Server saatı doğrulanmayıb — əməliyyat qəbul edilmədi.",
        _ => left ? $"Təhvil qeydi yazılmadı ({result.Outcome})." : $"Təhvil qəbul edilmədi ({result.Outcome}).",
    };

    private static string DescribeAnnualLeave(AnnualLeaveOutcome outcome) => outcome switch
    {
        AnnualLeaveOutcome.Ok => "Məzuniyyət sorğusu göndərildi — HR təsdiqini gözləyir.",
        AnnualLeaveOutcome.OverlapsApproved => "Bu tarixlər artıq təsdiqlənmiş məzuniyyətlə üst-üstə düşür.",
        AnnualLeaveOutcome.OverlapsPending => "Bu tarixlərə göndərdiyiniz sorğu artıq HR təsdiqini gözləyir — təkrar göndərmək lazım deyil.",
        AnnualLeaveOutcome.InsufficientBalance => "Balansınızda kifayət qədər gün yoxdur.",
        AnnualLeaveOutcome.InvalidRange => "Tarix aralığı düzgün deyil — bitmə tarixi başlanğıcdan əvvəl ola bilməz.",
        // Saat etibarsızdırsa sorğu QƏBUL EDİLMİR: məzuniyyət günü hesablaması tarixə
        // bağlıdır və saxta saatla balansdan yanlış gün silinərdi.
        AnnualLeaveOutcome.UntrustedClock => "Server saatı doğrulanmayıb — sorğu qəbul edilmədi.",
        _ => $"Sorğu göndərilmədi ({outcome}).",
    };

    private static string DescribeOpenShift(OpenShiftOutcome outcome, bool claimed) => outcome switch
    {
        OpenShiftOutcome.Ok => claimed
            ? "Növbə sizin adınıza götürüldü."
            : "Növbə buraxıldı — yenidən açıq siyahıya düşdü.",
        OpenShiftOutcome.NotFound => "Bu növbə artıq mövcud deyil — siyahını yeniləyin.",
        // İKİ işçi eyni anda basıb; uduzan tərəf bunu AÇIQ görməlidir, əks halda
        // növbənin öz adına keçdiyini düşünər.
        OpenShiftOutcome.RaceLost => "Növbəni başqa işçi sizdən bir an əvvəl götürdü.",
        OpenShiftOutcome.InvalidState => claimed
            ? "Bu növbə artıq açıq deyil."
            : "Bu növbə sizin adınıza deyil — buraxıla bilməz.",
        OpenShiftOutcome.UntrustedClock => "Server saatı doğrulanmayıb — əməliyyat qəbul edilmədi.",
        _ => claimed ? $"Növbə götürülmədi ({outcome})." : $"Növbə buraxılmadı ({outcome}).",
    };

    private static string DescribeTransferSubmit(TransferOutcome outcome) => outcome switch
    {
        TransferOutcome.Ok => "Köçürmə sorğusu göndərildi — HR baxışını gözləyir.",
        TransferOutcome.AlreadyOpen => "Artıq baxılan köçürmə sorğunuz var — əvvəlcə onu geri götürün.",
        TransferOutcome.InvalidInput => "Səbəb mətni qəbul edilmədi.",
        TransferOutcome.Unauthorized => "Bu sorğunu yaratmaq səlahiyyətiniz yoxdur.",
        TransferOutcome.InvalidState => "Bu sorğu hazırda göndərilə bilməz.",
        TransferOutcome.UntrustedClock => "Server saatı doğrulanmayıb — sorğu qəbul edilmədi.",
        _ => $"Sorğu göndərilmədi ({outcome}).",
    };

    private static string DescribeTransfer(TransferOutcome outcome) => outcome switch
    {
        TransferOutcome.Ok => "Köçürmə sorğusu geri götürüldü.",
        TransferOutcome.NotFound => "Sorğu tapılmadı — siyahını yeniləyin.",
        TransferOutcome.InvalidState => "Bu sorğu artıq qərar alıb — geri götürülə bilməz.",
        _ => $"Sorğu geri götürülmədi ({outcome}).",
    };

    private static string DescribeTask(TaskWorkflowOutcome outcome) => outcome switch
    {
        // «menecerin» deyilmir: tapşırığı CEO və ya HR da verə bilər (canlı QA, 2026-09-26).
        TaskWorkflowOutcome.Ok => "Sübut göndərildi — tapşırığı verənin təsdiqini gözləyir.",
        TaskWorkflowOutcome.NotFound => "Tapşırıq tapılmadı — siyahını yeniləyin.",
        TaskWorkflowOutcome.InvalidInput => "Sübut mətni boş ola bilməz.",
        TaskWorkflowOutcome.InvalidState => "Bu tapşırıq sübut qəbul edən mərhələdə deyil.",
        TaskWorkflowOutcome.Unauthorized => "Bu tapşırıq sizə təyin olunmayıb.",
        _ => $"Sübut göndərilmədi ({outcome}).",
    };
}
