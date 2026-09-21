using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Digest;

/// <summary>
/// SPEC kompas1.md Faza 6 — İcra Xülasəsi konfiqurasiyası.
/// <para>
/// «Boş dövr də göndərilir» qərarı Core-dakı use-case-də tətbiq olunur; UI yalnız KONFİQURASİYAnı
/// yazır (kim alacaq, nə tezliklə, hansı metriklər). Metrik siyahısı boş qalmasın deyə Save
/// düyməsi ən az bir metrik seçilmədikcə söndürülür.
/// </para>
/// </summary>
public partial class ExecutiveDigestConfigViewModel : ObservableObject
{
    private readonly ExecutiveDigestUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<ExecutiveDigestConfigViewModel> _log;

    public ObservableCollection<DigestConfigRow> Configs { get; } = new();
    public ObservableCollection<MetricSelection> MetricChoices { get; } = new();
    public IReadOnlyList<DigestFrequency> FrequencyChoices { get; } = new[]
    {
        DigestFrequency.Daily, DigestFrequency.Weekly, DigestFrequency.Monthly
    };
    /// <summary>
    /// Alıcı rol siyahısı. Saxlanan dəyər <see cref="SystemRole"/>-un ADI-dır
    /// (<c>Ceo</c>, <c>HrAdmin</c>…) — bu, bazadakı mövcud sətirlərin formasıdır və
    /// dəyişdirilsə köhnə konfiqurasiyalar tanınmaz olardı. Ekranda isə azərbaycanca
    /// ad görünür: əvvəl istifadəçi birbaşa «HrAdmin» oxuyurdu.
    /// </summary>
    public IReadOnlyList<RoleRecipientOption> RecipientRoleChoices { get; } =
        RoleDisplayName
            .OptionsFor(new[]
            {
                SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager,
            })
            .Select(o => new RoleRecipientOption(o.Role.ToString(), o.Label))
            .ToList();

    [ObservableProperty] private string _recipientRole = nameof(SystemRole.Ceo);
    [ObservableProperty] private DigestFrequency _frequency = DigestFrequency.Daily;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _canSave;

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

    public ExecutiveDigestConfigViewModel(
        ExecutiveDigestUseCase useCase,
        ICurrentActorContext actor,
        ILogger<ExecutiveDigestConfigViewModel> log)
    {
        _useCase = useCase;
        _actor = actor;
        _log = log;
        foreach (DigestMetric m in Enum.GetValues(typeof(DigestMetric)))
        {
            var sel = new MetricSelection(m);
            sel.PropertyChanged += (_, _) => UpdateCanSave();
            MetricChoices.Add(sel);
        }
        UpdateCanSave();
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Xülasə konfiqurasiyaları yüklənir…";
            var list = await _useCase.ListForManagementAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId);
            Configs.Clear();
            foreach (var c in list) Configs.Add(new DigestConfigRow(c));
            StatusMessage = $"{Configs.Count} konfiqurasiya (aktiv: {Configs.Count(c => c.Config.IsActive)}).";
        }
        catch (UnauthorizedAccessException uex) { StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Digest konfiqurasiyaları alınmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    private void UpdateCanSave() => CanSave = MetricChoices.Any(m => m.IsChecked);

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanSave)
        {
            StatusMessage = "Ən az bir metrik seçin.";
            return;
        }
        try
        {
            IsBusy = true;
            var metrics = MetricChoices.Where(m => m.IsChecked).Select(m => m.Metric).ToList();
            await _useCase.ConfigureAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, RecipientRole, Frequency, metrics);
            StatusMessage = $"Konfiqurasiya yadda saxlanıldı: {Frequency}, {metrics.Count} metrik.";
            await LoadAsync();
        }
        catch (UnauthorizedAccessException uex) { StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Digest konfiqurasiyası yazılmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DeactivateAsync(DigestConfigRow? row)
    {
        if (row?.Config.Id is not Guid id) return;
        var confirm = KompasDialog.Show(
            $"«{row.RecipientRoleLabel}» ({row.FrequencyLabel}) xülasəsi deaktiv edilsin?",
            "Xülasəni söndür", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            await _useCase.DeactivateAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, id);
            StatusMessage = "Konfiqurasiya deaktiv edildi.";
            await LoadAsync();
        }
        catch (UnauthorizedAccessException uex) { StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Digest deactivate uğursuz");
            StatusMessage = UserFacingError.Describe(ex);
        }
    }
}

public partial class MetricSelection : ObservableObject
{
    public MetricSelection(DigestMetric metric)
    {
        Metric = metric;
        LabelAz = metric switch
        {
            DigestMetric.FineCount => "Cərimə sayı",
            DigestMetric.OvertimeHours => "Overtime saatı",
            DigestMetric.TurnoverRisk => "Turnover riski",
            DigestMetric.OpenExceptionCount => "Açıq istisnalar",
            DigestMetric.LateCheckInCount => "Gecikən check-in",
            _ => metric.ToString(),
        };
    }
    public DigestMetric Metric { get; }
    public string LabelAz { get; }
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Açılan siyahı sətri: saxlanan dəyər + ekranda görünən ad.</summary>
public sealed record RoleRecipientOption(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class DigestConfigRow
{
    public DigestConfigRow(ExecutiveDigestConfig c)
    {
        Config = c;
        // Cədvəldə saxlanan dəyər («HrAdmin») deyil, azərbaycanca ad göstərilir.
        RecipientRoleLabel = RoleDisplayName.Describe(c.RecipientRole);
        FrequencyLabel = c.Frequency.LabelAz();
        MetricsLabel = string.Join(", ", c.Metrics);
        LastSentText = c.LastSentAt is DateTimeOffset ls
            ? ls.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "hələ göndərilməyib";
        StatusText = c.IsActive ? "Aktiv" : "Deaktiv";
        StatusToken = c.IsActive ? "State.Success" : "State.Danger";
    }
    public ExecutiveDigestConfig Config { get; }
    public string RecipientRoleLabel { get; }
    public string FrequencyLabel { get; }
    public string MetricsLabel { get; }
    public string LastSentText { get; }
    public string StatusText { get; }
    public string StatusToken { get; }
}
