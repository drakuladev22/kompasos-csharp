#nullable enable
using System.Collections.Frozen;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Policies;

/// <summary>
/// K-21 — hansı Root parametrinin HƏQİQƏTƏN oxunduğunu bildirir.
///
/// <para>
/// <b>PROBLEM:</b> <see cref="SystemLimitKey"/>-də 235 parametr elan olunub, lakin onların
/// yalnız 43-i hər hansı kod tərəfindən OXUNUR. Qalanları Root panelində görünür,
/// dəyişdirilə bilir, bazaya yazılır — və HEÇ NƏ baş vermir. Heç bir xəta da verilmir.
/// Sahibkar «gecikmə tolerantlığını 5 dəqiqə etdim» deyə bilər, halbuki həmin dəyər heç
/// yerdə oxunmur.
/// </para>
///
/// <para>
/// <b>NİYƏ SİYAHI, «HAMISINI QOŞMAQ» DEYİL:</b> qoşulmamış parametrlərin əksəriyyəti hələ
/// köçürülməmiş funksiyalara aiddir (illik məzuniyyət qaydaları, davranış analitikası,
/// növbə bazarı və s.). Onları süni şəkildə «oxumaq» heç nəyi düzəltməzdi. Dürüst həll
/// GÖRÜNÜRLÜKDÜR: istifadəçi hansı düyməyə basmağın nəticə verdiyini BİLMƏLİDİR.
/// </para>
///
/// <para>
/// <b>SİYAHI KÖHNƏLMİR:</b> <c>SystemLimitUsageTests</c> bütün <c>src/</c> ağacını skan edib
/// bu dəsti REALLIQLA tutuşdurur — hər iki istiqamətdə. Yeni parametr oxunmağa başlayanda
/// və ya oxunmaqdan çıxanda test sınır və siyahını yeniləməyi tələb edir.
/// </para>
/// </summary>
public static class SystemLimitUsage
{
    /// <summary>Kodun HƏQİQƏTƏN oxuduğu parametrlər (mexaniki skan ilə törədilib).</summary>
    public static readonly FrozenSet<SystemLimitKey> Wired = new HashSet<SystemLimitKey>
    {
        // Y-34 — ExceptionEngineUseCase.RunRulesAsync (qayda başına tapıntı həddi)
        SystemLimitKey.ExceptionMaxFindingsPerRule,
        // Y-24 — LeaveVerificationUseCase.CheckQuotaAsync (gündəlik fasilə sayğacı)
        SystemLimitKey.LunchBreakDailyCount,
        SystemLimitKey.TeaBreakDailyCount,
        // Fasilələr arası soyuma — LeaveVerificationUseCase.CheckQuotaAsync (BLOKLAYIR).
        // Ümumi qayda + hər fasilə növünün öz qaydası (LeaveQuotaPolicy.EvaluateCooldown).
        SystemLimitKey.BreakCooldownMinutes,
        SystemLimitKey.LunchBreakCooldownMinutes,
        SystemLimitKey.TeaBreakCooldownMinutes,
        // Y-06 — PersistentSessionManager.ResolveTimeoutsAsync
        SystemLimitKey.AdminPanelSessionIdleTimeoutMinutes,
        SystemLimitKey.AdminPanelSessionAbsoluteTimeoutHours,
        SystemLimitKey.CameraDashboardSessionAbsoluteTimeoutHours,
        // Y-10 — FaceEnrollmentUseCase.GraceForAsync / BuildOverdueFactsAsync
        // Y-44 — OneCSalesSyncUseCase (səhifələmə + ad uyğunlaşdırması) / OneCSyncWorker
        SystemLimitKey.ErpSyncPageSize,
        SystemLimitKey.ErpSyncMaxPagesPerRun,
        SystemLimitKey.ErpSyncMaxParallelServers,
        SystemLimitKey.ErpNameMatchThreshold,
        SystemLimitKey.ErpMatchAmbiguityMargin,
        SystemLimitKey.FaceEnrollmentGraceDays,
        SystemLimitKey.AnnouncementVisibilityDays,
        SystemLimitKey.AnnualLeaveCountsAsWorkedDay,
        // XAM SQL-dən oxunur (SupabaseAttendanceStores.VerifyAsync → `tolerance` CTE),
        // ona görə `ISystemLimits` üzərindən grep ilə görünmür. Qeydiyyat siyahısı
        // MEXANİZMDƏN asılı olmamalıdır — sual «kod bunu oxuyurmu», «necə oxuyur» deyil.
        SystemLimitKey.LateToleranceMinutes,
        // #6 — PIN uzunluğu: `PinPolicy.LoadAsync` oxuyur, kiosk pad-i ona tabedir.
        SystemLimitKey.PinMinLength,
        SystemLimitKey.PinMaxLength,

        // #15/#28 — üz-tanıma hədləri: `FaceControlPolicy.LoadAsync` hamısını oxuyur.
        // Əvvəl doqquz FACE_* açarı DefaultLimits-də vardı, oxuyan isə YOX idi.
        SystemLimitKey.FaceMatchTolerance,
        SystemLimitKey.FaceGateOnLoginEnabled,
        SystemLimitKey.FaceMismatchLockoutThreshold,
        SystemLimitKey.FaceDailyFailLimit,
        SystemLimitKey.FaceEnrollmentFrameCount,
        SystemLimitKey.FaceEnrollmentMinQuality,
        SystemLimitKey.FaceVerificationLogRetentionMonths,
        SystemLimitKey.FaceMinLivenessScore,

        // Hardcoded sabitlərin təmizlənməsi (#53, #79, #81, #84): hər biri əvvəl
        // yalnız `DefaultLimits`-də elan olunmuş, heç kim oxumayan açar idi.
        SystemLimitKey.PosMaxDiscountPctCeiling,
        SystemLimitKey.BenchmarkTrendMonths,
        SystemLimitKey.BenchmarkOutlierSigmaMultiplier,
        SystemLimitKey.AuditLogDefaultPageSize,
        SystemLimitKey.AuditLogMaxPageSize,
        SystemLimitKey.LicensePaymentReminderOffsetDays,
        // #31 — SMTP göndəriş taymautu. `SmtpMailer.ResolveTimeoutAsync` oxuyur; e-poçt
        // kanalı yazılana qədər açar elan olunmuşdu, lakin heç kim ona baxmırdı.
        SystemLimitKey.EmailSmtpTimeoutSeconds,

        // #55 — Master/Vendor dəstək panelinin SLA hədləri (kodda 4/24 idi, DB-də 24/72).
        SystemLimitKey.SupportFirstResponseSlaHours,
        SystemLimitKey.SupportResolutionSlaHours,
        SystemLimitKey.SupportSlaAtRiskRatio,
        // #78 — sənəd bitmə xəbərdarlığı (CSV «30,14,7»; kod tək 14-ə düşürdü).
        SystemLimitKey.EmployeeDocumentExpiryWarningDays,

        // #82 — fon işçilərinin skan tezliyi. Əvvəl `static readonly TimeSpan` idi:
        // nə DI, nə konfiqurasiya ilə dəyişdirilə bilmirdi.
        // #76/#89 — ehtiyat nüsxə saxlanma müddəti. Repozitoriya öz şərhində «DI wire
        // olunanadək 30» yazsa da, heç kim onu wire etmirdi — indi oxunur.
        // #54 — sübut/hesabat yükləmə həddi. Açar elan olunub, defoltu vardı, şərhlərdə
        // «Root parametri» yazılırdı, LAKİN heç kim oxumurdu: hədd həmişə 5 MB idi.
        // #77 — «AZN» beş müstəqil yerdə sabit idi; indi TƏK mənbədən (CurrencyDisplay).
        // KPI kataloqu — açar elan olunmuşdu və şərhlərdə «Root konfiqurasiyalıdır»
        // yazılırdı, lakin yeganə provayder kodda sabit dörd KPI qaytarırdı.
        SystemLimitKey.PerformanceReviewKpiCatalog,

        SystemLimitKey.CurrencyCode,

        SystemLimitKey.MaxUploadSizeBytes,

        SystemLimitKey.BackupRetentionDays,

        SystemLimitKey.WorkerAbsenceScanMinutes,
        SystemLimitKey.WorkerExceptionScanMinutes,
        SystemLimitKey.WorkerAnnualLeaveScanMinutes,
        SystemLimitKey.WorkerLeaveEscalationScanMinutes,
        // #14 — LeaveVerificationEscalationWorker: STEP 2 taymaut eskalasiyası.
        // Parametr əvvəl HEÇ YERDƏ oxunmurdu, çünki eskalasiyanı çağıran kod yox idi.
        SystemLimitKey.VerificationTimeoutMinutes,
        // Y-28 — AnnualLeaveEntitlementService.LoadAsync / CountDeductibleDaysAsync
        SystemLimitKey.AnnualLeaveBaseEntitlementDays,
        SystemLimitKey.AnnualLeaveSeniorityPeriodYears,
        SystemLimitKey.AnnualLeaveSeniorityBonusDays,
        SystemLimitKey.AnnualLeaveSeniorityBonusMaxDays,
        SystemLimitKey.AnnualLeaveCarryoverMaxDays,
        SystemLimitKey.AnnualLeaveCarryoverDeadlineMonth,
        SystemLimitKey.AnnualLeaveCarryoverDeadlineDay,
        SystemLimitKey.AnnualLeaveAccrualPeriod,
        SystemLimitKey.AnnualLeaveAccrualRateDaysPerPeriod,
        SystemLimitKey.AnnualLeaveDayCountMode,
        SystemLimitKey.AttritionAttendanceViolationWeight,
        SystemLimitKey.AttritionFineTrendWeight,
        SystemLimitKey.AttritionHighRiskThreshold,
        SystemLimitKey.AttritionLeaveUsageWeight,
        SystemLimitKey.AttritionNewHireRiskPoints,
        SystemLimitKey.AttritionNewHireThresholdMonths,
        SystemLimitKey.AttritionWindowMonths,
        SystemLimitKey.BehaviorBaselineWindowDays,
        SystemLimitKey.BehaviorPairCorrelationThreshold,
        SystemLimitKey.BehaviorPairMinSharedDays,
        SystemLimitKey.BehaviorPairSyncMinutes,
        SystemLimitKey.DashboardGridColumns,
        SystemLimitKey.DelayFineMaxPerIncident,
        SystemLimitKey.DelayFineRatePerMinute,
        SystemLimitKey.DualControlApprovalTimeoutMinutes,
        SystemLimitKey.DualControlThresholdMinutes,
        SystemLimitKey.FineAppealWindowHours,
        // Y-35 (qalıq): terminal PIN throttle-ın hədd və müddəti. Əvvəl `InMemoryPinThrottle`
        // üç dəyəri də hardcode edirdi (5 / 2 dəq / 15 dəq) — indi `KioskPinThrottlePolicy`
        // per-tenant oxuyur. AÇAR PƏNCƏRƏNİ DƏ TƏYİN EDİR (SPEC: «pəncərə + kilid müddəti»).
        SystemLimitKey.KioskStorePinLockoutMinutes,
        SystemLimitKey.KioskStorePinMaxFailedAttempts,
        SystemLimitKey.FineOwnerSharePercent,
        SystemLimitKey.LaborBreakRequiredAfterHours,
        SystemLimitKey.LaborMandatoryBreakMinutes,
        SystemLimitKey.LaborMaxConsecutiveWorkDays,
        SystemLimitKey.LaborMinRestHours,
        SystemLimitKey.LateArrivalFineMaxPerIncident,
        SystemLimitKey.LateArrivalFineRatePerMinute,
        SystemLimitKey.LeaveAllowanceFixedMinutes,
        SystemLimitKey.LeaveAllowanceSource,
        SystemLimitKey.LunchBreakDurationMinutes,
        SystemLimitKey.MonthlyLeaveMinutesLimit,
        SystemLimitKey.NtpMaxDriftSeconds,
        // Y-33: `OvertimeTrackingUseCase` artıq üç normanı da OXUYUR (əvvəl sinif sabiti idi —
        // Root normanı endirəndə aşım saatı sükutla itirdi).
        SystemLimitKey.OvertimeDailyNormHours,
        SystemLimitKey.OvertimeNotifyThresholdHours,
        SystemLimitKey.OvertimeWeeklyNormHours,
        SystemLimitKey.NtpMaxRoundTripSeconds,
        SystemLimitKey.NtpPollIntervalSeconds,
        SystemLimitKey.NtpQueryTimeoutSeconds,
        SystemLimitKey.NtpSampleTtlSeconds,
        // Y-35: PIN kilid parametrləri canlı bazada VAR idi, amma heç bir kod onları
        // oxumurdu — Root kilidi 60 dəqiqəyə qaldırırdı, sistem yenə 15-dən sonra açırdı.
        // İndi `PinPolicy.LoadAsync` hər PIN cəhdində per-tenant oxuyur.
        SystemLimitKey.PinLockoutMinutes,
        SystemLimitKey.PinMaxFailedAttempts,
        SystemLimitKey.ReportRangeMaxDays,
        SystemLimitKey.SchedulerLeaseMinutes,
        SystemLimitKey.SchedulerMaxAttempts,
        SystemLimitKey.SchedulerNightlyHour,
        SystemLimitKey.SchedulerPollIntervalMinutes,
        // Y-32: xal etiraz pəncərəsi ölü açar idi (sabit 72) — indi `SalesPointsUseCase`
        // onu award anında oxuyub sətrin özünə yazır.
        SystemLimitKey.SalesPointsDisputeWindowHours,
        // K-17 qalığı: qeydin YAZILMA yolu gələnə qədər uzunluq həddini heç kim oxumurdu —
        // indi `ShiftHandoffUseCase.LeaveNoteAsync` onu tətbiq edir.
        SystemLimitKey.ShiftHandoffNoteMaxChars,
        SystemLimitKey.ShiftHandoffVisibilityHours,
        SystemLimitKey.ShiftSwapHistoryPageSize,
        SystemLimitKey.ShiftSwapMaxLeadDays,
        // ── Y-41 / Y-39 (inteqrasiya + vendor paketi) ────────────────────────────
        // Bu açarlar canlı bazada VAR idi və Root paneldə dəyişdirilirdi, lakin heç bir kod
        // onları oxumurdu — «tənzimləmə var, təsiri yoxdur» halı.
        //   DRIVE_*  → SystemLimitsDriveApiOptions (DriveApiClient taymaut/retry/token marjası)
        //   ERP_REQUEST_TIMEOUT_SECONDS → HttpOneCConnectionTester (bağlantı testi taymautu)
        //   TELEGRAM_REQUEST_TIMEOUT_SECONDS → TelegramSupportBot (sorğu başına taymaut)
        //   LICENSE_*_OFFLINE_GRACE_DAYS → MTlsVendorLicenseClient (grace-in BİTMƏ həddi)
        SystemLimitKey.DriveMaxRetries,
        SystemLimitKey.DriveRequestTimeoutSeconds,
        SystemLimitKey.DriveTokenRefreshMarginSeconds,
        SystemLimitKey.ErpRequestTimeoutSeconds,
        SystemLimitKey.LicenseDefaultOfflineGraceDays,
        SystemLimitKey.LicenseMaxOfflineGraceDays,
        SystemLimitKey.LicenseMinOfflineGraceDays,
        SystemLimitKey.TelegramRequestTimeoutSeconds,
        // TELEGRAM_NOTIFY_MODE → SupportChatUseCase.ShouldNotifyAsync.
        //
        // Bu açar UZUN MÜDDƏT «tənzimləmə var, təsiri yoxdur» halında idi və səbəbi daha
        // dərində idi: texniki dəstək → Telegram körpüsünün ÖZÜ yox idi. Root panelə «yalnız
        // təcili» yazan operator bildirişlərin seçildiyini düşünürdü, halbuki heç bir texniki
        // mesaj Telegram-a getmirdi. Körpü qurulduqdan sonra açar real qapıya çevrildi.
        SystemLimitKey.TelegramNotifyMode,
        // FAZA 2 — filiallar arası danışıq.
        //   INTER_BRANCH_CHAT_ENABLED  → SupportChatUseCase.SendToBranchAsync (modul qapısı)
        //   INTER_BRANCH_ALLOWED_ROLES → InterBranchChatPolicy.CanStart (rol həddi)
        //   CHAT_POLL_INTERVAL_SECONDS → InterBranchChatViewModel (poll taymeri)
        SystemLimitKey.InterBranchChatEnabled,
        SystemLimitKey.InterBranchAllowedRoles,
        SystemLimitKey.ChatPollIntervalSeconds,
        //   CHAT_LOG_RETENTION_DAYS → ChatArchiveViewModel (defolt pəncərə + saxlanma nişanı)
        SystemLimitKey.ChatLogRetentionDays,
        //   CHAT_NOTIFICATION_SOUND_ENABLED → InterBranchChatViewModel (poll bildirişi)
        SystemLimitKey.ChatNotificationSoundEnabled,
        //   NOTIFICATION_SOUND_ENABLED → App.WireNotificationInbox (zəngin sayğac tiki)
        SystemLimitKey.NotificationSoundEnabled,
        //   BACKUP_DUMP_TIMEOUT_SECONDS / BACKUP_MIN_RETENTION_DAYS → TenantBackupService
        //   (ixracın vaxt həddi və saxlama müddətinin döşəməsi; 2026-09-27)
        SystemLimitKey.BackupDumpTimeoutSeconds,
        SystemLimitKey.BackupMinRetentionDays,
        //   UPDATE_DOWNLOAD_TIMEOUT_SECONDS → AutoUpdateService (installer endirməsinin ÜMUMİ həddi)
        SystemLimitKey.UpdateDownloadTimeoutSeconds,
        //   SALES_POINTS_CURRENCY_PER_POINT → MonthlySalesPointsUseCase (aylıq satış → xal dərəcəsi)
        SystemLimitKey.SalesPointsCurrencyPerPoint,
    }.ToFrozenSet();

    /// <summary>
    /// Bu parametrin dəyişdirilməsi real təsir göstərirmi?
    /// <c>false</c> olarsa UI istifadəçini XƏBƏRDAR etməlidir.
    /// </summary>
    public static bool IsWired(SystemLimitKey key) => Wired.Contains(key);

    /// <summary>Açar mətninə görə eyni yoxlama — UI kataloqu mətn açarla işləyir.</summary>
    public static bool IsWired(string dbKey) =>
        SystemLimitKeys.TryParse(dbKey, out var key) && Wired.Contains(key);
}
