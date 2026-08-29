using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace KompasOS.UI.ViewModels.Profile;

/// <summary>
/// SPEC v2 Faza 2.8 — İşçi profil paneli (self + admin baxış). Həssas sahələr
/// (məsələn <see cref="EmployeeProfileView.DateOfBirth"/>) icazə yoxdursa
/// <see cref="EmployeeProfileUseCase"/>-də süzülür — UI onları hər halda göstərməyəcək,
/// çünki VM boş dəyəri yalnız «—» ilə render edir.
/// <para>
/// <b>Görmək = səlahiyyət:</b> hər kəs öz profilini görür; başqasının profili üçün
/// <see cref="Permission.CanViewEmployeeReports"/> tələb olunur. Mağaza Meneceri
/// yalnız öz mağazasının işçilərini seçə bilir (UC-də iki-qat yoxlanılır).
/// </para>
/// </summary>
public partial class EmployeeProfileViewModel : ObservableObject
{
    private readonly IEmployeeDirectory _directory;
    private readonly IEmployeeRepository _repo;
    private readonly EmployeeProfileUseCase _profile;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<EmployeeProfileViewModel> _log;

    public ObservableCollection<EmployeeChoice> Candidates { get; } = new();

    [ObservableProperty] private EmployeeChoice? _selected;
    [ObservableProperty] private string? _fullName;
    [ObservableProperty] private string? _roleNameAz;
    [ObservableProperty] private string? _storeText;
    [ObservableProperty] private string? _hireDateText;
    [ObservableProperty] private string? _dateOfBirthText;
    [ObservableProperty] private string? _statusText;
    [ObservableProperty] private string? _photoUrl;
    [ObservableProperty] private BitmapImage? _photoPreview;
    [ObservableProperty] private bool _hasPhotoPreview;
    [ObservableProperty] private bool _isSelf;
    [ObservableProperty] private bool _canSeeDateOfBirth;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope.</summary>
    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public EmployeeProfileViewModel(
        IEmployeeDirectory directory,
        IEmployeeRepository repo,
        EmployeeProfileUseCase profile,
        ICurrentActorContext actor,
        ILogger<EmployeeProfileViewModel> log)
    {
        _directory = directory;
        _repo = repo;
        _profile = profile;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Namizədlər yüklənir…";
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);

            Candidates.Clear();
            foreach (var s in list.OrderBy(s => s.FullName))
                Candidates.Add(new EmployeeChoice(s.Id, s.FullName));

            // Defolt: aktoru özünü seç (əgər siyahıda varsa).
            Selected = Candidates.FirstOrDefault(c => c.Id == _actor.ActorId) ?? Candidates.FirstOrDefault();
            StatusMessage = $"{Candidates.Count} işçi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Namizədlər yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedChanged(EmployeeChoice? value) => _ = LoadProfileAsync();

    [RelayCommand]
    private async Task LoadProfileAsync()
    {
        Clear();
        if (Selected is null) return;
        try
        {
            IsBusy = true;
            var subject = await _repo.GetByIdAsync(ScopeTenantId, Selected.Id);
            if (subject is null)
            {
                StatusMessage = "Subject repository-də tapılmadı (in-memory scope boş ola bilər).";
                return;
            }

            var viewer = _actor.ActorId == subject.Id ? subject : SynthActor();
            var view = await _profile.BuildViewAsync(viewer, subject);

            FullName = view.FullName;
            RoleNameAz = view.RoleNameAz;
            StoreText = view.StoreId?.ToString("N")[..8].ToUpperInvariant() ?? "Təyin edilməyib";
            HireDateText = view.HireDate?.ToString("dd.MM.yyyy") ?? "—";
            DateOfBirthText = view.DateOfBirth?.ToString("dd.MM.yyyy") ?? "—";
            CanSeeDateOfBirth = view.DateOfBirth is not null;
            StatusText = view.IsActive ? "Aktiv" : "Deaktiv";
            PhotoUrl = view.ProfilePhotoUrl;
            IsSelf = view.IsSelf;
            StatusMessage = IsSelf ? "Öz profiliniz." : "Admin baxışı.";
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.LogInformation(ex, "Profil giriş rədd edildi");
            StatusMessage = "İcazə yoxdur: bu profili görə bilmirsiniz.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Profil yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    private void Clear()
    {
        FullName = null; RoleNameAz = null; StoreText = null;
        HireDateText = null; DateOfBirthText = null; StatusText = null;
        PhotoUrl = null; PhotoPreview = null; HasPhotoPreview = false;
        IsSelf = false; CanSeeDateOfBirth = false;
    }

    /// <summary>Self-edit foto upload — client-side preview + byte[] hazır.
    /// <b>Qeyd:</b> <see cref="EmployeeProfileUseCase"/>-də hələ
    /// <c>UpdateProfilePhotoAsync</c> yoxdur (Employee.ProfilePhotoUrl private setter,
    /// <see cref="UserManagementUseCase.UpdateProfileAsync"/> URL parametrini alır amma
    /// hazırda no-op edir — bax həmin metod). Bu commit UI-nı hazırlayır və byte[]-i
    /// domenə ötürən portun (foto storage + URL yazımı) yaradılmasını gözləyir.</summary>
    [RelayCommand]
    private async Task ChangePhotoAsync()
    {
        if (!IsSelf)
        {
            MessageBox.Show("Foto yalnız öz profilində dəyişdirilə bilər.",
                "İcazə", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = "Profil şəkli seç",
            Filter = "Şəkillər (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dlg.ShowDialog() != true) return;

        var path = dlg.FileName;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp"))
        {
            MessageBox.Show("Yalnız .jpg / .png / .webp qəbul olunur.",
                "Yanlış format", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var info = new FileInfo(path);
        const long maxBytes = 5 * 1024 * 1024;
        if (info.Length > maxBytes)
        {
            MessageBox.Show($"Fayl ölçüsü 5 MB-dan çox ola bilməz (indi {info.Length / 1024} KB).",
                "Çox böyük", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var bytes = await File.ReadAllBytesAsync(path);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            PhotoPreview = bmp;
            HasPhotoPreview = true;

            // TODO(port): EmployeeProfileUseCase.UpdateProfilePhotoAsync(subjectId, bytes)
            // əlavə olunduqda burada çağırılacaq. Hazırda foto sessiya-daxili preview kimi qalır;
            // team-lead-ə bildir: port genişlənməsi lazımdır (foto storage + Employee.SetProfilePhotoUrl).
            StatusMessage = $"Ön-baxış hazırdır ({bytes.Length / 1024} KB). Server yazımı port genişləndikdə aktivləşəcək.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Foto oxunmadı");
            StatusMessage = "Xəta: log-a baxın.";
        }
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
}

public sealed record EmployeeChoice(Guid Id, string FullName)
{
    public override string ToString() => FullName;
}
