using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Infrastructure;
using KompasOS.Core.Domain.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.DbSwitch;

/// <summary>
/// SPEC bölmə 2 — Cloud ↔ Private Server keçidi (Root ONLY, can_switch_db).
/// <para>
/// <b>Read-only lock:</b> ekran açılanda cari read-only vəziyyəti oxunur; başqa fasilə davamdadırsa
/// [Keçid Etmə] düyməsi bloklanır və UI vizual olaraq bunu göstərir.
/// </para>
/// <para>
/// <b>Double-confirm:</b> istifadəçi əvvəl [Bağlantını Test Et] etməli, sonra
/// «TƏSDİQLƏ» modaldan «TƏSDİQ EDİRƏM» yazmalıdır (yanlış klikləri süzür).
/// Rollback şərtləri (checksum uyğunsuzluğu / istisna / pəncərə bitir) tam avtomatikdir —
/// use case idarə edir.
/// </para>
/// </summary>
public partial class DbSwitchViewModel : ObservableObject
{
    private const int DefaultWindowMinutes = 30;
    private const int DefaultDrainTimeoutSeconds = 60;

    private readonly IDbEndpointRepository _endpoints;
    private readonly IReadOnlyModeController _readOnly;
    private readonly IOfflineBufferDrain _buffer;
    private readonly IDatabaseMigrator _migrator;
    private readonly DbSwitchUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<DbSwitchViewModel> _log;

    public ObservableCollection<DbEndpointRowViewModel> Endpoints { get; } = new();

