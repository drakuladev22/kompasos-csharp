using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Security;

/// <summary>
/// AÇIQ SESSİYALAR — kim harada daxil qalıb və uzaqdan çıxarılması (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>can_revoke_sessions</c> bayrağı kataloqda vardı, sessiya
/// aqreqatında <c>Revoke</c> metodu vardı, anbar onu yaza bilirdi — lakin nə siyahı metodu,
/// nə use-case, nə də ekran mövcud idi. Oğurlanmış noutbukdakı açıq sessiyanı dayandırmağın
/// YEGANƏ yolu bazaya əl ilə <c>UPDATE</c> yazmaq idi.
/// </para>
///
/// <para>
/// <b>Token hash EKRANDA GÖSTƏRİLMİR:</b> o, sessiyanın açarının törəməsidir və ekranda
/// göstərilməsi (skrinşot, çiyin üstündən baxış) lazımsız risk yaradır. Sətir kimliyi üçün
/// <c>id</c>-nin qısa forması kifayətdir.
/// </para>
/// </summary>
public partial class SessionManagementViewModel : ObservableObject
{
    private readonly SessionManagementUseCase _sessions;
    private readonly IEmployeeDirectory _employees;
    private readonly ICurrentActorContext _actor;
    private readonly ISessionLifecycle? _lifecycle;
    private readonly ILogger<SessionManagementViewModel> _log;

    public ObservableCollection<SessionRowViewModel> Sessions { get; } = new();

    [ObservableProperty] private SessionRowViewModel? _selectedSession;
    [ObservableProperty] private string _revokeReason = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public SessionManagementViewModel(
        SessionManagementUseCase sessions,
        IEmployeeDirectory employees,
        ICurrentActorContext actor,
        ILogger<SessionManagementViewModel> log,
        ISessionLifecycle? lifecycle = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        // Opsionaldır: yalnız «bu sessiya» işarəsi və öz sessiyanın DƏRHAL bitməsi üçün
        // lazımdır. Yoxdursa ekran yenə işləyir — sadəcə öz sətri ayrılmır.
        _lifecycle = lifecycle;
    }

    [RelayCommand]
    public Task LoadAsync() => ReloadAsync(resultMessage: null);

    /// <summary>
    /// Siyahını yenidən oxuyur. <paramref name="resultMessage"/> verilibsə status sətrində
    /// SAXLANILIR — sayğac mətninin ÖNÜNDƏ.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> «Sessiyanı dayandır» nəticəsini yazıb dərhal siyahını yeniləyirdi,
    /// yeniləmə isə status sətrini «N açıq sessiya» ilə ƏVƏZ edirdi. Operator «dayandırıldı»
    /// təsdiqini heç vaxt görmürdü və əməliyyatın işləmədiyini düşünürdü.
    /// </para>
    /// </summary>
    private async Task ReloadAsync(string? resultMessage)
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Sessiyalar bir şirkətə aiddir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            var names = await ResolveNamesAsync(scope).ConfigureAwait(true);
            var rows = await _sessions.ListActiveAsync(scope, _actor.ActorId).ConfigureAwait(true);
            var current = _lifecycle?.CurrentSessionId;

            Sessions.Clear();
            foreach (var s in rows)
                Sessions.Add(new SessionRowViewModel(
                    s, names.TryGetValue(s.UserId, out var n) ? n : "—", isCurrent: s.Id == current));

