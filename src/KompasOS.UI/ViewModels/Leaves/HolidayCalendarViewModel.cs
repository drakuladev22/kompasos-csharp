using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Leaves;

/// <summary>
/// FAZA 6 — rəsmi bayram təqvimi ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> təqvim portu, Postgres oxucusu, DDL və gün sayımına bağlanma
/// yazılmışdı — LAKİN cədvələ sətir SALAN heç bir yol yox idi. Bayram dəstəyi
/// HƏRƏKƏTSİZ qalırdı: doldurma yalnız əl ilə SQL ilə mümkün idi.
/// </para>
///
/// <para>
/// <b>Ekran NİYƏ İL-İL işləyir:</b> bayram tarixləri hər il fərmanla dəyişir (Novruz və
/// Qurban sürüşür, həftəsonuna düşən bayram iş gününə keçirilir). «Bütün illər» siyahısı
/// HR-ə hansı ilin doldurulduğunu göstərməzdi — halbuki yeganə vacib sual budur.
/// </para>
///
/// <para>
/// <b>KEÇMİŞ tarixə bayram əlavə etmək təsdiqlənmiş məzuniyyəti GERİ HESABLAMIR</b> —
/// bax <see cref="HolidayCalendarUseCase"/>. Ekran bunu açıq yazır ki, HR avtomatik
/// qaytarma gözləməsin və balansı əl ilə düzəltməli olduğunu bilsin.
/// </para>
/// </summary>
public partial class HolidayCalendarViewModel : ObservableObject
{
    private readonly HolidayCalendarUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<HolidayCalendarViewModel> _log;

    public ObservableCollection<PublicHoliday> Holidays { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private PublicHoliday? _selected;

    /// <summary>Göstərilən il. Defolt cari il — HR ən çox onu doldurur.</summary>
    [ObservableProperty] private int _year = DateTime.Today.Year;

    // ── yeni bayram formu ──
    [ObservableProperty] private DateTime _newDate = DateTime.Today;
    [ObservableProperty] private string _newTitle = string.Empty;

    /// <summary>Həftəsonuna düşdüyü üçün KEÇİRİLMİŞ iş günü.</summary>
    [ObservableProperty] private bool _newIsObserved;

    public static int MinTitleLength => HolidayCalendarUseCase.MinTitleLength;

    /// <summary>
    /// «Görmək = səlahiyyət». Marşrut qapısı da EYNİ flag-dədir — ikisi ayrılsa
    /// <c>MenuRouteParityTests</c> sınar.
    /// </summary>
    public bool CanManage => _actor.HasPermission(Permission.CanManageLeaveBalances);

    public HolidayCalendarViewModel(
        HolidayCalendarUseCase useCase,
        ICurrentActorContext actor,
        ILogger<HolidayCalendarViewModel> log)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = null;
        try
        {
            var rows = await _useCase.ListYearAsync(_actor.ActingScope, Year).ConfigureAwait(true);

            Holidays.Clear();
            foreach (var h in rows) Holidays.Add(h);
            Selected = null;

            if (Holidays.Count == 0)
                // «Boş» ilə «oxunmadı» fərqi vacibdir: boş təqvim səhv DEYİL, lakin
                // nəticəsi var — həmin il məzuniyyət sayımı bayramsız gedir.
                StatusMessage =
                    $"{Year} üçün bayram yazılmayıb — bu ildə məzuniyyət sayımı yalnız " +
                    "şənbə/bazarı çıxaracaq.";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "HOLIDAY_CALENDAR_LOAD_FAILED year={Year}", Year);
            StatusMessage = UserFacingError.Describe(ex, "Təqvim oxunmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>İl dəyişəndə siyahı avtomatik yenilənir — «Yenilə» basmaq lazım deyil.</summary>
    partial void OnYearChanged(int value) => _ = LoadAsync();

    [RelayCommand]
    private Task AddAsync() => MutateAsync(() => _useCase.AddAsync(
        _actor.ActingScope, _actor.ActorId,
        DateOnly.FromDateTime(NewDate), NewTitle, NewIsObserved));

    [RelayCommand]
    private Task RemoveAsync()
    {
        var selected = Selected;
        if (selected is null)
        {
            StatusMessage = "Əvvəlcə silinəcək bayramı seçin.";
            return Task.CompletedTask;
        }
        return MutateAsync(() => _useCase.RemoveAsync(
            _actor.ActingScope, _actor.ActorId, selected.Date));
    }

    private async Task MutateAsync(Func<Task<HolidayResult>> action)
    {
        if (IsBusy) return;

        // Səlahiyyət RUNTIME-da da yoxlanılır (use case özü də yoxlayır) — menyu
        // qapısından sonra fərdi DENY override qüvvəyə minə bilər.
        if (!CanManage) { StatusMessage = "Bu əməliyyat üçün səlahiyyətiniz yoxdur."; return; }

        IsBusy = true;
        StatusMessage = null;
        string? message;
        try
        {
            var result = await action().ConfigureAwait(true);
            message = result.MessageAz;

            if (result.Succeeded)
            {
                NewTitle = string.Empty;
                NewIsObserved = false;
            }
        }
        catch (NotSupportedException ex)
        {
            // Cədvəl hələ yaradılmayıb — səbəb operatora AÇIQ deyilir, «xəta» yox.
            message = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "HOLIDAY_CALENDAR_MUTATION_FAILED");
            message = UserFacingError.Describe(ex, "Əməliyyat alınmadı");
        }
        finally
        {
            IsBusy = false;
        }

        // Nəticə LOKAL saxlanılır: `LoadAsync` `StatusMessage`-i sıfırlayır, ona görə
        // birbaşa yazsaydıq operator nəticəni heç vaxt görməzdi.
        await LoadAsync().ConfigureAwait(true);
        StatusMessage = message;
    }
}
