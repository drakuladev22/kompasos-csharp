using System.Collections.Frozen;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.3 → 64 flag-in tam kataloqu. Adlar, təsvirlər, hardlock səviyyələri
/// və defolt rollar SPEC-in `permission_flags` seed sətirlərindən köçürülüb.
/// KOD İCADETMİR — hər dəyər SPEC-in müvafiq bəndinə bağlıdır. Bax `docs/SPEC_SUMMARY_CSHARP.md`.
/// </summary>
public static class PermissionCatalog
{
    private static readonly FrozenSet<SystemRole> Empty = new HashSet<SystemRole>().ToFrozenSet();

    private static FrozenSet<SystemRole> R(params SystemRole[] roles) => new HashSet<SystemRole>(roles).ToFrozenSet();

    private static readonly List<PermissionDescriptor> _all = new()
    {
        new(Permission.CanApproveBreakGlass, "can_approve_break_glass", "Fövqəladə girişi təsdiqlə", HardlockLevel.RootCeo, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanApproveDualControlOverride, "can_approve_dual_control_override", "Cüt nəzarət təsdiqi", HardlockLevel.None, R(SystemRole.HrAdmin), IsCameraOnly: true),
        new(Permission.CanApproveLeaveAppeal, "can_approve_leave_appeal", "İcazə etirazını təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanApproveShiftSwap, "can_approve_shift_swap", "Növbə dəyişməni təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanApproveTaskEvidence, "can_approve_task_evidence", "Tapşırıq sübutunu təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager)),
        new(Permission.CanApproveTransferRequest, "can_approve_transfer_request", "Filial köçürmə sorğusunu təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanAssignTasks, "can_assign_tasks", "Tapşırıq təyin et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager)),
        new(Permission.CanBroadcastAnnouncements, "can_broadcast_announcements", "Elan yayımla", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin)),
        new(Permission.CanConductPerformanceReview, "can_conduct_performance_review", "Performans qiymətləndirməsi apar", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin, SystemRole.StoreManager)),
        new(Permission.CanConductStoreAudit, "can_conduct_store_audit", "Mağaza auditi apar", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanConfigureExecutiveDigest, "can_configure_executive_digest", "İcra xülasəsini konfiqurasiya et", HardlockLevel.RootCeo, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanContactSupport, "can_contact_support", "Texniki dəstəklə əlaqə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanControlUserPermissions, "can_control_user_permissions", "İstifadəçi icazələrini idarə et", HardlockLevel.Delegable, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanEditDashboardWidgets, "can_edit_dashboard_widgets", "Widget-ləri redaktə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanExportReports, "can_export_reports", "Hesabatları export et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanFillDailyAttendance, "can_fill_daily_attendance", "Gündəlik tabeli doldur", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.StoreManager)),
        new(Permission.CanIssueFines, "can_issue_fines", "Cərimə ver", HardlockLevel.None, R(SystemRole.CameraOperator), IsCameraOnly: true),
        new(Permission.CanManageBackups, "can_manage_backups", "Ehtiyat nüsxə/bərpa", HardlockLevel.RootCeo, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageBreakGlass, "can_manage_break_glass", "Fövqəladə giriş reyestrini idarə et", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManageCampaignPeriods, "can_manage_campaign_periods", "Kampaniya dövrlərini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageDevices, "can_manage_devices", "Cihazları idarə et", HardlockLevel.Delegable, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageDriveConnection, "can_manage_drive_connection", "Drive bağlantısını idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageEmployeeDocuments, "can_manage_employee_documents", "İşçi sənədlərini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageEmployees, "can_manage_employees", "İşçiləri idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanManageErpConnections, "can_manage_erp_connections", "ERP bağlantılarını idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageErpServers, "can_manage_erp_servers", "ERP serverlərini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageExportCorrections, "can_manage_export_corrections", "Export düzəlişini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin)),
        new(Permission.CanManageFaceExemptions, "can_manage_face_exemptions", "Üz təsdiqi istisnalarını idarə et", HardlockLevel.RootCeo, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageFineTypes, "can_manage_fine_types", "Cərimə növlərini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageLeaveBalances, "can_manage_leave_balances", "İllik məzuniyyət balansını idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanManageLeaveTypes, "can_manage_leave_types", "İcazə növlərini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin)),
        new(Permission.CanManageLicense, "can_manage_license", "Lisenziya vəziyyətinə bax", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManagePermissions, "can_manage_permissions", "Yeni icazə flag-i yarat", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManagePlugins, "can_manage_plugins", "Plugin-ləri idarə et", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManagePosThresholds, "can_manage_pos_thresholds", "POS səlahiyyət həddini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanManagePositions, "can_manage_positions", "Rol/vəzifə yarat", HardlockLevel.RootCeo, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageRoles, "can_manage_roles", "İşçiyə rol təyin et", HardlockLevel.Delegable, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageSalesPoints, "can_manage_sales_points", "Xalları idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageShifts, "can_manage_shifts", "Növbələri planla", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanManageSystemLimits, "can_manage_system_limits", "Sistem limitləri və Feature Toggle", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManageTelegramConfig, "can_manage_telegram_config", "Telegram ayarlarını idarə et", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManageWebhooks, "can_manage_webhooks", "Webhook uc nöqtələrini idarə et", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManageWorkModes, "can_manage_work_modes", "İş rejimlərini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanOverrideReturnTime, "can_override_return_time", "Vaxtı əllə təyin et", HardlockLevel.None, R(SystemRole.CameraOperator), IsCameraOnly: true),
        new(Permission.CanPerformBulkOperations, "can_perform_bulk_operations", "Toplu əməliyyat apar", HardlockLevel.Delegable, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanPublishFines, "can_publish_fines", "Cərimələri filiallara göndər", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin), IsCameraOnly: true),
        new(Permission.CanPublishWhatsNew, "can_publish_whats_new", "\"Nə Yeni?\" qeydi nəşr et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanReportIncident, "can_report_incident", "İnsident bildir", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager, SystemRole.CameraOperator, SystemRole.Seller)),
        new(Permission.CanResetPassword, "can_reset_password", "Şifrə yenilə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanResetPin, "can_reset_pin", "PIN sıfırla", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanResolveSyncConflicts, "can_resolve_sync_conflicts", "Sinxronizasiya konfliktini həll et", HardlockLevel.None, R(SystemRole.CameraOperator), IsCameraOnly: true),
        new(Permission.CanRevokeSessions, "can_revoke_sessions", "Sessiyaları uzaqdan ləğv et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanSwitchDb, "can_switch_db", "Baza keçidi (DB switcher)", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanVerifyReturns, "can_verify_returns", "Qayıdışları təsdiqlə", HardlockLevel.None, R(SystemRole.CameraOperator), IsCameraOnly: true),
        new(Permission.CanViewAttritionRisk, "can_view_attrition_risk", "İşdən çıxma riskinə bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin)),
        new(Permission.CanViewAuditLogs, "can_view_audit_logs", "Audit log-lara bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanViewDashboardBuilder, "can_view_dashboard_builder", "Panel Qurucusuna bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanViewEmployeeReports, "can_view_employee_reports", "İşçi hesabatlarına bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager)),
        new(Permission.CanViewExceptions, "can_view_exceptions", "İstisnalara bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanViewInternalRequests, "can_view_internal_requests", "Daxili müraciətlərə bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanViewOperatorPerformance, "can_view_operator_performance", "Kamera operatoru performansına bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanViewSystemHealth, "can_view_system_health", "Sistem sağlamlığına bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanViewTechnicalSupport, "can_view_technical_support", "Texniki dəstək növbəsinə bax", HardlockLevel.Delegable, R(SystemRole.Root)),
        new(Permission.CanViewWhatsNew, "can_view_whats_new", "\"Nə Yeni?\" jurnalına bax", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
    };

    public static readonly FrozenDictionary<Permission, PermissionDescriptor> ByPermission =
        _all.ToDictionary(p => p.Permission).ToFrozenDictionary();

    public static readonly FrozenDictionary<string, Permission> ByDbKey =
        _all.ToDictionary(p => p.DbKey, p => p.Permission).ToFrozenDictionary();

    public static IReadOnlyList<PermissionDescriptor> All => _all;

    /// <summary>Rol-a görə defolt flag dəsti (SPEC seed-lərinin birləşməsi).</summary>
    public static readonly FrozenDictionary<SystemRole, FrozenSet<Permission>> DefaultsByRole =
        BuildDefaultsByRole();

    /// <summary>8 ROOT_ONLY flag.</summary>
    public static readonly FrozenSet<Permission> RootOnlyPermissions =
        _all.Where(p => p.Hardlock == HardlockLevel.RootOnly).Select(p => p.Permission).ToHashSet().ToFrozenSet();

    /// <summary>Kamera-only flag-lər — Store Manager/Seller-ə heç vaxt verilə bilməz (SEC-001 dual-control).</summary>
    public static readonly FrozenSet<Permission> CameraOnlyPermissions =
        _all.Where(p => p.IsCameraOnly).Select(p => p.Permission).ToHashSet().ToFrozenSet();

    public static string DbKey(Permission permission) => ByPermission[permission].DbKey;

    public static Permission FromDbKey(string dbKey) => ByDbKey[dbKey];

    public static HardlockLevel HardlockOf(Permission permission) => ByPermission[permission].Hardlock;

    public static bool IsCameraOnly(Permission permission) => ByPermission[permission].IsCameraOnly;

    private static FrozenDictionary<SystemRole, FrozenSet<Permission>> BuildDefaultsByRole()
    {
        var byRole = new Dictionary<SystemRole, HashSet<Permission>>();
        foreach (var role in System.Enum.GetValues<SystemRole>())
            byRole[role] = new HashSet<Permission>();

        foreach (var desc in _all)
            foreach (var role in desc.DefaultRoles)
                byRole[role].Add(desc.Permission);

        return byRole.ToDictionary(kv => kv.Key, kv => kv.Value.ToFrozenSet()).ToFrozenDictionary();
    }
}
