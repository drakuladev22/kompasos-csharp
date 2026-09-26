using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.BreakGlass;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.BreakGlass;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Security;

/// <summary>
/// BREAK-GLASS — fövqəladə giriş səlahiyyətlərinin idarəsi (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="BreakGlassUseCase"/> və onun Postgres anbarı yazılmışdı,
/// lakin heç bir ekran onlara toxunmurdu. Fövqəladə giriş sorğusu TƏSDİQ PƏNCƏRƏSİ ilə
/// məhduddur (adətən dəqiqələr) — görünməyən sorğu praktikada RƏDD EDİLMİŞ sorğudur. Yəni
/// «bütün adminlər kilidlənəndə açılan ehtiyat qapı» real vəziyyətdə bağlı idi.
/// </para>
///
/// <para>
/// <b>İki bayraq, iki fərqli iş:</b> <c>can_approve_break_glass</c> — etibarlı şəxsin
/// təsdiq/rədd hüququ; <c>can_manage_break_glass</c> — Root-un ləğv etmə və etibarlı şəxs
/// reyestrini görmə hüququ. Ekran hər iki bayrağa görə fərqli düymələr göstərir, qapılar isə
/// use-case-dədir.
/// </para>
/// </summary>
public partial class BreakGlassViewModel : ObservableObject
{
    /// <summary>
    /// Rədd/ləğv səbəbinin minimum uzunluğu — <b>Root parametri DEYİL</b>: fövqəladə giriş
    /// qərarı audit-kritikdir və boş səbəb sonrakı araşdırmanı mənasız edərdi.
    /// </summary>
    public const int MinReasonLength = 10;

    /// <summary>
    /// Təsdiq zamanı verilən səlahiyyət müddəti (dəqiqə) — ekranın defolt təklifi.
    /// Həqiqi hədd aqreqatın öz validasiyasındadır; bura yalnız formanın başlanğıc dəyəridir.
    /// </summary>
    public const int DefaultDurationMinutes = 60;

    private readonly BreakGlassUseCase _breakGlass;
    private readonly IEmployeeDirectory _employees;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<BreakGlassViewModel> _log;

    public ObservableCollection<GrantRowViewModel> Grants { get; } = new();
    public ObservableCollection<TrusteeRowViewModel> Trustees { get; } = new();

    [ObservableProperty] private GrantRowViewModel? _selectedGrant;
    [ObservableProperty] private string _decisionReason = string.Empty;
    [ObservableProperty] private int _durationMinutes = DefaultDurationMinutes;
    [ObservableProperty] private bool _showClosed;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public BreakGlassViewModel(
        BreakGlassUseCase breakGlass,
        IEmployeeDirectory employees,
        ICurrentActorContext actor,
        ILogger<BreakGlassViewModel> log)
    {
        _breakGlass = breakGlass ?? throw new ArgumentNullException(nameof(breakGlass));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Fövqəladə giriş bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            var names = await ResolveNamesAsync(scope).ConfigureAwait(true);
            await ReloadGrantsAsync(scope, names).ConfigureAwait(true);
            await ReloadTrusteesAsync(scope, names).ConfigureAwait(true);

            StatusMessage = Grants.Count == 0
                ? (ShowClosed ? "Heç bir fövqəladə giriş sətri yoxdur." : "Açıq fövqəladə giriş sorğusu yoxdur.")
                : $"{Grants.Count} sətir — {Grants.Count(g => g.IsPending)} təsdiq gözləyir.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage =
                "Bu ekran üçün «Fövqəladə giriş reyestrini idarə et» və ya «Fövqəladə girişi təsdiqlə» icazəsi tələb olunur.";
        }
        catch (NotSupportedException)
        {
            StatusMessage = "Bu quraşdırmada Break-Glass siyahısı dəstəklənmir (anbar portu implementasiya olunmayıb).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BREAK_GLASS_LOAD_FAILED");
            StatusMessage = "Siyahı yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task ReloadGrantsAsync(TenantScope scope, IReadOnlyDictionary<Guid, string> names)
    {
        var rows = await _breakGlass
            .ListGrantsAsync(scope, _actor.ActorId, openOnly: !ShowClosed).ConfigureAwait(true);

        Grants.Clear();
        foreach (var g in rows) Grants.Add(new GrantRowViewModel(g, names));
    }

