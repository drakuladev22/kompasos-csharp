using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.WhatsNew;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.WhatsNew;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.WhatsNew;

/// <summary>
/// «NƏ YENİ?» — versiya dəyişiklik jurnalı (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="WhatsNewUseCase"/> tam yazılmışdı və
/// <c>whats_new_entries</c> cədvəli canlı sxemdə vardı, lakin nə anbar implementasiyası, nə
/// DI qeydiyyatı, nə də ekran mövcud idi. Üstəlik sxemdə aqreqatın tələb etdiyi
/// <c>target_roles</c> sütunu və rədd cədvəli YOX idi (006 miqrasiyası əlavə edir).
/// Nəticədə <c>can_publish_whats_new</c> və <c>can_view_whats_new</c> bayraqları praktikada
/// heç nə etmirdi.
/// </para>
///
/// <para>
/// <b>İKİ ROL, BİR EKRAN:</b> nəşr formu yalnız <c>can_publish_whats_new</c> daşıyanda
/// görünür (<see cref="CanPublish"/>); siyahı isə <c>can_view_whats_new</c> ilə açılır.
/// «Görmək = səlahiyyət» qaydası marşrut qapısı ilə təmin olunur, məzmun qapısı isə
/// use-case-dədir — ekran onları TƏKRARLAMIR, sadəcə boş yerə form göstərmir.
/// </para>
/// </summary>
public partial class WhatsNewViewModel : ObservableObject
{
    /// <summary>
    /// Hədəf rol seçilməyəndə qeyd HƏR KƏSƏ görünür — aqreqatın qaydası budur
    /// (<see cref="WhatsNewEntry.VisibleTo"/>). Ekran bunu açıq yazır, çünki boş siyahını
    /// «heç kimə görünmür» kimi başa düşmək təbii səhvdir.
    /// </summary>
    public const string AllRolesHintAz = "Rol seçilməsə qeyd hər kəsə görünür";

    private readonly WhatsNewUseCase _whatsNew;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<WhatsNewViewModel> _log;

    public ObservableCollection<WhatsNewRowViewModel> Entries { get; } = new();

    /// <summary>Hədəf rol seçimləri — <see cref="SystemRole"/>-dan törəyir, əl ilə yazılmır.</summary>
    public ObservableCollection<RoleOption> Roles { get; } = new();

    [ObservableProperty] private WhatsNewRowViewModel? _selectedEntry;
    [ObservableProperty] private string _versionLabel = string.Empty;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _body = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Nəşr formu yalnız icazəsi olan aktora göstərilir.</summary>
    public bool CanPublish => _actor.HasPermission(Permission.CanPublishWhatsNew);

    /// <summary>XAML üçün — sabit mətn iki yerdə saxlanmasın deyə buradan bind olunur.</summary>
    public string AllRolesHint => AllRolesHintAz;

