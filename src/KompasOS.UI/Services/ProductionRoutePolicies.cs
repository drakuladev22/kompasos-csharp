using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Services;

/// <summary>
/// Marşrut → ekran → icazə siyasəti cədvəli — İSTEHSALAT qeydiyyatının YEGANƏ mənbəyi.
///
/// <para>
/// Əvvəl bu cədvəl <c>App.xaml.cs</c>-in içində 47 ayrıca <c>nav.Register(...)</c> çağırışı
/// kimi yaşayırdı və oradan oxumaq mümkün deyildi: <c>App</c> yalnız real WPF tətbiqi
/// başlayanda işə düşür. Nəticədə menyu ilə marşrutun uyğunluğunu (Y-53/Y-54) yoxlayan test
/// siyasətləri ÖZÜ üçün təkrar yazmalı olurdu — belə test istehsalatı yox, öz nüsxəsini
/// yoxlayır və iki siyahı bir-birindən sürüşəndə SUSUR.
/// </para>
///
/// <para>
/// İndi cədvəl buradadır: <c>App.xaml.cs</c> onu dövr edərək qeyd edir, test isə eyni cədvəli
/// oxuyub ekran tiplərini stub ilə əvəz edir. Siyasət dəyişdikdə hər ikisi eyni anda dəyişir,
/// sürüşmə struktur olaraq mümkün deyil.
/// </para>
///
/// <para>
/// <b>TƏHLÜKƏSİZLİK:</b> siyasəti buraxılmış marşrut <c>NavigationService</c>-də
/// <c>AuthenticatedOnly</c> alır, yəni İSTƏNİLƏN giriş etmiş işçiyə açılır. Yeni marşrut
/// əlavə edərkən siyasəti həmişə açıq yaz — "hələlik boş qoyum" susmaqla icazə verməkdir.
/// </para>
/// </summary>
public static class ProductionRoutePolicies
{
    /// <summary>Bir marşrutun tam qeydiyyatı: ünvan, ekran tipi və giriş qapısı.</summary>
    public sealed record RouteRegistration(string Route, Type ViewType, RouteAccessPolicy Policy);

