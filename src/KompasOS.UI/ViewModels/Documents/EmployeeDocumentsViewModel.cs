using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Documents;

/// <summary>
/// SPEC Faza 7 — İşçi sənədləri (müqavilə, tibbi arayış, sertifikat, vəs.) idarəetməsi.
/// <see cref="EmployeeDocumentsUseCase"/>-ə həvalə edir; icazə <see cref="Permission.CanManageEmployees"/>.
/// <para>
/// <b>Fiziki DELETE yoxdur:</b> «Sil» düyməsi yerinə «Deaktiv et» — soft delete səbəb tələb edir
/// (minimum <see cref="EmployeeDocument.MinDeactivationReasonLength"/> simvol). Müddəti bitmiş
/// sənəd keçmiş qərarlarını sübut edir və tarixçədə qalır.
/// </para>
/// <para>
/// <b>Xəbərdarlıq pəncərəsi (14 gün):</b> <see cref="EmployeeDocumentsUseCase.ListExpiringAsync"/>
/// asOf + windowDays arasında müddəti bitəcək sənədləri gətirir (aktor yoxdur — planlayıcı işidir).
/// </para>
/// </summary>
public partial class EmployeeDocumentsViewModel : ObservableObject
{
    private const int ExpiryWindowDays = 14;

    private readonly IEmployeeDirectory _directory;
    private readonly IEmployeeDocumentRepository _repo;
    private readonly EmployeeDocumentsUseCase _docs;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<EmployeeDocumentsViewModel> _log;

    public ObservableCollection<EmployeeChoice> Employees { get; } = new();
    public ObservableCollection<DocumentRow> Documents { get; } = new();
    public ObservableCollection<DocumentRow> Expiring { get; } = new();

    [ObservableProperty] private EmployeeChoice? _selectedEmployee;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope.</summary>
    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public EmployeeDocumentsViewModel(
        IEmployeeDirectory directory,
        IEmployeeDocumentRepository repo,
        EmployeeDocumentsUseCase docs,
        ICurrentActorContext actor,
        ILogger<EmployeeDocumentsViewModel> log)
    {
        _directory = directory;
        _repo = repo;
        _docs = docs;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər və müddəti bitən sənədlər yüklənir…";

            var list = await _directory.ListActiveAsync(_actor.CurrentScope);
            Employees.Clear();
            foreach (var s in list.OrderBy(s => s.FullName))
                Employees.Add(new EmployeeChoice(s.Id, s.FullName));

            var expiring = await _docs.ListExpiringAsync(ScopeTenantId, ExpiryWindowDays);
            Expiring.Clear();
            foreach (var d in expiring.OrderBy(d => d.ExpiryDate))
                Expiring.Add(new DocumentRow(d));

            if (Employees.Count > 0 && SelectedEmployee is null)
                SelectedEmployee = Employees.First();

            StatusMessage = $"{Expiring.Count} sənəd {ExpiryWindowDays} gün ərzində müddəti bitir.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Sənəd siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedEmployeeChanged(EmployeeChoice? value) => _ = LoadDocumentsAsync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task LoadDocumentsAsync()
    {
        Documents.Clear();
        if (SelectedEmployee is null) return;
        try
        {
            IsBusy = true;
            var list = await _repo.ListForEmployeeAsync(_actor.CurrentScope, SelectedEmployee.Id);
            foreach (var d in list.OrderByDescending(d => d.IsActive).ThenBy(d => d.DocType))
                Documents.Add(new DocumentRow(d));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi sənədləri yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    private bool CanManage() =>
        PermissionCatalog.DefaultsByRole[_actor.ActorRole].Contains(Permission.CanManageEmployees);

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task AddDocument()
    {
        if (SelectedEmployee is null) return;

        var type = ReasonInputWindow.Prompt(
            "Sənəd növü",
            "Növ kodu (MUQAVILE, SAGLAMLIQ, SERTIFIKAT, ...). Yaradılışdan sonra dəyişmir.",
            EmployeeDocument.MinDocTypeLength);
        if (type is null) return;

        var number = ReasonInputWindow.Prompt(
            "Sənəd nömrəsi",
            "Sənəd nömrəsi (istəyə bağlı, boş qoyulur olur — «-» yazın atmaq üçün).",
            minLength: 1);

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var doc = await _docs.AddAsync(
                ScopeTenantId, actor, SelectedEmployee.Id,
                type, number == "-" ? null : number, fileRef: null,
                expiryDate: null, isBlocking: false);
            StatusMessage = $"Əlavə edildi: {doc.DocType} ({doc.Id.ToString("N")[..8]}).";
            await LoadDocumentsAsync();
        }
        catch (Exception ex) { Warn(ex, "Sənəd əlavəsi uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ToggleBlocking(DocumentRow row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _docs.UpdateAsync(
                ScopeTenantId, actor, row.Id,
                row.Document.DocNumber, row.Document.ExpiryDate, !row.Document.IsBlocking);
            StatusMessage = $"«{row.DocType}» → bloklayıcı: {(!row.Document.IsBlocking)}.";
            await LoadDocumentsAsync();
        }
        catch (Exception ex) { Warn(ex, "Yeniləmə uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Deactivate(DocumentRow row)
    {
        if (row is null) return;
        if (!row.Document.IsActive)
        {
            MessageBox.Show("Sənəd artıq deaktivdir.", "Deaktiv sənəd",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var reason = ReasonInputWindow.Prompt(
            "Sənədi deaktiv et",
            $"«{row.DocType}» sənədi soft-delete edilir. Səbəb " +
            $"(minimum {EmployeeDocument.MinDeactivationReasonLength} simvol):",
            EmployeeDocument.MinDeactivationReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _docs.DeactivateAsync(ScopeTenantId, actor, row.Id, reason);
            StatusMessage = $"Deaktiv edildi: {row.DocType}.";
            await LoadDocumentsAsync();
        }
        catch (Exception ex) { Warn(ex, "Deaktivasiya uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        return new Employee(
            employeeId: _actor.ActorId,
            tenantId: ScopeTenantId,
            position: position,
            name: new EmployeeName("Aktor", "Sessiya"),
            hasPassword: true);
    }

    private void Warn(Exception ex, string title)
    {
        _log.LogWarning(ex, title);
        MessageBox.Show(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed record EmployeeChoice(Guid Id, string FullName)
{
    public override string ToString() => FullName;
}

public sealed class DocumentRow
{
    public DocumentRow(EmployeeDocument doc)
    {
        Document = doc;
        Id = doc.Id;
        DocType = doc.DocType;
        DocNumber = doc.DocNumber ?? "—";
        ExpiryText = doc.ExpiryDate?.ToString("dd.MM.yyyy") ?? "Müddətsiz";
        BlockingText = doc.IsBlocking ? "Bloklayıcı" : "Xəbərdarlıq";
        StatusText = doc.IsActive ? "Aktiv" : "Deaktiv";
        IsActive = doc.IsActive;
    }
    public EmployeeDocument Document { get; }
    public Guid Id { get; }
    public string DocType { get; }
    public string DocNumber { get; }
    public string ExpiryText { get; }
    public string BlockingText { get; }
    public string StatusText { get; }
    public bool IsActive { get; }
}
