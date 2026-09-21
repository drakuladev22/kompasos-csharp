using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// ROLLARARASI ÖTÜRMƏ — bir rol göndərir, DİGƏRİ GÖRÜRMÜ?
///
/// <para>
/// <b>Sahibin sualı (2026-09-21):</b> «real iş mühiti ssenarisində HR nəsə sorğu
/// göndərəndə mağaza menecerinə, hər şey işləyirmi?»
/// </para>
///
/// <para>
/// <b>Bundan əvvəlki heç bir yoxlama buna cavab vermirdi:</b>
/// </para>
/// <list type="bullet">
///   <item><see cref="ButtonPressAudit"/> düyməni basır və bazada iz axtarır — lakin hər
///         rolu AYRICA gəzir. Göndərilən şeyin QARŞI TƏRƏFDƏ görünüb-görünmədiyini
///         yoxlamır.</item>
///   <item><see cref="WorkdayScenario"/> əməliyyatları icra edir, lakin əsasən BİR
///         aktorun gözü ilə; qəbul edən tərəfin gələnlər qutusuna baxmır.</item>
/// </list>
///
/// <para>
/// Burada hər axın ÜÇ addımdır: <b>göndər → qarşı tərəf siyahısında TAP → qərar ver</b>.
/// İkinci addım ən vacibidir: sorğu bazaya yazılıb, lakin qəbul edənin siyahısına
/// düşmürsə (yanlış süzgəc, yanlış scope, yanlış status), istifadəçi üçün bu, «sorğu
/// itdi» deməkdir və heç bir xəta görünmür.
/// </para>
/// </summary>
public sealed class CrossRoleHandoffs
{
    private readonly IServiceProvider _sp;
    private readonly ScenarioRunner _runner;
    private readonly TenantScope _scope;
    private readonly Guid _storeId;

    public CrossRoleHandoffs(IServiceProvider sp, ScenarioRunner runner, TenantScope scope, Guid storeId)
    {
        _sp = sp;
        _runner = runner;
        _scope = scope;
        _storeId = storeId;
    }

    private T Use<T>() where T : notnull => _sp.GetRequiredService<T>();

    public async Task RunAsync(
        ScenarioRunner.Actor seller,
        ScenarioRunner.Actor hr,
        ScenarioRunner.Actor manager,
        ScenarioRunner.Actor ceo,
        CancellationToken ct = default)
    {
        await AnnualLeaveLoopAsync(seller, hr, ct).ConfigureAwait(false);
        await TransferLoopAsync(seller, hr, ceo, ct).ConfigureAwait(false);
        await HandoffNoteLoopAsync(seller, manager, ct).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  1. İLLİK MƏZUNİYYƏT: satıcı istəyir → HR-ın növbəsində GÖRÜNÜR → təsdiqləyir
    // ─────────────────────────────────────────────────────────────────────────

    private async Task AnnualLeaveLoopAsync(
        ScenarioRunner.Actor seller, ScenarioRunner.Actor hr, CancellationToken ct)
    {
        const string area = "Ötürmə: illik məzuniyyət";
        var leave = Use<AnnualLeaveUseCase>();
        var repo = Use<IAnnualLeaveRepository>();

        // Tarix HƏR QAÇIŞDA FƏRQLİDİR — eyni gün üçün ikinci sorğu domen qaydası ilə
        // rədd olunur və ssenari onu «sınıq» kimi göstərərdi.
        var start = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30 + DateTime.UtcNow.Minute);
        var end = start.AddDays(2);

        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);

