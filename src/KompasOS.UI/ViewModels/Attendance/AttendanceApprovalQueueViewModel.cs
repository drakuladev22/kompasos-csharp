using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Attendance;

/// <summary>
/// SPEC Faza 3 STEP C — KAMERA OPERATORUNUN SƏHƏR CHECK-IN TƏSDİQ NÖVBƏSİ.
///
/// <para>
/// <b>NİYƏ BU EKRAN YARADILDI.</b> <see cref="MorningCheckInUseCase"/> və
/// <see cref="AttendanceApprovalUseCase"/> DI-da qeydiyyatlı idi, lakin ikisinin də
/// PRODUKSİYADA ÇAĞIRANI YOX İDİ — heç bir View/ViewModel onları resolve etmirdi. Nəticədə
/// <c>attendance_records</c> C# tərəfdən heç vaxt dolmurdu və bütün zəncir ölü qalırdı:
/// gecikmə hesablanmırdı, işə gecikmə cəriməsi (<c>FineSource.AutoLateArrival</c>,
/// <c>001-late-arrival-fine.sql</c> miqrasiyası, <c>LATE_TOLERANCE_MINUTES</c> Root
/// parametri) heç vaxt işə düşmürdü, operatorun təsdiq ekranı isə ümumiyyətlə mövcud deyildi.
/// </para>
///
/// <para>
/// <b>ANTİ-FRAUD:</b> bu ekran operatordan VAXT QƏBUL ETMİR. Gecikmə dəqiqələri
/// <c>attendance_records</c>-un <c>UPDATE … RETURNING</c>-indən — yəni DB-nin təsdiq anında
/// gördüyü FAKTDAN — gəlir (<see cref="AttendanceVerifyResult"/>). Operatorun klik anı və ya
/// terminalın lokal saatı hesaba GİRMİR (CLAUDE.md: cərimə VERIFIED vaxta görə).
/// </para>
///
/// <para>
/// <b>Rədd səbəbi məcburidir</b> (ən azı <see cref="MinReasonLength"/> simvol): qısa səbəb
/// sükutla təsdiq kimi işləyər və işçi niyə rədd edildiyini bilməz. Hədd use-case tərəfində
/// də yoxlanılır — bu, UI-nın ERGONOMİK güzgüsüdür, yeganə qapı deyil.
/// </para>
/// </summary>
public partial class AttendanceApprovalQueueViewModel : ObservableObject
{
    /// <summary>
    /// <c>AttendanceApprovalUseCase.MinRejectReasonLength</c> güzgüsü. Sabit `internal`
    /// olduğu üçün burada təkrarlanır; uyğunsuzluq halında use-case yenə də rədd edir —
    /// istifadəçi isə səbəbi qabaqcadan görür.
    /// </summary>
    public const int MinReasonLength = 10;

    private const int PageSize = 50;

    private readonly IAttendanceStore _store;
    private readonly AttendanceApprovalUseCase _approval;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<AttendanceApprovalQueueViewModel> _log;

