using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Infrastructure;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Integrations;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <b>FAZA 6 A QRUPU — sxem sürüşməsi düzəlişlərinin kilidi.</b>
///
/// <para>
/// Hər test bir konkret <c>42703</c>/<c>42P01</c>/<c>23514</c> qüsurunu bağlayır. Naxış
/// <see cref="DailyAttendanceSheetRepositorySchemaShapeTests"/>-dən götürülüb: SQL sabiti
/// <c>public const</c> edilir və cədvəl/sütun adları test ilə KİLİDLƏNİR — belə ki, səhv ad
/// yalnız istifadəçi həmin ekranı açanda deyil, elə build-də üzə çıxsın.
/// </para>
/// <para>
/// Ümumi (bütün <c>src/</c> ağacı üzrə) mexaniki yoxlama üçün bax
/// <see cref="LiveSchemaTableContractTests"/>.
/// </para>
/// </summary>
public class SchemaDriftFixSchemaShapeTests
{
    // ═══════════════════ K-01 · audit_logs ═══════════════════

    /// <summary>
    /// <c>subject_id</c> canlı sxemdə YOXDUR. Sətir qayıtsaydı hər audit yazısı <c>42703</c>
    /// atardı və onu çağıran use case (icazə dəyişikliyi, DB switch, manual override)
    /// GERİ QAYIDARDI — yəni həm audit, həm əməliyyat itərdi.
    /// </summary>
    [Fact]
    public void AuditLog_Insert_Does_Not_Reference_subject_id() =>
        Assert.DoesNotContain("subject_id", SupabaseAuditLog.InsertSql, StringComparison.Ordinal);

    [Theory]
    [InlineData("kompasos.audit_logs")]
    [InlineData("action")]
    [InlineData("entity_type")]
    [InlineData("actor_id")]
    [InlineData("tenant_id")]
    public void AuditLog_Insert_Targets_The_Live_Columns(string fragment) =>
        Assert.Contains(fragment, SupabaseAuditLog.InsertSql, StringComparison.Ordinal);

    /// <summary>
    /// <c>occurred_at</c> QƏSDƏN göndərilmir — server saatı (DEFAULT now() + trigger)
    /// tətbiq olunur. Klient saatı manipulyasiya edilə bilər və CLAUDE.md cərimə
    /// hesablamasını VERİFİKASİYA OLUNMUŞ vaxta bağlayır.
    /// </summary>
    [Fact]
    public void AuditLog_Insert_Never_Sends_A_Client_Timestamp() =>
        Assert.DoesNotContain("occurred_at", SupabaseAuditLog.InsertSql, StringComparison.Ordinal);