        var sent = await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = area,
            Name = "1) Satıcı məzuniyyət istəyir",
            Run = async () =>
            {
                var result = await leave.SubmitAsync(
                    seller.Stores, _storeId, _scope.TenantId, seller.EmployeeId, start, end, ct)
                    .ConfigureAwait(false);
                return $"{result.Outcome} — {start:dd.MM} … {end:dd.MM}";
            },
        }).ConfigureAwait(false);

        if (!sent)
        {
            _runner.Skip(hr.Label, area, "2) HR növbəsində görünür", "Sorğu göndərilə bilmədi.");
            return;
        }

        await _runner.SwitchToAsync(hr, ct).ConfigureAwait(false);

        Guid? requestId = null;
        var seen = await _runner.RunAsync(new ScenarioStep
        {
            Role = hr.Label,
            Area = area,
            Name = "2) HR-ın təsdiq növbəsində GÖRÜNÜR",
            Run = async () =>
            {
                // Ekranın ÖZ oxuduğu port — VM `_repo.ListPendingAsync` çağırır.
                var pending = await repo.ListPendingAsync(_scope.TenantId, 200, ct).ConfigureAwait(false);
                var mine = pending.Where(r => r.EmployeeId == seller.EmployeeId).ToList();

                if (mine.Count == 0)
                    throw new InvalidOperationException(
                        $"sorğu HR növbəsinə DÜŞMƏDİ — növbədə {pending.Count} sətir var, "
                        + "satıcınınkı yoxdur");

                requestId = mine[^1].Id;
                return $"növbədə {pending.Count} sətir, satıcınınkı TAPILDI";
            },
        }).ConfigureAwait(false);

        if (!seen || requestId is not Guid id)
        {
            _runner.Skip(hr.Label, area, "3) HR təsdiqləyir", "Sorğu növbədə tapılmadı.");
            return;
        }

        var approved = false;
        await _runner.RunAsync(new ScenarioStep
        {
            Role = hr.Label,
            Area = area,
            Name = "3) HR təsdiqləyir",
            Run = async () =>
            {
                var result = await leave.ApproveAsync(
                    hr.Stores, _storeId, _scope.TenantId, id, hr.EmployeeId, ct).ConfigureAwait(false);

                approved = result.Outcome == AnnualLeaveOutcome.Ok;
                return result.Outcome.ToString();
            },
        }).ConfigureAwait(false);

        // DÖVRƏNİN BAĞLANMASI — YALNIZ TƏSDİQ BAŞ TUTUBSA.
        //
        // Əvvəl bu addım şərtsiz idi və balans çatmayanda («InsufficientBalance») sətir
        // haqlı olaraq növbədə qalırdı, test isə bunu TAPINTI kimi göstərirdi. Yəni alət
        // məhsulun DÜZGÜN davranışını qüsur kimi yazırdı — yanlış siyahı siyahıya olan
        // etibarı öldürür.
        if (!approved)
        {
            _runner.Skip(hr.Label, area, "4) Təsdiqlənən sətir növbədən ÇIXIR",
                "Təsdiq baş tutmadı (balans/qayda) — sətrin növbədə qalması DÜZGÜNDÜR.");
            return;
        }

        await _runner.RunAsync(new ScenarioStep
        {
            Role = hr.Label,
            Area = area,
            Name = "4) Təsdiqlənən sətir növbədən ÇIXIR",
            Run = async () =>
            {
                var pending = await repo.ListPendingAsync(_scope.TenantId, 200, ct).ConfigureAwait(false);
                if (pending.Any(r => r.Id == id))
                    throw new InvalidOperationException("təsdiqlənmiş sorğu HƏLƏ də növbədədir");
                return $"növbədə qalan: {pending.Count}";
            },
        }).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  2. FİLİAL KÖÇÜRMƏSİ: satıcı istəyir → HR gələnlər qutusunda görür → CEO təsdiqləyir
    // ─────────────────────────────────────────────────────────────────────────

    private async Task TransferLoopAsync(
        ScenarioRunner.Actor seller, ScenarioRunner.Actor hr, ScenarioRunner.Actor ceo, CancellationToken ct)
    {
        const string area = "Ötürmə: filial köçürməsi";
        var transfers = Use<EmployeeTransferUseCase>();

        // Köçürmə ÜÇÜN İKİNCİ FİLİAL LAZIMDIR. QA şirkətində bir filial var, ona görə
        // ikincisi burada yaradılır — «başqa aktiv filial tapılmadı» rəddi axını
        // yoxlamağa imkan verməzdi.
        Guid? secondStore = null;
        await _runner.SwitchToAsync(ceo, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = ceo.Label,
            Area = area,
            Name = "0) CEO ikinci filial açır",
            Run = async () =>
            {
                var stores = Use<IBenchmarkMetricProvider>();
                var existing = await stores.ActiveStoresAsync(_scope, ct).ConfigureAwait(false);

                var other = existing.Keys.FirstOrDefault(k => k != _storeId);
                if (other != Guid.Empty) { secondStore = other; return $"artıq var ({existing.Count} filial)"; }

                var created = await Use<StoreManagementUseCase>().CreateAsync(
                    _scope, ceo.EmployeeId, "QA02", "QA İkinci Mağaza", "QA",
                    "Bakı, Test küçəsi 2", "Asia/Baku", ct).ConfigureAwait(false);

                secondStore = created.Id;
                return "yaradıldı: QA02";
            },
        }).ConfigureAwait(false);

        if (secondStore is not Guid toStore)
        {
            _runner.Skip(seller.Label, area, "1) Satıcı köçürmə istəyir", "İkinci filial yoxdur.");
            return;
        }

        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);

        var sent = await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = area,
            Name = "1) Satıcı köçürmə istəyir",
            Run = async () =>
            {
                var result = await transfers.SubmitOwnAsync(
                    seller.Stores, _scope.TenantId, seller.EmployeeId, seller.EmployeeId,
                    _storeId, toStore, "QA ssenarisi — rollararası ötürmə yoxlaması", null, ct)
                    .ConfigureAwait(false);
                return result.ToString() ?? "göndərildi";
            },
        }).ConfigureAwait(false);

        if (!sent)
        {
            _runner.Skip(hr.Label, area, "2) HR gələnlər qutusunda görür", "Sorğu göndərilmədi.");
            return;
        }

        await _runner.SwitchToAsync(hr, ct).ConfigureAwait(false);

        Guid? requestId = null;
        var seen = await _runner.RunAsync(new ScenarioStep
        {
            Role = hr.Label,
            Area = area,
            Name = "2) HR-ın gələnlər qutusunda GÖRÜNÜR",
            Run = async () =>
            {
                var inbox = await transfers.PendingInboxAsync(
                    hr.Stores, _scope.TenantId, hr.EmployeeId, null, ct).ConfigureAwait(false);

                var mine = inbox.Where(r => r.EmployeeId == seller.EmployeeId).ToList();
                if (mine.Count == 0)
                    throw new InvalidOperationException(
                        $"köçürmə sorğusu HR qutusuna DÜŞMƏDİ — qutuda {inbox.Count} sətir var");

                requestId = mine[^1].Id;
                return $"qutuda {inbox.Count} sətir, satıcınınkı TAPILDI";
            },
        }).ConfigureAwait(false);

        if (!seen || requestId is null) return;
        var approveId = requestId.Value;

        await _runner.RunAsync(new ScenarioStep
        {
            Role = hr.Label,
            Area = area,
            Name = "3) HR təsdiqləyir",
            Run = async () =>
            {
                var result = await transfers.ApproveAsync(
                    hr.Stores, _scope.TenantId, approveId, hr.EmployeeId, ct).ConfigureAwait(false);
                return result.ToString() ?? "təsdiqləndi";
            },
        }).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  3. TƏHVİL QEYDİ: satıcı yazır → mağaza meneceri oxuyur
    // ─────────────────────────────────────────────────────────────────────────

    private async Task HandoffNoteLoopAsync(
        ScenarioRunner.Actor seller, ScenarioRunner.Actor manager, CancellationToken ct)
    {
        const string area = "Ötürmə: təhvil qeydi";
        var handoff = Use<ShiftHandoffUseCase>();
        var marker = "QA-" + DateTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);

        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);

        var written = await _runner.RunAsync(new ScenarioStep
        {
            Role = seller.Label,
            Area = area,
            Name = "1) Satıcı təhvil qeydi yazır",
            Run = async () =>
            {
                var note = await handoff.LeaveNoteAsync(
                    seller.Stores, _scope.TenantId, _storeId, seller.EmployeeId,
                    $"Növbə təhvili yoxlaması {marker}", ct).ConfigureAwait(false);
                return note.ToString() ?? marker;
            },
        }).ConfigureAwait(false);

        if (!written)
        {
            _runner.Skip(manager.Label, area, "2) Menecer qeydi görür", "Qeyd yazıla bilmədi.");
            return;
        }

        await _runner.SwitchToAsync(manager, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = manager.Label,
            Area = area,
            Name = "2) Mağaza meneceri həmin qeydi GÖRÜR",
            Run = async () =>
            {
                // Menecerin ekranı məhz bu portu oxuyur: ÖZ növbəsi üçün gözləyən
                // qeydlər. Satıcının yazdığı qeyd burada görünməlidir.
                var notes = await handoff.PendingForEmployeeAsync(
                    _scope, _storeId, manager.EmployeeId, ct).ConfigureAwait(false);

                var found = notes.Any(n => n.Note.Contains(marker, StringComparison.Ordinal));
                if (!found)
                    throw new InvalidOperationException(
                        $"qeyd menecerin siyahısına DÜŞMƏDİ — siyahıda {notes.Count} sətir var");

                return $"siyahıda {notes.Count} qeyd, satıcınınkı TAPILDI";
            },
        }).ConfigureAwait(false);
    }
}