    public ObservableCollection<PendingCheckInRow> Rows { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private PendingCheckInRow? _selected;

    /// <summary>
    /// Rədd səbəbini soruşan modal. Test seam-dir — `ShowDialog()` başsız test prosesində
    /// asılı qalardı. Defolt implementasiya `LeaveVerificationQueueViewModel` ilə eyni
    /// paylaşılan pəncərəni işlədir ki, iki təsdiq ekranı eyni davranışı versin.
    /// </summary>
    internal Func<string, string, int, string?> PromptForReason { get; set; } =
        (title, message, min) => KompasOS.UI.Views.Shared.ReasonInputWindow.Prompt(
            title, message, min,
            hint: "Məsələn: kamerada üz görünmür, işçi təkrar giriş etməlidir",
            multiline: true);

    /// <summary>«Görmək = səlahiyyət» — düymələr icazəsiz istifadəçidə RENDER OLUNMUR.</summary>
    public bool CanDecide => _actor.HasPermission(Permission.CanVerifyReturns);

    public AttendanceApprovalQueueViewModel(
        IAttendanceStore store,
        AttendanceApprovalUseCase approval,
        ICurrentActorContext actor,
        ILogger<AttendanceApprovalQueueViewModel> log)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _approval = approval ?? throw new ArgumentNullException(nameof(approval));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Növbə yüklənir…";
            Rows.Clear();

            var scope = _actor.ActingScope;
            if (scope.IsRoot)
            {
                // Root (vendor) sessiyasında konkret şirkət seçilməyib — cross-tenant
                // davamiyyət növbəsi mənasızdır (sətirlər qarışardı). Fail-closed mesaj.
                StatusMessage = "Əvvəlcə başlıqdan şirkət seçin.";
                return;
            }

            // Mağaza filtri: yalnız BİR mağazaya bağlı aktor (Kamera Operatoru, Mağaza
            // Meneceri) öz mağazasını görür. Şəbəkə səviyyəli rollar (HR/CEO) `null` ilə
            // bütün mağazaları görür — `StoreScope` özü qapını saxlayır.
            // `AllStores` boş set daşıyır (hər ID keçər) — onda filtr `null` olur.
            // `SingleStore` tək ID daşıyır; `ForStores` (mağaza klasteri) çoxlu ID daşıya
            // bilər, ona görə orada da filtr qoymuruq — `StoreScope` özü hər sətri
            // `ApproveAsync`/`RejectAsync` daxilində yoxlayır (defense-in-depth qalır).
            // FİLİAL DƏSTİ (2026-09-28): kamera nəzarətçisi indi TƏYİNAT dəstini daşıyır
            // (`ForStores`, bax LoginViewModel). Əvvəl `ForStores` üçün filtr `null` idi, yəni
            // BÜTÜN şəbəkənin gəlişləri görünürdü — «görmək = səlahiyyət» pozuntusu, təsdiqdəki
            // yoxlama isə bunu yalnız düymədə tuturdu. Hər filial ayrıca soruşulur: bir sorğu +
            // yaddaşda süzgəc səhifə həddində yad filialların sətirlərinə görə öz sətirlərini itirərdi.
            var storeScope = _actor.CurrentStoreScope;
            var pending = new List<PendingCheckIn>();
            if (storeScope.Category == StoreScopeCategory.AllStores)
            {
                pending.AddRange(await _store.ListPendingAsync(scope.TenantId, null, PageSize));
            }
            else
            {
                foreach (var storeId in storeScope.StoreIds)
                    pending.AddRange(await _store.ListPendingAsync(scope.TenantId, storeId, PageSize));
                pending.Sort((a, b) => a.RequestedAtUtc.CompareTo(b.RequestedAtUtc));
            }
            foreach (var p in pending) Rows.Add(new PendingCheckInRow(p));

            // BOŞ HALDA STATUS SƏTRİ SUSUR — mesajı `EmptyState` bloku deyir.
            //
            // Əvvəl hər ikisi eyni cümləni yazırdı: ekranın yuxarısında «Təsdiq gözləyən
            // gəliş yoxdur.», ortasında isə ikonla birlikdə yenə həmin cümlə. Bir ekranda
            // eyni mətnin iki dəfə görünməsi istifadəçini «bu ikisi fərqli şeydirmi?»
            // deyə axtarmağa məcbur edir. Dolu halda status sətri SAY verir — bu, boş-hal
            // blokunun demədiyi məlumatdır, ona görə orada qalır.
            StatusMessage = Rows.Count == 0 ? string.Empty : $"{Rows.Count} işçi təsdiq gözləyir.";
        }
        catch (NotSupportedException)
        {
            // Adapter siyahını dəstəkləmir (test qoşması) — səbəbi AÇIQ göstəririk.
            StatusMessage = "Bu quraşdırmada təsdiq növbəsi mənbəyi qoşulmayıb.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ATTENDANCE_QUEUE_LOAD_FAILED");
            StatusMessage = "Növbə yüklənmədi — bax jurnal.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ApproveAsync(PendingCheckInRow? row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            var ok = await _approval.ApproveAsync(
                _actor.CurrentStoreScope, row.StoreId, row.AttendanceId, _actor.ActorId);

            StatusMessage = ok
                ? $"{row.EmployeeName} — gəlişi təsdiqləndi."
                // `false` = sətir artıq qərar alıb (idempotentlik). Bu, XƏTA deyil:
                // başqa operator eyni anda təsdiqləmiş ola bilər.
                : $"{row.EmployeeName} — sətir artıq qərar alıb (başqa operator təsdiqləyib).";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ATTENDANCE_APPROVE_FAILED attendance={Id}", row.AttendanceId);
            StatusMessage = UserFacingError.Describe(ex, "Təsdiq alınmadı");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RejectAsync(PendingCheckInRow? row)
    {
        if (row is null) return;

        var reason = PromptForReason(
            "Gəlişi rədd et",
            $"{row.EmployeeName} — səbəb işçiyə göstəriləcək, ona görə konkret yazın.",
            MinReasonLength)?.Trim();

        // Ləğv edildi — status mesajı YAZMIRIQ: istifadəçi özü imtina etdi, bu, xəta deyil.
        if (string.IsNullOrEmpty(reason)) return;

        try
        {
            IsBusy = true;
            var result = await _approval.RejectAsync(
                _actor.CurrentStoreScope, row.StoreId, row.AttendanceId, _actor.ActorId, reason,
                employeeId: row.EmployeeId);

            StatusMessage = result.IsOk
                ? $"{row.EmployeeName} — gəliş rədd edildi."
                : result.ErrorMessage ?? "Rədd alınmadı.";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ATTENDANCE_REJECT_FAILED attendance={Id}", row.AttendanceId);
            StatusMessage = UserFacingError.Describe(ex, "Rədd alınmadı");
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Növbədəki bir sətrin ekran görüntüsü.</summary>
public sealed class PendingCheckInRow
{
    public PendingCheckInRow(PendingCheckIn p)
    {
        AttendanceId = p.AttendanceId;
        EmployeeId = p.EmployeeId;
        StoreId = p.StoreId;
        EmployeeName = p.EmployeeName;
        PositionName = p.PositionName ?? "—";
        RequestedAtUtc = p.RequestedAtUtc;
    }

    public Guid AttendanceId { get; }
    /// <summary>Rədd bildirişinin alıcısı.</summary>
    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public string EmployeeName { get; }
    public string PositionName { get; }
    public DateTimeOffset RequestedAtUtc { get; }

    /// <summary>Operatorun gördüyü yerli vaxt — gecikmə qərarı DEYİL, sadəcə kontekst.</summary>
    public string RequestedAtLocal => RequestedAtUtc.ToLocalTime().ToString("HH:mm");

    /// <summary>Nə qədərdir gözləyir — növbənin ədalətini operator gözü ilə görünən edir.</summary>
    public string WaitingFor
    {
        get
        {
            var mins = (int)Math.Max(0, (DateTimeOffset.UtcNow - RequestedAtUtc).TotalMinutes);
            return mins < 60 ? $"{mins} dəq" : $"{mins / 60} saat {mins % 60} dəq";
        }
    }
}