    [ObservableProperty] private DbEndpointRowViewModel? _selectedSource;
    [ObservableProperty] private DbEndpointRowViewModel? _selectedDestination;
    [ObservableProperty] private int _windowMinutes = DefaultWindowMinutes;
    [ObservableProperty] private int _drainTimeoutSeconds = DefaultDrainTimeoutSeconds;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExecuteSwitch))]
    private bool _isReadOnlyLocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExecuteSwitch))]
    private bool _isBusy;

    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _lastReport;

    /// <summary>Read-only kilidi vaxtı və ya iş görülərkən Execute düyməsi bloklanır.</summary>
    public bool CanExecuteSwitch => !IsBusy && !IsReadOnlyLocked;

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

    public DbSwitchViewModel(
        IDbEndpointRepository endpoints, IReadOnlyModeController readOnly,
        IOfflineBufferDrain buffer, IDatabaseMigrator migrator,
        DbSwitchUseCase useCase, ICurrentActorContext actor,
        ILogger<DbSwitchViewModel> log)
    {
        _endpoints = endpoints;
        _readOnly = readOnly;
        _buffer = buffer;
        _migrator = migrator;
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Endpoint kataloqu yüklənir…";

            var list = await _endpoints.ListAsync(_actor.CurrentScope);
            var active = await _endpoints.GetActiveAsync(_actor.CurrentScope);
            Endpoints.Clear();
            foreach (var e in list.OrderBy(e => e.Kind).ThenBy(e => e.DisplayName))
                Endpoints.Add(new DbEndpointRowViewModel(e, active?.Id == e.Id));

            SelectedSource = Endpoints.FirstOrDefault(e => e.IsActive) ?? Endpoints.FirstOrDefault();
            SelectedDestination = Endpoints.FirstOrDefault(e => !e.IsActive);

            IsReadOnlyLocked = await _readOnly.IsReadOnlyAsync(_actor.CurrentScope);
            var pending = await _buffer.PendingCountAsync(_actor.CurrentScope);
            StatusMessage = IsReadOnlyLocked
                ? "Sistem hazırda read-only rejimdədir — başqa fasilə davam edir."
                : pending > 0
                    ? $"{pending} sinxronlaşmamış offline yazı var — keçid boşaltmadan başlamayacaq."
                    : "Sistem hazırdır.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "DB endpoint kataloqu yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (SelectedDestination is null)
        {
            KompasDialog.Show("Hədəf endpoint seçilməlidir.", "Test",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            IsBusy = true;
            StatusMessage = $"«{SelectedDestination.DisplayName}» üçün pre-flight barmaq izi hesablanır…";
            var checksum = await _migrator.ChecksumAsync(_actor.CurrentScope, SelectedDestination.Endpoint);
            KompasDialog.Show(
                $"Endpoint əlçatandır. Pre-flight checksum: {checksum}",
                "Bağlantı uğurludur", MessageBoxButton.OK, MessageBoxImage.Information);
            StatusMessage = $"«{SelectedDestination.DisplayName}» — əlçatan.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Endpoint testi uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex, "Bağlantı alınmadı"), "Test uğursuz",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusMessage = "Endpoint əlçatan deyil.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ExecuteSwitchAsync()
    {
        if (SelectedSource is null || SelectedDestination is null)
        {
            KompasDialog.Show("Mənbə və hədəf endpoint seçilməlidir.", "Keçid",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (SelectedSource.Endpoint.Id == SelectedDestination.Endpoint.Id)
        {
            KompasDialog.Show("Mənbə və hədəf endpoint eyni ola bilməz.", "Keçid",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (IsReadOnlyLocked)
        {
            KompasDialog.Show("Sistem artıq read-only rejimindədir — yeni keçid başladıla bilməz.",
                "Bloklandı", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        MigrationPlan plan;
        try
        {
            plan = MigrationPlan.Create(SelectedSource.Endpoint, SelectedDestination.Endpoint,
                WindowMinutes, DrainTimeoutSeconds);
        }
        catch (Exception ex)
        {
            KompasDialog.Show(UserFacingError.Describe(ex), "Plan yaradıla bilmədi",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var warnings = await _useCase.PreflightAsync(ScopeTenantId, _actor.ActorId, plan);
            var preflightText = warnings.Count == 0
                ? "Pre-flight xəbərdarlıqları yoxdur."
                : "Diqqət:\n • " + string.Join("\n • ", warnings);

            var firstConfirm = KompasDialog.Show(
                $"«{SelectedSource.DisplayName}» → «{SelectedDestination.DisplayName}» keçidi başlansın?\n\n" +
                $"Pəncərə: {WindowMinutes} dəq, drain: {DrainTimeoutSeconds}s.\n\n" +
                preflightText,
                "Baza keçidi — TƏSDİQ",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (firstConfirm != MessageBoxResult.Yes) return;

            var reason = KompasOS.UI.Views.Shared.ReasonInputWindow.Prompt(
                "İkinci təsdiq",
                "Bu əməliyyat bütün istifadəçiləri müvəqqəti bloklayacaq. Davam etmək üçün «TƏSDİQ EDİRƏM» yazın (minimum 10 simvol):",
                minLength: 10,
                hint: "TƏSDİQ EDİRƏM",
                multiline: false);
            if (reason is null) return;
            if (!reason.Contains("TƏSDİQ", StringComparison.OrdinalIgnoreCase))
            {
                KompasDialog.Show("Təsdiq mətni tanınmadı — keçid ləğv edildi.",
                    "Ləğv edildi", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            StatusMessage = "Keçid icrada… (read-only aktivdir)";
            IsReadOnlyLocked = true;
            var report = await _useCase.ExecuteAsync(ScopeTenantId, _actor.ActorId, plan);

            LastReport = BuildReportLine(report);
            StatusMessage = report.Succeeded
                ? $"Keçid tamamlandı: aktiv endpoint «{report.ActiveTargetAfter.DisplayName}»."
                : report.Status == MigrationStatus.RolledBack
                    ? $"Keçid geri qaytarıldı: {report.RollbackReason}. Aktiv mənbə qaldı."
                    : $"UĞURSUZ: {report.RollbackReason}";
            KompasDialog.Show(LastReport, "Miqrasiya hesabatı",
                MessageBoxButton.OK,
                report.Succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (UnauthorizedAccessException uex)
        {
            KompasDialog.Show(uex.Message, "İcazə yoxdur", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "DB keçidi uğursuz oldu");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
            await LoadAsync();
        }
    }

    private static string BuildReportLine(MigrationReport report)
    {
        var phase = report.FailedPhase is null ? "-" : report.FailedPhase.ToString()!;
        var checksums = report.Checksums is null
            ? "checksum: -"
            : $"pre: {report.Checksums.Preflight ?? "-"} / post: {report.Checksums.Postflight ?? "-"} ({(report.Checksums.Matched ? "uyğun" : "FƏRQLİ")})";
        return $"Status: {report.Status}\nFailed phase: {phase}\nBuffer boşaldıldı: {report.BufferFlushed}\n{checksums}\nRollback səbəbi: {report.RollbackReason ?? "-"}";
    }
}

public sealed class DbEndpointRowViewModel
{
    public DbEndpointRowViewModel(DbEndpoint endpoint, bool isActive)
    {
        Endpoint = endpoint;
        IsActive = isActive;
    }

    public DbEndpoint Endpoint { get; }
    public bool IsActive { get; }
    public string DisplayName => Endpoint.DisplayName;
    public string KindAz => Endpoint.Kind switch
    {
        DbEndpointKind.Cloud => "Bulud",
        DbEndpointKind.PrivateServer => "Özəl server",
        _ => Endpoint.Kind.ToString(),
    };
    public string MaskedConnection => Endpoint.MaskedConnectionString;
    public string StatusAz => IsActive ? "AKTİV" : "Boşdur";
    public string StatusToken => IsActive ? "State.Success" : "State.Info";
}