    /// <summary>
    /// Tətbiqin bütün marşrutları. Sıra əhəmiyyətsizdir — <c>NavigationService</c> lüğətdir.
    /// </summary>
    public static IReadOnlyList<RouteRegistration> All { get; } = new RouteRegistration[]
    {
        // ── Pre-auth / hər kəsə açıq ─────────────────────────────────────────
        new("login", typeof(Views.Login.LoginView), RouteAccessPolicy.PreAuth),
        new("recovery", typeof(Views.Recovery.RecoveryView), RouteAccessPolicy.PreAuth),
        new("onboarding", typeof(Views.Onboarding.FirstRunSetupWizard), RouteAccessPolicy.PreAuth),

        // Lisenziya bloklaması. `PreAuth` QƏSDƏNdir: müddəti bitmiş quraşdırmada istifadəçi
        // login ola bilməməlidir, yəni ekran authentication-dan ƏVVƏL əlçatan olmalıdır.
        // Səlahiyyət qapısı burada mənasızdır — ekran heç bir məlumat göstərmir, yalnız
        // vəziyyəti və «yenidən yoxla» düyməsini.
        new("license-blocked", typeof(Views.Licensing.LicenseBlockedView), RouteAccessPolicy.PreAuth),

        // ── Hər authenticated işçi üçün ──────────────────────────────────────
        // «kiosk» marşrutu (KioskMainView) 2026-09-27-də SİLİNDİ: menyuda yox idi, heç kim ona
        // keçmirdi; kiosk funksiyaları «Şəxsi kabinet»dədir (my-day).

        // «Mənim günüm» — hər autentifikasiya olunmuş işçiyə açıqdır, çünki bu, ONUN ÖZ
        // günüdür: fasilə, icazə sorğusu, öz cəriməsi, öz xalları. Ayrıca icazə flag-i
        // QOYULMUR — «öz məlumatını görmək» üçün icazə tələb etmək mənasızdır və hər
        // yeni işçi üçün HR-ın əlavə iş görməsini tələb edərdi.
        new("my-day", typeof(Views.MyDay.MyDayView), RouteAccessPolicy.AuthenticatedOnly),
        new("profile", typeof(Views.Profile.EmployeeProfileView), RouteAccessPolicy.AuthenticatedOnly),

        // Elanlar — bayram aralığı və sərbəst bildiriş YARATMA ekranı. Oxu tərəfi (işçinin
        // öz səhifəsindəki elan kartı) icazəsizdir; yalnız YARATMA/deaktiv bu bayraq arxasındadır.
        new("announcements", typeof(Views.Announcements.AnnouncementsView),
            RouteAccessPolicy.AnyOf(Permission.CanBroadcastAnnouncements)),

        // Tapşırıqlar. Lövhəni GÖRMƏK (`can_view_employee_reports`) ilə tapşırıq YARATMAQ
        // (`can_assign_tasks`) AYRI səlahiyyətlərdir, ona görə route hər ikisini qəbul edir:
        // yalnız yaratma bayrağı olan adam ekrana girib «Yeni tapşırıq» düyməsini görür,
        // başqalarının iş lövhəsi isə ona GÖSTƏRİLMİR.
        new("tasks", typeof(Views.Tasks.TaskBoardView),
            RouteAccessPolicy.AnyOf(Permission.CanViewEmployeeReports, Permission.CanAssignTasks)),
        new("task-review", typeof(Views.Tasks.TaskReviewView),
            RouteAccessPolicy.AnyOf(Permission.CanApproveTaskEvidence)),

        // ── Root-a xas — CEO belə girə bilməz ────────────────────────────────
        new("root", typeof(Views.RootControl.RootControlCenterView), RouteAccessPolicy.RootOnly()),
        new("dev-console", typeof(Views.Developer.DeveloperConsoleView), RouteAccessPolicy.RootOnly()),

        // ── Root + CEO ───────────────────────────────────────────────────────
        new("branding", typeof(Views.Branding.TenantBrandingView), RouteAccessPolicy.RootCeo()),

        // ── İdarəetmə panelləri — icazə flag-ı tələb edir ────────────────────
        new("admin", typeof(Views.Admin.AdminDashboardView),
            RouteAccessPolicy.AnyOf(Permission.CanViewSystemHealth, Permission.CanViewEmployeeReports)),
        new("analytics", typeof(Views.Analytics.AnalyticsView),
            RouteAccessPolicy.AnyOf(Permission.CanViewEmployeeReports, Permission.CanExportReports)),
        new("employees", typeof(Views.Employees.EmployeesListView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployees, Permission.CanViewEmployeeReports)),
        new("fines-review", typeof(Views.Fines.FinesReviewView),
            RouteAccessPolicy.AnyOf(Permission.CanApproveLeaveAppeal, Permission.CanPublishFines)),

        // ── Wave 2b — HR/Users, Integration/Config, POS/Ops/Analytics ───────
        new("users", typeof(Views.Users.UserManagementView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployees, Permission.CanControlUserPermissions)),
        new("positions", typeof(Views.Positions.PositionManagementView),
            RouteAccessPolicy.AnyOf(Permission.CanManagePositions)),
        new("documents", typeof(Views.Documents.EmployeeDocumentsView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployeeDocuments)),
        new("backup", typeof(Views.Backup.BackupAccessView),
            RouteAccessPolicy.AnyOf(Permission.CanManageBackups)),
        new("erp", typeof(Views.Erp.ErpConnectionView),
            RouteAccessPolicy.AnyOf(Permission.CanManageErpConnections, Permission.CanManageErpServers)),
        new("telegram", typeof(Views.Telegram.TelegramConfigView),
            RouteAccessPolicy.AnyOf(Permission.CanManageTelegramConfig)),
        new("webhooks", typeof(Views.Webhooks.WebhookRegistryView),
            RouteAccessPolicy.AnyOf(Permission.CanManageWebhooks)),
        new("plugins", typeof(Views.Plugins.PluginManagementView),
            RouteAccessPolicy.AnyOf(Permission.CanManagePlugins)),
        new("plugin-wizard", typeof(Views.Plugins.PluginInstallWizard),
            RouteAccessPolicy.AnyOf(Permission.CanManagePlugins)),
        new("db-switch", typeof(Views.DbSwitch.DbSwitchView),
            RouteAccessPolicy.AnyOf(Permission.CanSwitchDb)),

        // Y-53 DÜZƏLİŞİ MARŞRUTDA, MENYUDA DEYİL. Ekran İŞ REJİMİ / CƏRİMƏ NÖVÜ / İCAZƏ
        // NÖVÜ kataloqlarını idarə edir; `can_manage_sales_points` isə satış xallarına aiddir
        // və bura yanlışlıqla düşüb. Menyu üç doğru bayrağa baxırdı, yəni uyğunsuzluğun
        // səhv tərəfi marşrut idi. İndi hər ikisi eyni üç bayrağı qəbul edir.
        new("catalog", typeof(Views.Catalog.CatalogManagementView),
            RouteAccessPolicy.AnyOf(
                Permission.CanManageWorkModes,
                Permission.CanManageFineTypes,
                Permission.CanManageLeaveTypes)),

        new("sales-review", typeof(Views.SalesReview.SalesReviewQueueView),
            RouteAccessPolicy.AnyOf(Permission.CanManageSalesPoints)),
        new("sync-conflicts", typeof(Views.SyncConflicts.SyncConflictsView),
            RouteAccessPolicy.AnyOf(Permission.CanResolveSyncConflicts)),
        new("fine-management", typeof(Views.Fines.FineManagementView),
            RouteAccessPolicy.AnyOf(Permission.CanManageFineTypes, Permission.CanPublishFines)),
        new("campaigns", typeof(Views.Campaigns.CampaignPeriodsView),
            RouteAccessPolicy.AnyOf(Permission.CanManageCampaignPeriods)),
        // KPI xalları və hədiyyələr (sahibin qərarı 2026-09-28). Hər ekran ÖZ flag-indədir —
        // Root üçünü ayrı-ayrı adamlara verə bilər (kataloqu biri, göndərişi başqası idarə edir).
        // Menyu qapısı eyni flag-lərdir (`ShellViewModel.RefreshNavItems`) — `MenuRouteParityTests`.
        new("reward-catalog", typeof(Views.Rewards.RewardCatalogView),
            RouteAccessPolicy.AnyOf(Permission.CanManageRewards)),
        new("reward-requests", typeof(Views.Rewards.RewardRequestsView),
            RouteAccessPolicy.AnyOf(Permission.CanFulfilRewards)),
        new("sales-points-monthly", typeof(Views.Rewards.MonthlySalesPointsView),
            RouteAccessPolicy.AnyOf(Permission.CanApproveSalesPoints)),
        // Y-31 — Kamera Operatorunun manual cərimə ekranı. Use case eyni flag-i RUNTIME-də
        // yenidən yoxlayır: fərdi DENY override-ı menyudan sonra da tətbiq olunmalıdır.
        new("manual-fine", typeof(Views.Fines.ManualFineIssueView),
            RouteAccessPolicy.AnyOf(Permission.CanIssueFines)),
        // Y-62 — export manual düzəlişləri. Marşrut qapısı menyu qapısı ilə EYNİ flag-dədir
        // (`ShellViewModel.RefreshNavItems`); ayrılsa `MenuRouteParityTests` sınar.
        new("export-corrections", typeof(Views.Exports.ExportCorrectionsView),
            RouteAccessPolicy.AnyOf(Permission.CanManageExportCorrections)),
        // Y-28 — HR illik məzuniyyət təsdiqləri. Marşrut qapısı menyu qapısı ilə EYNİ
        // flag-dədir (`ShellViewModel.RefreshNavItems`); ayrılsa `MenuRouteParityTests` sınar.
        new("annual-leave-approvals", typeof(Views.Leaves.AnnualLeaveApprovalsView),
            RouteAccessPolicy.AnyOf(Permission.CanManageLeaveBalances)),
        // Bayram təqvimi illik məzuniyyətin «iş günü» sayımını təyin edir — eyni
        // səlahiyyət, çünki nəticəsi birbaşa balansdan çıxan gündür.
        new("holiday-calendar", typeof(Views.Leaves.HolidayCalendarView),
            RouteAccessPolicy.AnyOf(Permission.CanManageLeaveBalances)),
        // Y-10 — üz qeydiyyatı. Bənd 1: qeydiyyat `can_manage_employees` tələb edir; use case
        // eyni flag-i RUNTIME-də yenidən yoxlayır və ÖZÜNƏ qeydiyyatı ayrıca bloklayır.
        // BACKLOG-1 — kamera nəzarətçisinin filial əhatəsi. Menyu qapısı ilə EYNİ flag
        // (`ShellViewModel.RefreshNavItems`); use-case onu RUNTIME-də yenidən yoxlayır.
        new("camera-operator-stores", typeof(Views.Employees.CameraOperatorStoresView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployees)),
        new("face-enrollment", typeof(Views.FaceControl.FaceEnrollmentView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployees)),

        // ── Wave 3 ───────────────────────────────────────────────────────────
        new("staffing", typeof(Views.Staffing.StaffingPatternView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployees, Permission.CanViewEmployeeReports)),
        // Növbə matrisi — `ShiftPlanningUseCase`-in ekranı (blocker #8). Oxu hüququ
        // GENİŞDİR (Store Manager öz filialını görür, işçi öz təqvimini), yazma isə
        // use-case-də `CanManageShifts` tələb edir — «görmək = edə bilmək» DEYİL.
        new("shift-matrix", typeof(Views.Shifts.ShiftMatrixView),
            RouteAccessPolicy.AnyOf(Permission.CanManageShifts, Permission.CanFillDailyAttendance)),
        new("compliance", typeof(Views.Compliance.DocumentComplianceView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployeeDocuments)),
        new("overtime", typeof(Views.Overtime.OvertimeTrackingView),
            RouteAccessPolicy.AnyOf(Permission.CanManageShifts, Permission.CanViewEmployeeReports)),
        new("pos-thresholds", typeof(Views.PosThresholds.PosThresholdView),
            RouteAccessPolicy.AnyOf(Permission.CanManagePosThresholds)),

        // ── Wave 4 ───────────────────────────────────────────────────────────
        new("audit", typeof(Views.Audit.AuditLogViewerView),
            RouteAccessPolicy.AnyOf(Permission.CanViewAuditLogs)),
        new("support-inbox", typeof(Views.Support.SupportInboxView),
            RouteAccessPolicy.AnyOf(Permission.CanViewTechnicalSupport)),

        // Filiallar arası söhbət — ÖZ flag-ı ilə.
        //
        // ƏVVƏL `CanContactSupport` yazılmışdı və bu, funksiyanı işlədəcək adamları məhz
        // KƏNARDA qoyurdu: həmin flag yalnız Root/CEO/Admin/HrAdmin-dədir, filiallar arası
        // danışığı isə Mağaza Müdiri və Satıcı aparır. Nəticədə ekran onlara ümumiyyətlə
        // açılmazdı, `INTER_BRANCH_ALLOWED_ROLES = MAĞAZA MÜDİRİ` seçimi isə ölü qalardı.
        new("branch-chat", typeof(Views.Support.InterBranchChatView),
            RouteAccessPolicy.AnyOf(Permission.CanUseBranchChat)),

        // Söhbət Arxivi — ROOT_ONLY flag. Arxiv gündəlik ekranların görünürlük
        // qaydalarından kənara çıxdığı üçün başqa heç bir flag onu aça bilməz.
        new("chat-archive", typeof(Views.Support.ChatArchiveView),
            RouteAccessPolicy.AnyOf(Permission.CanViewChatArchive)),
        new("dashboard-builder", typeof(Views.Dashboard.DashboardBuilderView),
            RouteAccessPolicy.AnyOf(Permission.CanViewDashboardBuilder, Permission.CanEditDashboardWidgets)),
        new("digest-config", typeof(Views.Digest.ExecutiveDigestConfigView),
            RouteAccessPolicy.AnyOf(Permission.CanConfigureExecutiveDigest)),
        // Çox-filiallı müqayisə — use-case yalnız AllStores aktora işləyir (`RequireAllStores`).
        // Mağaza meneceri flag-i daşısa da ekranı açıb «texniki xəta» alırdı (canlı QA, 2026-10-04).
        new("benchmark", typeof(Views.Benchmarks.MultiStoreBenchmarkView),
            RouteAccessPolicy.AnyOf(Permission.CanViewEmployeeReports, Permission.CanExportReports)
                with { RequiresAllStores = true }),

        // Aylıq Hesabatlar — TƏK flag: `can_export_reports`. `CanViewEmployeeReports` QƏSDƏN
        // əlavə edilmir; bu ekran fayl ÇIXARIR (və cəriməni «ixrac olundu» işarələyir),
        // sadəcə hesabata baxmır.
        new("monthly-reports", typeof(Views.Reports.MonthlyReportsView),
            RouteAccessPolicy.AnyOf(Permission.CanExportReports)),

        // Kamera picker — cihaz idarəetməsi
        new("camera-picker", typeof(Views.Camera.CameraPickerView),
            RouteAccessPolicy.AnyOf(Permission.CanManageDevices)),

        // Qayıdış təsdiqi — kamera operatorunun əsas iş yeri.
        // K-16: `CanApproveDualControlOverride` DƏ qəbul edilir. `can_verify_returns`
        // kamera-only, `can_approve_dual_control_override` isə HR_Admin flag-ıdır və
        // anti-fraud qaydasına görə eyni adamda toplana bilmir — yalnız kamera flag-ı
        // tələb edilsəydi, 30+ dəqiqəlik vaxt düzəlişini təsdiqləyə biləcək YEGANƏ rol
        // bu ekrana ümumiyyətlə girə bilməzdi.
        new("leave-verification", typeof(Views.Camera.LeaveVerificationQueueView),
            RouteAccessPolicy.AnyOf(Permission.CanVerifyReturns, Permission.CanApproveDualControlOverride)),

        // STEP C — səhər check-in təsdiq növbəsi (Kamera Operatoru).
        // Eyni icazə `leave-verification` ilədir: hər ikisi operatorun TƏSDİQ işidir və
        // `AttendanceApprovalUseCase` daxildə məhz `CanVerifyReturns` tələb edir — burada
        // başqa flag yazsaydıq menyu açılar, əməliyyat isə istisna ilə dayanardı.
        new("attendance-approval", typeof(Views.Attendance.AttendanceApprovalQueueView),
            RouteAccessPolicy.AnyOf(Permission.CanVerifyReturns)),

        // Gündəlik tabel — Mağaza Menecerinin əsas gündəlik işi.
        new("daily-attendance", typeof(Views.Attendance.DailyAttendanceSheetView),
            RouteAccessPolicy.AnyOf(Permission.CanFillDailyAttendance)),

        // #17/#30 — ödənişlər və xatırlatma kanalı. `can_manage_license` ROOT_ONLY-dir:
        // ekran müştərilərin əlaqə ünvanlarını və lisenziya ödəniş vəziyyətini göstərir,
        // üstəlik oradan REAL məktub göndərilir. «Görmək = səlahiyyət» qaydası burada
        // ikiqat çəkir, çünki səhv adam «göndər» düyməsinə basa bilməməlidir.
        new("payments", typeof(Views.Payments.PaymentsView),
            RouteAccessPolicy.AnyOf(Permission.CanManageLicense)),

        // #26 — işdən çıxma checklist-i. HR sənəd axınıdır, ona görə eyni bayraq
        // (`can_manage_employee_documents`); use-case özü AllStores tələb edir.
        new("offboarding", typeof(Views.Offboarding.OffboardingView),
            RouteAccessPolicy.AnyOf(Permission.CanManageEmployeeDocuments)),

        // #26 — davranış və fırıldaq konsolu. Qapı ROL-ƏSASLIDIR (Root/CEO), bayraq deyil:
        // kataloqda bu analitikaya uyğun bayraq YOXDUR. `can_view_operator_performance` adı
        // ilə kamera operatoruna aiddir və sxemdə operator atribusiyası saxlanmır — uyğun
        // olmayan bayrağı «yaxın mənalı» deyə işlətmək kataloqu yalançı edərdi.
        new("fraud-console", typeof(Views.Analytics.FraudConsoleView), RouteAccessPolicy.RootCeo()),

        // #61 — istisna qutusu. `ExceptionDetectionWorker` hər 15 dəqiqədən bir sətir
        // yazırdı, use-case-də icazə qapısı da vardı — ekran isə yox idi.
        new("exceptions", typeof(Views.Exceptions.ExceptionInboxView),
            RouteAccessPolicy.AnyOf(Permission.CanViewExceptions)),

        // #61 — açıq sessiyalar. Ekran həssas məlumat göstərir (kim harada daxildir),
        // ona görə OXU da eyni bayraq arxasındadır — «görmək = səlahiyyət».
        new("sessions", typeof(Views.Security.SessionManagementView),
            RouteAccessPolicy.AnyOf(Permission.CanRevokeSessions)),

        // #61 — toplu əməliyyatlar. Bayraq girişi, Strict Hierarchy Guard isə hər SƏTRİ
        // qoruyur — ikisi fərqli suala cavab verir və ikisi də lazımdır.
        new("bulk-operations", typeof(Views.Employees.BulkOperationsView),
            RouteAccessPolicy.AnyOf(Permission.CanPerformBulkOperations)),

        // #61 — «Nə Yeni?» versiya jurnalı. Qapı OXU bayrağıdır; nəşr formu ekranın
        // içində ayrıca `can_publish_whats_new` ilə gizlədilir (iki fərqli hüquq).
        new("whats-new", typeof(Views.WhatsNew.WhatsNewView),
            RouteAccessPolicy.AnyOf(Permission.CanViewWhatsNew, Permission.CanPublishWhatsNew)),

        // #61 — sahə hesabatları. Qapı «bağlama» bayrağıdır (`can_conduct_store_audit`):
        // bildirmək (satıcı da bacarır) ilə hesabatı QƏRARA BAĞLAMAQ eyni hüquq deyil.
        new("field-reports", typeof(Views.FieldReports.FieldReportView),
            RouteAccessPolicy.AnyOf(Permission.CanConductStoreAudit)),

        // #61 — performans qiymətləndirməsi. Bayraq «kim apara bilər», Strict Hierarchy
        // Guard isə «kimi» sualına cavab verir — hər iki qat use-case-dədir.
        new("performance-reviews", typeof(Views.Performance.PerformanceReviewView),
            RouteAccessPolicy.AnyOf(Permission.CanConductPerformanceReview)),

        // #61 — işdən çıxma riski. Bal işçi haqqında HƏSSAS qiymətdir, ona görə ayrıca bayraq.
        new("attrition-risk", typeof(Views.Analytics.AttritionRiskView),
            RouteAccessPolicy.AnyOf(Permission.CanViewAttritionRisk)),

        // #61 — fövqəladə giriş (Break-Glass). İKİ bayraqdan BİRİ kifayətdir: idarəçi də,
        // təsdiqləyən etibarlı şəxs də eyni siyahıya baxmalıdır, əks halda təsdiqçi öz
        // növbəsini görməzdi (təsdiq pəncərəsi dəqiqələrlə ölçülür).
        new("break-glass", typeof(Views.Security.BreakGlassView),
            RouteAccessPolicy.AnyOf(Permission.CanManageBreakGlass, Permission.CanApproveBreakGlass)),

        // #29 — filial köçürmə təsdiq növbəsi.
        new("transfer-approvals", typeof(Views.Employees.TransferApprovalView),
            RouteAccessPolicy.AnyOf(Permission.CanApproveTransferRequest)),

        // #23 — növbə dəyişmə təsdiq növbəsi. Qapı use-case ilə EYNİ bayraqdadır
        // (`can_approve_shift_swap`): menyuda görünən element həmişə açıla bilməlidir.
        new("shift-swap-approvals", typeof(Views.Shifts.ShiftSwapApprovalView),
            RouteAccessPolicy.AnyOf(Permission.CanApproveShiftSwap)),

        // #43 — cihaz reyestri. `can_manage_devices` MƏHZ bu ekranın bayrağıdır; use-case
        // siyahını da onunla qoruyur, yəni «görmək = səlahiyyət» hər iki qatda eynidir.
        new("devices", typeof(Views.Devices.DeviceManagementView),
            RouteAccessPolicy.AnyOf(Permission.CanManageDevices)),

        // Filial reyestri. Kataloqda mağaza üçün ayrıca flag YOXDUR; `can_manage_positions`
        // seçilib — o, təşkilat skeletini quran ROOT_CEO hardlock-lu flag-dir, yəni HR_Admin
        // və ya Mağaza Menecerinə deleqasiya oluna bilmir (menecer öz filialının qurşağını
        // sürüşdürüb gecikmə hesablamasını dəyişə bilməməlidir). Əsaslandırma:
        // `StoreManagementUseCase` sinif başlığı.
        new("stores", typeof(Views.Stores.StoreManagementView),
            RouteAccessPolicy.AnyOf(Permission.CanManagePositions)),

        // ── Faza 8 dizayn demo-ları — İSTEHSALAT SİYAHISINDAN ÇIXARILDI (#83).
        //
        // Üç ekran qeydiyyatda qalırdı, lakin heç bir menyuda görünmürdü və heç bir
        // `NavigateTo` onlara aparmırdı — yəni Root belə çata bilmirdi. Ölü səth
        // müştəri buraxılışında qalmamalıdır: hər qeydiyyatlı marşrut ya çatılan
        // olmalıdır, ya da olmamalıdır.
        //
        // Fayllar SİLİNMİR — dizayn istinadı kimi repo-da qalır və lazım olsa bu üç
        // sətir geri qaytarılır.
    };
}
