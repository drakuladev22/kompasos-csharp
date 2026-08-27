using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.UI.ViewModels;

public partial class AdminDashboardViewModel : ObservableObject
{
    private readonly ISupabaseService _db;
    private readonly IEmployeeDirectory _dir;

    public ObservableCollection<StatCard> Stats { get; } = new();

    [ObservableProperty] private string? _dbHealthMessage;

    public AdminDashboardViewModel(ISupabaseService db, IEmployeeDirectory dir)
    {
        _db = db;
        _dir = dir;
        Stats.Add(new StatCard("Permission flag-ları", PermissionCatalog.All.Count.ToString(), "ShieldOutline"));
        Stats.Add(new StatCard("ROOT_ONLY", PermissionCatalog.RootOnlyPermissions.Count.ToString(), "Lock"));
        Stats.Add(new StatCard("Camera-only", PermissionCatalog.CameraOnlyPermissions.Count.ToString(), "Camera"));
        Stats.Add(new StatCard("Rol sayı", System.Enum.GetValues<SystemRole>().Length.ToString(), "AccountGroup"));
    }

    public async Task LoadAsync()
    {
        // ConfigureAwait(true) — davamı UI thread-də qalır (ObservableCollection update-i)
        var h = await _db.HealthCheckAsync();
        DbHealthMessage = h.IsHealthy ? $"✓ DB canlıdır — {h.DiagnosticMessage}" : $"✗ {h.DiagnosticMessage}";
        var emps = await _dir.ListActiveAsync();
        Stats.Add(new StatCard("Aktiv işçilər", emps.Count.ToString(), "AccountCheck"));
    }
}

public sealed record StatCard(string TitleAz, string Value, string IconKind);
