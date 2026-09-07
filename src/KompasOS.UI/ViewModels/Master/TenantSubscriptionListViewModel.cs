using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Master;

/// <summary>
/// SPEC bölmə 8 — Master License Panel-in tenant siyahısı sıraları.
/// <para>
/// <b>Görmək = ola bilmək DEYİL:</b> siyahı Master aktoru tərəfindən açılsa da, hər əməliyyat
/// <see cref="MasterLicensePanelUseCase"/> daxilində <c>IMasterAuthGuard</c> ilə TƏKRAR yoxlanır.
/// UI-də dəyərin cache-dən gəlməsi hər sətir üçün "aktivləşdirmə/deaktivləşdirmə" düyməsini
/// tenant Root-un görə bilməsini deyil, YALNIZ Master seans-ında görünməsini nəzərdə tutur.
/// </para>
/// </summary>
public partial class TenantSubscriptionListViewModel : ObservableObject
{
    private readonly MasterLicensePanelUseCase _useCase;
    private readonly IMasterSession _session;
    private readonly ITenantLicenseWriter _licenseWriter;
    private readonly ILogger<TenantSubscriptionListViewModel> _log;

    public ObservableCollection<TenantRowViewModel> All { get; } = new();
    public ObservableCollection<TenantRowViewModel> Filtered { get; } = new();
    public ObservableCollection<string> StatusOptions { get; } = new()
    {
        "Hamısı", "Active", "Grace", "Expired", "Blocked", "KillSwitched",
    };

    [ObservableProperty] private string _statusFilter = "Hamısı";
    [ObservableProperty] private bool _onlyExpiringSoon;
    [ObservableProperty] private TenantRowViewModel? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>
    /// Seçilmiş müştərinin baza DSN-i. Operator onu bura yazır, panel isə şifrələyib
    /// vendor bazasında saxlayır. <b>Ekranda maskalanmır</b> — istifadəçi onu özü yazır,
    /// maskalamaq yazı səhvini tapılmaz edərdi; yazıldıqdan sonra sahə TƏMİZLƏNİR.
    /// </summary>
    [ObservableProperty] private string _endpointDsnInput = string.Empty;

    /// <summary>Yeni abunə üçün şirkət kimliyi (UUID) — provisioning nəticəsindən götürülür.</summary>
    [ObservableProperty] private string _newTenantIdInput = string.Empty;

    /// <summary>Yeni abunənin lisenziya açarı.</summary>
    [ObservableProperty] private string _newLicenseKeyInput = string.Empty;

    /// <summary>Son çatdırılma cəhdlərinin qısa xülasəsi (paneldə «həqiqətən çatdımı?»).</summary>
    [ObservableProperty] private string? _deliveryMessage;

    public TenantSubscriptionListViewModel(
        MasterLicensePanelUseCase useCase,
        IMasterSession session,
        ITenantLicenseWriter licenseWriter,
        ILogger<TenantSubscriptionListViewModel> log)
    {
        _useCase = useCase;
        _session = session;
        _licenseWriter = licenseWriter;
        _log = log;
    }

