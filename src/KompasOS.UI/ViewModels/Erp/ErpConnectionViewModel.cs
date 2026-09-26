using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Erp;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Erp;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Erp;

/// <summary>
/// SPEC bölmə 7 — çox-serverli 1C bağlantı idarəçiliyi.
/// Yalnız Root/CEO görməlidir (Permission.CanManageErpServers). «Görmək = səlahiyyət»
/// qaydası sidebar tərəfindən tətbiq edilir; use-case ikinci qat kimi eyni yoxlamanı təkrarlayır.
/// <para>
/// <b>Şifrə heç vaxt ViewModel property olaraq plain-text saxlanmır</b> — dialoq
/// (<see cref="ErpServerEditWindow"/>) <c>PasswordBox.SecurePassword</c>-dan alıb dərhal use-case-ə
/// ötürür; sonrakı redaktədə <see cref="SecretHandle"/> daşınır (maska).
/// </para>
/// <para>
/// Real ICurrentActorContext.TenantId gələnədək <see cref="ScopeTenantId"/> müvəqqəti debug
/// scope-dur (bax FinesReviewViewModel eyni patern).
/// </para>
/// </summary>
public partial class ErpConnectionViewModel : ObservableObject
{
    private readonly IErpServerRepository _repo;
    private readonly ErpConnectionUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<ErpConnectionViewModel> _log;

