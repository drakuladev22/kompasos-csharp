namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.3 — 64 `can_*` flag-i. Adlar SPEC-in `permission_flags` cədvəlindəki dəqiq
/// snake-case adlarına uyğundur (bax <see cref="PermissionCatalog.DbKey"/>).
/// Şərti-idarəçilik həddi (<see cref="HardlockLevel"/>) və defolt rollar
/// <see cref="PermissionCatalog"/>-da.
/// </summary>
public enum Permission
{
    // Alfabet sırası ilə. Numerik dəyər sabit — DB seed ilə heç bir asılılıq YOX;
    // sırf enum kimliyi. Ad → DbKey mapping-i PermissionCatalog-dadır.
    CanApproveBreakGlass = 1,
    CanApproveDualControlOverride = 2,
    CanApproveLeaveAppeal = 3,
    CanApproveShiftSwap = 4,
    CanApproveTaskEvidence = 5,
    CanApproveTransferRequest = 6,
    CanAssignTasks = 7,
    CanBroadcastAnnouncements = 8,
    CanConductPerformanceReview = 9,
    CanConductStoreAudit = 10,
    CanConfigureExecutiveDigest = 11,
    CanContactSupport = 12,
    CanControlUserPermissions = 13,
    CanEditDashboardWidgets = 14,
    CanExportReports = 15,
    CanFillDailyAttendance = 16,
    CanIssueFines = 17,
    CanManageBackups = 18,
    CanManageBreakGlass = 19,
    CanManageCampaignPeriods = 20,
    CanManageDevices = 21,
    CanManageDriveConnection = 22,
    CanManageEmployeeDocuments = 23,
    CanManageEmployees = 24,
    CanManageErpConnections = 25,
    CanManageErpServers = 26,
    CanManageExportCorrections = 27,
    CanManageFaceExemptions = 28,
    CanManageFineTypes = 29,
    CanManageLeaveBalances = 30,
    CanManageLeaveTypes = 31,
    CanManageLicense = 32,
    CanManagePermissions = 33,
    CanManagePlugins = 34,
    CanManagePosThresholds = 35,
    CanManagePositions = 36,
    CanManageRoles = 37,
    CanManageSalesPoints = 38,
    CanManageShifts = 39,
    CanManageSystemLimits = 40,
    CanManageTelegramConfig = 41,
    CanManageWebhooks = 42,
    CanManageWorkModes = 43,
    CanOverrideReturnTime = 44,
    CanPerformBulkOperations = 45,
    CanPublishFines = 46,
    CanPublishWhatsNew = 47,
    CanReportIncident = 48,
    CanResetPassword = 49,
    CanResetPin = 50,
    CanResolveSyncConflicts = 51,
    CanRevokeSessions = 52,
    CanSwitchDb = 53,
    CanVerifyReturns = 54,
    CanViewAttritionRisk = 55,
    CanViewAuditLogs = 56,
    CanViewDashboardBuilder = 57,
    CanViewEmployeeReports = 58,
    CanViewExceptions = 59,
    CanViewInternalRequests = 60,
    CanViewOperatorPerformance = 61,
    CanViewSystemHealth = 62,
    CanViewTechnicalSupport = 63,
    CanViewWhatsNew = 64,

    /// <summary>
    /// Filiallar arası söhbət (BRANCH kanalı).
    ///
    /// <para>
    /// <b>Niyə <see cref="CanContactSupport"/> yaramır:</b> həmin flag Root/CEO/Admin/HrAdmin-ə
    /// verilir və MƏQSƏDİ hazırlayıcı ilə əlaqədir. Filiallar arası danışığı isə məhz mağaza
    /// işçiləri (Mağaza Müdiri, Satıcı) aparır — onlara `can_contact_support` versəydik,
    /// hər satıcı eyni zamanda hazırlayıcıya birbaşa müraciət kanalı da alardı. İki fərqli
    /// auditoriya = iki fərqli flag.
    /// </para>
    ///
    /// <para>
    /// Anti-fraud qadağan siyahısına DAXİL DEYİL: yazışma nə cərimə yaradır, nə qayıdış
    /// təsdiqləyir, nə vaxt dəyişir — vəzifə ayrılığına toxunmur.
    /// </para>
    /// </summary>
    CanUseBranchChat = 65,

    /// <summary>
    /// Söhbət Arxivi — BÜTÜN keçmiş yazışmalar (texniki + daxili + filiallar arası),
    /// bütün filiallar üzrə.
    ///
    /// <para>
    /// <b>Niyə ROOT_ONLY:</b> arxiv gündəlik ekranların görünürlük qaydalarından KƏNARA
    /// çıxır — filial C, A↔B söhbətini adi ekranda görmür, arxivdə isə hər şey açıqdır.
    /// Belə bir səlahiyyəti paylanabilən etsəydik, «görmək = icazəyə malik olmaq» prinsipi
    /// bir dəlik açardı: kimsə arxiv vasitəsilə heç vaxt icazəsi olmayan yazışmanı oxuyardı.
    /// </para>
    ///
    /// <para>
    /// <b>Arxivə baxış AUDİTLƏNİR</b> (<c>chat.archive.viewed:&lt;ticket&gt;</c>) — Root-un
    /// öz baxışı da izlənilir. Nəzarətsiz arxiv nəzarətdən kənar qalan yeganə yer olardı.
    /// </para>
    /// </summary>
    CanViewChatArchive = 66,

    // ─── KPI XALLARI VƏ HƏDİYYƏLƏR (sahibin qərarı 2026-09-28) ───
    //
    // «Root təyin edə bilsin kim satışları və balları təsdiq edəcək, kim hədiyyə əlavə edəcək.»
    // Üçü də sistem rollarında belə flag matrisindən açılıb-bağlanır
    // (PermissionCatalog.IsAdjustableOnSystemRoles). Hər biri QƏRAR verir, ona görə hər birinin
    // domendə öz-özünə qadağası var: öz xalını təsdiqləmək, öz hədiyyəsini göndərmək olmaz.

    /// <summary>Aylıq satış xallarını təsdiqlə — 1C satışından hesablanan xal yalnız təsdiqdən sonra yazılır.</summary>
    CanApproveSalesPoints = 67,

    /// <summary>Hədiyyə kataloqunu idarə et — əlavə et, qiymət/stok dəyiş, passivləşdir.</summary>
    CanManageRewards = 68,

    /// <summary>Hədiyyə sorğularını icra et — təsdiq / göndərildi / rədd. Yeni sorğu bildirişi bunlara gedir.</summary>
    CanFulfilRewards = 69
}
