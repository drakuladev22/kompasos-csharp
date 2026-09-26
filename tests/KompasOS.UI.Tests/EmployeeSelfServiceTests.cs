using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.Kiosk;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-17 — işçi ana ekranının SELF-SERVICE əməliyyatları.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> ekran səkkiz kartın MƏLUMATINI göstərirdi, lakin cəmi İKİ
/// əmri vardı (fasilə, çıxış). Python <c>EmployeeHomeScreen</c> isə 13 siqnal yayır. Yəni
/// işçi açıq növbəni GÖRÜRDÜ, amma götürə bilmirdi; məzuniyyət balansını görürdü, amma
/// sorğu verə bilmirdi. Satıcı kiosk lockdown-dadır (yan menyu yoxdur) — bu əməliyyatlar
/// məhz bu ekrandan əlçatan olmalıdır, başqa yol yoxdur.
/// </para>
/// </summary>
public class EmployeeSelfServiceTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid StoreId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid EmployeeId = Guid.Parse("33333333-3333-3333-3333-333333333333");

#pragma warning disable CS0618 // test scope-u
    // Satıcı konteksti — xal detalı testləri kartın görünən halını sınayır (xal yalnız
    // satış edənlərdədir, bax `PointsCardIsOnlyForSellersTests`).
    private static KioskHomeContext Context =>
        new(TenantScope.ForTests(TenantId), EmployeeId, StoreId, EarnsSalesPoints: true);
