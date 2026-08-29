using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Ana pəncərənin ViewModel-i: sidebar nav-i, aktiv view, tema göstəricisi.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    private readonly INavigationService _nav;
    private readonly ICurrentActorContext _actor;

    [ObservableProperty] private UserControl? _currentView;
    [ObservableProperty] private string? _currentRoute;
    [ObservableProperty] private bool _isSidebarExpanded = true;

    /// <summary>
    /// Kiosk lockdown: Seller və CameraOperator login etdikdə bütün sidebar/menu
    /// GİZLƏNMƏLİDİR — disabled deyil, tamam görünməz. Kiosk view Shell-in mərkəzini
    /// doldurur.
    /// </summary>
    [ObservableProperty] private bool _isKioskLocked;

    public ObservableCollection<NavItem> NavItems { get; } = new();

    public SnackbarMessageQueue NotificationQueue { get; }

    public ShellViewModel(INavigationService nav, ICurrentActorContext actor, SnackbarMessageQueue notificationQueue)
    {
        _nav = nav;
        _actor = actor;
        NotificationQueue = notificationQueue;
        _nav.Navigated += (_, _) =>
        {
            CurrentView = _nav.CurrentView;
            CurrentRoute = _nav.CurrentRoute;
        };
        _actor.AuthChanged += OnAuthChanged;
        RefreshNavItems();
    }

    private void OnAuthChanged(object? sender, EventArgs e)
    {
        // Auth mutasiyası fon thread-dən gələ bilər — UI thread-ə marshal et.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) ApplyAuthState();
        else dispatcher.BeginInvoke(new Action(ApplyAuthState));
    }

    private void ApplyAuthState()
    {
        IsKioskLocked = _actor.IsAuthenticated
            && _actor.ActorRole is SystemRole.Seller or SystemRole.CameraOperator;
        if (IsKioskLocked) IsSidebarExpanded = false;
        RefreshNavItems();
    }

    /// <summary>
    /// «GÖRMƏK = SƏLAHİYYƏTİN OLMASI»: icazəsi olmayan menyu elementi göz qabağında BOZ
    /// deyil, tamamilə əlavə olunmur. Auth-dan əvvəl və ya kiosk lockdown-da menu
    /// tamamilə boşdur — LoginView / KioskMainView Shell mərkəzini doldurur.
    /// </summary>
    public void RefreshNavItems()
    {
        NavItems.Clear();

        // Unauthenticated: LoginView tam pəncərəni doldurur, heç bir menu yoxdur.
        if (!_actor.IsAuthenticated) return;

        // Kiosk lockdown: Seller/CameraOperator üçün sidebar YOX.
        if (IsKioskLocked) return;

        var defaults = PermissionCatalog.DefaultsByRole[_actor.ActorRole];

        // Hər kəs öz profilinə çıxış (admin-tier rolları)
        NavItems.Add(new NavItem("profile", "Profil", "AccountBoxOutline"));

        // HR/Users bölməsi
        if (defaults.Contains(Permission.CanManageEmployees))
        {
            NavItems.Add(new NavItem("employees", "İşçilər", "AccountGroupOutline"));
            NavItems.Add(new NavItem("users", "İstifadəçi İdarəetməsi", "AccountEditOutline"));
            NavItems.Add(new NavItem("documents", "Sənədlər", "FileDocumentMultipleOutline"));
        }
        if (defaults.Contains(Permission.CanManagePositions))
            NavItems.Add(new NavItem("positions", "Vəzifələr", "Sitemap"));

        // Cərimə axını
        if (defaults.Contains(Permission.CanPublishFines))
        {
            NavItems.Add(new NavItem("fines-review", "Cərimə İcmalı", "CashMultiple"));
            NavItems.Add(new NavItem("fine-management", "Aylıq İcmal", "CashSync"));
        }

        // POS/Ops
        if (defaults.Contains(Permission.CanManageWorkModes)
            || defaults.Contains(Permission.CanManageFineTypes)
            || defaults.Contains(Permission.CanManageLeaveTypes))
            NavItems.Add(new NavItem("catalog", "Kataloqlar", "FormatListBulletedType"));
        if (defaults.Contains(Permission.CanManageSalesPoints))
            NavItems.Add(new NavItem("sales-review", "Satış İcmalı", "StoreCheckOutline"));
        if (defaults.Contains(Permission.CanResolveSyncConflicts))
            NavItems.Add(new NavItem("sync-conflicts", "Sync Konfliktləri", "SourceMerge"));
        if (defaults.Contains(Permission.CanManageCampaignPeriods))
            NavItems.Add(new NavItem("campaigns", "Kampaniyalar", "MegaphoneOutline"));

        // İnteqrasiya / Konfiqurasiya
        if (defaults.Contains(Permission.CanManageErpServers))
            NavItems.Add(new NavItem("erp", "1C Serverlər", "ServerNetwork"));
        if (defaults.Contains(Permission.CanManageTelegramConfig))
            NavItems.Add(new NavItem("telegram", "Telegram Bot", "SendCircleOutline"));
        if (defaults.Contains(Permission.CanManageWebhooks))
            NavItems.Add(new NavItem("webhooks", "Webhook-lar", "Webhook"));
        if (defaults.Contains(Permission.CanManagePlugins))
            NavItems.Add(new NavItem("plugins", "Plugin-lər", "PuzzleOutline"));
        if (defaults.Contains(Permission.CanSwitchDb))
            NavItems.Add(new NavItem("db-switch", "DB Keçidi", "DatabaseSwitch"));
        if (defaults.Contains(Permission.CanManageBackups))
            NavItems.Add(new NavItem("backup", "Backup", "BackupRestore"));

        // Wave 3 — brendinq, onboarding, HR məsləhət
        if (defaults.Contains(Permission.CanManageSystemLimits))
        {
            NavItems.Add(new NavItem("branding", "Brend", "PaletteOutline"));
            NavItems.Add(new NavItem("camera-picker", "Kamera Seçimi", "CameraSwitchOutline"));
        }
        if (defaults.Contains(Permission.CanManageEmployeeDocuments))
            NavItems.Add(new NavItem("compliance", "Sənəd Uyğunluğu", "FileCheckOutline"));
        if (defaults.Contains(Permission.CanManageShifts))
            NavItems.Add(new NavItem("staffing", "Kadr Şablonu", "AccountMultipleCheckOutline"));
        if (defaults.Contains(Permission.CanFillDailyAttendance))
            NavItems.Add(new NavItem("overtime", "Overtime", "ClockAlertOutline"));
        if (defaults.Contains(Permission.CanManagePosThresholds))
            NavItems.Add(new NavItem("pos-thresholds", "POS Hədləri", "GateAnd"));

        // Wave 4 — audit, dəstək, dev, dashboard builder, benchmark, digest, plugin wizard
        if (defaults.Contains(Permission.CanViewAuditLogs))
            NavItems.Add(new NavItem("audit", "Audit Log", "HistoryOutline"));
        if (defaults.Contains(Permission.CanContactSupport))
            NavItems.Add(new NavItem("support-inbox", "Dəstək Inbox", "EmailAlertOutline"));
        if (defaults.Contains(Permission.CanManagePlugins))
        {
            NavItems.Add(new NavItem("dev-console", "Developer Console", "CodeBraces"));
            NavItems.Add(new NavItem("plugin-wizard", "Plugin Quraşdır", "PuzzlePlus"));
        }
        NavItems.Add(new NavItem("dashboard-builder", "Panel Qurucusu", "ViewGridPlus"));
        if (defaults.Contains(Permission.CanConfigureExecutiveDigest))
            NavItems.Add(new NavItem("digest-config", "İcra Xülasəsi", "EmailMultipleOutline"));
        if (defaults.Contains(Permission.CanExportReports))
            NavItems.Add(new NavItem("benchmark", "Benchmark", "ChartLineVariant"));

        // Analitika + admin — yalnız Root-a xas ekranlar Root gating-lə.
        NavItems.Add(new NavItem("analytics", "Analitika", "ChartBar"));
        if (_actor.ActorRole == SystemRole.Root)
        {
            NavItems.Add(new NavItem("root", "Root Control", "Cog"));
            NavItems.Add(new NavItem("recovery", "Bərpa", "Lifebuoy"));
        }
    }

    [RelayCommand]
    private void Navigate(string route) => _nav.NavigateTo(route);

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;

    [RelayCommand]
    private void SignOut() => _actor.SignOut();
}

public sealed record NavItem(string Route, string TitleAz, string IconKind);
