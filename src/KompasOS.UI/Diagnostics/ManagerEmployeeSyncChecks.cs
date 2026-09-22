using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// MENECER → İŞÇİ SİNXRONİZASİYASI VƏ FİLİAL İZOLYASİYASI (QA planı, ADDIM 3).
///
/// <para>
/// <b>«Dərhal düşürmü» sualının dürüst cavabı.</b> Bu tətbiqdə PUSH YOXDUR —
/// <c>AutoConnectRealtime = false</c> (bax <c>SupabaseService</c>), SignalR/WebSocket
/// istifadə olunmur. Sinxronizasiya ÇƏKMƏ modelidir: ekran naviqasiyada və «Yenilə»də
/// oxuyur. Ona görə burada ölçülən sual «millisaniyədə düşürmü» DEYİL —
/// <b>«qarşı tərəf oxuyanda GÖRÜRMÜ»</b>. Push olmadığı halda «dərhal» iddiası yalan
/// olardı; testin gözləntisi arxitekturaya uyğun qurulub.
/// </para>
///
/// <para>
/// <b>Üç dövrə, hər biri üç addım:</b> göndər → qarşı tərəf GÖRÜR → qərar/dəyişiklik.
/// İkinci addım ən vacibidir: sətir bazaya yazıla bilər, lakin qəbul edənin siyahısına
/// düşməsə istifadəçi üçün bu «itdi» deməkdir və heç bir xəta görünmür.
/// </para>
/// </summary>
public sealed class ManagerEmployeeSyncChecks
{
    private readonly IServiceProvider _sp;
    private readonly ScenarioRunner _runner;
    private readonly TenantScope _scope;

    public ManagerEmployeeSyncChecks(IServiceProvider sp, ScenarioRunner runner, TenantScope scope)
    {
        _sp = sp;
        _runner = runner;
        _scope = scope;
    }

    private T Use<T>() where T : notnull => _sp.GetRequiredService<T>();