#pragma warning restore CS0618

    // ─────────────── konfiqurasiya olunmamış hallar ───────────────

    /// <summary>
    /// Körpü yoxdursa düymə SÜKUTLA heç nə etməməlidir — istifadəçi səbəbi görməlidir.
    /// (K-15 dərsi: heç nə etməyən düymə ən pis haldır.)
    /// </summary>
    [Fact]
    public async Task Without_the_action_bridge_the_user_is_told_why()
    {
        var vm = new EmployeeHomeViewModel { Context = Context, Actions = null };

        await vm.RequestAnnualLeaveCommand.ExecuteAsync(null);

        Assert.Contains("konfiqurasiya olunmayıb", vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>
    /// Filial olmadan FİLİAL TƏLƏB EDƏN əməliyyat aparıla bilməz (açıq növbə, fasilə, köçürmə).
    ///
    /// <para>
    /// Mətn 2026-09-22-də dəyişdi: əvvəl «Terminal mağazaya bağlanmayıb» yazılırdı və bu,
    /// «Mənim günüm»də YANLIŞ ünvan idi — orada terminal yoxdur, istifadəçinin hesabı
    /// filiala bağlı deyil (CEO, HR, Admin belədir).
    /// </para>
    /// </summary>
    [Fact]
    public async Task Without_a_store_the_operation_is_refused()
    {
#pragma warning disable CS0618
        // Körpü MÖVCUDDUR — yoxlanılan məhz mağaza qapısıdır, körpü qapısı yox.
        var vm = new EmployeeHomeViewModel
        {
            Context = new KioskHomeContext(TenantScope.ForTests(TenantId), EmployeeId, StoreId: null),
            Actions = new RecordingActions(),
        };
#pragma warning restore CS0618

        await vm.ClaimOpenShiftCommand.ExecuteAsync(new OpenShift(Guid.NewGuid(), "01.01", "—"));

        Assert.Contains("Filial təyin edilməyib", vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>
    /// MƏZUNİYYƏT İSTİSNADIR — filialsız işçi də istəyə bilər.
    ///
    /// <para>
    /// CEO, HR və Admin heç bir filiala bağlı deyil, lakin onların da məzuniyyəti var.
    /// Sahibin qərarı (2026-09-22): <b>«məzuniyyəti HR təsdiqləməlidir»</b> — yəni sorğu
    /// verilə bilməlidir, qərar onsuz da HR-dadır. Əvvəl bu yol ümumi filial qapısına
    /// dəyirdi və həmin rollar məzuniyyət sorğusu verə bilmirdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Annual_leave_is_allowed_without_a_store()
    {
        var actions = new RecordingActions();
#pragma warning disable CS0618
        var vm = new EmployeeHomeViewModel
        {
            Context = new KioskHomeContext(TenantScope.ForTests(TenantId), EmployeeId, StoreId: null),
            Actions = actions,
        };
#pragma warning restore CS0618

        await vm.RequestAnnualLeaveCommand.ExecuteAsync(null);

        Assert.DoesNotContain("Filial təyin edilməyib", vm.ActionStatus ?? string.Empty, StringComparison.Ordinal);
    }

    // ─────────────── ləğv etmə ───────────────

    /// <summary>
    /// İstifadəçi dialoqu ləğv etsə HEÇ NƏ baş verməməlidir — nə çağırış, nə status
    /// dəyişikliyi. «Ləğv etdim, amma nəsə oldu» ən çaşdırıcı haldır.
    /// </summary>
    [Fact]
    public async Task Cancelling_the_dialog_performs_no_action()
    {
        var vm = NewVm(out _);
        vm.DateRangePrompt = () => null;

        await vm.RequestAnnualLeaveCommand.ExecuteAsync(null);

        Assert.Equal("", vm.ActionStatus);
    }

    [Fact]
    public async Task Cancelling_the_release_reason_performs_no_action()
    {
        var vm = NewVm(out _);
        vm.TextPrompt = (_, _, _) => null;

        await vm.ReleaseOpenShiftCommand.ExecuteAsync(new OpenShift(Guid.NewGuid(), "01.01", "—"));

        Assert.Equal("", vm.ActionStatus);
    }

    // ─────────────── null sətir ───────────────

    /// <summary>Sətir null olarsa (boş siyahıda klik) çökmə OLMAMALIDIR.</summary>
    [Fact]
    public async Task A_null_row_does_not_crash()
    {
        var vm = NewVm(out _);

        await vm.ClaimOpenShiftCommand.ExecuteAsync(null);
        await vm.SubmitTaskEvidenceCommand.ExecuteAsync(null);

        Assert.Equal("", vm.ActionStatus);
    }

    // ─────────────── xəta idarəetməsi ───────────────

    /// <summary>
    /// Use case istisna atsa ekran ÇÖKMƏMƏLİDİR — bu, kiosk terminalıdır və tutulmamış
    /// istisna prosesi öldürərdi (K-10/K-11 ilə eyni dərs).
    /// </summary>
    [Fact]
    public async Task An_exception_is_shown_not_thrown()
    {
        var vm2 = NewVm(out _);
        vm2.DateRangePrompt = () => throw new InvalidOperationException("dialoq sındı");

        var ex = await Record.ExceptionAsync(() => vm2.RequestAnnualLeaveCommand.ExecuteAsync(null));

        Assert.Null(ex);
        Assert.Contains("dialoq sındı", vm2.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>Əməliyyat gedərkən ikinci klik qəbul olunmamalıdır.</summary>
    [Fact]
    public async Task A_second_click_while_busy_is_ignored()
    {
        var vm = NewVm(out var actions);

        // Qapı ASİNXRON hissədədir. Dialoqda `Wait()` etmək testin ÖZÜNÜ deadlock edirdi:
        // dialoq sinxrondur (modal pəncərə), ona görə birinci çağırış çağıran thread-i
        // bloklayır və ikinci klik heç vaxt baş vermir.
        actions.Gate = new TaskCompletionSource();

        var first = vm.RequestAnnualLeaveCommand.ExecuteAsync(null);
        await vm.RequestAnnualLeaveCommand.ExecuteAsync(null); // busy ikən — atılmalıdır
        actions.Gate.SetResult();
        await first;

        Assert.Single(actions.Calls);
    }

    // ─────────────── yenidən yükləmə ───────────────

    /// <summary>
    /// Uğurlu əməliyyatdan sonra kartlar TƏZƏLƏNMƏLİDİR — işçi «götürdüm» deyib köhnə
    /// siyahıya baxmamalıdır.
    /// </summary>
    [Fact]
    public async Task A_successful_action_reloads_the_cards()
    {
        var vm = NewVm(out _);
        var reloads = 0;
        vm.ReloadRequested = () => { reloads++; return Task.CompletedTask; };
        vm.DateRangePrompt = () => (new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 3));

        await vm.RequestAnnualLeaveCommand.ExecuteAsync(null);

        Assert.Equal(1, reloads);
    }

    /// <summary>Ləğv edilmiş əməliyyat yenidən yükləmə TETİKLƏMƏMƏLİDİR.</summary>
    [Fact]
    public async Task A_cancelled_action_does_not_reload()
    {
        var vm = NewVm(out _);
        var reloads = 0;
        vm.ReloadRequested = () => { reloads++; return Task.CompletedTask; };
        vm.DateRangePrompt = () => null;

        await vm.RequestAnnualLeaveCommand.ExecuteAsync(null);

        Assert.Equal(0, reloads);
    }

    // ─────────────── sətir kimliyi ───────────────

    /// <summary>
    /// Sətirlərdə <c>Id</c> OLMALIDIR. Əvvəl onlar yalnız göstərmə mətni daşıyırdı və
    /// məhz buna görə heç bir əməliyyat onlara bağlana bilmirdi.
    /// </summary>
    [Fact]
    public void Rows_carry_an_identifier()
    {
        var shiftId = Guid.NewGuid();
        var taskId = Guid.NewGuid();

        Assert.Equal(shiftId, new OpenShift(shiftId, "01.01.2026", "—").Id);
        Assert.Equal(taskId, new TaskRow(taskId, "Vitrin", "Bu gün", false).Id);
    }

    // ─────────────── köçürmə sorğusunun geri götürülməsi ───────────────

    /// <summary>
    /// Yalnız HƏLƏ QƏRAR VERİLMƏMİŞ sorğu geri götürülə bilər — kart ID-siz olanda düymə
    /// görünmür və əmr heç nə etmir.
    /// </summary>
    [Fact]
    public async Task Without_an_open_request_the_withdrawal_does_nothing()
    {
        var vm = NewVm(out var actions);
        vm.TransferRequestId = null;

        await vm.WithdrawTransferRequestCommand.ExecuteAsync(null);

        Assert.False(vm.HasOpenTransferRequest);
        Assert.Empty(actions.Calls);
    }

    [Fact]
    public async Task An_open_request_can_be_withdrawn_with_a_reason()
    {
        var vm = NewVm(out var actions);
        var requestId = Guid.NewGuid();
        vm.TransferRequestId = requestId;

        await vm.WithdrawTransferRequestCommand.ExecuteAsync(null);

        Assert.True(vm.HasOpenTransferRequest);
        Assert.Contains(actions.Calls, c => c.StartsWith($"withdraw:{requestId}", StringComparison.Ordinal));
        Assert.Contains("geri götürüldü", vm.ActionStatus, StringComparison.Ordinal);
    }

    // ─────────────── növbə təhvili qeydləri (K-17 qalığı) ───────────────

    /// <summary>
    /// Təhvil sətri ID daşımalıdır — əvvəl YALNIZ <c>TimeLabel</c>/<c>Text</c> vardı və məhz
    /// buna görə «Qəbul edirəm» əmri konkret qeydə bağlana bilmirdi.
    /// </summary>
    [Fact]
    public void Handoff_row_carries_an_identifier()
    {
        var noteId = Guid.NewGuid();

        Assert.Equal(noteId, new HandoffNote(noteId, "14.08 · 18:00", "Kassa qeydi").Id);
    }

    /// <summary>Qəbul KONKRET sətrə gedir (toplu qəbul yoxdur).</summary>
    [Fact]
    public async Task Acknowledging_a_note_targets_that_exact_row()
    {
        var vm = NewVm(out var actions);
        var noteId = Guid.NewGuid();
        vm.HandoffNotes.Add(new HandoffNote(Guid.NewGuid(), "14.08 · 17:00", "Başqa qeyd"));
        var target = new HandoffNote(noteId, "14.08 · 18:00", "Kassada 20 ₼ artıqlıq");
        vm.HandoffNotes.Add(target);

        await vm.AcknowledgeHandoffNoteCommand.ExecuteAsync(target);

        Assert.Equal($"handoff_ack:{noteId}", Assert.Single(actions.Calls));
        Assert.Contains("qəbul etdiniz", vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>Boş siyahıda klik (null sətir) çökmə YARATMIR və heç nə göndərmir.</summary>
    [Fact]
    public async Task A_null_handoff_row_does_nothing()
    {
        var vm = NewVm(out var actions);

        await vm.AcknowledgeHandoffNoteCommand.ExecuteAsync(null);

        Assert.Empty(actions.Calls);
        Assert.Equal("", vm.ActionStatus);
    }

    [Fact]
    public async Task Leaving_a_handoff_note_sends_the_text()
    {
        var vm = NewVm(out var actions);
        vm.TextPrompt = (_, _, _) => "Anbarda 3 karton yerini dəyiş";

        await vm.LeaveHandoffNoteCommand.ExecuteAsync(null);

        Assert.Equal("handoff_note:Anbarda 3 karton yerini dəyiş", Assert.Single(actions.Calls));
        Assert.Contains("növbəti işçiyə göstəriləcək", vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>Dialoq ləğv edilsə HEÇ NƏ göndərilmir — kiosk paylaşılan cihazdır və yarımçıq
    /// mətn başqasının adından yazılmamalıdır.</summary>
    [Fact]
    public async Task Cancelling_the_handoff_note_dialog_sends_nothing()
    {
        var vm = NewVm(out var actions);
        vm.TextPrompt = (_, _, _) => null;

        await vm.LeaveHandoffNoteCommand.ExecuteAsync(null);

        Assert.Empty(actions.Calls);
        Assert.Equal("", vm.ActionStatus);
    }

    /// <summary>Körpü yoxdursa təhvil düymələri də SÜKUTLA heç nə etməməlidir (K-15 dərsi).</summary>
    [Fact]
    public async Task Without_the_bridge_the_handoff_buttons_explain_themselves()
    {
        var vm = new EmployeeHomeViewModel { Context = Context, Actions = null };

        await vm.LeaveHandoffNoteCommand.ExecuteAsync(null);

        Assert.Contains("konfiqurasiya olunmayıb", vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>Səbəb ləğv edilsə sorğu TOXUNULMAMIŞ qalır.</summary>
    [Fact]
    public async Task Cancelling_the_withdrawal_reason_leaves_the_request_alone()
    {
        var vm = NewVm(out var actions);
        vm.TransferRequestId = Guid.NewGuid();
        vm.TextPrompt = (_, _, _) => null;

        await vm.WithdrawTransferRequestCommand.ExecuteAsync(null);

        Assert.Empty(actions.Calls);
        Assert.Equal("", vm.ActionStatus);
    }

    // ─────────────── köçürmə sorğusu (yeni) ───────────────

    /// <summary>
    /// Açıq sorğu varkən ikincisi YARADILMAMALIDIR — istifadəçini dialoqdan keçirib sonra
    /// rədd etmək əvəzinə səbəb DƏRHAL deyilir.
    /// </summary>
    [Fact]
    public async Task A_second_transfer_request_is_refused_before_any_dialog()
    {
        var vm = NewVm(out var actions);
        vm.TransferRequestId = Guid.NewGuid();

        await vm.RequestTransferCommand.ExecuteAsync(null);

        Assert.Empty(actions.Calls);
        Assert.Contains("əvvəlcə onu geri götürün", vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>Başqa filial yoxdursa istifadəçi səbəbi görür, boş dialoq açılmır.</summary>
    [Fact]
    public async Task With_no_other_branch_the_user_is_told_why()
    {
        var vm = NewVm(out var actions);
        actions.NoDestinations = true;

        await vm.RequestTransferCommand.ExecuteAsync(null);

        Assert.Contains("başqa aktiv filial tapılmadı", vm.ActionStatus, StringComparison.Ordinal);
        Assert.DoesNotContain(actions.Calls, c => c.StartsWith("transfer:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_transfer_request_carries_the_chosen_branch_and_reason()
    {
        var vm = NewVm(out var actions);
        var target = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        vm.ChoicePrompt = (_, _, _) => target;

        await vm.RequestTransferCommand.ExecuteAsync(null);

        Assert.Contains(actions.Calls, c => c.StartsWith($"transfer:{target}:", StringComparison.Ordinal));
        Assert.Contains("HR baxışını gözləyir", vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>Filial seçimi ləğv edilsə səbəb SORUŞULMUR və sorğu getmir.</summary>
    [Fact]
    public async Task Cancelling_the_branch_choice_stops_the_flow()
    {
        var vm = NewVm(out var actions);
        vm.ChoicePrompt = (_, _, _) => null;

        await vm.RequestTransferCommand.ExecuteAsync(null);

        Assert.DoesNotContain(actions.Calls, c => c.StartsWith("transfer:", StringComparison.Ordinal));
        Assert.Equal("", vm.ActionStatus);
    }

    // ─────────────── xal detalı (yeni) ───────────────

    [Fact]
    public async Task The_points_detail_opens_and_closes()
    {
        var vm = NewVm(out var actions);
        actions.PointsRows = new[]
        {
            new PointsDetailRow("01.05.2026", "+12", "Satış əməliyyatı", "Qüvvədə"),
        };

        await vm.TogglePointsDetailCommand.ExecuteAsync(null);
        Assert.True(vm.IsPointsDetailOpen);
        Assert.True(vm.HasPointsDetail);
        Assert.Single(vm.PointsDetail);

        await vm.TogglePointsDetailCommand.ExecuteAsync(null);
        Assert.False(vm.IsPointsDetailOpen);
        Assert.Empty(vm.PointsDetail);
    }

    /// <summary>
    /// Boş dövr SÜKUTLA qalmamalıdır: işçi düyməni basıb heç nə görməsə, ekranın sınıq
    /// olduğunu düşünər.
    /// </summary>
    [Fact]
    public async Task An_empty_points_period_is_explained()
    {
        var vm = NewVm(out var actions);
        actions.PointsRows = Array.Empty<PointsDetailRow>();

        await vm.TogglePointsDetailCommand.ExecuteAsync(null);

        Assert.Contains("xal hərəkəti yoxdur", vm.ActionStatus, StringComparison.Ordinal);
        Assert.False(vm.HasPointsDetail);
    }

    // ─────────────── profil şəkli (yeni) ───────────────

    /// <summary>
    /// Python-un kiosk yolu da yükləmə ETMİR — səbəbi açıq deyir. Saxta axın qurmaq
    /// istifadəçini yanıldardı.
    /// </summary>
    [Fact]
    public void The_photo_button_explains_that_upload_is_not_configured()
    {
        var vm = NewVm(out var actions);

        vm.ChangePhotoCommand.Execute(null);

        Assert.Contains("yükləmə hələ konfiqurasiya edilməyib", vm.ActionStatus, StringComparison.Ordinal);
        Assert.Empty(actions.Calls);
    }

    // ─────────────── qoşqular ───────────────

    private static EmployeeHomeViewModel NewVm(out RecordingActions actions)
    {
        var recorded = new RecordingActions();
        actions = recorded;

        var vm = new EmployeeHomeViewModel
        {
            Context = Context,
            Actions = recorded,
            DateRangePrompt = () => (new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 3)),
            TextPrompt = (_, _, _) => "kifayət qədər uzun səbəb",
        };
        return vm;
    }

    /// <summary>
    /// Portu qeydə alan saxta implementasiya. Use case-lərin ÖZ davranışı Core
    /// testlərindədir; burada ViewModel-in qabığı yoxlanılır.
    /// </summary>
    private sealed class RecordingActions : IEmployeeSelfServiceActions
    {
        public List<string> Calls { get; } = new();

        /// <summary>Qurulubsa əməliyyat burada gözləyir — busy qorumasını sınamaq üçün.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public async Task<string> RequestAnnualLeaveAsync(
            TenantScope tenant, Guid storeId, Guid employeeId,
            DateOnly start, DateOnly end, System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"leave:{start:yyyy-MM-dd}..{end:yyyy-MM-dd}");
            if (Gate is not null) await Gate.Task;
            return "Məzuniyyət sorğusu göndərildi — HR təsdiqini gözləyir.";
        }

        public Task<string> ClaimOpenShiftAsync(
            TenantScope tenant, Guid storeId, Guid postingId, Guid employeeId,
            System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"claim:{postingId}");
            return Task.FromResult("Növbə sizin adınıza götürüldü.");
        }

        public Task<string> ReleaseOpenShiftAsync(
            TenantScope tenant, Guid storeId, Guid postingId, Guid employeeId, string reason,
            System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"release:{postingId}:{reason}");
            return Task.FromResult("Növbə buraxıldı — yenidən açıq siyahıya düşdü.");
        }

        public Task<string> SubmitTaskEvidenceAsync(
            TenantScope tenant, Guid storeId, Guid taskId, Guid employeeId, string evidence,
            System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"evidence:{taskId}:{evidence}");
            return Task.FromResult("Sübut göndərildi — menecerin təsdiqini gözləyir.");
        }

        public Task<string> WithdrawTransferAsync(
            TenantScope tenant, Guid storeId, Guid requestId, Guid employeeId, string reason,
            System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"withdraw:{requestId}:{reason}");
            return Task.FromResult("Köçürmə sorğusu geri götürüldü.");
        }

        // ─── Köçürmə/xal metodları — porta PARALEL əlavə olunub; testləri ayrıca yazılacaq.
        //     Bu saxta sinif onları yalnız qeydə alır.
        public Task<IReadOnlyList<(Guid Id, string Name)>> ListTransferDestinationsAsync(
            TenantScope tenant, Guid currentStoreId, System.Threading.CancellationToken ct = default)
        {
            Calls.Add("destinations");
            if (NoDestinations)
                return Task.FromResult<IReadOnlyList<(Guid, string)>>(Array.Empty<(Guid, string)>());
            IReadOnlyList<(Guid, string)> rows = new List<(Guid, string)>
            {
                (Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "28 May filialı"),
                (Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), "Nizami filialı"),
            };
            return Task.FromResult(rows);
        }

        public Task<string> RequestTransferAsync(
            TenantScope tenant, Guid fromStoreId, Guid toStoreId, Guid employeeId, string reason,
            System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"transfer:{toStoreId}:{reason}");
            return Task.FromResult("Köçürmə sorğusu göndərildi — HR baxışını gözləyir.");
        }

        /// <summary>Xal detalı sətirləri — test halına görə dəyişdirilir.</summary>
        public IReadOnlyList<PointsDetailRow> PointsRows { get; set; } = Array.Empty<PointsDetailRow>();

        /// <summary>Boş filial siyahısı halını modelləşdirmək üçün.</summary>
        public bool NoDestinations { get; set; }

        public Task<IReadOnlyList<PointsDetailRow>> ListOwnPointsAsync(
            TenantScope tenant, Guid employeeId, System.Threading.CancellationToken ct = default)
        {
            Calls.Add("points");
            return Task.FromResult(PointsRows);
        }

        public Task<string> LeaveHandoffNoteAsync(
            TenantScope tenant, Guid storeId, Guid employeeId, string note,
            System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"handoff_note:{note}");
            return Task.FromResult("Təhvil qeydiniz növbəti işçiyə göstəriləcək.");
        }

        public Task<string> AcknowledgeHandoffNoteAsync(
            TenantScope tenant, Guid storeId, Guid noteId, Guid employeeId,
            System.Threading.CancellationToken ct = default)
        {
            Calls.Add($"handoff_ack:{noteId}");
            return Task.FromResult("Təhvili qəbul etdiniz.");
        }
    }
}