    private async Task ReloadTrusteesAsync(TenantScope scope, IReadOnlyDictionary<Guid, string> names)
    {
        Trustees.Clear();
        try
        {
            foreach (var t in await _breakGlass.ListTrusteesAsync(scope, _actor.ActorId).ConfigureAwait(true))
                Trustees.Add(new TrusteeRowViewModel(t, names));
        }
        catch (UnauthorizedAccessException)
        {
            // Təsdiqçinin (idarəçi olmayan) etibarlı şəxs reyestrini görmək hüququ YOXDUR.
            // Bu, xəta deyil — siyahı sadəcə boş qalır və ekran işləməyə davam edir.
            _log.LogDebug("BREAK_GLASS_TRUSTEES_FORBIDDEN — aktor idarəçi deyil.");
        }
        catch (NotSupportedException)
        {
            _log.LogDebug("BREAK_GLASS_TRUSTEES_UNSUPPORTED — anbar portu implementasiya olunmayıb.");
        }
    }

    private async Task<Dictionary<Guid, string>> ResolveNamesAsync(TenantScope scope)
    {
        var map = new Dictionary<Guid, string>();
        try
        {
            foreach (var e in await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                map[e.Id] = e.FullName;
        }
        catch (Exception ex)
        {
            // Ad çözülməsə siyahı YENƏ göstərilir — fövqəladə sorğunu gizlətmək daha pisdir.
            _log.LogDebug(ex, "BREAK_GLASS_NAME_RESOLVE_FAILED");
        }
        return map;
    }

    // ─────────────── qərarlar ───────────────

    [RelayCommand]
    public async Task ApproveAsync()
    {
        if (SelectedGrant is not { IsPending: true } row)
        {
            StatusMessage = "Təsdiq üçün «Gözləyir» statusunda sətir seçin.";
            return;
        }

        if (DurationMinutes <= 0)
        {
            StatusMessage = "Səlahiyyət müddəti sıfırdan böyük olmalıdır.";
            return;
        }

        await DecideAsync(
            () => _breakGlass.ApproveGrantAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, _actor.ActorId,
                DurationMinutes),
            okAz: $"{row.RequesterName} üçün {DurationMinutes} dəqiqəlik fövqəladə giriş açıldı.",
            logKey: "BREAK_GLASS_APPROVE_FAILED").ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task RejectAsync()
    {
        if (SelectedGrant is not { IsPending: true } row)
        {
            StatusMessage = "Rədd üçün «Gözləyir» statusunda sətir seçin.";
            return;
        }

        if (DecisionReason.Trim().Length < MinReasonLength)
        {
            StatusMessage = $"Səbəb ən azı {MinReasonLength} simvol olmalıdır.";
            return;
        }

        await DecideAsync(
            () => _breakGlass.RejectGrantAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, _actor.ActorId,
                DecisionReason.Trim()),
            okAz: $"{row.RequesterName} sorğusu rədd edildi.",
            logKey: "BREAK_GLASS_REJECT_FAILED").ConfigureAwait(true);

        DecisionReason = string.Empty;
    }

    [RelayCommand]
    public async Task RevokeAsync()
    {
        if (SelectedGrant is not { IsActive: true } row)
        {
            StatusMessage = "Ləğv üçün «Aktiv» statusunda sətir seçin.";
            return;
        }

        if (DecisionReason.Trim().Length < MinReasonLength)
        {
            StatusMessage = $"Ləğv səbəbi ən azı {MinReasonLength} simvol olmalıdır.";
            return;
        }

        await DecideAsync(
            () => _breakGlass.RevokeGrantAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, _actor.ActorId,
                DecisionReason.Trim()),
            okAz: $"{row.RequesterName} üçün fövqəladə giriş vaxtından əvvəl dayandırıldı.",
            logKey: "BREAK_GLASS_REVOKE_FAILED").ConfigureAwait(true);

