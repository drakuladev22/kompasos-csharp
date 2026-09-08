using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Attendance;   // TimeTrustLevel
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
// Ad toqquşması: `KompasOS.Core.UseCases`-də DA `LeaveRequest` DTO-su var.
// Bu ekran AQREQATLA işləyir, DTO ilə yox — alias qəsdən qoyulub.
using LeaveRequestAggregate = KompasOS.Core.Domain.Leaves.LeaveRequest;
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Camera;

/// <summary>
/// SPEC bölmə 1/4 — KAMERA OPERATORUNUN TƏSDİQ NÖVBƏSİ (3 addımlı icazə axınının 3-cü addımı).
///
/// <para>
/// <b>NİYƏ BU EKRAN YARADILDI:</b> <see cref="LeaveVerificationUseCase"/> DI-da qeydiyyatlı idi,
/// lakin onun HEÇ BİR metodu UI-dan çağırılmırdı — <c>OpenLeaveAsync</c>, <c>ClaimReturnAsync</c>,
/// <c>VerifyReturnAsync</c> üçü də sıfır çağırışçı ilə qalmışdı. Nəticədə gecikmə cəriməsi
/// (<c>AUTO_DELAY</c>) real istifadəçi tərəfindən HEÇ VAXT yaradıla bilmirdi: domen məntiqi,
/// saqa kompensasiyası, dərəcə/tavan siyasəti, sahibkar payı və Excel ixracı hamısı hazır
/// idi, sadəcə onları işə salacaq ekran yox idi.
/// </para>
///
/// <para>
/// <b>ANTİ-FRAUD (M-3) — POZULMAMALIDIR:</b> cərimə operatorun KLİK anına görə deyil,
/// təsdiqlənmiş FAKTİKİ qayıdış vaxtına görə hesablanır. Bu ekran operatordan sərbəst vaxt
/// QƏBUL ETMİR — adi «Təsdiqlə» düyməsi heç bir vaxt ötürmür və domen
/// <see cref="LeaveRequestAggregate.ResolvedReturnTime"/>-ı özü seçir. Vaxt düzəlişi yalnız AYRI
/// override axını ilə mümkündür: səbəb məcburidir və 30 dəqiqədən böyük düzəliş cüt nəzarət
/// (dual-control) tələb edir.
/// </para>
///
/// <para>
/// <b>Növbədə İKİ status var:</b> 🟡 <see cref="LeaveStatus.PendingReturnVerification"/> və
/// ⚠️ <see cref="LeaveStatus.TimeoutEscalated"/>. Eskalasiya olunmuşları gizlətmək işçini
/// təsdiqlənməmiş icazə ilə əbədi asılı qoyardı — domen 45 dəqiqədən sonra da təsdiqə icazə verir.
/// </para>
///
/// <para>
/// <b>Qapı — <see cref="Permission.CanVerifyReturns"/>:</b> naviqasiya elementi və route bu
/// flag arxasındadır. Buradakı təkrar yoxlama <see cref="ICurrentActorContext.HasPermission"/>
/// ilədir (rol-defoltu YOX — fərdi grant/revoke yalnız orada nəzərə alınır).
/// </para>
/// </summary>
public partial class LeaveVerificationQueueViewModel : ObservableObject
{
    private readonly LeaveVerificationUseCase _leaves;
    private readonly ILeaveRequestRepository _repo;
    private readonly IEmployeeDirectory _employees;
    private readonly IServerClock _clock;
    private readonly PinAuthUseCase _pinAuth;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<LeaveVerificationQueueViewModel> _log;

    public ObservableCollection<LeaveQueueRowViewModel> Rows { get; } = new();