    /// <summary>Audit APPEND-ONLY-dir: bu sinifdə UPDATE/DELETE yolu olmamalıdır.</summary>
    [Fact]
    public void AuditLog_Sql_Is_Append_Only()
    {
        Assert.DoesNotContain("UPDATE ", SupabaseAuditLog.InsertSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE ", SupabaseAuditLog.InsertSql, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <c>entity_type</c> NOT NULL və DEFAULT-suzdur. Dəyər action-ın birinci nöqtə-seqmentindən
    /// DETERMİNİST çıxarılır — uydurma sabit yazılmır.
    /// </summary>
    [Theory]
    [InlineData("employee.created", "employee")]
    [InlineData("erp.server.added", "erp")]
    [InlineData("db_switch.started", "db_switch")]
    [InlineData("auth.success", "auth")]
    [InlineData("nodot", "nodot")]
    [InlineData("  employee.updated  ", "employee")]
    public void AuditLog_EntityType_Comes_From_The_Action_Prefix(string action, string expected) =>
        Assert.Equal(expected, SupabaseAuditLog.EntityTypeFromAction(action));

    /// <summary>Boş action NOT NULL sütununu poza bilməz — erkən və ucadan rədd.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void AuditLog_Empty_Action_Fails_Loudly(string? action) =>
        Assert.Throws<ArgumentException>(() => SupabaseAuditLog.EntityTypeFromAction(action!));

    // ═══════════════════ K-02 · employees (PIN) ═══════════════════

    /// <summary>
    /// Canlı ad <c>pin_failed_attempts</c>-dir. Səhv ad kiosk PIN girişini TAMAMİLƏ
    /// çökdürürdü — oxu sorğusunun özü <c>42703</c> atırdı.
    /// </summary>
    [Fact]
    public void Credentials_Select_Uses_pin_failed_attempts()
    {
        Assert.Contains("pin_failed_attempts", SupabaseEmployeeCredentialsStore.SelectSql, StringComparison.Ordinal);
        Assert.DoesNotContain("failed_pin_attempts", SupabaseEmployeeCredentialsStore.SelectSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Credentials_Update_Uses_pin_failed_attempts()
    {
        Assert.Contains("pin_failed_attempts", SupabaseEmployeeCredentialsStore.UpdateAttemptsSql, StringComparison.Ordinal);
        Assert.DoesNotContain("failed_pin_attempts", SupabaseEmployeeCredentialsStore.UpdateAttemptsSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>totp_secret</c> sütunu canlı sxemdə ÜMUMİYYƏTLƏ yoxdur — sorğuya qayıtsa PIN
    /// girişi yenidən çökər. Sirr <c>null</c> qaytarılır və axın «2FA qurulmayıb» kimi davranır.
    /// </summary>
    [Fact]
    public void Credentials_Select_Never_Asks_For_totp_secret() =>
        Assert.DoesNotContain("totp_secret", SupabaseEmployeeCredentialsStore.SelectSql, StringComparison.Ordinal);

    /// <summary>Tenant filtri hər iki sorğuda qalmalıdır (SEC-008 fail-closed).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Credentials_Sql_Keeps_The_Tenant_Filter(bool read)
    {
        var sql = read ? SupabaseEmployeeCredentialsStore.SelectSql : SupabaseEmployeeCredentialsStore.UpdateAttemptsSql;
        Assert.Contains("@tenantId::uuid IS NULL OR tenant_id = @tenantId", sql, StringComparison.Ordinal);
    }

    // ═══════════════════ K-03 · attendance_events ═══════════════════

    /// <summary>
    /// Hədəf cədvəl yoxdursa çağıran ALDADILMAMALIDIR — mesaj səbəbi ADLA deyir və
    /// hadisənin buferdə saxlandığını bildirir.
    /// </summary>
    [Fact]
    public void Attendance_TargetMissing_Message_Names_The_Table_And_The_Buffer()
    {
        Assert.Contains("attendance_events", PostgresAttendanceEventLogger.TargetMissingMessage, StringComparison.Ordinal);
        Assert.Contains("bufer", PostgresAttendanceEventLogger.TargetMissingMessage, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <c>attendance_records</c> REAL QARŞILIQ DEYİL (gündə işçi başına bir sətir, hadisə
    /// növü sütunu yoxdur). Logger ora YÖNƏLDİLMƏMƏLİDİR — əks halda gün ərzindəki dörd
    /// hadisədən üçü sükutla itərdi.
    /// </summary>
    [Fact]
    public void Attendance_Logger_Is_Not_Redirected_To_attendance_records() =>
        Assert.DoesNotContain("attendance_records", PostgresAttendanceEventLogger.InsertSql, StringComparison.Ordinal);

    /// <summary>
    /// Drain yolu üçün dar port implement olunmalıdır — o, buferə TƏKRAR yazmır və
    /// uğursuzluqda istisna atır, yəni <c>MarkSyncedAsync</c>-ə çatmır.
    /// </summary>
    [Fact]
    public void Attendance_Logger_Implements_The_Replay_Port() =>
        Assert.True(typeof(IAttendanceEventReplayTarget)
            .IsAssignableFrom(typeof(PostgresAttendanceEventLogger)));

    /// <summary>Hədəf yoxluğu AYRICA istisna tipidir — keçici şəbəkə xətası ilə qarışmır.</summary>
    [Fact]
    public void Attendance_TargetMissing_Is_A_Distinct_Exception_Type() =>
        Assert.True(typeof(InvalidOperationException)
            .IsAssignableFrom(typeof(AttendanceEventTargetMissingException)));

    // ═══════════════════ K-22 · positions + position_permissions ═══════════════════

    [Fact]
    public void Position_Flags_Target_position_permissions()
    {
        foreach (var sql in new[]
                 {
                     SupabasePositionRepository.DeleteFlagsSql,
                     SupabasePositionRepository.InsertFlagSql,
                     SupabasePositionRepository.SelectFlagsSql,
                     SupabasePositionRepository.SchemaProbeSql,
                 })
        {
            Assert.Contains("position_permissions", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("role_permissions", sql, StringComparison.Ordinal);
        }
    }

    /// <summary>Sütunun canlı adı <c>flag_code</c>-dur, <c>permission_key</c> DEYİL.</summary>
    [Fact]
    public void Position_Flags_Use_flag_code()
    {
        Assert.Contains("flag_code", SupabasePositionRepository.InsertFlagSql, StringComparison.Ordinal);
        Assert.Contains("flag_code", SupabasePositionRepository.SelectFlagsSql, StringComparison.Ordinal);
        Assert.DoesNotContain("permission_key", SupabasePositionRepository.SelectFlagsSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Oxu <c>granted = TRUE</c> ilə süzülməlidir — açıq şəkildə RƏDD edilmiş sətir icazə
    /// kimi bərpa olunsaydı, geri alma tərsinə işləyərdi (fail-open).
    /// </summary>
    [Fact]
    public void Position_Flag_Read_Only_Restores_Granted_Rows() =>
        Assert.Contains("granted = TRUE", SupabasePositionRepository.SelectFlagsSql, StringComparison.Ordinal);

    /// <summary><c>effective_system_role</c> canlı <c>positions</c>-da yoxdur.</summary>
    [Theory]
    [InlineData(nameof(SupabasePositionRepository.SelectColumns))]
    [InlineData(nameof(SupabasePositionRepository.UpsertPositionSql))]
    public void Positions_Sql_Does_Not_Reference_effective_system_role(string which)
    {
        var sql = which == nameof(SupabasePositionRepository.SelectColumns)
            ? SupabasePositionRepository.SelectColumns
            : SupabasePositionRepository.UpsertPositionSql;
        Assert.DoesNotContain("effective_system_role", sql, StringComparison.Ordinal);
        Assert.Contains("priority", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// SPEC 2.1 pillə cədvəli. Domendəki <c>Position.Priority</c> (0..6) BU DEYİL —
    /// birbaşa yazılsaydı Kamera(5)/Satıcı(6) <c>chk_positions_priority_range</c>-i pozardı.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root, 0)]
    [InlineData(SystemRole.Ceo, 1)]
    [InlineData(SystemRole.Admin, 2)]
    [InlineData(SystemRole.HrAdmin, 3)]
    [InlineData(SystemRole.StoreManager, 3)]
    [InlineData(SystemRole.CameraOperator, 3)]
    [InlineData(SystemRole.Seller, 4)]
    public void Position_Priority_Matches_The_Spec_Tier_Table(SystemRole role, short expected) =>
        Assert.Equal(expected, SupabasePositionRepository.PriorityFor(role));

    /// <summary>Hər rol canlı CHECK diapazonuna (0..4) sığmalıdır.</summary>
    [Fact]
    public void Every_Role_Fits_The_Live_Priority_Check()
    {
        foreach (var role in Enum.GetValues<SystemRole>())
        {
            var p = SupabasePositionRepository.PriorityFor(role);
            Assert.InRange(p, (short)0, (short)4);
            // chk_camera_role_priority: kamera tipli rol üçün priority <= 3.
            if (role.IsCameraType()) Assert.True(p <= 3);
        }
    }

    /// <summary>Kanonik kod rolu birbaşa verir — login yolu ilə eyni mənbə.</summary>
    [Theory]
    [InlineData("ROOT", SystemRole.Root)]
    [InlineData("CEO", SystemRole.Ceo)]
    [InlineData("MAGAZA_MENECERI", SystemRole.StoreManager)]
    [InlineData("KAMERA_NEZARETCISI", SystemRole.CameraOperator)]
    [InlineData("SATICI", SystemRole.Seller)]
    public void Role_Is_Resolved_From_The_Canonical_Code(string code, SystemRole expected) =>
        Assert.Equal(expected, SupabasePositionRepository.ResolveRole(code, priority: 4, isCameraType: false, isStoreTier: false));

    /// <summary>
    /// T6 DƏRSİ: prioritet 3 ÜÇ rola uyğun gəlir — ayırd etmə <c>is_camera_type</c> və
    /// <c>is_store_tier</c> bayraqları ilə aparılır. Python-da məhz burada prioritet-3
    /// fərdi rol HR_ADMIN kimi görünüb anti-fraud qapısını yan keçmişdi.
    /// </summary>
    [Theory]
    [InlineData(3, true, false, SystemRole.CameraOperator)]
    [InlineData(3, false, true, SystemRole.StoreManager)]
    [InlineData(3, false, false, SystemRole.HrAdmin)]
    [InlineData(0, false, false, SystemRole.Root)]
    [InlineData(4, false, true, SystemRole.Seller)]
    public void Custom_Position_Role_Comes_From_Priority_Plus_Flags(
        short priority, bool camera, bool storeTier, SystemRole expected) =>
        Assert.Equal(expected, SupabasePositionRepository.ResolveRole("XUSUSI_VEZIFE", priority, camera, storeTier));

    /// <summary>
    /// Diapazondan kənar prioritet SÜKUTLA Satıcıya düşmür — belə davranış icazəsiz
    /// istifadəçini legitim rol kimi göstərərdi.
    /// </summary>
    [Fact]
    public void Unknown_Priority_Fails_Loudly() =>
        Assert.Throws<NotSupportedException>(
            () => SupabasePositionRepository.ResolveRole("XUSUSI", priority: 9, isCameraType: false, isStoreTier: false));

    /// <summary>
    /// `position_permissions` MƏCBURİDİR: prob onu tapmasa kod dayanmalıdır. Sükutla
    /// atlama fail-open idi — geri alınmış icazə <c>PermissionGuard.HasDefault</c>
    /// fallback-ı ilə açıq qalırdı.
    /// </summary>
    [Fact]
    public void Position_Schema_Probe_Checks_Both_Tables()
    {
        Assert.Contains("'positions'", SupabasePositionRepository.SchemaProbeSql, StringComparison.Ordinal);
        Assert.Contains("'position_permissions'", SupabasePositionRepository.SchemaProbeSql, StringComparison.Ordinal);
    }

    // ═══════════════════ webhook_endpoints ═══════════════════

    [Fact]
    public void Webhook_Sql_Uses_target_url_And_secret_encrypted()
    {
        foreach (var sql in new[] { SupabaseWebhookRepository.SelectColumns, SupabaseWebhookRepository.UpsertSql })
        {
            Assert.DoesNotContain("secret_mask", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("secret_updated_at", sql, StringComparison.Ordinal);
        }
        Assert.Contains("target_url", SupabaseWebhookRepository.UpsertSql, StringComparison.Ordinal);
        Assert.Contains("secret_encrypted", SupabaseWebhookRepository.UpsertSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Registry sorğusu <c>url</c> DEYİL <c>target_url</c> oxumalıdır və <c>max_per_minute</c>
    /// (canlıda yoxdur) sorğuya qayıtmamalıdır.
    /// </summary>
    [Fact]
    public void WebhookRegistry_List_Targets_The_Live_Columns()
    {
        Assert.Contains("target_url", WebhookRegistryService.ListSql, StringComparison.Ordinal);
        Assert.DoesNotContain("max_per_minute", WebhookRegistryService.ListSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Tenant filtri MƏCBURİDİR — əks halda bir tenant-in hadisəsi başqa tenant-in
    /// endpoint-inə göndərilə bilərdi.
    /// </summary>
    [Fact]
    public void WebhookRegistry_List_Filters_By_Tenant() =>
        Assert.Contains("tenant_id = @t", WebhookRegistryService.ListSql, StringComparison.Ordinal);

    /// <summary>Sürət limiti söndürülməməlidir — sütun yoxdursa da müsbət hədd qalır.</summary>
    [Fact]
    public void WebhookRegistry_Rate_Limit_Stays_Positive() =>
        Assert.True(WebhookRegistryService.DefaultMaxPerMinute > 0);

    // ═══════════════════ catalog · fine_types / leave_types / work_modes ═══════════════════

    /// <summary>
    /// <c>catalog_items</c> canlıda yoxdur — üç kataloq ÜÇ AYRI cədvəldədir. Bu, istifadəçinin
    /// cərimə növü qiymətlərini dəyişdiyi ekrandır; köhnə kod <c>NotSupportedException</c>
    /// ilə onu tamamilə bağlayırdı.
    /// </summary>
    [Theory]
    [InlineData("kompasos.work_modes")]
    [InlineData("kompasos.fine_types")]
    [InlineData("kompasos.leave_types")]
    public void Catalog_Targets_The_Three_Live_Tables(string table)
    {
        var all = string.Join("\n",
            SupabaseCatalogRepository.SelectWorkModeColumns, SupabaseCatalogRepository.UpsertWorkModeSql,
            SupabaseCatalogRepository.SelectFineTypeColumns, SupabaseCatalogRepository.UpsertFineTypeSql,
            SupabaseCatalogRepository.SelectLeaveTypeColumns, SupabaseCatalogRepository.UpsertLeaveTypeSql);
        Assert.Contains(table, all, StringComparison.Ordinal);
        Assert.DoesNotContain("catalog_items", all, StringComparison.Ordinal);
    }

    /// <summary>Cərimə/icazə növünün ad sütunu <c>name_az</c>-dır, <c>name</c> DEYİL.</summary>
    [Fact]
    public void Fine_And_Leave_Types_Use_name_az()
    {
        Assert.Contains("name_az", SupabaseCatalogRepository.SelectFineTypeColumns, StringComparison.Ordinal);
        Assert.Contains("name_az", SupabaseCatalogRepository.UpsertFineTypeSql, StringComparison.Ordinal);
        Assert.Contains("name_az", SupabaseCatalogRepository.SelectLeaveTypeColumns, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>work_modes.start_time</c>/<c>end_time</c> NOT NULL-dur — etiket hər yazıda
    /// parçalanmalıdır.
    /// </summary>
    [Theory]
    [InlineData("10:00–19:00", 10, 0, 19, 0)]
    [InlineData("09:30-18:15", 9, 30, 18, 15)]
    [InlineData(" 22:00 — 06:00 ", 22, 0, 6, 0)]
    public void Schedule_Label_Parses_Into_Two_Times(string label, int h1, int m1, int h2, int m2)
    {
        var (start, end) = SupabaseCatalogRepository.ParseScheduleLabel(label);
        Assert.Equal(new TimeSpan(h1, m1, 0), start);
        Assert.Equal(new TimeSpan(h2, m2, 0), end);
    }

    /// <summary>
    /// Naməlum format SÜKUTLA 00:00–00:00-a düşməməlidir — belə sətir bütün növbə və
    /// gecikmə hesablamalarını yanlış edərdi.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("tam gün")]
    [InlineData("10:00")]
    [InlineData("25:00–26:00")]
    public void Unparseable_Schedule_Label_Fails_Loudly(string label) =>
        Assert.Throws<ArgumentException>(() => SupabaseCatalogRepository.ParseScheduleLabel(label));

    // ═══════════════════ erp_servers ═══════════════════

    [Fact]
    public void Erp_Sql_Uses_password_encrypted_Not_password_mask()
    {
        foreach (var sql in new[] { SupabaseErpServerRepository.SelectColumns, SupabaseErpServerRepository.UpsertSql })
        {
            Assert.DoesNotContain("password_mask", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("password_updated_at", sql, StringComparison.Ordinal);
        }
        Assert.Contains("password_encrypted", SupabaseErpServerRepository.SelectColumns, StringComparison.Ordinal);
        Assert.Contains("password_encrypted", SupabaseErpServerRepository.UpsertSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Mövcud şifrəli parol adi «adı dəyiş» əməliyyatında ÜZƏRİNƏ YAZILMAMALIDIR —
    /// port plain parolu daşımır, ona görə sütun DO UPDATE siyahısında olmamalıdır.
    /// </summary>
    [Fact]
    public void Erp_Update_Never_Overwrites_The_Stored_Password()
    {
        var updatePart = SupabaseErpServerRepository.UpsertSql
            .Split("DO UPDATE SET", StringSplitOptions.None)[1];
        Assert.DoesNotContain("password_encrypted", updatePart, StringComparison.Ordinal);
    }

    /// <summary>Nüsxə cədvəlinin canlı adı <c>erp_server_config_backups</c>-dır.</summary>
    [Fact]
    public void Erp_Backups_Target_The_Live_Table()
    {
        foreach (var sql in new[]
                 {
                     SupabaseErpServerRepository.InsertBackupSql,
                     SupabaseErpServerRepository.SelectLastBackupSql,
                     SupabaseErpServerRepository.DeleteBackupSql,
                 })
        {
            Assert.Contains("erp_server_config_backups", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("erp_server_backups ", sql + " ", StringComparison.Ordinal);
        }
    }

    /// <summary>Nüsxə TƏK şifrəli JSON sahəsindədir — sütun-sütun kopya deyil.</summary>
    [Fact]
    public void Erp_Backup_Stores_An_Encrypted_Json_Blob() =>
        Assert.Contains("config_json_encrypted", SupabaseErpServerRepository.InsertBackupSql, StringComparison.Ordinal);

    /// <summary>Nüsxə LIFO-dur: son götürülən əvvəl bərpa olunur.</summary>
    [Fact]
    public void Erp_Backup_Restore_Is_LIFO() =>
        Assert.Contains("ORDER BY b.backed_up_at DESC", SupabaseErpServerRepository.SelectLastBackupSql, StringComparison.Ordinal);

    /// <summary>
    /// Canlı <c>kompasos.erp_server_status</c> enum-unun YALNIZ üç etiketi var. Köhnə kod
    /// <c>DRAFT</c>/<c>DISABLED</c> yazırdı və hər yazı <c>22P02</c> ilə düşürdü.
    /// </summary>
    [Theory]
    [InlineData(ErpServerStatus.Draft, "INACTIVE")]
    [InlineData(ErpServerStatus.Active, "ACTIVE")]
    [InlineData(ErpServerStatus.Disabled, "INACTIVE")]
    public void Erp_Status_Maps_To_A_Live_Enum_Label(ErpServerStatus status, string expected) =>
        Assert.Equal(expected, SupabaseErpServerRepository.StatusToDb(status));

    [Fact]
    public void Erp_Status_Never_Writes_A_Label_Outside_The_Live_Enum()
    {
        var live = new[] { "ACTIVE", "INACTIVE", "ERROR" };
        foreach (var s in Enum.GetValues<ErpServerStatus>())
            Assert.Contains(SupabaseErpServerRepository.StatusToDb(s), live);
    }

    /// <summary>
    /// FAIL-CLOSED xəritələmə: <c>INACTIVE</c> → <c>Draft</c>. <c>Disabled</c> qaytarsaydıq
    /// <c>ErpServer.HasVerifiedConfig</c> (<c>Status != Draft</c>) heç vaxt test edilməmiş
    /// serveri «konfiqurasiyası yoxlanılıb» sayardı.
    /// </summary>
    [Theory]
    [InlineData("ACTIVE", ErpServerStatus.Active)]
    [InlineData("INACTIVE", ErpServerStatus.Draft)]
    [InlineData("ERROR", ErpServerStatus.Active)]
    public void Erp_Status_Read_Back_Is_Fail_Closed(string raw, ErpServerStatus expected) =>
        Assert.Equal(expected, SupabaseErpServerRepository.StatusFromDb(raw));

    [Fact]
    public void Erp_Unknown_Status_Fails_Loudly() =>
        Assert.Throws<NotSupportedException>(() => SupabaseErpServerRepository.StatusFromDb("DRAFT"));

    // ═══════════════════ db_migration_events ═══════════════════

    /// <remarks>
    /// Söz sərhədi ilə axtarılır: <c>pending_buffer_flushed</c> canlı (DOĞRU) addır və
    /// köhnə <c>buffer_flushed</c>-i alt-sətir kimi ehtiva edir — sadə <c>Contains</c>
    /// yalançı uğursuzluq verərdi.
    /// </remarks>
    [Theory]
    [InlineData("event_id")]
    [InlineData("source_kind")]
    [InlineData("destination_kind")]
    [InlineData("started_at")]
    [InlineData("ended_at")]
    [InlineData("buffer_flushed")]
    public void Migration_Event_Sql_Drops_The_Nonexistent_Columns(string dead)
    {
        var all = SupabaseMigrationEventLog.StartSql + "\n"
                + SupabaseMigrationEventLog.FinishSql + "\n"
                + SupabaseMigrationEventLog.HistorySql;
        Assert.DoesNotMatch($@"(?<![a-z_]){System.Text.RegularExpressions.Regex.Escape(dead)}", all);
    }

    [Theory]
    [InlineData("source_target")]
    [InlineData("destination_target")]
    [InlineData("maintenance_window_start")]
    [InlineData("pending_buffer_flushed")]
    [InlineData("checksum_matched")]
    public void Migration_Event_Sql_Uses_The_Live_Columns(string live)
    {
        var all = SupabaseMigrationEventLog.StartSql + "\n"
                + SupabaseMigrationEventLog.FinishSql + "\n"
                + SupabaseMigrationEventLog.HistorySql;
        Assert.Contains(live, all, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>db_migration_events_status_check</c> yalnız dörd etiketi qəbul edir;
    /// <c>MigrationStatus.ToString()</c> («InProgress») <c>23514</c> atırdı.
    /// </summary>
    [Theory]
    [InlineData(MigrationStatus.InProgress, "IN_PROGRESS")]
    [InlineData(MigrationStatus.Completed, "COMPLETED")]
    [InlineData(MigrationStatus.RolledBack, "ROLLED_BACK")]
    [InlineData(MigrationStatus.Failed, "FAILED")]
    public void Migration_Status_Matches_The_Live_Check(MigrationStatus status, string expected)
    {
        Assert.Equal(expected, SupabaseMigrationEventLog.StatusToDb(status));
        Assert.Equal(status, SupabaseMigrationEventLog.StatusFromDb(expected));
    }

    [Fact]
    public void Migration_Status_Round_Trips_For_Every_Member()
    {
        foreach (var s in Enum.GetValues<MigrationStatus>())
            Assert.Equal(s, SupabaseMigrationEventLog.StatusFromDb(SupabaseMigrationEventLog.StatusToDb(s)));
    }

    // ═══════════════════ app_scheduled_job_runs ═══════════════════

    [Fact]
    public void Scheduler_Lease_Targets_app_scheduled_job_runs()
    {
        var all = SupabaseScheduledJobRepository.AcquireSql + "\n"
                + SupabaseScheduledJobRepository.MarkSucceededSql + "\n"
                + SupabaseScheduledJobRepository.MarkFailedSql;
        Assert.Contains("kompasos.app_scheduled_job_runs", all, StringComparison.Ordinal);
        Assert.DoesNotContain("kompasos.scheduled_jobs", all, StringComparison.Ordinal);
        // `leased_by` — köhnə `instance_id` sütunu canlıda yoxdur.
        Assert.Contains("leased_by", all, StringComparison.Ordinal);
        Assert.DoesNotContain("instance_id", all, StringComparison.Ordinal);
    }

    /// <summary>
    /// İcarə ATOMİK qalmalıdır: şərtli UPSERT + UNIQUE açar. Şərt itsəydi iki instansiya
    /// eyni işi paralel götürərdi.
    /// </summary>
    [Fact]
    public void Scheduler_Lease_Stays_Atomic()
    {
        Assert.Contains("ON CONFLICT (tenant_id, job_key, scheduled_for) DO UPDATE",
            SupabaseScheduledJobRepository.AcquireSql, StringComparison.Ordinal);
        Assert.Contains("leased_until <= @now", SupabaseScheduledJobRepository.AcquireSql, StringComparison.Ordinal);
        Assert.Contains("attempts < @maxAttempts", SupabaseScheduledJobRepository.AcquireSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>chk_job_run_finished</c>: RUNNING sətirdə <c>finished_at</c> NULL olmalıdır —
    /// təkrar icarədə sütun açıq şəkildə sıfırlanır.
    /// </summary>
    [Fact]
    public void Scheduler_Reacquire_Clears_finished_at() =>
        Assert.Contains("finished_at  = NULL", SupabaseScheduledJobRepository.AcquireSql, StringComparison.Ordinal);

    /// <summary><c>app_scheduled_job_runs_job_key_check</c>: açar BÖYÜK hərfli, ≥3 simvol.</summary>
    [Theory]
    [InlineData("nightly_backup", "NIGHTLY_BACKUP")]
    [InlineData("  Digest ", "DIGEST")]
    public void Scheduler_Job_Key_Is_Normalized(string input, string expected) =>
        Assert.Equal(expected, SupabaseScheduledJobRepository.NormalizeJobKey(input));

    [Theory]
    [InlineData("ab")]
    [InlineData("")]
    public void Scheduler_Too_Short_Job_Key_Fails_Loudly(string input) =>
        Assert.Throws<ArgumentException>(() => SupabaseScheduledJobRepository.NormalizeJobKey(input));

    // ═══════════════════ telegram_config ═══════════════════

    [Fact]
    public void Telegram_Sql_Uses_bot_token_encrypted()
    {
        var all = SupabaseTelegramConfigRepository.SelectSql + "\n"
                + SupabaseTelegramConfigRepository.ArchiveSql + "\n"
                + SupabaseTelegramConfigRepository.UpsertSql;
        Assert.Contains("bot_token_encrypted", all, StringComparison.Ordinal);
        Assert.DoesNotContain("token_mask", all, StringComparison.Ordinal);
        // `secret_encrypted` telegram cədvəlində YOXDUR (o, webhook_endpoints sütunudur).
        Assert.DoesNotContain("secret_encrypted", all, StringComparison.Ordinal);
    }

    /// <summary>
    /// Tarixçə cədvəlində <c>is_active</c>/<c>updated_by</c>/<c>archived_at</c> YOXDUR —
    /// canlı adlar <c>replaced_by</c>/<c>replaced_at</c>-dır.
    /// </summary>
    [Fact]
    public void Telegram_History_Uses_replaced_by_And_replaced_at()
    {
        Assert.Contains("replaced_by", SupabaseTelegramConfigRepository.ArchiveSql, StringComparison.Ordinal);
        Assert.Contains("replaced_at", SupabaseTelegramConfigRepository.ArchiveSql, StringComparison.Ordinal);
        Assert.DoesNotContain("archived_at", SupabaseTelegramConfigRepository.ArchiveSql, StringComparison.Ordinal);
        Assert.DoesNotContain("is_active", SupabaseTelegramConfigRepository.ArchiveSql, StringComparison.Ordinal);
    }

    // ═══════════════════ plugins ═══════════════════

    [Theory]
    [InlineData("digest")]
    [InlineData("installed_at")]
    [InlineData("last_changed_by")]
    [InlineData("last_changed_at")]
    public void Plugin_Sql_Drops_The_Nonexistent_Columns(string dead)
    {
        var all = SupabasePluginRegistry.SelectColumns + "\n" + SupabasePluginRegistry.UpsertSql;
        Assert.DoesNotContain(dead, all, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>capabilities</c> canlıda AYRICA sütun deyil — <c>manifest</c> jsonb-nin açarıdır.
    /// Xam sütun kimi yazılsaydı hər plugin sorğusu yenidən <c>42703</c> atardı.
    /// </summary>
    [Fact]
    public void Plugin_Capabilities_Live_Inside_The_Manifest_Json()
    {
        Assert.Contains("manifest->'capabilities'", SupabasePluginRegistry.SelectColumns, StringComparison.Ordinal);
        // INSERT sütun siyahısında xam `capabilities` OLMAMALIDIR.
        var insertList = SupabasePluginRegistry.UpsertSql
            .Split("VALUES", StringSplitOptions.None)[0];
        Assert.DoesNotContain("capabilities", insertList, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("manifest")]
    [InlineData("approved_by")]
    [InlineData("approved_at")]
    [InlineData("package_path")]
    public void Plugin_Sql_Uses_The_Live_Columns(string live)
    {
        var all = SupabasePluginRegistry.SelectColumns + "\n" + SupabasePluginRegistry.UpsertSql;
        Assert.Contains(live, all, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>chk_plugin_approved</c>: APPROVED sətir <c>signature_verified</c> tələb edir.
    /// Aqreqat imzasız plugin yaratmadığı üçün dəyər sabit TRUE yazılır.
    /// </summary>
    [Fact]
    public void Plugin_Insert_Marks_Signature_Verified() =>
        Assert.Contains("signature_verified", SupabasePluginRegistry.UpsertSql, StringComparison.Ordinal);

    /// <summary>
    /// <c>name</c>/<c>version</c> UNIQUE açarın hissəsidir — DO UPDATE-də dəyişdirilməməlidir.
    /// </summary>
    [Fact]
    public void Plugin_Update_Does_Not_Touch_The_Unique_Key()
    {
        var updatePart = SupabasePluginRegistry.UpsertSql.Split("DO UPDATE SET", StringSplitOptions.None)[1];
        Assert.DoesNotContain("name ", updatePart, StringComparison.Ordinal);
        Assert.DoesNotContain("version ", updatePart, StringComparison.Ordinal);
    }

    // ═══════════════════ backup_records ═══════════════════

    /// <summary>
    /// <c>backup_restore_events</c> canlıda yoxdur — bərpa izi <c>backup_records</c>
    /// sətrinin öz sütunlarına yazılır. Köhnə kod <c>42P01</c>-i tutub yalnız WARNING
    /// yazırdı, yəni audit izi HEÇ YERƏ düşmürdü.
    /// </summary>
    [Fact]
    public void Backup_Restore_Trail_Goes_To_backup_records()
    {
        Assert.Contains("kompasos.backup_records", SupabaseBackupOperations.MarkRestoredSql, StringComparison.Ordinal);
        Assert.Contains("restored_at", SupabaseBackupOperations.MarkRestoredSql, StringComparison.Ordinal);
        Assert.Contains("restored_by", SupabaseBackupOperations.MarkRestoredSql, StringComparison.Ordinal);
        Assert.DoesNotContain("backup_restore_events", SupabaseBackupOperations.MarkRestoredSql, StringComparison.Ordinal);
    }

    /// <summary>Bərpa vaxtı SERVER saatındandır — klient saatı manipulyasiya edilə bilər.</summary>
    [Fact]
    public void Backup_Restore_Timestamp_Comes_From_The_Server() =>
        Assert.Contains("restored_at = now()", SupabaseBackupOperations.MarkRestoredSql, StringComparison.Ordinal);
}