            var summary = Sessions.Count == 0
                ? "Açıq sessiya yoxdur."
                : $"{Sessions.Count} açıq sessiya.";
            StatusMessage = resultMessage is null ? summary : resultMessage + " " + summary;
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu ekran üçün «Sessiyaları uzaqdan ləğv et» icazəsi tələb olunur.";
        }
        catch (NotSupportedException)
        {
            StatusMessage = "Bu quraşdırmada sessiya siyahısı dəstəklənmir (anbar portu implementasiya olunmayıb).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SESSION_LIST_FAILED");
            StatusMessage = "Sessiyalar yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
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
            // Ad çözülməsə siyahı YENƏ göstərilir — açıq sessiyanı gizlətmək daha pisdir.
            _log.LogDebug(ex, "SESSION_NAME_RESOLVE_FAILED");
        }
        return map;
    }

    [RelayCommand]
    public async Task RevokeAsync()
    {
        if (SelectedSession is not { } row)
        {
            StatusMessage = "Əvvəlcə sessiya seçin.";
            return;
        }

        if (RevokeReason.Trim().Length < SessionManagementUseCase.MinRevokeReasonLength)
        {
            StatusMessage =
                $"Ləğv səbəbi ən azı {SessionManagementUseCase.MinRevokeReasonLength} simvol olmalıdır.";
            return;
        }

        try
        {
            IsBusy = true;
            var ok = await _sessions.RevokeAsync(
                _actor.CurrentScope, _actor.ActorId, row.Id, RevokeReason.Trim()).ConfigureAwait(true);

            // `false` sükutla uğur sayılmır: sessiya artıq bağlanmış ola bilər və operator
            // «dayandırdım» görüb yoxlamağı dayandırardı.
            var result = ok
                ? $"{row.UserName} sessiyası dayandırıldı — həmin kompüterdə proqram ən geci bir "
                  + "dəqiqəyə giriş ekranına qayıdacaq."
                : "Sessiya dəyişmədi — artıq bağlanmış və ya tapılmamış ola bilər.";

            _log.LogInformation("SESSION_REVOKE_REQUESTED sid={Sid} ok={Ok} own={Own}", row.Id, ok, row.IsCurrent);
            RevokeReason = string.Empty;

            // ÖZ sessiyasını dayandıran operator DƏRHAL çıxır — 60 saniyəlik taymeri gözləmək
            // «dayandırdım, amma hələ içəridəyəm» ziddiyyətini yaradardı. Yoxlama adi yolla
            // gedir (`SessionEnded` → giriş ekranı), ayrıca çıxış kodu yazılmır.
            if (ok && row.IsCurrent && _lifecycle is not null)
            {
                StatusMessage = result;
                await _lifecycle.CheckNowAsync().ConfigureAwait(true);
                return;
            }

            await ReloadAsync(result).ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (ArgumentException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            // «Server saatı doğrulanmayıb» — istifadəçi dilində, olduğu kimi göstərilir.
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SESSION_REVOKE_FAILED");
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Bir açıq sessiyanın sətri.</summary>
public sealed class SessionRowViewModel
{
    public SessionRowViewModel(AuthSession session, string userName, bool isCurrent = false)
    {
        Id = session.Id;
        IsCurrent = isCurrent;
        // Öz sətri ayrılır: operator səhvən ÖZ sessiyasını dayandırıb «niyə çıxdım?» sualı
        // ilə qalmasın.
        UserName = isCurrent ? userName + " (siz — bu sessiya)" : userName;
        Context = session.Context;
        IssuedAt = session.IssuedAt;
        LastSeenAt = session.LastSeenAt;
        ExpiresAt = session.ExpiresAt;
        AbsoluteExpiry = session.AbsoluteExpiry;
        MachineName = string.IsNullOrWhiteSpace(session.MachineName) ? "—" : session.MachineName!;
        IpAddress = string.IsNullOrWhiteSpace(session.IpAddress) ? "—" : session.IpAddress!;
    }

    public Guid Id { get; }

    /// <summary>Bu sətir ekranı açan proqramın ÖZ sessiyasıdır.</summary>
    public bool IsCurrent { get; }

    public string UserName { get; }
    public SessionContext Context { get; }
    public DateTimeOffset IssuedAt { get; }
    public DateTimeOffset LastSeenAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public DateTimeOffset AbsoluteExpiry { get; }
    public string MachineName { get; }
    public string IpAddress { get; }

    /// <summary>Sətir kimliyi — token hash DEYİL (bax ViewModel başlığı).</summary>
    public string ShortId => Id.ToString()[..8];

    public string ContextAz => Context switch
    {
        SessionContext.AdminPanel => "Admin paneli",
        SessionContext.CameraDashboard => "Kamera paneli",
        SessionContext.Kiosk => "Kiosk",
        // Naməlum dəyər GİZLƏDİLMİR: enum genişlənsə ekran xam adı göstərməlidir.
        _ => Context.ToString(),
    };

    public string IssuedText => IssuedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
    public string LastSeenText => LastSeenAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
    public string ExpiresText => ExpiresAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");

    /// <summary>
    /// Hərəkətsizlik müddəti — «bu sessiya unudulub?» sualının cavabı. Təhlükəsizlik
    /// baxımından ən vacib sütun budur: aylardır toxunulmayan açıq sessiya risk siqnalıdır.
    /// </summary>
    public int IdleMinutes => Math.Max(0, (int)(DateTimeOffset.UtcNow - LastSeenAt).TotalMinutes);
}