    /// <summary>
    /// K-16 — İKİNCİ TƏSDİQ GÖZLƏYƏN vaxt düzəlişləri (dual-control).
    /// <para>
    /// AYRI kolleksiyadır, <see cref="Rows"/>-un içində gizli sütun deyil: bu sətirlər
    /// FƏRQLİ səlahiyyət (<see cref="Permission.CanApproveDualControlOverride"/>) və FƏRQLİ
    /// aktor tələb edir — düzəlişi TƏTBİQ EDƏN operator onu təsdiqləyə bilməz.
    /// Eyni cədvəldə göstərmək operatoru «öz sətrimi təsdiqləyim» səhvinə itələyərdi.
    /// </para>
    /// </summary>
    public ObservableCollection<LeaveQueueRowViewModel> PendingOverrides { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Sonuncu təsdiqin nəticəsi — cərimə yaranıbsa məbləği ilə birlikdə.</summary>
    [ObservableProperty] private string? _lastOutcome;

    /// <summary>«Görmək = səlahiyyət» qapısı — fərdi grant/revoke daxil.</summary>
    public bool CanVerify => _actor.HasPermission(Permission.CanVerifyReturns);

    /// <summary>Vaxt düzəlişi AYRI səlahiyyət tələb edir — adi təsdiqdən fərqli qapı.</summary>
    public bool CanOverrideTime => _actor.HasPermission(Permission.CanOverrideReturnTime);

    /// <summary>
    /// K-16 — cüt nəzarət bölməsinin görünmə qapısı. Səlahiyyət SONUNCU sözü DEYİL: qərar
    /// təsdiqləyən İKİNCİ ŞƏXSİN flag-ı ilə verilir və onu use case yoxlayır. Bu xassə
    /// yalnız «bu ekranda belə bir bölmə göstərilsinmi?» sualına cavab verir — «görmək =
    /// səlahiyyət» qaydası (CLAUDE.md) üzrə flag yoxdursa bölmə render OLUNMUR.
    /// </summary>
    public bool CanSeeDualControlQueue => _actor.HasPermission(Permission.CanApproveDualControlOverride);

    /// <summary>Cüt nəzarət namizədləri — cari aktor İSTİSNA (özünü təsdiq qadağandır).</summary>
    private readonly Dictionary<Guid, string> _employeeNames = new();

    /// <summary>
    /// Test seam — prodda modal <see cref="DualControlWindow.Prompt"/> açır. WPF modalı
    /// pəncərəsiz mühitdə işləmir, ona görə YALNIZ dialoq nöqtəsi əvəzlənir; icazə, PIN
    /// doğrulaması və use case çağırışı əsl kodda qalır (naxış:
    /// <c>KioskShellViewModel.ShowPinPrompt</c>).
    /// </summary>
    internal Func<string, string, string, IReadOnlyList<(Guid Id, string Name)>, int,
        DualControlWindow.DualControlResult?> ShowDualControlPrompt { get; set; }
        = DualControlWindow.Prompt;

    public LeaveVerificationQueueViewModel(
        LeaveVerificationUseCase leaves,
        ILeaveRequestRepository repo,
        IEmployeeDirectory employees,
        IServerClock clock,
        PinAuthUseCase pinAuth,
        ICurrentActorContext actor,
        ILogger<LeaveVerificationQueueViewModel> log)
    {
        _leaves = leaves;
        _repo = repo;
        _employees = employees;
        _clock = clock;
        _pinAuth = pinAuth;
        _actor = actor;
        _log = log;
    }

    // ─────────────────────────── yükləmə ───────────────────────────

    public async Task LoadAsync()
    {
        // ─────────────────────────────────────────────────────────────────────
        // K-16 — İKİ AYRI AUDİTORİYA, İKİ AYRI FLAG.
        //
        // `can_verify_returns` KAMERA-ONLY flag-dır (yalnız Kamera Operatoru),
        // `can_approve_dual_control_override` isə HR_Admin flag-ıdır — anti-fraud
        // qaydasına görə eyni adamda TOPLANA BİLMİR. Əvvəl bu metod yalnız
        // `CanVerify`-a baxırdı; belə qalsaydı cüt nəzarət bölməsi məhz onu təsdiqləyə
        // biləcək YEGANƏ rol (HR_Admin) üçün ƏLÇATMAZ olardı — yəni K-16 düzəlişi
        // kağız üzərində qalardı.
        // ─────────────────────────────────────────────────────────────────────
        if (!CanVerify && !CanSeeDualControlQueue)
        {
            // Bura normalda çatılmır (route policy qapını bağlayır) — səlahiyyəti sonradan
            // geri alınmış açıq sessiya üçün fail-closed davranış.
            StatusMessage =
                "Bu ekran üçün «can_verify_returns» və ya «can_approve_dual_control_override» " +
                "səlahiyyəti tələb olunur — heç bir növbə göstərilmir.";
            Rows.Clear();
            PendingOverrides.Clear();
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Təsdiq növbəsi yüklənir…";
            Rows.Clear();
            PendingOverrides.Clear();

            var scope = _actor.CurrentScope;
            var storeScope = _actor.CurrentStoreScope;

            // Operatorun scope-una düşən mağazalar. `AllStores` halında `StoreIds` boşdur
            // və repozitoriya mağaza filtrini atır — bu, qəsdəndir: tenant üzrə bütün
            // növbəni görən rol (HR/CEO) filtrsiz oxumalıdır.
            var storeIds = storeScope.StoreIds.ToList();

            var pending = await _repo.ListAwaitingVerificationAsync(scope.TenantId, storeIds);
            var names = (await _employees.ListActiveAsync(scope))
                .ToDictionary(e => e.Id, e => e.FullName);

            _employeeNames.Clear();
            foreach (var kv in names) _employeeNames[kv.Key] = kv.Value;

            var (now, trust) = await _clock.NowAsync();

            foreach (var request in pending)
            {
                var name = names.TryGetValue(request.EmployeeId, out var n)
                    ? n
                    : request.EmployeeId.ToString();
                var row = new LeaveQueueRowViewModel(request, name, now);

                // Təsdiq növbəsi YALNIZ kamera flag-ı ilə doldurulur — «görmək = səlahiyyət».
                if (CanVerify) Rows.Add(row);

                // K-16: gözləyən düzəliş EYNİ sətirdir, lakin AYRI qərar və AYRI flag tələb
                // edir — ona görə ayrıca kolleksiyaya düşür. Kamera Operatoru üçün sətir hər
                // iki bölmədə görünür (növbədən çıxarmaq «bu işçi hara getdi?» sualı yaradardı),
                // HR_Admin üçün isə YALNIZ cüt nəzarət bölməsində.
                if (row.HasPendingOverride && CanSeeDualControlQueue)
                    PendingOverrides.Add(row);
            }

            var overrideNote = PendingOverrides.Count > 0
                ? $" ⏳ {PendingOverrides.Count} vaxt düzəlişi ikinci təsdiq gözləyir."
                : string.Empty;

            var clockNote = trust == TimeTrustLevel.ServerVerified
                ? string.Empty
                : " ⚠️ Server saatı təsdiqlənməyib — gecikmə dəqiqələri təxminidir.";

            StatusMessage = !CanVerify
                ? (PendingOverrides.Count == 0
                    ? "İkinci təsdiq gözləyən vaxt düzəlişi yoxdur."
                    : $"{PendingOverrides.Count} vaxt düzəlişi ikinci təsdiqinizi gözləyir." + clockNote)
                : Rows.Count == 0
                    ? "Təsdiq gözləyən qayıdış yoxdur." + overrideNote
                    : $"{Rows.Count} işçi qayıdış təsdiqi gözləyir." + clockNote + overrideNote;
        }
        catch (NotSupportedException ex)
        {
            // Port adapteri təsdiq növbəsini dəstəkləmir — bu, BOŞ SİYAHI kimi göstərilə
            // BİLMƏZ: operator növbəni səhvən boş sanardı və işçi təsdiqsiz qalardı.
            _log.LogError(ex, "Təsdiq növbəsi adapteri dəstəklənmir");
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Təsdiq növbəsi yüklənmədi");
            StatusMessage = "Növbə yüklənmədi — log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    // ─────────────────────────── təsdiq ───────────────────────────

    /// <summary>
    /// Adi təsdiq — vaxt ÖTÜRÜLMÜR. Domen faktiki qayıdış vaxtını özü seçir
    /// (<see cref="LeaveRequestAggregate.ResolvedReturnTime"/>), yəni operator məbləği dolayısı ilə
    /// də olsa dəyişə bilmir (M-3 anti-fraud).
    /// </summary>
    [RelayCommand]
    private async Task VerifyAsync(LeaveQueueRowViewModel? row)
    {
        if (row is null || !CanVerify) return;

        try
        {
            IsBusy = true;
            var result = await _leaves.VerifyReturnAsync(
                _actor.CurrentStoreScope,
                leaveStoreId: row.StoreId,
                tenantId: _actor.CurrentScope.TenantId,
                leaveRequestId: row.Id,
                operatorId: _actor.ActorId);

            LastOutcome = DescribeOutcome(row, result);
            if (result.Outcome == LeaveVerificationOutcome.Ok) await LoadAsync();
            else StatusMessage = LastOutcome;
        }
        catch (Exception ex) { Fail("Qayıdış təsdiqi", ex); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// VAXT DÜZƏLİŞİ — ayrı axın, ayrı səlahiyyət, MƏCBURİ səbəb.
    /// <para>
    /// 30 dəqiqədən böyük düzəliş cüt nəzarət tələb edir: domen istisna atır və mətn
    /// istifadəçiyə nə etməli olduğunu deyir. Həmin mətn OLDUĞU KİMİ göstərilir —
    /// generik «xəta» ilə əvəz edilsə operator nə edəcəyini bilməzdi.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task OverrideTimeAsync(LeaveQueueRowViewModel? row)
    {
        if (row is null || !CanOverrideTime) return;

        var raw = ReasonInputWindow.Prompt(
            "Qayıdış vaxtını düzəlt",
            $"«{row.EmployeeName}» üçün FAKTİKİ qayıdış vaxtını daxil edin (HH:mm).\n\n" +
            "Bu düzəliş auditə yazılır. 30 dəqiqədən böyük fərq cüt nəzarət (ikinci " +
            "təsdiqləyici) tələb edir.",
            minLength: 4,
            hint: "Vaxt (HH:mm)",
            multiline: false);
        if (raw is null) return;

        if (!TryParseTimeToday(raw, row.RequestedTime, out var explicitTime))
        {
            StatusMessage = "Vaxt formatı düzgün deyil — HH:mm gözlənilir (məs. 14:35).";
            return;
        }

        var reason = ReasonInputWindow.Prompt(
            "Düzəliş səbəbi",
            "Vaxt düzəlişinin səbəbi (auditə yazılır, minimum 10 simvol):",
            minLength: 10);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var result = await _leaves.ApplyOverrideAsync(
                _actor.CurrentStoreScope,
                tenantId: _actor.CurrentScope.TenantId,
                leaveRequestId: row.Id,
                operatorId: _actor.ActorId,
                overriddenTime: explicitTime,
                reason: reason);

            LastOutcome = DescribeOutcome(row, result);
            if (result.Outcome == LeaveVerificationOutcome.Ok) await LoadAsync();
            else StatusMessage = LastOutcome;
        }
        catch (Exception ex) { Fail("Vaxt düzəlişi", ex); }
        finally { IsBusy = false; }
    }

    // ══════════════════ K-16 — CÜT NƏZARƏT (dual-control) ikinci təsdiqi ══════════════════
    //
    // NİYƏ BU BÖLMƏ YARANDI: `LeaveVerificationUseCase.ApproveOverrideAsync` /
    // `RejectOverrideAsync` layihədə SIFIR çağıranlı idi. Nəticə: operator 30 dəqiqədən
    // böyük vaxt düzəlişi tətbiq edəndə `ManualOverride.IsEffective` `false` qalırdı
    // (fail-closed, düzgün), LAKİN onu təsdiqləyəcək ekran YOX İDİ — yəni düzəliş ƏBƏDİ
    // gözləmədə qalır, işçinin icazəsi bağlanmır və `RequireNoPendingOverride` operatorun
    // ikinci cəhdini də bloklayırdı. Bu, çıxışsız kilid idi.
    //
    // İkinci şəxsin kimliyi + ONUN PIN-i + səbəb `DualControlWindow`-dan gəlir (eyni
    // müqavilə tabelin geri açılmasında da işlənir). Səlahiyyət yoxlaması BURADA DEYİL,
    // use case-dədir: ekranı yan keçən çağırış da eyni qapıdan keçir.

    /// <summary>
    /// Vaxt düzəlişini İKİNCİ şəxs təsdiqləyir. Təsdiqdən sonra
    /// <see cref="ManualOverride.IsEffective"/> <c>true</c> olur və cərimə həmin vaxta görə
    /// hesablanır.
    /// </summary>
    [RelayCommand]
    private async Task ApproveOverrideAsync(LeaveQueueRowViewModel? row)
        => await DecideOverrideAsync(row, approve: true);

    /// <summary>
    /// Vaxt düzəlişi RƏDD edilir — orijinal vaxt qüvvədə qalır. Rədd edilmiş düzəliş
    /// SİLİNMİR (audit üçün qalır), lakin operator artıq YENİ düzəliş tətbiq edə bilir.
    /// </summary>
    [RelayCommand]
    private async Task RejectOverrideAsync(LeaveQueueRowViewModel? row)
        => await DecideOverrideAsync(row, approve: false);

    private async Task DecideOverrideAsync(LeaveQueueRowViewModel? row, bool approve)
    {
        if (row is null || !CanSeeDualControlQueue) return;
        if (!row.HasPendingOverride)
        {
            StatusMessage = "Bu sətirdə ikinci təsdiq gözləyən vaxt düzəlişi yoxdur — siyahını yeniləyin.";
            return;
        }

        // Namizədlərdən İKİ nəfər çıxarılır:
        //   • düzəlişi TƏTBİQ EDƏN operator — domen onun öz sətrini təsdiqləməsini onsuz da
        //     qadağan edir (`ManualOverride.Approve`), lakin onu siyahıda GÖSTƏRMƏK
        //     istifadəçini işləməyəcək seçimə aparardı;
        //   • ekranı açan aktorun özü DEYİL — o, ikinci şəxs OLA BİLƏR (məsələn operator A
        //     düzəliş etdi, operator B ekranı açıb təsdiqləyir).
        var candidates = _employeeNames
            .Where(kv => kv.Key != row.OverrideOperatorId)
            .OrderBy(kv => kv.Value, StringComparer.CurrentCulture)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();

        if (candidates.Count == 0)
        {
            StatusMessage =
                "Təsdiqləyə biləcək ikinci şəxs tapılmadı — düzəlişi tətbiq edən operatordan " +
                "başqa aktiv işçi yoxdur.";
            return;
        }

        var title = approve ? "Vaxt düzəlişini təsdiqlə" : "Vaxt düzəlişini rədd et";
        var prompt = ShowDualControlPrompt(
            title,
            $"«{row.EmployeeName}» üçün qayıdış vaxtı {row.OverrideTargetText} olaraq düzəldilib " +
            $"(fərq {row.OverrideDeltaText}).\n\nOperatorun səbəbi: {row.OverrideReason}\n\n" +
            "Bu qərar dəyişməz audit jurnalına yazılır. Düzəlişi tətbiq edən operator onu " +
            "özü təsdiqləyə bilməz.",
            approve ? "Təsdiq səbəbi" : "Rədd səbəbi",
            candidates,
            ManualOverride.MinReasonLength);
        if (prompt is null) return;

        try
        {
            IsBusy = true;

            // PIN ikinci şəxsin FİZİKİ OLARAQ klaviaturanın önündə olduğunu sübut edir —
            // siyahıdan ad seçmək bunu sübut etmir.
            // Y-04: scope AÇIQ ötürülür. Əvvəl bu axının HƏR DB oxu/yazısı və hər audit
            // sətri sabit `TenantScope.Root` ilə gedirdi — tenant filtri sönür, RLS bypass
            // olunur və `audit_logs.tenant_id` NULL düşürdü. Terminal A başqa şirkətin
            // işçisinin PIN hash-ini oxuya bilirdi.
            var auth = await _pinAuth.AuthenticateAsync(
                _actor.CurrentScope, prompt.ApproverId, prompt.Pin, null);
            if (auth.Outcome != AuthOutcome.Success)
            {
                StatusMessage = DescribeAuthFailure(auth);
                return;
            }

            var result = approve
                ? await _leaves.ApproveOverrideAsync(
                    _actor.CurrentStoreScope,
                    tenantId: _actor.CurrentScope.TenantId,
                    leaveRequestId: row.Id,
                    approverId: prompt.ApproverId)
                : await _leaves.RejectOverrideAsync(
                    _actor.CurrentStoreScope,
                    tenantId: _actor.CurrentScope.TenantId,
                    leaveRequestId: row.Id,
                    approverId: prompt.ApproverId,
                    reason: prompt.Reason);

            LastOutcome = DescribeOverrideOutcome(row, result, approve);
            if (result.Outcome == LeaveVerificationOutcome.Ok) await LoadAsync();
            StatusMessage = LastOutcome;
        }
        catch (Exception ex) { Fail(approve ? "Düzəlişin təsdiqi" : "Düzəlişin rəddi", ex); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// HƏR auth halı üçün AYRI mətn — «PIN yanlışdır» hər şeyi örtsəydi, bloklanmış hesab
    /// ilə səhv yığılmış rəqəm ayırd edilə bilməzdi və ikinci şəxs təkrar-təkrar cəhd edərdi.
    /// </summary>
    private static string DescribeAuthFailure(AuthAttemptResult auth) => auth.Outcome switch
    {
        AuthOutcome.LockedOut =>
            $"Təsdiqləyənin hesabı bloklanıb ({auth.LockoutRemaining?.TotalMinutes:F0} dəq) — təsdiq alınmadı.",
        AuthOutcome.Deactivated => "Təsdiqləyən işçi aktiv deyil — təsdiq alınmadı.",
        AuthOutcome.TotpRequired or AuthOutcome.TotpInvalid =>
            "Təsdiqləyən üçün əlavə doğrulama tələb olunur — bu ekrandan mümkün deyil.",
        _ => "PIN yanlışdır — təsdiq alınmadı. Vaxt düzəlişi olduğu kimi qaldı.",
    };

    private static string DescribeOverrideOutcome(
        LeaveQueueRowViewModel row, LeaveVerifyResult result, bool approve) => result.Outcome switch
    {
        LeaveVerificationOutcome.Ok when approve =>
            $"«{row.EmployeeName}» üçün vaxt düzəlişi təsdiqləndi — {row.OverrideTargetText} " +
            "artıq qüvvədədir və gecikmə həmin vaxta görə hesablanacaq.",

        LeaveVerificationOutcome.Ok =>
            $"«{row.EmployeeName}» üçün vaxt düzəlişi rədd edildi — orijinal vaxt qüvvədə qaldı. " +
            "Operator lazım gələrsə yeni düzəliş tətbiq edə bilər.",

        LeaveVerificationOutcome.PermissionDenied =>
            "Seçilmiş şəxsdə «can_approve_dual_control_override» səlahiyyəti yoxdur — heç nə dəyişmədi. " +
            "Bu flag anti-fraud qaydasına görə Mağaza Menecerinə və Satıcıya verilmir.",

        LeaveVerificationOutcome.UntrustedClock =>
            "Server saatı təsdiqlənməyib — cüt nəzarət qərarı bloklandı. NTP bərpa olunandan sonra təkrar edin.",

        LeaveVerificationOutcome.NotFound =>
            "İcazə sətri tapılmadı — güman ki, artıq qərar alıb. Siyahını yeniləyin.",

        LeaveVerificationOutcome.InvalidState =>
            "Düzəliş artıq qərar alıb və ya müddəti bitib (avtomatik ləğv olunub). Siyahını yeniləyin.",

        _ => $"Nəticə: {result.Outcome}.",
    };

    // ─────────────────────────── köməkçilər ───────────────────────────

    /// <summary>
    /// HƏR nəticə halı üçün AYRI Azərbaycanca mətn. Generik «xəta» yazmaq operatoru
    /// nə baş verdiyini bilmədən qoyardı — məsələn səlahiyyət çatışmazlığı ilə
    /// saat problemini ayırd edə bilməzdi.
    /// </summary>
    private static string DescribeOutcome(LeaveQueueRowViewModel row, LeaveVerifyResult result) =>
        result.Outcome switch
        {
            LeaveVerificationOutcome.Ok when result.Fine is not null =>
                $"«{row.EmployeeName}» təsdiqləndi. Gecikmə {result.Penalty?.DelayMinutes ?? 0} dəq → " +
                $"{result.Fine.Amount} cərimə yaradıldı (Aylıq İcmala göndərildi, işçiyə hələ görünmür).",

            LeaveVerificationOutcome.Ok when result.Penalty is { IsLate: true } =>
                $"«{row.EmployeeName}» təsdiqləndi. Gecikmə {result.Penalty.Value.DelayMinutes} dəq " +
                "qeydə alındı, LAKİN pul cəriməsi yaranmadı — Root Control-da " +
                "«DELAY_FINE_RATE_PER_MINUTE» dərəcəsi 0-dır (BR-002).",

            LeaveVerificationOutcome.Ok =>
                $"«{row.EmployeeName}» vaxtında qayıtdı — təsdiqləndi, cərimə yoxdur.",

            LeaveVerificationOutcome.PermissionDenied =>
                "Səlahiyyət yoxdur: bu əməliyyat üçün «can_verify_returns» " +
                "(vaxt düzəlişi üçün «can_override_return_time») tələb olunur. Heç nə dəyişmədi.",

            LeaveVerificationOutcome.UntrustedClock =>
                "Server saatı təsdiqlənməyib — vaxt-kritik əməliyyat bloklandı. " +
                "NTP sinxronizasiyası bərpa olunandan sonra təkrar cəhd edin.",

            LeaveVerificationOutcome.NotFound =>
                "İcazə sətri tapılmadı — güman ki, başqa operator artıq təsdiqləyib. Siyahını yeniləyin.",

            LeaveVerificationOutcome.InvalidState =>
                "İcazənin statusu bu əməliyyata uyğun deyil (artıq təsdiqlənib və ya bağlanıb). " +
                "Siyahını yeniləyin.",

            _ => $"Nəticə: {result.Outcome}.",
        };

    /// <summary>
    /// «HH:mm» mətnini icazənin GÜNÜNƏ bağlayır. Tarix seçimi qəsdən verilmir: qayıdış
    /// həmişə çıxış günündədir; ayrı tarix imkanı operatora keçmiş günü göstərmək yolu
    /// açardı. Gecə yarısını keçən növbə üçün vaxt sorğudan əvvələ düşərsə növbəti günə keçir.
    ///
    /// <para>
    /// <b>Niyə YERLİ təqvim:</b> operator ekranda YERLİ saat görür
    /// (<c>RequestedText</c>/<c>ClaimedText</c> hamısı <c>ToLocalTime()</c> ilə yazılır) və
    /// «09:00» yazanda həmin yerli saatı nəzərdə tutur. Əvvəl giriş <c>UtcDateTime.Date</c> +
    /// sıfır ofsetlə qurulurdu, yəni UTC+4 mağazada operatorun yazdığı 09:00 domenə 13:00
    /// yerli (09:00Z) kimi gedirdi — cərimə 4 saat sürüşürdü. Göstərim və giriş İNDİ eyni
    /// təqvimdədir.
    /// </para>
    /// <para>
    /// <b>Niyə <c>GetUtcOffset(local)</c>:</b> ofset ilin gününə görə dəyişir (yay/qış saatı);
    /// sabit ofset götürsək keçid gecəsi bir saatlıq səhv qalardı.
    /// </para>
    /// </summary>
    /// <param name="tz">
    /// Təqvimin bağlandığı qurşaq — istehsalda maşının qurşağı, testdə isə determinizm üçün
    /// açıq verilir (<c>DateTimeOffset.ToLocalTime</c> test maşınının qurşağından asılıdır).
    /// </param>
    internal static bool TryParseTimeToday(string raw, DateTimeOffset requestedTime, out DateTimeOffset result, TimeZoneInfo? tz = null)
    {
        result = default;
        if (!TimeSpan.TryParse(raw.Trim(), System.Globalization.CultureInfo.InvariantCulture, out var time))
            return false;

        var zone = tz ?? TimeZoneInfo.Local;
        var day = TimeZoneInfo.ConvertTime(requestedTime, zone).Date;
        var local = day.Add(time);
        var candidate = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
        if (candidate < requestedTime) candidate = candidate.AddDays(1);
        result = candidate;
        return true;
    }

    private void Fail(string action, Exception ex)
    {
        _log.LogWarning(ex, "{Action} uğursuz", action);
        // Domen istisnalarının mətni ONSUZ DA istifadəçi üçün yazılıb (məs. cüt nəzarət
        // tələbi) — olduğu kimi göstərilir.
        StatusMessage = UserFacingError.Describe(ex);
        LastOutcome = null;
    }
}

/// <summary>Növbədəki bir sətir — yalnız GÖSTƏRMƏ, heç bir hesablama.</summary>
public sealed class LeaveQueueRowViewModel
{
    public LeaveQueueRowViewModel(LeaveRequestAggregate request, string employeeName, DateTimeOffset now)
    {
        _r = request;
        EmployeeName = employeeName;
        _now = now;
    }

    private readonly LeaveRequestAggregate _r;
    private readonly DateTimeOffset _now;

    public Guid Id => _r.Id;
    public Guid StoreId => _r.StoreId;
    public string EmployeeName { get; }
    public DateTimeOffset RequestedTime => _r.RequestedTime;

    public string RequestedText => _r.RequestedTime.ToLocalTime().ToString("HH:mm");
    public string ClaimedText => _r.ReturnClaimedTime is DateTimeOffset t
        ? t.ToLocalTime().ToString("HH:mm")
        : "—";
    public string AllowanceText => $"{_r.AllowanceMinutes} dəq";

    /// <summary>
    /// Keçən vaxt — YALNIZ operatorun növbəni qiymətləndirməsi üçün göstərilir.
    /// <b>Cərimə bu rəqəmdən HESABLANMIR</b>: məbləği domen təsdiqlənmiş faktiki qayıdış
    /// vaxtına görə hesablayır (M-3). Burada ekranın açıq qalma müddəti də bu rəqəmi
    /// artırır, ona görə ona güvənmək olmaz.
    /// </summary>
    public string ElapsedText
    {
        get
        {
            var reference = _r.ReturnClaimedTime ?? _now;
            var minutes = (int)Math.Max(0, (reference - _r.RequestedTime).TotalMinutes);
            return $"{minutes} dəq";
        }
    }

    /// <summary>Eskalasiya olunmuş sətir operatorun diqqətini tələb edir.</summary>
    public bool IsEscalated => _r.Status == LeaveStatus.TimeoutEscalated;

    // ─────────────── K-16: vaxt düzəlişinin göstərim sahələri ───────────────

    /// <summary>İkinci təsdiq gözləyən vaxt düzəlişi VARMI (<c>IsEffective = false</c>).</summary>
    public bool HasPendingOverride => _r.Override is { IsPendingApproval: true };

    /// <summary>Düzəlişi TƏTBİQ EDƏN operator — namizəd siyahısından çıxarılır
    /// (özünü-təsdiq domendə onsuz da qadağandır).</summary>
    public Guid? OverrideOperatorId => _r.Override?.OperatorId;

    /// <summary>Operatorun göstərdiyi FAKTİKİ qayıdış vaxtı.</summary>
    public string OverrideTargetText => _r.Override is { } o
        ? o.OverriddenTime.ToLocalTime().ToString("HH:mm")
        : "—";

    /// <summary>Sistem vaxtı ilə fərq — 30 dəqiqədən böyük olduğu üçün cüt nəzarətə düşüb.</summary>
    public string OverrideDeltaText => _r.Override is { } o ? $"{o.DeltaMinutes} dəq" : "—";

    /// <summary>Operatorun MƏCBURİ səbəbi — ikinci şəxs qərarını buna görə verir.</summary>
    public string OverrideReason => _r.Override?.Reason ?? "—";

    public string StatusAz => _r.Status switch
    {
        LeaveStatus.PendingReturnVerification => "Təsdiq gözləyir",
        LeaveStatus.TimeoutEscalated => "Vaxt aşımı — eskalasiya",
        _ => _r.Status.ToString(),
    };
}