    public async Task RunAsync(
        ScenarioRunner.Actor manager,
        ScenarioRunner.Actor seller,
        ScenarioRunner.Actor foreignManager,
        Guid sellerStoreId,
        CancellationToken ct = default)
    {
        await TaskAssignmentLoopAsync(manager, seller, sellerStoreId, ct).ConfigureAwait(false);
        await StoreIsolationAsync(foreignManager, seller, sellerStoreId, ct).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  1. TAPŞIRIQ: menecer təyin edir → işçi GÖRÜR → status dəyişir → menecer GÖRÜR
    // ─────────────────────────────────────────────────────────────────────────

    private async Task TaskAssignmentLoopAsync(
        ScenarioRunner.Actor manager, ScenarioRunner.Actor seller, Guid storeId, CancellationToken ct)
    {
        var tasks = Use<TaskWorkflowUseCase>();
        var marker = "QA-SYNC-" + DateTime.UtcNow.ToString("HHmmss");
        Guid? taskId = null;

        await _runner.SwitchToAsync(manager, ct).ConfigureAwait(false);

        var assigned = await _runner.RunAsync(new ScenarioStep
        {
            Role = manager.Label,
            Area = "Sinxronizasiya: tapşırıq",
            Name = "1) Menecer işçiyə tapşırıq təyin edir",
            Run = async () =>
            {
                var r = await tasks.AssignAsync(
                    manager.Stores, _scope.TenantId, marker, seller.EmployeeId, manager.EmployeeId,
                    DateTimeOffset.UtcNow.AddDays(1), description: "QA sinxronizasiya yoxlaması",
                    storeId: storeId, ct: ct).ConfigureAwait(false);

                taskId = r.Task?.Id;
                return $"{r.Outcome} · id={taskId}";
            },
        }).ConfigureAwait(false);

        if (!assigned || taskId is null)
        {
            _runner.Skip(seller.Label, "Sinxronizasiya: tapşırıq",
                "2) İşçinin siyahısında GÖRÜNÜR", "təyinat baş tutmadı — yoxlanacaq sətir yoxdur");
            return;
        }

        // ── ADDIM 2: İŞÇİ TƏRƏFİ ──
        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);

        var visible = await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = "Sinxronizasiya: tapşırıq",
            Name = "2) İşçinin öz siyahısında GÖRÜNÜR",
            Run = async () =>
            {
                var mine = await tasks.ListMyOpenTasksAsync(seller.Stores, seller.EmployeeId, seller.EmployeeId, ct).ConfigureAwait(false);
                var found = mine.Tasks.Any(t => t.Id == taskId);
                if (!found)
                    throw new InvalidOperationException(
                        $"Tapşırıq işçinin siyahısına DÜŞMƏDİ — siyahıda {mine.Tasks.Count} sətir var, "
                        + "təyin olunan yoxdur. İstifadəçi üçün bu «tapşırıq itdi» deməkdir.");

                return $"siyahıda {mine.Tasks.Count} sətir, təyin olunan TAPILDI";
            },
        }).ConfigureAwait(false);

        if (!visible) return;

        var confirmedId = taskId.Value;   // yuxarıda yoxlanılıb

        // ── ADDIM 3: İŞÇİ STATUSU DƏYİŞİR ──
        var submitted = await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = "Sinxronizasiya: tapşırıq",
            Name = "3) İşçi sübut göndərir (status dəyişir)",
            Run = async () =>
            {
                var r = await tasks.SubmitEvidenceAsync(
                    seller.Stores, _scope.TenantId, confirmedId, seller.EmployeeId,
                    new[] { "qa://evidence/" + marker }, ct).ConfigureAwait(false);
                return r.Outcome.ToString();
            },
        }).ConfigureAwait(false);

        if (!submitted) return;

        // ── ADDIM 4: MENECER TƏRƏFİ DƏYİŞİKLİYİ GÖRÜR ──
        await _runner.SwitchToAsync(manager, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = manager.Label,
            Area = "Sinxronizasiya: tapşırıq",
            Name = "4) Menecerin baxış növbəsində GÖRÜNÜR",
            Run = async () =>
            {
                var review = await tasks.ListAwaitingReviewAsync(manager.Stores, manager.EmployeeId, ct)
                    .ConfigureAwait(false);
                var found = review.Tasks.Any(t => t.Id == taskId);
                if (!found)
                    throw new InvalidOperationException(
                        $"Status dəyişdi, lakin menecerin baxış növbəsinə DÜŞMƏDİ — növbədə "
                        + $"{review.Tasks.Count} sətir var. Menecer üçün iş görünməz qalır.");

                return $"növbədə {review.Tasks.Count} sətir, dəyişən TAPILDI";
            },
        }).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  2. FİLİAL İZOLYASİYASI: A filialının meneceri B filialını GÖRMƏMƏLİDİR
    // ─────────────────────────────────────────────────────────────────────────

    private async Task StoreIsolationAsync(
        ScenarioRunner.Actor foreignManager, ScenarioRunner.Actor seller,
        Guid sellerStoreId, CancellationToken ct)
    {
        var tasks = Use<TaskWorkflowUseCase>();

        await _runner.SwitchToAsync(foreignManager, ct).ConfigureAwait(false);

        // (a) YAD FİLİALA TAPŞIRIQ TƏYİNİ — rədd edilməlidir.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = foreignManager.Label,
            Area = "Filial izolyasiyası",
            Name = "Yad filialın işçisinə tapşırıq təyin edir",
            Expectation = Expect.Denied,
            Run = async () =>
            {
                var r = await tasks.AssignAsync(
                    foreignManager.Stores, _scope.TenantId, "QA-IZOLYASIYA", seller.EmployeeId,
                    foreignManager.EmployeeId, DateTimeOffset.UtcNow.AddDays(1),
                    storeId: sellerStoreId, ct: ct).ConfigureAwait(false);

                return $"RƏDD EDİLMƏLİ İDİ, nəticə: {r.Outcome}";
            },
        }).ConfigureAwait(false);

        // (b) YAD FİLİALIN LÖVHƏSİNİ OXUMAQ — sətirlər sızmamalıdır.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = foreignManager.Label,
            Area = "Filial izolyasiyası",
            Name = "Öz lövhəsində YAD filialın sətri görünmür",
            Run = async () =>
            {
                var board = await tasks
                    .ListForStoreScopeAsync(foreignManager.Stores, foreignManager.EmployeeId, ct: ct)
                    .ConfigureAwait(false);

                var leaked = board.Tasks.Count(t => t.AssigneeId == seller.EmployeeId);
                if (leaked > 0)
                    throw new InvalidOperationException(
                        $"SIZMA: yad filialın işçisinə aid {leaked} tapşırıq göründü.");

                return $"lövhədə {board.Tasks.Count} sətir, yad filialdan 0";
            },
        }).ConfigureAwait(false);

        // (c) YAD İŞÇİNİN ŞƏXSİ SİYAHISI — başqasının adından oxumaq.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = foreignManager.Label,
            Area = "Filial izolyasiyası",
            Name = "Yad işçinin şəxsi siyahısı BAĞLIDIR",
            Run = async () =>
            {
                // AKTOR yad menecerdir, HƏDƏF satıcıdır — «öz siyahım» DEYİL.
                // Əvvəl bu port aktoru heç yoxlamırdı və 1 sətir qaytarırdı (ADDIM 3
                // tapıntısı); indi `can_view_employee_reports` tələb olunur.
                var mine = await tasks
                    .ListMyOpenTasksAsync(foreignManager.Stores, foreignManager.EmployeeId, seller.EmployeeId, ct)
                    .ConfigureAwait(false);

                if (mine.Tasks.Count > 0)
                    throw new InvalidOperationException(
                        $"SIZMA: yad işçinin şəxsi siyahısından {mine.Tasks.Count} sətir oxundu.");

                return $"port bağlıdır — nəticə {mine.Outcome}, 0 sətir";
            },
        }).ConfigureAwait(false);
    }
}