    public async Task LoadAsync()
    {
        if (_session.MasterActorId is not { } actor)
        {
            StatusMessage = "Master sessiyası tapılmadı — pəncərəni yenidən açın.";
            return;
        }
        try
        {
            IsBusy = true;
            StatusMessage = "Vendor DB-dən tenant siyahısı oxunur…";
            var tenants = await _useCase.ListTenantsAsync(actor).ConfigureAwait(true);
            All.Clear();
            foreach (var t in tenants) All.Add(new TenantRowViewModel(t));
            ApplyFilter();
            StatusMessage = $"{All.Count} tenant yükləndi.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "İcazə rədd edildi — mTLS sertifikatınız keçərli deyil.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Tenant siyahısı yüklənə bilmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    partial void OnStatusFilterChanged(string value) => ApplyFilter();
    partial void OnOnlyExpiringSoonChanged(bool value) => ApplyFilter();

    private void ApplyFilter()
    {
        Filtered.Clear();
        var soonThreshold = DateTimeOffset.UtcNow.AddDays(7);
        foreach (var row in All)
        {
            if (StatusFilter != "Hamısı" && row.Status.ToString() != StatusFilter) continue;
            if (OnlyExpiringSoon && row.NextCheckAt > soonThreshold) continue;
            Filtered.Add(row);
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private Task ActivateAsync() =>
        ChangeStatusAsync(TenantSubscriptionStatus.Active, "Tenant aktivləşdirilir");

    [RelayCommand]
    private Task DeactivateAsync() =>
        ChangeStatusAsync(TenantSubscriptionStatus.Blocked, "Tenant bloklanır");

    /// <summary>Güzəşt günləri qədər uzadır — status DA, TARİX də dəyişir (#46).</summary>
    [RelayCommand]
    private Task ExtendGraceAsync() =>
        ExtendAsync(ExtendGraceDays, TenantSubscriptionStatus.Grace, "Güzəşt pəncərəsi uzadılır");

    /// <summary>Ödəniş gəldi — bir ay uzadır və statusu AKTİV edir (#9, #34).</summary>
    [RelayCommand]
    private Task RenewAsync() =>
        ExtendAsync(RenewDays, TenantSubscriptionStatus.Active, "Ödəniş qəbul edildi — abunə uzadılır");

    /// <summary>Standart güzəşt uzatması (gün). Panel düyməsinin mənası sabit olmalıdır.</summary>
    private const int ExtendGraceDays = 7;

    /// <summary>Ödənişdən sonrakı standart uzatma — bir aylıq abunə.</summary>
    private const int RenewDays = 30;

    private async Task ExtendAsync(int days, TenantSubscriptionStatus target, string title)
    {
        if (Selected is null) { StatusMessage = "Əvvəlcə bir tenant seçin."; return; }
        if (_session.MasterActorId is not { } actor) { StatusMessage = "Master sessiyası bitib."; return; }

        var reason = ReasonInputWindow.Prompt(
            title,
            $"«{Selected.TenantId:N}» — {days} gün uzadılır. Səbəb yazın (min 10 simvol). " +
            "Bu mətn həm yerli, həm uzaq vendor auditinə düşür.",
            TenantSubscription.MinReasonLength);
        if (reason is null) { StatusMessage = "Ləğv edildi."; return; }

        try
        {
            IsBusy = true;
            var result = await _useCase
                .ExtendSubscriptionAsync(actor, Selected.TenantId, days, target, reason)
                .ConfigureAwait(true);

            StatusMessage = result.Outcome == MasterOperationOutcome.Ok
                ? $"Uzadıldı: +{days} gün → {result.Subscription!.NextCheckAt.LocalDateTime:yyyy-MM-dd}"
                : $"Alınmadı: {result.Outcome}";
            DeliveryMessage = DescribePush(result.TenantPush);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ExtendSubscription xətası");
            StatusMessage = "Uzatma alınmadı — audit yolu uğursuz oldu.";
        }
        finally { IsBusy = false; }
    }

    private async Task ChangeStatusAsync(TenantSubscriptionStatus target, string title)
    {
        if (Selected is null) { StatusMessage = "Əvvəlcə bir tenant seçin."; return; }
        if (_session.MasterActorId is not { } actor)
        {
            StatusMessage = "Master sessiyası bitib.";
            return;
        }
        // Səbəb minimum 10 simvol — TenantSubscription.MinReasonLength (aqreqat tələbi).
        var reason = ReasonInputWindow.Prompt(
            title,
            $"«{Selected.TenantId:N}» — statusu «{target}»-a keçirmək üçün səbəb yazın (min 10 simvol). " +
            "Bu mətn həm yerli, həm də uzaq vendor auditinə düşür.",
            TenantSubscription.MinReasonLength);
        if (reason is null) { StatusMessage = "Ləğv edildi."; return; }

        try
        {
            IsBusy = true;
            var result = await _useCase.SetSubscriptionStatusAsync(
                actor, Selected.TenantId, target, reason).ConfigureAwait(true);
            StatusMessage = result.Outcome switch
            {
                MasterOperationOutcome.Ok => $"Status dəyişildi: {target}",
                MasterOperationOutcome.UntrustedClock => "Server saatı etibarsızdır — əməliyyat rədd edildi.",
                MasterOperationOutcome.NotFound => "Tenant tapılmadı.",
                MasterOperationOutcome.InvalidState => "Aqreqat bu keçidi qəbul etmədi (bax audit).",
                _ => "Naməlum nəticə.",
            };

            // DÜRÜSTLÜK: «vendor tərəfdə yazıldı» ilə «müştəridə qüvvəyə mindi» EYNİ ŞEY
            // DEYİL. Əvvəl panel yalnız birincini bilirdi və ikincini olmuş kimi göstərirdi.
            DeliveryMessage = DescribePush(result.TenantPush);
            if (result.TenantPush is { Outcome: not TenantLicensePushOutcome.Delivered })
                StatusMessage += "  ⚠ müştəri bazasında HƏLƏ qüvvədə deyil.";

            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SetSubscriptionStatus xətası");
            StatusMessage = "Xəta: audit yolu uğursuz oldu (əməliyyat geri qaytarıldı).";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Seçilmiş müştərinin baza ünvanını qeyd edir.
    ///
    /// <para>
    /// <b>Bu addım olmadan lisenziya idarəsi işləmir:</b> panel müştərinin bazasına
    /// yazmalıdır, ünvan isə heç yerdə saxlanılmırdı. DSN <b>SAHİB</b> rolu ilə
    /// olmalıdır — `license_tenants` üzərində UPDATE siyasəti QƏSDƏN yoxdur ki,
    /// müştəri özünü aça bilməsin.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task RegisterEndpointAsync()
    {
        if (Selected is null) { StatusMessage = "Əvvəlcə bir tenant seçin."; return; }
        if (_session.MasterActorId is not { } actor) { StatusMessage = "Master sessiyası bitib."; return; }
        if (string.IsNullOrWhiteSpace(EndpointDsnInput))
        {
            StatusMessage = "Müştəri bazasının DSN-i boşdur.";
            return;
        }

        try
        {
            IsBusy = true;
            var reg = await _licenseWriter
                .RegisterEndpointAsync(Selected.TenantId, EndpointDsnInput.Trim(), actor)
                .ConfigureAwait(true);

            EndpointDsnInput = string.Empty;   // sirr ekranda qalmasın
            StatusMessage = reg.ReplacedPrevious
                ? $"Ünvan yeniləndi: {reg.HostHint} (köhnəsi arxivə keçdi)."
                : $"Ünvan qeyd olundu: {reg.HostHint}.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "RegisterEndpoint xətası");
            StatusMessage = "Ünvan qeyd olunmadı — vendor bazasına yazmaq mümkün olmadı.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Mövcud şirkət üçün abunə sətri yaradır (#16).
    ///
    /// <para>
    /// Provisioning tenant/mağaza/CEO yaradır, lakin abunə sətrini YARATMIRDI — yeni
    /// satılan müştəri bu siyahıda heç vaxt görünmürdü. İndi operator kimliyi və açarı
    /// yazıb siyahıya əlavə edə bilir.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task CreateSubscriptionAsync()
    {
        if (_session.MasterActorId is not { } actor) { StatusMessage = "Master sessiyası bitib."; return; }
        if (!Guid.TryParse(NewTenantIdInput.Trim(), out var tenantId) || tenantId == Guid.Empty)
        {
            StatusMessage = "Şirkət kimliyi UUID formatında deyil.";
            return;
        }
        if (string.IsNullOrWhiteSpace(NewLicenseKeyInput))
        {
            StatusMessage = "Lisenziya açarı boşdur.";
            return;
        }

        try
        {
            IsBusy = true;
            var r = await _useCase
                .CreateSubscriptionAsync(actor, tenantId, NewLicenseKeyInput.Trim(), RenewDays)
                .ConfigureAwait(true);

            StatusMessage = r.Outcome == MasterOperationOutcome.Ok
                ? "Abunə yaradıldı (və ya artıq mövcud idi)."
                : $"Alınmadı: {r.Outcome}";
            DeliveryMessage = DescribePush(r.TenantPush);
            NewLicenseKeyInput = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "CreateSubscription xətası");
            StatusMessage = "Abunə yaradılmadı — audit yolu uğursuz oldu.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>Seçilmiş müştəri üçün son çatdırılma cəhdlərini göstərir.</summary>
    [RelayCommand]
    private async Task ShowDeliveriesAsync()
    {
        if (Selected is null) { StatusMessage = "Əvvəlcə bir tenant seçin."; return; }

        try
        {
            IsBusy = true;
            var rows = await _licenseWriter.ListDeliveriesAsync(Selected.TenantId, 5).ConfigureAwait(true);
            if (rows.Count == 0)
            {
                DeliveryMessage = "Bu müştəri üçün heç bir çatdırılma cəhdi yoxdur.";
                return;
            }

            DeliveryMessage = string.Join("  ·  ", rows.Select(d =>
                d.DeliveredAt is { } at
                    ? $"{d.DesiredStatus} ✓ {at.LocalDateTime:MM-dd HH:mm}"
                    : $"{d.DesiredStatus} ⏳ {d.Attempts} cəhd — {d.LastError ?? "səbəb yoxdur"}"));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ListDeliveries xətası");
            DeliveryMessage = "Çatdırılma tarixçəsi oxunmadı.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Çatdırılma nəticəsini istifadəçi cümləsinə çevirir. <c>null</c> — bu əməliyyat
    /// müştəri bazasına toxunmur.
    /// </summary>
    internal static string? DescribePush(TenantLicensePushResult? push) => push?.Outcome switch
    {
        null => null,
        TenantLicensePushOutcome.Delivered => "✓ Müştəri bazasında qüvvəyə mindi.",
        TenantLicensePushOutcome.Queued => "⏳ Müştəri əlçatan deyil — NÖVBƏDƏDİR, fon işçisi təkrar cəhd edir. " + push.MessageAz,
        TenantLicensePushOutcome.NoEndpoint => "✗ Müştəri bazasının ünvanı qeyd olunmayıb — aşağıdakı sahəni doldurun.",
        TenantLicensePushOutcome.Rejected => "✗ Müştəri bazası yazını RƏDD ETDİ. " + push.MessageAz,
        _ => push.MessageAz,
    };
}

public partial class TenantRowViewModel : ObservableObject
{
    private readonly TenantSubscription _model;

    public TenantRowViewModel(TenantSubscription model)
    {
        _model = model;
    }

    public Guid TenantId => _model.TenantId;
    public string TenantIdShort => _model.TenantId.ToString("N")[..8];
    public string LicenseKey => _model.LicenseKey;
    public TenantSubscriptionStatus Status => _model.Status;
    public string StatusLabel => Status.ToString();
    public DateTimeOffset NextCheckAt => _model.NextCheckAt;
    public string NextCheckText => _model.NextCheckAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public string ActivationText => _model.ActivationDate.LocalDateTime.ToString("yyyy-MM-dd");
    public string LastChangeText => _model.LastChangedAt is { } t
        ? $"{t.LocalDateTime:yyyy-MM-dd HH:mm} — {_model.LastChangeReason}"
        : "—";
}