        DecisionReason = string.Empty;
    }

    [RelayCommand]
    public async Task ToggleClosedAsync()
    {
        ShowClosed = !ShowClosed;
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task DecideAsync(Func<Task<BreakGlassResult>> action, string okAz, string logKey)
    {
        try
        {
            IsBusy = true;
            var result = await action().ConfigureAwait(true);
            StatusMessage = result.Outcome == BreakGlassOutcome.Ok ? okAz : DescribeAz(result.Outcome);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (StoreScopeViolationException)
        {
            // Break-Glass STRUKTUR olaraq AllStores tələb edir: mağaza kəsimli aktor
            // fövqəladə giriş qərarını verə bilməz.
            StatusMessage = "Fövqəladə giriş qərarı yalnız bütün filiallara çıxışı olan aktor tərəfindən verilə bilər.";
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{Key}", logKey);
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    internal static string DescribeAz(BreakGlassOutcome outcome) => outcome switch
    {
        BreakGlassOutcome.Ok => "Tamamlandı.",
        BreakGlassOutcome.UntrustedClock =>
            "Server saatı doğrulanmayıb — qərar yazılmadı. Fövqəladə girişin müddəti saatdan asılıdır.",
        BreakGlassOutcome.NotTrustee => "Sorğu sahibi etibarlı şəxs siyahısında deyil.",
        BreakGlassOutcome.MonthlyCapExceeded => "Aylıq fövqəladə giriş həddi dolub.",
        BreakGlassOutcome.InvalidReason => "Səbəb qəbul olunmadı — daha ətraflı yazın.",
        BreakGlassOutcome.NotFound => "Sətir tapılmadı — başqası artıq qərar vermiş ola bilər.",
        BreakGlassOutcome.InvalidState => "Sətir artıq qərara bağlanıb və ya müddəti keçib.",
        BreakGlassOutcome.InvalidDuration => "Səlahiyyət müddəti icazəli aralıqdan kənardadır.",
        // Naməlum dəyər GİZLƏDİLMİR: enum genişlənsə ekran susmamalıdır.
        _ => $"Nəticə: {outcome}",
    };
}

/// <summary>Səlahiyyət sətri — status və vaxtlar istifadəçi dilinə burada çevrilir.</summary>
public sealed class GrantRowViewModel
{
    public GrantRowViewModel(BreakGlassGrant grant, IReadOnlyDictionary<Guid, string> names)
    {
        Id = grant.Id;
        RequesterName = names.TryGetValue(grant.RequestedBy, out var r) ? r : "—";
        ApproverName = grant.ApprovedBy is Guid a && names.TryGetValue(a, out var an) ? an : "—";
        Reason = grant.Reason;
        Status = grant.Status;
        RequestedAt = grant.RequestedAt;
        ApprovalExpiresAt = grant.ApprovalExpiresAt;
        ExpiresAt = grant.ExpiresAt;
    }

    public Guid Id { get; }
    public string RequesterName { get; }
    public string ApproverName { get; }
    public string Reason { get; }
    public BreakGlassStatus Status { get; }
    public DateTimeOffset RequestedAt { get; }
    public DateTimeOffset ApprovalExpiresAt { get; }
    public DateTimeOffset? ExpiresAt { get; }

    public bool IsPending => Status == BreakGlassStatus.PendingApproval;
    public bool IsActive => Status == BreakGlassStatus.Active;

    public string StatusAz => Status switch
    {
        BreakGlassStatus.PendingApproval => "Gözləyir",
        BreakGlassStatus.Active => "Aktiv",
        BreakGlassStatus.Rejected => "Rədd edilib",
        BreakGlassStatus.Expired => "Müddəti bitib",
        BreakGlassStatus.Revoked => "Ləğv edilib",
        _ => Status.ToString(),
    };

    public string RequestedText => RequestedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");

    /// <summary>
    /// Təsdiq pəncərəsinin sonu. Bu, ekranın ƏN VACİB sütunudur: pəncərə bağlananda sorğu
    /// təsdiqlənə bilmir və istifadəçi yenidən sorğu göndərməlidir.
    /// </summary>
    public string ApprovalDeadlineText => ApprovalExpiresAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");

    public string ExpiresText => ExpiresAt is { } e ? e.LocalDateTime.ToString("dd.MM.yyyy HH:mm") : "—";
}

/// <summary>Etibarlı şəxs sətri.</summary>
public sealed class TrusteeRowViewModel
{
    public TrusteeRowViewModel(BreakGlassTrustee trustee, IReadOnlyDictionary<Guid, string> names)
    {
        EmployeeName = names.TryGetValue(trustee.EmployeeId, out var n) ? n : "—";
        DesignatedByName = names.TryGetValue(trustee.DesignatedBy, out var d) ? d : "—";
        DesignatedAt = trustee.DesignatedAt;
        IsActive = trustee.IsActive;
    }

    public string EmployeeName { get; }
    public string DesignatedByName { get; }
    public DateTimeOffset DesignatedAt { get; }
    public bool IsActive { get; }

    public string DesignatedText => DesignatedAt.LocalDateTime.ToString("dd.MM.yyyy");
    public string StatusAz => IsActive ? "Aktiv" : "Ləğv edilib";
}
