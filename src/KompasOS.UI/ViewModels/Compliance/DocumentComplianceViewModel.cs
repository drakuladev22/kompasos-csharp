using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Documents;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Compliance;

/// <summary>
/// SPEC Faza 7 — Bloklayıcı sənədlərin cari uyğunluq hesabatı.
/// <see cref="DocumentComplianceUseCase"/> heç bir icazə yoxlamır (fail-open məsləhət);
/// ekranın özü matrisdən HR/CanManageEmployeeDocuments qrupu üçün açılır.
/// </summary>
public partial class DocumentComplianceViewModel : ObservableObject
{
    private readonly IEmployeeDirectory _directory;
    private readonly DocumentComplianceUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<DocumentComplianceViewModel> _log;

    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public ObservableCollection<EmployeeChoice> Employees { get; } = new();
    public ObservableCollection<ComplianceRow> Findings { get; } = new();

    [ObservableProperty] private EmployeeChoice? _selectedEmployee;
    [ObservableProperty] private int _expiryWarningDays = DocumentRuleEvaluator.DefaultExpiryWarningDays;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private int _blockingCount;
    [ObservableProperty] private int _expiringCount;

    public DocumentComplianceViewModel(
        IEmployeeDirectory directory,
        DocumentComplianceUseCase useCase,
        ICurrentActorContext actor,
        ILogger<DocumentComplianceViewModel> log)
    {
        _directory = directory;
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər yüklənir…";
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);
            Employees.Clear();
            foreach (var e in list.OrderBy(e => e.FullName))
                Employees.Add(new EmployeeChoice(e.Id, e.FullName));

            if (Employees.Count > 0 && SelectedEmployee is null)
                SelectedEmployee = Employees.First();
            else if (SelectedEmployee is not null)
                await LoadFindingsAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı yüklənmədi");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedEmployeeChanged(EmployeeChoice? value) => _ = LoadFindingsAsync();

    partial void OnExpiryWarningDaysChanged(int value)
    {
        if (value <= 0) return;
        _ = LoadFindingsAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadFindingsAsync();

    private async Task LoadFindingsAsync()
    {
        Findings.Clear();
        BlockingCount = 0;
        ExpiringCount = 0;
        if (SelectedEmployee is null) return;

        try
        {
            IsBusy = true;
            StatusMessage = $"«{SelectedEmployee.FullName}» üçün sənədlər yoxlanılır…";
            var window = ExpiryWarningDays > 0 ? ExpiryWarningDays : DocumentRuleEvaluator.DefaultExpiryWarningDays;
            var findings = await _useCase.ReviewAsync(ScopeTenantId, SelectedEmployee.Id, window);
            foreach (var f in findings)
                Findings.Add(new ComplianceRow(f));
            BlockingCount = Findings.Count(f => f.IsBlocking);
            ExpiringCount = Findings.Count - BlockingCount;
            StatusMessage = Findings.Count == 0
                ? "Bloklayıcı problem tapılmadı — bütün bloklayıcı sənədlər aktivdir."
                : $"{Findings.Count} tapıntı ({BlockingCount} bloklayır, {ExpiringCount} xəbərdarlıq).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Uyğunluq hesabatı alınmadı");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }
}

public sealed class ComplianceRow
{
    public ComplianceRow(DocumentRuleFinding f)
    {
        DocType = f.DocType;
        DocNumber = string.IsNullOrWhiteSpace(f.DocNumber) ? "—" : f.DocNumber!;
        ExpiryText = f.ExpiryDate.ToString("dd.MM.yyyy");
        IsBlocking = f.IsBlockingNow;
        SeverityText = f.Severity == DocumentFindingSeverity.Expired ? "MÜDDƏTİ BİTİB" : "Yaxınlaşır";
        StatusColor = IsBlocking ? "State.Danger" : "State.Warning";
        DaysText = f.DaysUntilExpiry >= 0
            ? $"{f.DaysUntilExpiry} gün qaldı"
            : $"{-f.DaysUntilExpiry} gün əvvəl bitib";
    }

    public string DocType { get; }
    public string DocNumber { get; }
    public string ExpiryText { get; }
    public bool IsBlocking { get; }
    public string SeverityText { get; }
    public string StatusColor { get; }
    public string DaysText { get; }
}