    public WhatsNewViewModel(
        WhatsNewUseCase whatsNew,
        ICurrentActorContext actor,
        ILogger<WhatsNewViewModel> log)
    {
        _whatsNew = whatsNew ?? throw new ArgumentNullException(nameof(whatsNew));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        foreach (var role in Enum.GetValues<SystemRole>())
            Roles.Add(new RoleOption(role));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            // Jurnal bir şirkətin sənədidir (`whats_new_entries.tenant_id` NOT NULL) —
            // Root sessiyasında «hansı şirkət?» sualının cavabı yoxdur.
            StatusMessage = "Versiya jurnalı bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            var rows = await _whatsNew.ListForAdminAsync(scope, _actor.ActorId).ConfigureAwait(true);

            Entries.Clear();
            foreach (var e in rows) Entries.Add(new WhatsNewRowViewModel(e));

            StatusMessage = Entries.Count == 0
                ? "Hələ versiya qeydi yoxdur."
                : $"{Entries.Count} aktiv qeyd.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu ekran üçün `can_view_whats_new` icazəsi tələb olunur.";
        }
        catch (NotSupportedException ex)
        {
            // Miqrasiya tətbiq olunmayıbsa səbəb AÇIQ yazılır — boş siyahı «qeyd yoxdur»
            // kimi oxunardı və operator səbəbini heç vaxt tapmazdı.
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "WHATS_NEW_LOAD_FAILED");
            StatusMessage = "Jurnal yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public async Task PublishAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Root sessiyasında nəşr edilə bilmir — şirkət seçilməlidir.";
            return;
        }

        var targets = Roles.Where(r => r.IsSelected).Select(r => r.Role).ToArray();

        try
        {
            IsBusy = true;
            var entry = await _whatsNew.PublishAsync(
                _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId, _actor.ActorRole,
                VersionLabel, Title, Body, targets).ConfigureAwait(true);

            StatusMessage = targets.Length == 0
                ? $"«{entry.VersionLabel}» nəşr olundu — hər kəsə görünür."
                : $"«{entry.VersionLabel}» nəşr olundu — {targets.Length} rola görünür.";

            VersionLabel = string.Empty;
            Title = string.Empty;
            Body = string.Empty;
            foreach (var r in Roles) r.IsSelected = false;

            await LoadAsync().ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (StoreScopeViolationException)
        {
            // Nəşr şəbəkə-səviyyəli dəyişiklikdir: mağaza kəsimli aktor onu edə bilməz.
            StatusMessage = "Versiya qeydi yalnız bütün filiallara çıxışı olan aktor tərəfindən nəşr edilə bilər.";
        }
        catch (InvalidOperationException ex)
        {
            // Aqreqatın validasiya mesajları Azərbaycancadır — olduğu kimi göstərilir.
            StatusMessage = ex.Message;
        }
        catch (NotSupportedException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "WHATS_NEW_PUBLISH_FAILED");
            StatusMessage = "Nəşr alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public async Task DeactivateAsync()
    {
        if (SelectedEntry is not { } row)
        {
            StatusMessage = "Əvvəlcə qeyd seçin.";
            return;
        }

        try
        {
            IsBusy = true;
            await _whatsNew.DeactivateAsync(_actor.CurrentScope, _actor.ActorId, row.Id)
                .ConfigureAwait(true);
            StatusMessage = $"«{row.VersionLabel}» arxivləşdirildi — sətir silinmədi.";
            await LoadAsync().ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "WHATS_NEW_DEACTIVATE_FAILED");
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Hədəf rol seçimi — checkbox sətri.</summary>
public partial class RoleOption : ObservableObject
{
    public RoleOption(SystemRole role) => Role = role;

    public SystemRole Role { get; }

    /// <summary>Ekranda görünən ad — rol adları ingiliscədir, etiket isə istifadəçi dilində.</summary>
    public string LabelAz => Role switch
    {
        SystemRole.Root => "Root",
        SystemRole.Ceo => "CEO",
        SystemRole.Admin => "Admin",
        SystemRole.HrAdmin => "HR Admin",
        SystemRole.StoreManager => "Mağaza Meneceri",
        SystemRole.CameraOperator => "Kamera Operatoru",
        SystemRole.Seller => "Satıcı",
        _ => Role.ToString(),
    };

    [ObservableProperty] private bool _isSelected;
}

/// <summary>Jurnalın bir sətri.</summary>
public sealed class WhatsNewRowViewModel
{
    public WhatsNewRowViewModel(WhatsNewEntry entry)
    {
        Id = entry.Id;
        VersionLabel = entry.VersionLabel;
        Title = entry.TitleAz;
        Body = entry.BodyAz;
        PublishedAt = entry.PublishedAt;

        // Boş hədəf «hamı» deməkdir — boş xana göstərmək «heç kim» kimi oxunardı.
        TargetsText = entry.TargetRoles.Count == 0
            ? "Hər kəs"
            : string.Join(", ", entry.TargetRoles.Select(r => r.ToString()));
    }

    public Guid Id { get; }
    public string VersionLabel { get; }
    public string Title { get; }
    public string Body { get; }
    public DateTimeOffset PublishedAt { get; }
    public string TargetsText { get; }

    public string PublishedText => PublishedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
}
