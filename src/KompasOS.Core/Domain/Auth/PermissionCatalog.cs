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

    // ═══ ROOT DÖRD ANTİ-FRAUD FLAG-İNİ DƏ DAŞIYIR (sahibin qərarı, 2026-09-21) ═══
    //
    // `can_issue_fines`, `can_override_return_time`, `can_verify_returns` və
    // `can_approve_dual_control_override` əvvəl Root-un defolt dəstində YOX idi.
    // Nəticə QA rol gəzintisində ölçüldü: sistem sahibi «Cərimə ver», «Qayıdış Təsdiqi»
    // və «Gəliş Təsdiq Növbəsi» ekranlarını ümumiyyətlə aça bilmirdi — marşrut qapıları
    // məhz bu flag-ləri tələb edir, yəni 69 marşrutdan 3-ü sahibə bağlı idi.
    //
    // Mağaza-pilləli rollar (`StoreManager`, `Satıcı`) HƏLƏ DƏ bloklanır — sənədləşdirilmiş
    // zəmanət odur (CLAUDE.md §5) və o, `PermissionGuard`-ın BİRİNCİ qaydasındadır.
    private static readonly List<PermissionDescriptor> _all = new()
    {
        new(Permission.CanApproveBreakGlass, "can_approve_break_glass", "Fövqəladə girişi təsdiqlə", HardlockLevel.RootCeo, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanApproveDualControlOverride, "can_approve_dual_control_override", "Cüt nəzarət təsdiqi", HardlockLevel.None, R(SystemRole.Root, SystemRole.HrAdmin), IsAntiFraud: true),
        new(Permission.CanApproveLeaveAppeal, "can_approve_leave_appeal", "İcazə etirazını təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanApproveShiftSwap, "can_approve_shift_swap", "Növbə dəyişməni təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanApproveTaskEvidence, "can_approve_task_evidence", "Tapşırıq sübutunu təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager)),
        new(Permission.CanApproveTransferRequest, "can_approve_transfer_request", "Filial köçürmə sorğusunu təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanAssignTasks, "can_assign_tasks", "Tapşırıq təyin et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager)),
        new(Permission.CanBroadcastAnnouncements, "can_broadcast_announcements", "Elan yayımla", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin)),
        new(Permission.CanConductPerformanceReview, "can_conduct_performance_review", "Performans qiymətləndirməsi apar", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin, SystemRole.StoreManager)),
        new(Permission.CanConductStoreAudit, "can_conduct_store_audit", "Mağaza auditi apar", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanConfigureExecutiveDigest, "can_configure_executive_digest", "İcra xülasəsini konfiqurasiya et", HardlockLevel.RootCeo, R(SystemRole.Root, SystemRole.Ceo)),
        // Mağaza pilləsi DƏ daxildir (əlavə olundu 2026-09-22, QA ölçüsündən sonra).
        // Kanalın öz tərifi «İşçi → hazırlayıcı»dır (bax `SupportChannel.Technical`), lakin
        // defolt rollar yalnız Root/CEO/Admin/HR idi — yəni nasazlığı GÖRƏN yeganə adam,
        // kiosk terminalında dayanan satıcı, onu bildirə bilmirdi. Bildirişin rəhbərlikdən
        // keçməsi tələbi kanalı ləngidir və hadisə anını itirir.
        // Qonşu `can_use_branch_chat` eyni mülahizə ilə onsuz da mağaza pilləsini daşıyır.
        // Bu flag anti-fraud DEYİL və hardlock daşımır, yəni vəzifə ayrılığına toxunmur.
        new(Permission.CanContactSupport, "can_contact_support", "Texniki dəstəklə əlaqə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager, SystemRole.Seller)),
        // Mağaza pilləsi DƏ daxildir — funksiyanın bütün mənası filialların bir-biri ilə
        // yazışmasıdır. Mağaza Müdiri/Satıcı olmadan bu flag mənasız qalardı.
        new(Permission.CanUseBranchChat, "can_use_branch_chat", "Filiallar arası söhbət", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager, SystemRole.Seller)),
        new(Permission.CanViewChatArchive, "can_view_chat_archive", "Söhbət arxivi", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanControlUserPermissions, "can_control_user_permissions", "İstifadəçi icazələrini idarə et", HardlockLevel.Delegable, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanEditDashboardWidgets, "can_edit_dashboard_widgets", "Widget-ləri redaktə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanExportReports, "can_export_reports", "Hesabatları export et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanFillDailyAttendance, "can_fill_daily_attendance", "Gündəlik tabeli doldur", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.StoreManager)),
        new(Permission.CanIssueFines, "can_issue_fines", "Cərimə ver", HardlockLevel.None, R(SystemRole.Root, SystemRole.CameraOperator), IsAntiFraud: true, IsCameraOnly: true),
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
        new(Permission.CanApproveSalesPoints, "can_approve_sales_points", "Aylıq satış xallarını təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageRewards, "can_manage_rewards", "Hədiyyə kataloqunu idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanFulfilRewards, "can_fulfil_rewards", "Hədiyyə sorğularını icra et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanManageShifts, "can_manage_shifts", "Növbələri planla", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanManageSystemLimits, "can_manage_system_limits", "Sistem limitləri və Feature Toggle", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManageTelegramConfig, "can_manage_telegram_config", "Telegram ayarlarını idarə et", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManageWebhooks, "can_manage_webhooks", "Webhook uc nöqtələrini idarə et", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanManageWorkModes, "can_manage_work_modes", "İş rejimlərini idarə et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanOverrideReturnTime, "can_override_return_time", "Vaxtı əllə təyin et", HardlockLevel.None, R(SystemRole.Root, SystemRole.CameraOperator), IsAntiFraud: true, IsCameraOnly: true),
        new(Permission.CanPerformBulkOperations, "can_perform_bulk_operations", "Toplu əməliyyat apar", HardlockLevel.Delegable, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanPublishFines, "can_publish_fines", "Cərimələri filiallara göndər", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin), IsAntiFraud: true, ExcludesCameraRole: true),
        new(Permission.CanPublishWhatsNew, "can_publish_whats_new", "\"Nə Yeni?\" qeydi nəşr et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanReportIncident, "can_report_incident", "İnsident bildir", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.StoreManager, SystemRole.CameraOperator, SystemRole.Seller)),
        new(Permission.CanResetPassword, "can_reset_password", "Şifrə yenilə", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)),
        new(Permission.CanResetPin, "can_reset_pin", "PIN sıfırla", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin)),
        new(Permission.CanResolveSyncConflicts, "can_resolve_sync_conflicts", "Sinxronizasiya konfliktini həll et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin), IsAntiFraud: true, ExcludesCameraRole: true),
        new(Permission.CanRevokeSessions, "can_revoke_sessions", "Sessiyaları uzaqdan ləğv et", HardlockLevel.None, R(SystemRole.Root, SystemRole.Ceo)),
        new(Permission.CanSwitchDb, "can_switch_db", "Baza keçidi (DB switcher)", HardlockLevel.RootOnly, R(SystemRole.Root)),
        new(Permission.CanVerifyReturns, "can_verify_returns", "Qayıdışları təsdiqlə", HardlockLevel.None, R(SystemRole.Root, SystemRole.CameraOperator), IsAntiFraud: true, IsCameraOnly: true),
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

    /// <summary>
    /// Anti-fraud flag-lər — mağaza-pilləli rollara (Mağaza Meneceri, Satıcı) HEÇ VAXT
    /// verilə bilməz. Canlı <c>permission_flags.is_anti_fraud</c> sütununun qarşılığı.
    /// </summary>
    public static readonly FrozenSet<Permission> AntiFraudPermissions =
        _all.Where(p => p.IsAntiFraud).Select(p => p.Permission).ToHashSet().ToFrozenSet();

    /// <summary>
    /// YALNIZ kamera-tipli rolda ola bilən flag-lər (<c>permission_flags.is_camera_only</c>).
    /// <para>
    /// <b>Diqqət — mənası dəyişdi (K-05):</b> əvvəl bu dəst «anti-fraud» mənasını daşıyırdı
    /// və içində <c>can_publish_fines</c> ilə <c>can_resolve_sync_conflicts</c> də vardı —
    /// halbuki bazada onlar kamera rolundan məhz QADAĞANdır. Anti-fraud dəsti üçün
    /// <see cref="AntiFraudPermissions"/> istifadə et.
    /// </para>
    /// </summary>
    public static readonly FrozenSet<Permission> CameraOnlyPermissions =
        _all.Where(p => p.IsCameraOnly).Select(p => p.Permission).ToHashSet().ToFrozenSet();

    /// <summary>Kamera-tipli rola QADAĞAN flag-lər (<c>permission_flags.excludes_camera_role</c>).</summary>
    public static readonly FrozenSet<Permission> CameraForbiddenPermissions =
        _all.Where(p => p.ExcludesCameraRole).Select(p => p.Permission).ToHashSet().ToFrozenSet();

    /// <summary>
    /// Kataloq özü-özü ilə ziddiyyətsizdirmi — proses açılışında BİR dəfə yoxlanılır.
    /// <para>
    /// Statik konstruktorda çağırılır: səhv tərif tətbiqi işə düşən kimi dayandırır, əks
    /// halda o, aylarla sükutla yaşayır (K-05 məhz belə yaşamışdı).
    /// </para>
    /// </summary>
    static PermissionCatalog()
    {
        foreach (var descriptor in _all) descriptor.Validate();
    }

    // Senior review #23 pattern-i bura da tətbiq olundu: naməlum enum dəyəri (legacy DB,
    // yarımçıq miqrasiya) birbaşa indexer-də KeyNotFoundException atırdı. İndi hamısı
    // FAIL-CLOSED — naməlum icazə ən məhdudlaşdırıcı kimi qiymətləndirilir, crash olmur.

    public static string DbKey(Permission permission)
        => ByPermission.TryGetValue(permission, out var d)
            ? d.DbKey
            : throw new System.ArgumentOutOfRangeException(nameof(permission),
                $"Kataloqda olmayan icazə: {permission}");

    /// <summary>
    /// DB açarını enum-a çevirir. Naməlum açar üçün aydın istisna atır
    /// (əvvəl çılpaq <c>KeyNotFoundException</c> idi — hansı açarın səhv olduğu görünmürdü).
    /// Naməlum açarın gözlənildiyi yerdə <see cref="TryFromDbKey"/> istifadə et.
    /// </summary>
    public static Permission FromDbKey(string dbKey)
        => ByDbKey.TryGetValue(dbKey, out var p)
            ? p
            : throw new System.ArgumentOutOfRangeException(nameof(dbKey),
                $"Kataloqda olmayan icazə açarı: '{dbKey}'");

    /// <summary>Naməlum açar üçün <c>false</c> — DB-dən gələn açarları fail-closed emal etmək üçün.</summary>
    public static bool TryFromDbKey(string dbKey, out Permission permission)
        => ByDbKey.TryGetValue(dbKey, out permission);

    /// <summary>Naməlum icazə → <see cref="HardlockLevel.RootOnly"/> (ən məhdudlaşdırıcı, fail-closed).</summary>
    public static HardlockLevel HardlockOf(Permission permission)
        => ByPermission.TryGetValue(permission, out var d) ? d.Hardlock : HardlockLevel.RootOnly;

    /// <summary>
    /// Anti-fraud flag-dirmi? Naməlum icazə → <c>true</c> (fail-closed). <c>false</c>
    /// qaytarmaq fail-OPEN olardı: kataloqda olmayan flag Store Manager/Seller-ə
    /// sıza bilərdi (SEC-001 pozuntusu).
    /// </summary>
    public static bool IsAntiFraud(Permission permission)
        => !ByPermission.TryGetValue(permission, out var d) || d.IsAntiFraud;

    /// <summary>
    /// YALNIZ kamera-tipli rolda ola bilərmi? Naməlum icazə → <c>false</c>.
    /// <para>
    /// Burada fail-closed istiqamət TƏRSDİR: <c>true</c> qaytarmaq naməlum flag-i
    /// «yalnız kamera operatoru daşıya bilər» elan edərdi və onu bütün admin rollarından
    /// QOPARDARDI — yəni məhdudlaşdırma yox, sıradan çıxarma olardı. Məhdudlaşdırıcı
    /// tərəf <see cref="IsAntiFraud"/>-dadır.
    /// </para>
    /// </summary>
    public static bool IsCameraOnly(Permission permission)
        => ByPermission.TryGetValue(permission, out var d) && d.IsCameraOnly;

    /// <summary>Kamera-tipli rola qadağandırmı? Naməlum icazə → <c>true</c> (fail-closed).</summary>
    public static bool ExcludesCameraRole(Permission permission)
        => !ByPermission.TryGetValue(permission, out var d) || d.ExcludesCameraRole;

    /// <summary>
    /// SİSTEM vəzifəsində (Satıcı, Mağaza Meneceri, Kamera, HR, Admin) şirkət rəhbərinin
    /// açıb-bağlaya bildiyi flag-lər — hazırda yalnız iki söhbət kanalı.
    ///
    /// <para>
    /// <b>Niyə lazımdır (sahibin qərarı 2026-09-27):</b> «texniki dəstək və filiallar arası
    /// söhbət flag olaraq verilsin, hansı rollara veriləcəyini biz təyin edək». Sistem
    /// vəzifələri isə bütövlükdə oxu-yönlüdür — flag matrisi onlarda heç nəyi dəyişməyə
    /// imkan vermirdi, yəni söhbəti satıcıdan bağlamaq və ya kamera nəzarətçisinə açmaq
    /// yalnız fərdi override ilə, hər işçi üçün ayrı-ayrı mümkün idi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə BÜTÜN flag-lər açılmadı:</b> sistem vəzifəsinin matrisi SPEC-in rol tərifidir
    /// («Satıcı nə edə bilər»). Onu tam redaktə edilən etsək, bir kliklə «Satıcı» adlı rol
    /// başqa məna daşıyardı və vəzifə ayrılığı yalnız struktur qadağalara qalardı. Söhbət
    /// kanalları isə əməliyyat seçimidir: anti-fraud deyil, hardlock daşımır, heç bir
    /// qərar vermir — şirkətdən şirkətə fərqlənməsi təbiidir.
    /// </para>
    ///
    /// <para>
    /// Siyahı QƏSDƏN kodda və bağlıdır: Root parametri olsaydı, parametrin özü sistem
    /// rolunun istənilən flag-ini açmaq üçün arxa qapıya çevrilərdi. Yeni flag bura yalnız
    /// iki şərtlə (anti-fraud deyil, hardlock <see cref="HardlockLevel.None"/>) əlavə olunur —
    /// <c>RoleAdjustableChatFlagsTests</c> hər ikisini yoxlayır.
    /// </para>
    ///
    /// <para>
    /// <b>KPI və hədiyyə flag-ləri (sahibin qərarı 2026-09-28):</b> «Root təyin edə bilsin kim
    /// satışları və balları təsdiq edəcək, kim hədiyyə əlavə edəcək». Bunlar söhbətdən FƏRQLİ
    /// olaraq qərar verir, ona görə siyahıya yalnız hər birinin domendə öz-özünə qadağası
    /// olduğu üçün düşüb: öz aylıq xalını təsdiqləmək (<c>MonthlySalesPointsUseCase</c>) və öz
    /// hədiyyə sorğusunu göndərmək (<c>RewardRedemption.EnsureNotSelf</c>) bloklanır. Cərimə,
    /// qayıdış kimi anti-fraud flag-ləri isə bu yolla heç vaxt açılmır — onlar kataloqda
    /// <c>IsAntiFraud</c>-dır və yuxarıdakı test onları buraxmır.
    /// </para>
    /// </summary>
    public static bool IsAdjustableOnSystemRoles(Permission permission)
        => permission is Permission.CanContactSupport or Permission.CanUseBranchChat
            or Permission.CanApproveSalesPoints or Permission.CanManageRewards or Permission.CanFulfilRewards;

    /// <summary>
    /// Sistem rolunda açılıb-bağlana bilən flag-lərin adları — istifadəçi mesajı və ekran
    /// izahı ÜÇÜN. Siyahıdan qurulur ki, yeni flag əlavə olunanda mətn köhnə siyahını
    /// söyləməsin (əvvəl «yalnız iki söhbət flag-i» sətri üç yerdə əllə yazılmışdı).
    /// </summary>
    public static string AdjustableOnSystemRolesNames()
        => string.Join(", ", All.Where(d => IsAdjustableOnSystemRoles(d.Permission)).Select(d => $"«{d.DescriptionAz}»"));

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