    public ObservableCollection<ErpServerRowViewModel> Servers { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    public ErpConnectionViewModel(
        IErpServerRepository repo,
        ErpConnectionUseCase useCase,
        ICurrentActorContext actor,
        ILogger<ErpConnectionViewModel> log)
    {
        _repo = repo;
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "1C serverləri yüklənir…";
            var list = await _repo.ListAsync(_actor.CurrentScope);
            Servers.Clear();
            foreach (var s in list.OrderBy(s => s.ServerName, StringComparer.CurrentCultureIgnoreCase))
                Servers.Add(new ErpServerRowViewModel(s));
            StatusMessage = list.Count > 0
                ? $"{list.Count} server qeydiyyatda."
                : "Hələ heç bir 1C serveri əlavə edilməyib.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ERP server siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task CreateAsync()
    {
        var draft = ErpServerEditWindow.Prompt(existing: null);
        if (draft is null) return;

        try
        {
            IsBusy = true;
            var result = await _useCase.CreateAsync(
                ScopeTenantId, _actor.ActorId,
                draft.ServerName, draft.ConnectorType, draft.Host, draft.Port,
                draft.Infobase, draft.Username, draft.NewPassword ?? SecretHandle.None,
                draft.SyncIntervalSeconds, draft.PlainPassword);
            HandleOutcome(result.Outcome, result.Test, "Server yaradıldı.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ERP server yaradılmadı");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task EditAsync(ErpServerRowViewModel row)
    {
        if (row is null) return;
        var draft = ErpServerEditWindow.Prompt(row.Server);
        if (draft is null) return;

        try
        {
            IsBusy = true;
            var result = await _useCase.UpdateAsync(
                ScopeTenantId, _actor.ActorId, row.Server.Id,
                draft.ServerName, draft.ConnectorType, draft.Host, draft.Port,
                draft.Infobase, draft.Username,
                // Şifrə dəyişilmədi → köhnəni saxla (SecretHandle-i domendən daşıyırıq).
                draft.NewPassword ?? row.Server.Password,
                draft.SyncIntervalSeconds, draft.PlainPassword);
            HandleOutcome(result.Outcome, result.Test, "Server yeniləndi.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ERP server yenilənmədi");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task TestAsync(ErpServerRowViewModel row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            StatusMessage = $"«{row.Server.ServerName}» bağlantısı yoxlanılır…";
            var result = await _useCase.TestAsync(ScopeTenantId, _actor.ActorId, row.Server);
            if (result.Outcome != ErpOutcome.Ok && result.Outcome != ErpOutcome.TestFailed)
            {
                HandleOutcome(result.Outcome, result.Test, string.Empty);
                return;
            }
            var ok = result.Test?.Ok == true;
            KompasDialog.Show(
                result.Test?.Message ?? (ok ? "Uğurlu" : "Uğursuz"),
                ok ? "Bağlantı uğurludur" : "Bağlantı uğursuz",
                MessageBoxButton.OK,
                ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            StatusMessage = ok
                ? $"«{row.Server.ServerName}» — bağlantı uğurludur."
                : $"«{row.Server.ServerName}» — bağlantı alınmadı.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ERP test uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex), "Test xətası", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RollbackAsync(ErpServerRowViewModel row)
    {
        if (row is null) return;
        var confirm = KompasDialog.Show(
            $"«{row.Server.ServerName}» üçün sonuncu işlək konfiqurasiya bərpa edilsin?\n" +
            "Cari sətir arxivdə qalır. Test tələb olunmur — «indi heç nə işləmir» halında lazımdır.",
            "Konfiqurasiyanı geri qaytar",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var result = await _useCase.RollbackAsync(ScopeTenantId, _actor.ActorId, row.Server.Id);
            HandleOutcome(result.Outcome, result.Test, "Konfiqurasiya bərpa edildi.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ERP rollback uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex), "Rollback xətası", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    private void HandleOutcome(ErpOutcome outcome, ErpConnectionTestResult? test, string successMessage)
    {
        switch (outcome)
        {
            case ErpOutcome.Ok:
                StatusMessage = successMessage;
                break;
            case ErpOutcome.NotAuthorized:
                KompasDialog.Show(
                    "Bu əməliyyat üçün «ERP serverlərini idarə et» icazəniz yoxdur (Root/CEO tələb olunur).",
                    "İcazə yoxdur", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case ErpOutcome.UntrustedClock:
                KompasDialog.Show(
                    "Server saatı etibarlı deyil — əməliyyat dayandırıldı. Sistem saatını sinxronlaşdırın.",
                    "Saat problemi", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case ErpOutcome.InvalidInput:
                KompasDialog.Show("Daxil edilmiş dəyərlər natamamdır və ya səhvdir.",
                    "Yanlış giriş", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case ErpOutcome.TestFailed:
                KompasDialog.Show(
                    test?.Message ?? "Test uğursuz oldu — server DRAFT statusunda qalır.",
                    "Bağlantı testi uğursuz", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case ErpOutcome.NotActivatable:
                KompasDialog.Show(
                    "Tipə görə minimum konfiqurasiya tamamlanmayıb (HTTP/COM üçün 'infobase', FILE_EXCHANGE üçün 'host' məcburi).",
                    "Aktivləşdirmə mümkün olmadı", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case ErpOutcome.NotFound:
                KompasDialog.Show("Server və ya backup tapılmadı.",
                    "Tapılmadı", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
        }
    }
}

/// <summary>Bir server sətrinin göstərim modeli.</summary>
public sealed class ErpServerRowViewModel
{
    public ErpServerRowViewModel(ErpServer server) => Server = server;

    public ErpServer Server { get; }
    public string ServerName => Server.ServerName;
    public string ConnectorTypeAz => Server.ConnectorType switch
    {
        ErpConnectorType.Http => "HTTP servisi",
        ErpConnectorType.Com => "Windows COM",
        ErpConnectorType.FileExchange => "Fayl mübadiləsi",
        _ => Server.ConnectorType.ToString(),
    };
    public string Endpoint => Server.ConnectorType == ErpConnectorType.FileExchange
        ? Server.Host
        : $"{Server.Host}:{Server.Port} / {Server.Infobase}";
    public string StatusAz => Server.Status switch
    {
        ErpServerStatus.Draft => "Layihə",
        ErpServerStatus.Active => "Aktiv",
        ErpServerStatus.Disabled => "Deaktiv",
        _ => Server.Status.ToString(),
    };
    public string StatusToken => Server.Status switch
    {
        ErpServerStatus.Active => "State.Success",
        ErpServerStatus.Disabled => "State.Danger",
        _ => "State.Warning",
    };
    public string SyncInterval => $"{Server.SyncIntervalSeconds}s";
}

/// <summary>Wizard nəticəsi — heç bir field plain-text sirri saxlamır (parol <see cref="SecretHandle"/>).</summary>
public sealed record ErpServerDraft(
    string ServerName,
    ErpConnectorType ConnectorType,
    string Host,
    int Port,
    string Infobase,
    string Username,
    /// <summary>`null` = «şifrəni dəyişmə» (edit modu). Yeni server üçün icazə verilir.</summary>
    SecretHandle? NewPassword,
    int SyncIntervalSeconds,
    /// <summary>
    /// Y-45 — ŞİFRƏLƏNMƏK ÜÇÜN açıq parol. KEÇİCİDİR: yalnız pəncərədən repozitoriyaya
    /// gedən yolda mövcuddur, aqreqata (<c>ErpServer</c>) HEÇ VAXT yazılmır və orada
    /// yalnız maskalı <see cref="SecretHandle"/> qalır (SEC-016).
    /// <para>
    /// <b>Niyə lazım oldu:</b> pəncərə açıq mətni dərhal atırdı, ona görə
    /// <c>erp_servers.password_encrypted</c> HEÇ VAXT doldurulmurdu — 1C-yə autentifikasiya
    /// mümkün deyildi. Eyni naxış artıq <c>SupabaseWebhookRepository.SaveAsync(..., plainSecret, ...)</c>-dədir.
    /// </para>
    /// </summary>
    string? PlainPassword = null);
