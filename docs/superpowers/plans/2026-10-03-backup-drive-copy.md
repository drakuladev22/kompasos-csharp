# Ehtiyat nüsxənin Google Drive-a ikinci nüsxəsi — İcra planı

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Hər uğurlu `.kbak` nüsxəsi, «Drive-a da yüklə» açarı açıqdırsa, şirkətin qoşulu Google Drive-ına da (resumable + MD5 yoxlaması ilə) yüklənir; lokal ilə eyni saxlama; gecikmədə bildiriş.

**Architecture:** Növbə (outbox): lokal nüsxə əvvəlki kimi yazılır, «Drive-a gözləyir» HESABLANIR (açar ∧ `created_at ≥ drive_copy_since` ∧ `drive_file_id IS NULL`). `BackupDriveCopyService` (Infrastructure) atomik götürmə ilə yükləyir; gecə işçisi hər turda, ekran «İndi Nüsxə Yarat»-dan sonra onu çağırır. Mövcud backup SQL-inə toxunulmur — `028` yoxdursa yalnız Drive hissəsi «miqrasiya yoxdur» deyir.

**Tech Stack:** .NET 8, WPF (CommunityToolkit.Mvvm), Npgsql 8, xUnit, Google Drive REST v3 (resumable upload).

**Spec:** `docs/superpowers/specs/2026-10-03-backup-drive-copy-design.md`

## Global Constraints

- Qat sırası: `KompasOS.Core` → yalnız BCL; portlar `Core/Interfaces/`-də, implementasiya `Infrastructure/`-da; UI hər ikisini bilir.
- Şərhlər, XML `<summary>`, istifadəçi mətnləri, log açarları **Azərbaycan dilində**; sinif/metod adları ingiliscə. Şərh NİYƏ-ni izah edir.
- Placeholder QADAĞANDIR (`// TODO`, `NotImplementedException` — interfeys imzasından başqa).
- Domen kodu `DateTime.Now` çağırmır — `IServerClock`; bütün `DateTimeOffset` UTC.
- SQL 100% parametrli (`@name`); hər sorğuda `tenant_id = @t`.
- Mövcud `TenantBackupService` SQL sabitlərinə (`SelectSettingsSql`, `InsertRecordSql`, `ListForRetentionSql`) `drive_` sütunu ƏLAVƏ EDİLMİR.
- Yükləmə zamanı DB bağlantısı TUTULMUR (pooler 15 bağlantı).
- Audit istisnası udulmur (`IAuditLog.WriteAsync` xətası çağırana çatır).
- Yeni sabitlər (sahibin təsdiqi ilə «Root parametri DEYİL»): hissə **2 MiB**, götürmə müddəti **30 dəq**, turda şirkət başına **3** nüsxə. Gecikmə həddi mövcud `BackupSchedule.StaleAfter` (26 saat).
- Qapı (hər tapşırıqdan sonra): `dotnet build KompasOS.sln --no-restore -c Release -warnaserror` (0 xəbərdarlıq) və `dotnet test KompasOS.sln --no-build -c Release`.
  PowerShell-də əvvəl: `$env:PATH = "$env:PATH;C:\Program Files\dotnet"`. WDAC bloklasa: `Get-ChildItem . -Recurse -Include *.dll | Unblock-File`.
- Commit mesajı sonu: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Sahibin `prompt/`, `docs/reco/` və s. 34 silinməsi commit-ə SALINMIR — yalnız adı çəkilən fayllar `git add` olunur.

## Review Focus

1. **`028` tətbiq olunmayıb** — nüsxə ekranı və gecə nüsxəsi əvvəlki kimi işləməlidir, yalnız Drive açarı «028 tətbiq olunmayıb» deməlidir. → Tapşırıq 5 (`Existing_backup_sql_never_mentions_drive_columns`), Tapşırıq 8 (`Migration_missing_disables_the_switch_with_the_reason`).
2. **Yavaş/qırılan kanal yükləmənin ortasında** — server hissənin bir qismini saxlayıb 503 qaytarır; yükləmə saxlanan yerdən davam etməli, fayl bütöv çatmalıdır. → Tapşırıq 4 (`After_a_failed_chunk_the_upload_resumes_from_what_the_server_kept`).
3. **Drive hesabı dəyişib / razılıq geri alınıb, sonra saxlama müddəti bitir** — köhnə bağlantı ilə silinməli; ləğv olunubsa lokal silmə dayanmamalı; müvəqqəti xətada nüsxə qalmalıdır. → Tapşırıq 6 (`TryDeleteCopy_*` testləri), Tapşırıq 7 (`Records_whose_drive_copy_could_not_be_removed_are_kept`).
4. **İki kompüter eyni nüsxəni eyni anda götürür** — yalnız biri götürməlidir. → Tapşırıq 5 SQL forması (`FOR UPDATE OF c SKIP LOCKED` + lease) və Tapşırıq 9 canlı yoxlaması (`A_second_claim_does_not_get_the_same_record`).
5. **Fayl yalnız başqa kompüterin qovluğundadır** — bu kompüter Drive-a müraciət etməməli, götürməni dərhal buraxmalı, səbəbi yazmalıdır. → Tapşırıq 6 (`A_file_this_computer_cannot_see_is_released_without_touching_drive`).

---

## Fayl xəritəsi

| Fayl | Yeni/Dəyişən | Məsuliyyət |
|---|---|---|
| `installer/migrations/028-backup-drive-copy.sql` | Yeni | Sütunlar, indeks, `GRANT UPDATE` |
| `src/KompasOS.Core/Domain/Backup/BackupDriveCopy.cs` | Yeni | Vəziyyət tipləri + `BackupDrivePolicy` |
| `src/KompasOS.Core/Interfaces/IBackupDriveCopy.cs` | Yeni | Core portu |
| `src/KompasOS.Core/UseCases/BackupAccessUseCase.cs` | Dəyişən | Drive statusu, açar, «indi yüklə», sətir vəziyyəti |
| `src/KompasOS.Core/Interfaces/IDriveStoragePorts.cs` | Dəyişən | `IDriveApi.UploadFileResumableAsync` + `DriveUploadResult` |
| `src/KompasOS.Infrastructure/Storage/DriveApiClient.cs` | Dəyişən | Resumable yükləmə |
| `src/KompasOS.Infrastructure/Backup/BackupDriveCopyStore.cs` | Yeni | SQL (sxemə dözümlü) |
| `src/KompasOS.Infrastructure/Backup/BackupDriveClientFactory.cs` | Yeni | Şirkət/bağlantı üçün qısaömürlü klient |
| `src/KompasOS.Infrastructure/Backup/BackupDriveCopyService.cs` | Yeni | `IBackupDriveCopy` + silmə |
| `src/KompasOS.Infrastructure/Backup/TenantBackupService.cs` | Dəyişən | Saxlamada Drive-dakını əvvəl sil |
| `src/KompasOS.Infrastructure/Backup/BackupSchedulerWorker.cs` | Dəyişən | Tur + gecikmə bildirişi |
| `src/KompasOS.UI/App.xaml.cs` | Dəyişən | DI |
| `src/KompasOS.UI/ViewModels/Backup/BackupAccessViewModel.cs` | Dəyişən | Açar, status, sətir mətni |
| `src/KompasOS.UI/Views/Backup/BackupAccessView.xaml` | Dəyişən | Açar bölməsi, sətirdə nişan |
| `CLAUDE.md` | Dəyişən | §5 sabitlər, §8 cədvəl, §10 bənd 10 |

---

### Task 1: Miqrasiya `028`

**Files:**
- Create: `installer/migrations/028-backup-drive-copy.sql`
- Modify: `tests/KompasOS.Infrastructure.Tests/SqlMigrationRunnerTests.cs` (gözlənilən sıra)
- Create: `tests/KompasOS.Infrastructure.Tests/BackupDriveCopyMigrationTests.cs`

**Interfaces:**
- Produces: `backup_settings.drive_copy_enabled boolean NOT NULL DEFAULT false`, `backup_settings.drive_copy_since timestamptz`; `backup_records.drive_file_id text`, `drive_connection_id uuid`, `drive_uploaded_at timestamptz`, `drive_last_error text`, `drive_attempts integer NOT NULL DEFAULT 0`, `drive_claimed_at timestamptz`, `drive_claimed_by text`.

- [ ] **Step 1: Uğursuz testləri yaz**

`tests/KompasOS.Infrastructure.Tests/BackupDriveCopyMigrationTests.cs`:

```csharp
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// 028 — Drive-a ikinci nüsxənin sütunları. Fayl idempotent olmalıdır (runner təkrar çağırışı
/// reyestrlə atlayır, amma operator faylı əl ilə də işlədə bilər) və tətbiq rolu sütunları
/// YENİLƏYƏ bilməlidir — baza sxemi `backup_records`-a yalnız SELECT/INSERT/DELETE verir.
/// </summary>
public sealed class BackupDriveCopyMigrationTests
{
    private static string Sql() => File.ReadAllText(Path.Combine(RepoRoot(), "installer", "migrations", "028-backup-drive-copy.sql"));

    [Theory]
    [InlineData("drive_copy_enabled")]
    [InlineData("drive_copy_since")]
    [InlineData("drive_file_id")]
    [InlineData("drive_connection_id")]
    [InlineData("drive_uploaded_at")]
    [InlineData("drive_last_error")]
    [InlineData("drive_attempts")]
    [InlineData("drive_claimed_at")]
    [InlineData("drive_claimed_by")]
    public void Every_column_is_added_idempotently(string column) =>
        Assert.Contains($"ADD COLUMN IF NOT EXISTS {column}", Sql(), StringComparison.Ordinal);

    [Fact]
    public void The_app_role_may_update_backup_records() =>
        Assert.Contains("GRANT UPDATE ON kompasos.backup_records TO kompasos_app", Sql(), StringComparison.Ordinal);

    [Fact]
    public void Encoding_is_the_first_statement() =>
        Assert.StartsWith("-- UTF-8.", Sql(), StringComparison.Ordinal);

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
```

`tests/KompasOS.Infrastructure.Tests/SqlMigrationRunnerTests.cs` — `"027-kpi-rewards.sql",` sətrindən SONRA əlavə et:

```csharp
                // Drive-a ikinci nüsxə (2026-10-03) -- backup_settings/backup_records-a
                // sütunlar; 026-dan SONRA (backup_settings-i məhz 026 yaradır).
                "028-backup-drive-copy.sql",
```

- [ ] **Step 2: Testləri qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test tests/KompasOS.Infrastructure.Tests --no-build -c Release --filter "FullyQualifiedName~BackupDriveCopyMigrationTests|FullyQualifiedName~Real_miqrasiya_qovlugu"`
Expected: FAIL — `FileNotFoundException` (028 yoxdur) və sıra testi 028-i tapmır.

- [ ] **Step 3: Miqrasiyanı yaz**

`installer/migrations/028-backup-drive-copy.sql`:

```sql
-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — EHTİYAT NÜSXƏNİN GOOGLE DRIVE-A İKİNCİ NÜSXƏSİ
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN (sahibin qərarı 2026-10-03)
--  ───────────────────────────────────
--  Nüsxə yalnız bir qovluqdadır — kompüter/server sıradan çıxsa nüsxə də gedir. İkinci
--  nüsxə şirkətin qoşulu Google Drive-ına yüklənir (bax docs/superpowers/specs/
--  2026-10-03-backup-drive-copy-design.md).
--
--  «GÖZLƏYİR» YAZILMIR, HESABLANIR: açar açıq ∧ created_at ≥ drive_copy_since ∧
--  drive_file_id IS NULL. Mövcud nüsxə SQL-i dəyişmir — bu fayl tətbiq olunmasa da lokal
--  nüsxə əvvəlki kimi işləyir, yalnız Drive açarı «028 tətbiq olunmayıb» deyir.
--
--  FK YOXDUR (drive_connection_id): bağlantı sətri silinsə belə qeyd qalmalıdır; silmə
--  yolu tapılmayan bağlantını «yetim fayl» kimi jurnala yazır.
--
--  İDEMPOTENT: ADD COLUMN IF NOT EXISTS, CREATE INDEX IF NOT EXISTS, şərti GRANT.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

ALTER TABLE kompasos.backup_settings
    ADD COLUMN IF NOT EXISTS drive_copy_enabled boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS drive_copy_since   timestamp with time zone;

ALTER TABLE kompasos.backup_records
    ADD COLUMN IF NOT EXISTS drive_file_id       text,
    ADD COLUMN IF NOT EXISTS drive_connection_id uuid,
    ADD COLUMN IF NOT EXISTS drive_uploaded_at   timestamp with time zone,
    ADD COLUMN IF NOT EXISTS drive_last_error    text,
    ADD COLUMN IF NOT EXISTS drive_attempts      integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS drive_claimed_at    timestamp with time zone,
    ADD COLUMN IF NOT EXISTS drive_claimed_by    text;

-- Götürmə sorğusu «bu şirkətin Drive-a hələ çatmamış nüsxələri»ni ən yenidən axtarır.
CREATE INDEX IF NOT EXISTS ix_backup_records_drive_pending
    ON kompasos.backup_records (tenant_id, created_at DESC)
    WHERE drive_file_id IS NULL;

-- Baza sxemi kompasos_app-a backup_records üzərində yalnız SELECT/INSERT/DELETE verir;
-- götürmə və «yükləndi» qeydi UPDATE-dir.
DO $mig$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_app') THEN
        GRANT UPDATE ON kompasos.backup_records TO kompasos_app;
    END IF;
END
$mig$;

COMMIT;
```

- [ ] **Step 4: Testləri qaçır, keçdiyini gör**

Run: eyni əmr. Expected: PASS (12 test).

- [ ] **Step 5: Commit**

```bash
git add installer/migrations/028-backup-drive-copy.sql tests/KompasOS.Infrastructure.Tests/BackupDriveCopyMigrationTests.cs tests/KompasOS.Infrastructure.Tests/SqlMigrationRunnerTests.cs
git commit -m "feat(nusxe-drive): miqrasiya 028 - Drive ikinci nusxe sutunlari"
```

---

### Task 2: Domen — vəziyyət tipləri və `BackupDrivePolicy`

**Files:**
- Create: `src/KompasOS.Core/Domain/Backup/BackupDriveCopy.cs`
- Test: `tests/KompasOS.Core.Tests/BackupDrivePolicyTests.cs`

**Interfaces:**
- Produces (namespace `KompasOS.Core.Domain.Backup`):
  - `enum BackupDriveAvailability { Ready, MigrationMissing, NoConnection, NotConfigured }`
  - `enum BackupDriveCopyState { NotRequested, Pending, Uploaded }`
  - `record BackupDriveStatus(BackupDriveAvailability Availability, bool Enabled, string? AccountEmail)` + `bool CanEnable`, `string? ReasonAz`
  - `record BackupDriveRecordState(Guid RecordId, BackupDriveCopyState State, DateTimeOffset? UploadedAt, string? LastError)`
  - `record BackupDriveOverdue(DateTimeOffset OldestPendingCreatedAt, string? LastError)`
  - `record BackupDriveTourResult(int Uploaded, int Failed, BackupDriveOverdue? Overdue)` + `static Nothing`
  - `static class BackupDrivePolicy`: `ClaimLease`, `MaxUploadsPerTour`, `FolderName`, `StateFor(bool enabled, DateTimeOffset? since, DateTimeOffset createdAt, string? fileId)`, `IsOverdue(DateTimeOffset? newestUploadedCreatedAt, DateTimeOffset? oldestPendingCreatedAt, DateTimeOffset nowUtc)`, `DescribeAz(BackupDriveRecordState?)`

- [ ] **Step 1: Uğursuz testi yaz**

`tests/KompasOS.Core.Tests/BackupDrivePolicyTests.cs`:

```csharp
using KompasOS.Core.Domain.Backup;
using Xunit;

namespace KompasOS.Core.Tests;

public sealed class BackupDrivePolicyTests
{
    private static readonly DateTimeOffset Since = new(2026, 10, 3, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_file_id_means_uploaded_even_if_the_switch_is_off_now() =>
        Assert.Equal(BackupDriveCopyState.Uploaded,
            BackupDrivePolicy.StateFor(enabled: false, Since, Since.AddDays(1), "F1"));

    [Fact]
    public void A_backup_after_the_switch_was_turned_on_waits_for_drive() =>
        Assert.Equal(BackupDriveCopyState.Pending,
            BackupDrivePolicy.StateFor(enabled: true, Since, Since, driveFileId: null));

    [Fact]
    public void A_backup_older_than_the_switch_is_not_requested() =>
        Assert.Equal(BackupDriveCopyState.NotRequested,
            BackupDrivePolicy.StateFor(enabled: true, Since, Since.AddSeconds(-1), driveFileId: null));

    [Fact]
    public void With_the_switch_off_nothing_waits() =>
        Assert.Equal(BackupDriveCopyState.NotRequested,
            BackupDrivePolicy.StateFor(enabled: false, Since, Since.AddDays(1), driveFileId: null));

    [Fact]
    public void Overdue_when_nothing_fresh_reached_drive_for_more_than_26_hours() =>
        Assert.True(BackupDrivePolicy.IsOverdue(
            newestUploadedCreatedAt: Now.AddDays(-3), oldestPendingCreatedAt: Now.AddDays(-2), nowUtc: Now));

    /// <summary>Köhnə bir nüsxə ilişib, amma Drive-da TƏZƏ nüsxə var — bildiriş yoxdur.</summary>
    [Fact]
    public void A_stuck_old_backup_is_not_an_alarm_while_fresh_copies_arrive() =>
        Assert.False(BackupDrivePolicy.IsOverdue(
            newestUploadedCreatedAt: Now.AddHours(-2), oldestPendingCreatedAt: Now.AddDays(-5), nowUtc: Now));

    [Fact]
    public void A_young_pending_backup_is_not_overdue() =>
        Assert.False(BackupDrivePolicy.IsOverdue(
            newestUploadedCreatedAt: null, oldestPendingCreatedAt: Now.AddHours(-3), nowUtc: Now));

    [Fact]
    public void Nothing_pending_is_never_overdue() =>
        Assert.False(BackupDrivePolicy.IsOverdue(Now.AddDays(-10), oldestPendingCreatedAt: null, Now));

    [Fact]
    public void The_row_text_names_the_last_error() =>
        Assert.Equal("Drive: yüklənmədi — kvota dolub",
            BackupDrivePolicy.DescribeAz(new BackupDriveRecordState(Guid.NewGuid(), BackupDriveCopyState.Pending, null, "kvota dolub")));

    [Fact]
    public void A_not_requested_row_has_no_drive_text() =>
        Assert.Equal(string.Empty, BackupDrivePolicy.DescribeAz(null));

    [Fact]
    public void Migration_missing_status_says_which_migration() =>
        Assert.Contains("028", new BackupDriveStatus(BackupDriveAvailability.MigrationMissing, false, null).ReasonAz, StringComparison.Ordinal);
}
```

- [ ] **Step 2: Qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror`
Expected: FAIL — `BackupDrivePolicy` tapılmır (CS0103/CS0246).

- [ ] **Step 3: Domeni yaz**

`src/KompasOS.Core/Domain/Backup/BackupDriveCopy.cs`:

```csharp
namespace KompasOS.Core.Domain.Backup;

/// <summary>Drive-a ikinci nüsxənin bu şirkət üçün mümkünlüyü — ekran açarı buna görə açılır.</summary>
public enum BackupDriveAvailability
{
    /// <summary>Açar açıla bilər.</summary>
    Ready = 0,
    /// <summary>Miqrasiya 028 tətbiq olunmayıb — lokal nüsxə işləyir, Drive hissəsi yox.</summary>
    MigrationMissing = 1,
    /// <summary>Şirkətin aktiv Google Drive bağlantısı yoxdur.</summary>
    NoConnection = 2,
    /// <summary>Bu quraşdırmada Google Cloud OAuth klienti qurulmayıb.</summary>
    NotConfigured = 3,
}

/// <summary>Bir nüsxənin Drive vəziyyəti — HESABLANIR, bazada ayrıca sütun deyil (spec §5).</summary>
public enum BackupDriveCopyState
{
    NotRequested = 0,
    Pending = 1,
    Uploaded = 2,
}

/// <summary>Ekranın Drive bölməsi: mümkünlük, açar, qoşulu hesab.</summary>
public sealed record BackupDriveStatus(BackupDriveAvailability Availability, bool Enabled, string? AccountEmail)
{
    public bool CanEnable => Availability == BackupDriveAvailability.Ready;

    /// <summary>Açar niyə açıla bilmir — istifadəçi dilində; mümkündürsə <c>null</c>.</summary>
    public string? ReasonAz => Availability switch
    {
        BackupDriveAvailability.Ready => null,
        BackupDriveAvailability.MigrationMissing =>
            "Drive nüsxəsi üçün 028 miqrasiyası tətbiq olunmayıb — Root panelində «Miqrasiyaları tətbiq et».",
        BackupDriveAvailability.NoConnection =>
            "Şirkətin Google Drive bağlantısı yoxdur — əvvəlcə Drive-ı qoşun.",
        _ => "Google Drive inteqrasiyası bu quraşdırmada qurulmayıb (Google Cloud OAuth klienti yoxdur).",
    };
}

/// <summary>Bir nüsxə sətrinin Drive vəziyyəti (ekran üçün).</summary>
public sealed record BackupDriveRecordState(
    Guid RecordId, BackupDriveCopyState State, DateTimeOffset? UploadedAt, string? LastError);

/// <summary>Drive-da təzə nüsxə yoxdur — bildiriş üçün.</summary>
public sealed record BackupDriveOverdue(DateTimeOffset OldestPendingCreatedAt, string? LastError);

/// <summary>Bir yükləmə turunun nəticəsi.</summary>
public sealed record BackupDriveTourResult(int Uploaded, int Failed, BackupDriveOverdue? Overdue)
{
    public static BackupDriveTourResult Nothing { get; } = new(0, 0, null);
}

/// <summary>
/// Drive-a ikinci nüsxənin SAF qaydaları. Vaxt çağırandan gəlir (TIME-1), yəni deterministikdir.
/// </summary>
public static class BackupDrivePolicy
{
    /// <summary>
    /// Götürmə müddəti. <b>Root parametri DEYİL</b> (CLAUDE.md §5): ölmüş prosesin götürdüyü
    /// nüsxəni azad etmənin tərifidir; Root azaltsa yükləmə hələ davam edərkən ikinci kompüter
    /// eyni faylı götürüb ikinci dəfə yükləyərdi.
    /// </summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Bir turda şirkət başına ən çox bu qədər nüsxə. <b>Root parametri DEYİL</b>: gecə işçisinin
    /// bir turunun sərhədidir (kompüter saatlarla tutulmasın); qalanı növbəti turda gedir.
    /// </summary>
    public const int MaxUploadsPerTour = 3;

    /// <summary>Drive-da bağlantının kök qovluğunun içindəki qovluq.</summary>
    public const string FolderName = "Ehtiyat nüsxələr";

    /// <summary>
    /// Nüsxə Drive-a gözləyirmi. <b>Qayda İKİ yerdədir</b>: burada (ekran) və götürmə SQL-ində
    /// (<c>BackupDriveCopyStore.ClaimNextSql</c>) — <c>BackupDriveCopyStoreSqlTests</c> ikisini tutuşdurur.
    /// </summary>
    public static BackupDriveCopyState StateFor(
        bool enabled, DateTimeOffset? enabledSince, DateTimeOffset createdAt, string? driveFileId)
    {
        if (!string.IsNullOrEmpty(driveFileId)) return BackupDriveCopyState.Uploaded;
        return enabled && enabledSince is DateTimeOffset since && createdAt >= since
            ? BackupDriveCopyState.Pending
            : BackupDriveCopyState.NotRequested;
    }

    /// <summary>
    /// Drive-da TƏZƏ nüsxə yoxdur: ən köhnə gözləyən nüsxə <see cref="BackupSchedule.StaleAfter"/>-dən
    /// köhnədir VƏ ən yeni yüklənmiş nüsxə də o qədər köhnədir (və ya yoxdur).
    /// <para>
    /// <b>Niyə ikinci şərt:</b> fayl yalnız sönülü kompüterdə olan köhnə bir nüsxə ilişə bilər —
    /// ondan yeniləri Drive-a çatırsa, Drive-da təzə nüsxə VAR və bu, bildiriş deyil. Lokal
    /// <c>IsStale</c> də sonuncu uğura baxır, ilişmiş köhnə cəhdə yox.
    /// </para>
    /// </summary>
    public static bool IsOverdue(
        DateTimeOffset? newestUploadedCreatedAt, DateTimeOffset? oldestPendingCreatedAt, DateTimeOffset nowUtc)
    {
        if (oldestPendingCreatedAt is not DateTimeOffset pending) return false;
        if (nowUtc - pending <= BackupSchedule.StaleAfter) return false;
        return newestUploadedCreatedAt is not DateTimeOffset uploaded
               || nowUtc - uploaded > BackupSchedule.StaleAfter;
    }

    /// <summary>Sətir nişanının mətni; Drive tələb olunmayıbsa boş.</summary>
    public static string DescribeAz(BackupDriveRecordState? state)
    {
        if (state is null) return string.Empty;
        return state.State switch
        {
            BackupDriveCopyState.Uploaded => "Drive-da var",
            BackupDriveCopyState.Pending when !string.IsNullOrWhiteSpace(state.LastError) =>
                $"Drive: yüklənmədi — {state.LastError}",
            BackupDriveCopyState.Pending => "Drive-a yüklənməyi gözləyir",
            _ => string.Empty,
        };
    }
}
```

- [ ] **Step 4: Qaçır, keçdiyini gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test tests/KompasOS.Core.Tests --no-build -c Release --filter "FullyQualifiedName~BackupDrivePolicyTests"`
Expected: PASS (11 test).

- [ ] **Step 5: Commit**

```bash
git add src/KompasOS.Core/Domain/Backup/BackupDriveCopy.cs tests/KompasOS.Core.Tests/BackupDrivePolicyTests.cs
git commit -m "feat(nusxe-drive): domen - Drive veziyyeti ve saf qaydalar"
```

---

### Task 3: Core portu və use-case

**Files:**
- Create: `src/KompasOS.Core/Interfaces/IBackupDriveCopy.cs`
- Modify: `src/KompasOS.Core/UseCases/BackupAccessUseCase.cs`
- Test: `tests/KompasOS.Core.Tests/BackupDriveCopyUseCaseTests.cs`

**Interfaces:**
- Consumes: Task 2 tipləri.
- Produces:
  - `interface IBackupDriveCopy` (namespace `KompasOS.Core.Interfaces`):
    `Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default)`;
    `Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default)`;
    `Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default)`;
    `Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default)`.
  - `BackupAccessUseCase`: yeni ctor parametri `IBackupDriveCopy? drive = null` (SONUNCU); metodlar
    `Task<BackupDriveStatus> GetDriveStatusAsync(Guid tenantId, Employee actor, CancellationToken ct = default)`,
    `Task SetDriveCopyAsync(Guid tenantId, Employee actor, bool enabled, CancellationToken ct = default)`,
    `Task<BackupDriveTourResult> UploadToDriveNowAsync(Guid tenantId, Employee actor, CancellationToken ct = default)`.
  - `RestorePoint` yeni sonuncu parametr: `BackupDriveRecordState? Drive = null`.
  - Audit hadisələri: `backup.drive_copy.enabled`, `backup.drive_copy.disabled`.

- [ ] **Step 1: Uğursuz testi yaz**

`tests/KompasOS.Core.Tests/BackupDriveCopyUseCaseTests.cs`:

```csharp
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

public sealed class BackupDriveCopyUseCaseTests
{
    private static readonly Guid Tenant = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Turning_the_copy_on_is_audited_and_reaches_the_port()
    {
        var (uc, drive, audit) = Make(BackupDriveAvailability.Ready);

        await uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: true);

        Assert.True(drive.Enabled);
        Assert.Contains(audit.Entries, e => e.Action == "backup.drive_copy.enabled");
    }

    [Fact]
    public async Task Turning_the_copy_off_is_audited()
    {
        var (uc, drive, audit) = Make(BackupDriveAvailability.Ready);
        drive.Enabled = true;

        await uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: false);

        Assert.False(drive.Enabled);
        Assert.Contains(audit.Entries, e => e.Action == "backup.drive_copy.disabled");
    }

    /// <summary>Drive qoşulu deyilsə açar AÇILMIR və səbəb istifadəçi dilindədir; audit yazılmır.</summary>
    [Fact]
    public async Task It_cannot_be_turned_on_without_a_drive_connection()
    {
        var (uc, drive, audit) = Make(BackupDriveAvailability.NoConnection);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: true));

        Assert.Contains("Drive bağlantısı", ex.Message, StringComparison.Ordinal);
        Assert.False(drive.Enabled);
        Assert.DoesNotContain(audit.Entries, e => e.Action.StartsWith("backup.drive_copy", StringComparison.Ordinal));
    }

    /// <summary>Bağlamaq həmişə mümkündür — bağlantı itsə belə operator yükləməni dayandıra bilməlidir.</summary>
    [Fact]
    public async Task It_can_always_be_turned_off()
    {
        var (uc, drive, _) = Make(BackupDriveAvailability.NoConnection);
        drive.Enabled = true;

        await uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: false);

        Assert.False(drive.Enabled);
    }

    [Fact]
    public async Task A_seller_cannot_touch_the_switch()
    {
        var (uc, _, _) = Make(BackupDriveAvailability.Ready);
        var seller = MakeEmployee(SystemRole.Seller);
        seller.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: seller.Id));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.SetDriveCopyAsync(Tenant, seller, enabled: true));
    }

    [Fact]
    public async Task Restore_points_carry_the_drive_state()
    {
        var (uc, drive, _) = Make(BackupDriveAvailability.Ready);
        var record = new BackupRecord(Guid.NewGuid(), Tenant, @"D:\a.kbak", 10, "sha256:x", BackupType.Nightly, T0, 30);
        drive.Catalog.Add(record);
        drive.States[record.Id] = new BackupDriveRecordState(record.Id, BackupDriveCopyState.Uploaded, T0, null);

        var points = await uc.RestorePointsAsync(Tenant, Ceo());

        Assert.Equal(BackupDriveCopyState.Uploaded, Assert.Single(points).Drive!.State);
    }

    [Fact]
    public async Task Without_a_drive_port_the_status_says_not_configured()
    {
        var uc = new BackupAccessUseCase(new StubCatalog(new()), new StubOps(), new StubSetup(), new FixedClock(T0), new RecordingAudit());

        var status = await uc.GetDriveStatusAsync(Tenant, Ceo());

        Assert.Equal(BackupDriveAvailability.NotConfigured, status.Availability);
    }

    [Fact]
    public async Task Upload_now_runs_one_tour()
    {
        var (uc, drive, _) = Make(BackupDriveAvailability.Ready);

        await uc.UploadToDriveNowAsync(Tenant, Ceo());

        Assert.Equal(1, drive.Tours);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static Employee Ceo()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: ceo.Id));
        return ceo;
    }

    private static (BackupAccessUseCase Uc, StubDrive Drive, RecordingAudit Audit) Make(BackupDriveAvailability availability)
    {
        var drive = new StubDrive(availability);
        var audit = new RecordingAudit();
        var uc = new BackupAccessUseCase(new StubCatalog(drive.Catalog), new StubOps(), new StubSetup(), new FixedClock(T0), audit, drive);
        return (uc, drive, audit);
    }

    private sealed class StubDrive : IBackupDriveCopy
    {
        private readonly BackupDriveAvailability _availability;
        public StubDrive(BackupDriveAvailability availability) => _availability = availability;

        public bool Enabled { get; set; }
        public int Tours { get; private set; }
        public List<BackupRecord> Catalog { get; } = new();
        public Dictionary<Guid, BackupDriveRecordState> States { get; } = new();

        public Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default) =>
            Task.FromResult(new BackupDriveStatus(_availability, Enabled, "sahib@example.com"));

        public Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
            TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupDriveRecordState>>(
                States.Where(kv => recordIds.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));

        public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default)
        {
            Enabled = enabled;
            return Task.CompletedTask;
        }

        public Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default)
        {
            Tours++;
            return Task.FromResult(BackupDriveTourResult.Nothing);
        }
    }

    private sealed class StubCatalog : IBackupCatalog
    {
        private readonly List<BackupRecord> _records;
        public StubCatalog(List<BackupRecord> records) => _records = records;
        public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid t, int lim, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupRecord>>(_records.ToList());
    }

    private sealed class StubOps : IBackupOperations
    {
        public Task<BackupRecord> CreateAsync(TenantScope scope, BackupType type, CancellationToken ct = default) =>
            Task.FromResult(new BackupRecord(Guid.NewGuid(), scope.TenantId, @"D:\k.kbak", 1, "sha256:x", type, T0, 30));

        public Task<BackupVerification> VerifyAsync(TenantScope scope, BackupRecord record, string password, CancellationToken ct = default) =>
            Task.FromResult(new BackupVerification(1, 1, T0, Array.Empty<string>()));

        public Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(IReadOnlyList<BackupRecord> records, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupFileState>>(records.ToDictionary(r => r.Id, _ => BackupFileState.Present));
    }

    private sealed class StubSetup : IBackupSetup
    {
        public Task<BackupSettings?> GetSettingsAsync(TenantScope scope, CancellationToken ct = default) =>
            Task.FromResult<BackupSettings?>(null);
        public Task<BackupSettings> ConfigureAsync(TenantScope scope, string folderPath, string password, Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));
        public Task<BackupSettings> ChangeFolderAsync(TenantScope scope, string folderPath, Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));
        public Task ChangePasswordAsync(TenantScope scope, string current, string next, Guid actorId, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new BackupFolderProbe(true, null));
    }
}
```

- [ ] **Step 2: Qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror`
Expected: FAIL — `IBackupDriveCopy`, `SetDriveCopyAsync`, `RestorePoint.Drive` yoxdur.

- [ ] **Step 3: Portu yaz**

`src/KompasOS.Core/Interfaces/IBackupDriveCopy.cs`:

```csharp
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Ehtiyat nüsxənin Google Drive-a ikinci nüsxəsi (spec 2026-10-03).
/// <para>
/// <b>Niyə port:</b> «İndi Nüsxə Yarat»-dan sonrakı yükləmə use-case-dən başlayır; use-case
/// Infrastructure-a (Drive HTTP, SQL) birbaşa bağlana bilməz (CLAUDE.md §3).
/// </para>
/// <para>
/// <b>Miqrasiya 028 yoxdursa</b> implementasiya istisna ATMIR: status
/// <see cref="BackupDriveAvailability.MigrationMissing"/>, sətir vəziyyətləri boş, tur heç nə
/// etmir — lokal nüsxə Drive hissəsindən asılı deyil.
/// </para>
/// </summary>
public interface IBackupDriveCopy
{
    Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default);

    /// <summary>Verilən nüsxələrin Drive vəziyyəti; sətri olmayan nüsxə lüğətə düşmür.</summary>
    Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default);

    /// <exception cref="BackupNotConfiguredException">Nüsxə quraşdırılmayıb.</exception>
    Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default);

    /// <summary>
    /// Bir tur: gözləyən nüsxələri (ən yenidən, ən çox <see cref="BackupDrivePolicy.MaxUploadsPerTour"/>)
    /// götürüb yükləyir. Yükləmə xətası istisna DEYİL — nüsxənin sətrinə yazılır.
    /// </summary>
    Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default);
}
```

- [ ] **Step 4: Use-case-i dəyiş**

`src/KompasOS.Core/UseCases/BackupAccessUseCase.cs`:

(a) sahələr və konstruktor — `private readonly IAuditLog _audit;` sətrindən sonra əlavə et və konstruktoru əvəzlə:

```csharp
    private readonly IAuditLog _audit;

    /// <summary>
    /// Drive-a ikinci nüsxə — OPSİONAL: test və Drive-sız quraşdırma onsuz qurulur; yoxdursa
    /// status <see cref="BackupDriveAvailability.NotConfigured"/>, ekranda açar deaktivdir.
    /// </summary>
    private readonly IBackupDriveCopy? _drive;

    public BackupAccessUseCase(
        IBackupCatalog catalog, IBackupOperations operations, IBackupSetup setup,
        IServerClock clock, IAuditLog audit, IBackupDriveCopy? drive = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _setup = setup ?? throw new ArgumentNullException(nameof(setup));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _drive = drive;
    }
```

(b) `RestorePointsAsync` — `var states = await _operations.InspectFilesAsync(records, ct)...;` sətrindən sonra və `points.Add(...)` sətrini əvəzlə:

```csharp
        var states = await _operations.InspectFilesAsync(records, ct).ConfigureAwait(false);
        var drive = _drive is null || records.Count == 0
            ? null
            : await _drive.GetRecordStatesAsync(TenantScope.Create(tenantId), records.Select(r => r.Id).ToList(), ct)
                .ConfigureAwait(false);
```

və dövrənin içində:

```csharp
            points.Add(new RestorePoint(r, label, r.IsExpiredOn(today), state,
                drive is not null && drive.TryGetValue(r.Id, out var d) ? d : null));
```

(c) `VerifyAsync` metodundan SONRA (`private static void Require` metodundan əvvəl) əlavə et:

```csharp
    /// <summary>Ekranın Drive bölməsi: açar, hesab, açıla bilmirsə səbəb.</summary>
    public async Task<BackupDriveStatus> GetDriveStatusAsync(Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        return _drive is null
            ? new BackupDriveStatus(BackupDriveAvailability.NotConfigured, Enabled: false, AccountEmail: null)
            : await _drive.GetStatusAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// «Drive-a da yüklə» açarı.
    /// <para>
    /// <b>Açmaq yalnız Drive hazır olanda</b> (səbəb istifadəçi dilində qayıdır); <b>bağlamaq
    /// HƏMİŞƏ mümkündür</b> — bağlantı itsə və ya Google tərəfi pozulsa belə operator yükləməni
    /// dayandıra bilməlidir.
    /// </para>
    /// </summary>
    public async Task SetDriveCopyAsync(Guid tenantId, Employee actor, bool enabled, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        if (_drive is null)
            throw new InvalidOperationException("Google Drive inteqrasiyası bu quraşdırmada yoxdur.");

        if (enabled)
        {
            var status = await _drive.GetStatusAsync(scope, ct).ConfigureAwait(false);
            if (!status.CanEnable)
                throw new InvalidOperationException(status.ReasonAz ?? "Drive nüsxəsi açıla bilmir.");
        }

        await _drive.SetEnabledAsync(scope, enabled, ct).ConfigureAwait(false);
        await _audit.WriteAsync(enabled ? "backup.drive_copy.enabled" : "backup.drive_copy.disabled", actor.Id, scope, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gözləyən nüsxələri indi yükləyir («İndi Nüsxə Yarat»-dan və açar açılandan sonra).
    /// Səlahiyyət yoxlanılır — ekran əməliyyatıdır; gecə işçisi portu birbaşa çağırır.
    /// </summary>
    public async Task<BackupDriveTourResult> UploadToDriveNowAsync(Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        return _drive is null
            ? BackupDriveTourResult.Nothing
            : await _drive.UploadPendingAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
    }
```

(d) `RestorePoint` qeydini əvəzlə:

```csharp
/// <summary>Bir nüsxə sətri + faylın bu kompüterdən vəziyyəti + Drive vəziyyəti (Drive yoxdursa <c>null</c>).</summary>
public sealed record RestorePoint(
    BackupRecord Record, string LabelAz, bool IsExpired,
    BackupFileState FileState = BackupFileState.Present, BackupDriveRecordState? Drive = null)
{
    public double SizeMb => Math.Round(Record.SizeBytes / (1024.0 * 1024.0), 1);
}
```

- [ ] **Step 5: Qaçır, keçdiyini gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test tests/KompasOS.Core.Tests --no-build -c Release --filter "FullyQualifiedName~BackupDriveCopyUseCaseTests|FullyQualifiedName~BackupAccessUseCaseTests"`
Expected: PASS (yeni 8 + mövcud).

- [ ] **Step 6: Commit**

```bash
git add src/KompasOS.Core/Interfaces/IBackupDriveCopy.cs src/KompasOS.Core/UseCases/BackupAccessUseCase.cs tests/KompasOS.Core.Tests/BackupDriveCopyUseCaseTests.cs
git commit -m "feat(nusxe-drive): Core portu ve use-case - acar, status, indi yukle"
```

---

### Task 4: `DriveApiClient` — hissə-hissə (resumable) yükləmə

**Files:**
- Modify: `src/KompasOS.Core/Interfaces/IDriveStoragePorts.cs` (`IDriveApi` + `DriveUploadResult`)
- Modify: `src/KompasOS.Infrastructure/Storage/DriveApiClient.cs`
- Modify: `tests/KompasOS.Infrastructure.Tests/DriveStorageTests.cs` (`FakeDriveApi` yeni metodu implementasiya edir)
- Test: `tests/KompasOS.Infrastructure.Tests/DriveResumableUploadTests.cs`

**Interfaces:**
- Produces: `public sealed record DriveUploadResult(string FileId, string? Md5Checksum);` (namespace `KompasOS.Core.Interfaces`);
  `IDriveApi.UploadFileResumableAsync(string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default) → Task<DriveUploadResult>`;
  `DriveApiClient.ResumableChunkSize = 2 * 1024 * 1024` (internal const).

- [ ] **Step 1: Uğursuz testi yaz**

`tests/KompasOS.Infrastructure.Tests/DriveResumableUploadTests.cs`:

```csharp
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Ehtiyat nüsxə Drive-a hissə-hissə gedir: fayl yaddaşa bütöv yüklənmir və qırılan kanalda
/// SERVERİN SAXLADIĞI yerdən davam edilir (Google resumable protokolu, 308 + Range).
/// </summary>
public sealed class DriveResumableUploadTests
{
    private const int Chunk = DriveApiClient.ResumableChunkSize;

    [Fact]
    public async Task A_large_file_goes_up_in_2_MiB_chunks_and_arrives_intact()
    {
        var data = RandomBytes(2 * Chunk + 123_456);
        var drive = new FakeResumableDrive();

        var result = await Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream");

        Assert.Equal(data, drive.Stored);
        Assert.Equal("F1", result.FileId);
        Assert.Equal(Md5(data), result.Md5Checksum);
        var total = data.Length.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(new[]
        {
            $"bytes 0-{Chunk - 1}/{total}",
            $"bytes {Chunk}-{2 * Chunk - 1}/{total}",
            $"bytes {2 * Chunk}-{data.Length - 1}/{total}",
        }, drive.ContentRanges);
    }

    /// <summary>Review Focus #2 — server hissənin bir qismini saxlayıb 503 qaytarır.</summary>
    [Fact]
    public async Task After_a_failed_chunk_the_upload_resumes_from_what_the_server_kept()
    {
        var data = RandomBytes(2 * Chunk + 10);
        var drive = new FakeResumableDrive { FailChunkNumber = 2, KeepBytesOnFailure = 1000 };

        var result = await Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream");

        Assert.Equal(data, drive.Stored);
        Assert.Equal(Md5(data), result.Md5Checksum);
        Assert.Contains($"bytes */{data.Length}", drive.ContentRanges);   // vəziyyət soruşuldu
        Assert.Contains($"bytes {Chunk + 1000}-", string.Join("|", drive.ContentRanges), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lost_session_is_restarted_once()
    {
        var data = RandomBytes(Chunk + 5);
        var drive = new FakeResumableDrive { LoseFirstSession = true };

        var result = await Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream");

        Assert.Equal(2, drive.Sessions);
        Assert.Equal(data, drive.Stored);
        Assert.Equal("F2", result.FileId);
    }

    [Fact]
    public async Task A_permanent_error_is_not_retried()
    {
        var data = RandomBytes(100);
        var drive = new FakeResumableDrive { RejectChunksWith = HttpStatusCode.Forbidden };

        var ex = await Assert.ThrowsAsync<DriveApiException>(() =>
            Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream"));

        Assert.Equal(403, ex.StatusCode);
        Assert.Single(drive.ContentRanges);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static DriveApiClient Client(FakeResumableDrive drive) =>
        new(new DriveOAuthClient("id", "secret"), "refresh", NullLogger.Instance,
            new DriveApiOptions { RequestTimeoutSeconds = 30, MaxRetries = 3 },
            new HttpClient(drive));

    private static byte[] RandomBytes(int n)
    {
        var bytes = new byte[n];
        new Random(42).NextBytes(bytes);
        return bytes;
    }

    private static string Md5(byte[] data) => Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();

    /// <summary>Google resumable protokolunun yaddaşda modeli.</summary>
    private sealed class FakeResumableDrive : HttpMessageHandler
    {
        private readonly MemoryStream _stored = new();
        private long _total = -1;
        private int _chunkPuts;

        public int Sessions { get; private set; }
        public List<string> ContentRanges { get; } = new();
        public int FailChunkNumber { get; init; } = -1;
        public int KeepBytesOnFailure { get; init; }
        public bool LoseFirstSession { get; init; }
        public HttpStatusCode? RejectChunksWith { get; init; }
        public byte[] Stored => _stored.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            if (url.StartsWith(DriveApiClient.TokenEndpoint, StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"access_token\":\"t\",\"expires_in\":3600}");

            if (request.Method == HttpMethod.Post && url.Contains("uploadType=resumable", StringComparison.Ordinal))
            {
                Sessions++;
                _total = long.Parse(request.Headers.GetValues("X-Upload-Content-Length").Single(), CultureInfo.InvariantCulture);
                _stored.SetLength(0);
                var ok = new HttpResponseMessage(HttpStatusCode.OK);
                ok.Headers.Location = new Uri($"https://upload.test/session/{Sessions}");
                return ok;
            }

            if (request.Method == HttpMethod.Put && url.StartsWith("https://upload.test/session/", StringComparison.Ordinal))
            {
                if (LoseFirstSession && url.EndsWith("/1", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                var range = request.Content!.Headers.ContentRange!;
                ContentRanges.Add(range.ToString());
                if (RejectChunksWith is HttpStatusCode reject)
                    return Json(reject, "{\"error\":{\"message\":\"icazə yoxdur\"}}");

                var bytes = await request.Content.ReadAsByteArrayAsync(ct);
                if (range.From is long from)
                {
                    if (from != _stored.Length)
                        return Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"offset\"}}");
                    if (++_chunkPuts == FailChunkNumber)
                    {
                        _stored.Write(bytes, 0, Math.Min(KeepBytesOnFailure, bytes.Length));
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    }
                    _stored.Write(bytes, 0, bytes.Length);
                }

                if (_stored.Length < _total)
                {
                    var incomplete = new HttpResponseMessage((HttpStatusCode)308);
                    if (_stored.Length > 0)
                        incomplete.Headers.TryAddWithoutValidation("Range", $"bytes=0-{_stored.Length - 1}");
                    return incomplete;
                }

                var md5 = Convert.ToHexString(MD5.HashData(_stored.ToArray())).ToLowerInvariant();
                return Json(HttpStatusCode.OK, $"{{\"id\":\"F{Sessions}\",\"md5Checksum\":\"{md5}\"}}");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
    }
}
```

- [ ] **Step 2: Qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror`
Expected: FAIL — `UploadFileResumableAsync`, `ResumableChunkSize` yoxdur.

- [ ] **Step 3: Port imzasını əlavə et**

`src/KompasOS.Core/Interfaces/IDriveStoragePorts.cs` — `IDriveApi`-də `UploadFileAsync` imzasından SONRA:

```csharp
    /// <summary>
    /// Böyük fayl üçün hissə-hissə (resumable) yükləmə — axın yaddaşa bütöv oxunmur, qırılan
    /// kanalda serverin saxladığı yerdən davam edilir. Fayl PRIVATE qalır.
    /// <para>
    /// <b>Niyə multipart yetmir:</b> ehtiyat nüsxə zamanla onlarla MB olur; multipart bütün faylı
    /// bir sorğuda göndərir və yavaş mağaza kanalında sorğu taymautuna düşər, hər cəhd isə
    /// SIFIRDAN başlayardı.
    /// </para>
    /// </summary>
    /// <param name="content">Geri sarıla bilən axın (davam üçün <c>Seek</c> lazımdır).</param>
    /// <returns>Drive fayl ID-si və Drive-ın hesabladığı MD5 (yoxlama üçün).</returns>
    Task<DriveUploadResult> UploadFileResumableAsync(
        string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default);
```

və faylın sonuna:

```csharp
/// <summary>Resumable yükləmənin nəticəsi; <paramref name="Md5Checksum"/> Drive-ın öz hesabıdır.</summary>
public sealed record DriveUploadResult(string FileId, string? Md5Checksum);
```

- [ ] **Step 4: `DriveApiClient`-də implementasiya**

`src/KompasOS.Infrastructure/Storage/DriveApiClient.cs` — `public async Task<byte[]> DownloadFileAsync(` metodundan ƏVVƏL əlavə et:

```csharp
    // ─────────────────────── hissə-hissə (resumable) yükləmə ───────────────────────

    /// <summary>
    /// Hissə ölçüsü. <b>Root parametri DEYİL</b> (CLAUDE.md §5): Google hissənin 256 KiB-ın misli
    /// olmasını tələb edir; 2 MiB hər hissə sorğusunu defolt 60 s taymautun içində saxlayır
    /// (512 kbit/s mağaza kanalında ~33 s). 8 MiB həmin kanalda HƏR DƏFƏ taymauta düşərdi.
    /// </summary>
    internal const int ResumableChunkSize = 2 * 1024 * 1024;

    public async Task<DriveUploadResult> UploadFileResumableAsync(
        string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanSeek)
            throw new ArgumentException("Axın geri sarıla bilməlidir — davam üçün Seek lazımdır.", nameof(content));
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));

        var session = await StartResumableSessionAsync(fileName, parentId, mimeType, length, ct).ConfigureAwait(false);
        var buffer = new byte[(int)Math.Min(ResumableChunkSize, Math.Max(length, 1))];
        long offset = 0;
        var failures = 0;
        var restarted = false;
        var probeNext = false;

        while (true)
        {
            ChunkOutcome outcome;
            if (probeNext)
            {
                // Uğursuz hissədən sonra server hissənin bir qismini SAXLAMIŞ ola bilər — eyni
                // hissəni körü-körünə təkrar göndərmək əvəzinə əvvəl nə qədər çatdığı soruşulur.
                probeNext = false;
                outcome = await QueryResumableAsync(session, length, ct).ConfigureAwait(false);
            }
            else
            {
                var count = (int)Math.Min(buffer.Length, length - offset);
                content.Seek(offset, SeekOrigin.Begin);
                await content.ReadExactlyAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                outcome = await SendChunkAsync(session, buffer, offset, count, length, ct).ConfigureAwait(false);
            }

            switch (outcome.Kind)
            {
                case ChunkKind.Completed:
                    _log.LogInformation(
                        "DRIVE_FILE_UPLOADED_RESUMABLE file_id={FileId} bytes={Bytes} parent_id={ParentId}",
                        outcome.Result!.FileId, length, parentId);
                    return outcome.Result!;

                case ChunkKind.Continue:
                    // Sayğac YALNIZ irəliləyiş olanda sıfırlanır: vəziyyət sorğusu uğurlu, hissə isə
                    // hər dəfə uğursuz olsa, dövrə sonsuz fırlanmamalıdır.
                    if (outcome.NextOffset > offset) failures = 0;
                    offset = outcome.NextOffset;
                    break;

                case ChunkKind.SessionLost:
                    if (restarted)
                        throw new DriveApiException("Drive yükləmə sessiyası təkrar başlanğıcdan sonra da itdi.");
                    restarted = true;
                    _log.LogWarning("DRIVE_RESUMABLE_SESSION_LOST — sessiya yenidən açılır, yükləmə əvvəldən.");
                    session = await StartResumableSessionAsync(fileName, parentId, mimeType, length, ct).ConfigureAwait(false);
                    offset = 0;
                    break;

                default:
                    if (++failures >= Math.Max(1, _options.MaxRetries))
                        throw new DriveApiException($"Drive-a yükləmə dayandı ({outcome.Error}).");
                    _log.LogWarning("DRIVE_RESUMABLE_RETRY reason={Reason} attempt={Attempt}", outcome.Error, failures);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, failures - 1)), ct).ConfigureAwait(false);
                    probeNext = true;
                    break;
            }
        }
    }

    private async Task<Uri> StartResumableSessionAsync(
        string fileName, string parentId, string mimeType, long length, CancellationToken ct)
    {
        var metadata = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = fileName,
            ["parents"] = new[] { parentId },
        });

        using var response = await SendAsync(
            () =>
            {
                var request = new HttpRequestMessage(
                    HttpMethod.Post, $"{DriveUploadApiBase}/files?uploadType=resumable&fields=id,md5Checksum")
                {
                    Content = new StringContent(metadata, Encoding.UTF8, "application/json"),
                };
                request.Headers.TryAddWithoutValidation("X-Upload-Content-Type", mimeType);
                request.Headers.TryAddWithoutValidation("X-Upload-Content-Length", length.ToString(CultureInfo.InvariantCulture));
                return request;
            }, ct).ConfigureAwait(false);

        return response.Headers.Location
               ?? throw new DriveApiException("Drive yükləmə sessiyası açmadı (Location başlığı yoxdur).");
    }

    private async Task<ChunkOutcome> SendChunkAsync(
        Uri session, byte[] buffer, long offset, int count, long length, CancellationToken ct)
    {
        var response = await SendOnceAsync(
            () =>
            {
                var body = new ByteArrayContent(buffer, 0, count);
                body.Headers.ContentRange = count == 0
                    ? new ContentRangeHeaderValue(length)
                    : new ContentRangeHeaderValue(offset, offset + count - 1, length);
                return new HttpRequestMessage(HttpMethod.Put, session) { Content = body };
            }, ct).ConfigureAwait(false);
        return await ClassifyAsync(response, ct).ConfigureAwait(false);
    }

    /// <summary>«Nə qədər çatıb?» — boş gövdə, <c>Content-Range: bytes */N</c>.</summary>
    private async Task<ChunkOutcome> QueryResumableAsync(Uri session, long length, CancellationToken ct)
    {
        var response = await SendOnceAsync(
            () =>
            {
                var body = new ByteArrayContent(Array.Empty<byte>());
                body.Headers.ContentRange = new ContentRangeHeaderValue(length);
                return new HttpRequestMessage(HttpMethod.Put, session) { Content = body };
            }, ct).ConfigureAwait(false);
        return await ClassifyAsync(response, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Bir cəhd; status qərarı ÇAĞIRANDADIR. <b>Niyə ümumi <see cref="SendAsync"/> deyil:</b> o,
    /// 308-i («davam et») tanımır və 5xx-də EYNİ hissəni təkrar göndərir — halbuki server onun bir
    /// qismini artıq saxlamış ola bilər. Yalnız 401 burada həll olunur (token bir dəfə yenilənir).
    /// Şəbəkə xətası/taymaut <c>null</c> qaytarır — çağıran vəziyyəti soruşub davam edir.
    /// </summary>
    private async Task<HttpResponseMessage?> SendOnceAsync(Func<HttpRequestMessage> requestFactory, CancellationToken ct)
    {
        for (var auth = 0; auth < 2; auth++)
        {
            var token = await GetAccessTokenAsync(ct).ConfigureAwait(false);
            using var request = requestFactory();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var attemptCts = WithTimeout(ct);

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, attemptCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _log.LogWarning("DRIVE_RESUMABLE_TIMEOUT timeout_seconds={Timeout}", _options.RequestTimeoutSeconds);
                return null;
            }
            catch (HttpRequestException ex)
            {
                _log.LogWarning("DRIVE_RESUMABLE_NETWORK_ERROR type={Type}", ex.GetType().Name);
                return null;
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized && auth == 0)
            {
                response.Dispose();
                InvalidateToken();
                continue;
            }
            return response;
        }
        return null;
    }

    private async Task<ChunkOutcome> ClassifyAsync(HttpResponseMessage? response, CancellationToken ct)
    {
        if (response is null) return ChunkOutcome.Transient("şəbəkə və ya taymaut");
        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is 200 or 201)
            {
                using var doc = await ReadJsonAsync(response, ct).ConfigureAwait(false);
                var id = doc.RootElement.GetProperty("id").GetString()
                         ?? throw new DriveApiException("Drive fayl ID-si qaytarmadı.");
                var md5 = doc.RootElement.TryGetProperty("md5Checksum", out var m) ? m.GetString() : null;
                return ChunkOutcome.Done(new DriveUploadResult(id, md5));
            }
            if (status == 308) return ChunkOutcome.Next(NextOffset(response));
            if (status is 404 or 410) return ChunkOutcome.Lost();
            if (RetryStatuses.Contains(status)) return ChunkOutcome.Transient($"HTTP {status}");

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw BuildError(status, body);
        }
    }

    /// <summary><c>Range: bytes=0-N</c> — server N-ə qədər (daxil) saxlayıb; başlıq yoxdursa heç nə.</summary>
    internal static long NextOffset(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Range", out var values)) return 0;
        var range = values.FirstOrDefault() ?? string.Empty;
        var dash = range.LastIndexOf('-');
        return dash >= 0 && long.TryParse(range[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
            ? last + 1
            : 0;
    }

    private enum ChunkKind { Completed, Continue, SessionLost, Transient }

    private sealed record ChunkOutcome(ChunkKind Kind, long NextOffset = 0, DriveUploadResult? Result = null, string? Error = null)
    {
        public static ChunkOutcome Done(DriveUploadResult result) => new(ChunkKind.Completed, Result: result);
        public static ChunkOutcome Next(long offset) => new(ChunkKind.Continue, NextOffset: offset);
        public static ChunkOutcome Lost() => new(ChunkKind.SessionLost);
        public static ChunkOutcome Transient(string error) => new(ChunkKind.Transient, Error: error);
    }
```

- [ ] **Step 5: Test saxtasını yenilə**

`tests/KompasOS.Infrastructure.Tests/DriveStorageTests.cs` — `FakeDriveApi`-də `UploadFileAsync` metodundan SONRA:

```csharp
        public async Task<DriveUploadResult> UploadFileResumableAsync(
            string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            return new DriveUploadResult(await UploadFileAsync(fileName, copy.ToArray(), parentId, mimeType, ct), null);
        }
```

- [ ] **Step 6: Qaçır, keçdiyini gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test tests/KompasOS.Infrastructure.Tests --no-build -c Release --filter "FullyQualifiedName~DriveResumableUploadTests|FullyQualifiedName~DriveStorageTests"`
Expected: PASS. (`After_a_failed_chunk…` ~1 s gözləyir — təkrar cəhd gecikməsi.)

- [ ] **Step 7: Commit**

```bash
git add src/KompasOS.Core/Interfaces/IDriveStoragePorts.cs src/KompasOS.Infrastructure/Storage/DriveApiClient.cs tests/KompasOS.Infrastructure.Tests/DriveStorageTests.cs tests/KompasOS.Infrastructure.Tests/DriveResumableUploadTests.cs
git commit -m "feat(drive): hisse-hisse (resumable) yukleme, 308 + Range ile davam"
```

---

### Task 5: SQL anbarı — `BackupDriveCopyStore`

**Files:**
- Create: `src/KompasOS.Infrastructure/Backup/BackupDriveCopyStore.cs`
- Test: `tests/KompasOS.Infrastructure.Tests/BackupDriveCopyStoreSqlTests.cs`

**Interfaces:**
- Consumes: Task 1 sütunları; Task 2 `BackupDrivePolicy.ClaimLease`.
- Produces (namespace `KompasOS.Infrastructure.Backup`):
  - `public interface IBackupDriveCopyStore` — `ReadSettingsAsync`, `SetEnabledAsync`, `ReadRecordsAsync`, `TryClaimNextAsync`, `MarkUploadedAsync`, `ReleaseWithErrorAsync`, `ReadSummaryAsync`, `ReadDriveRefAsync` (imzalar aşağıda).
  - Qeydlər: `BackupDriveSettingsRow(bool Exists, bool Enabled, DateTimeOffset? Since)`, `BackupDriveRecordRow(Guid Id, DateTimeOffset CreatedAt, string? FileId, DateTimeOffset? UploadedAt, string? LastError, bool Enabled, DateTimeOffset? Since)`, `BackupDriveClaim(Guid RecordId, string StorageRef)`, `BackupDriveSummary(DateTimeOffset? NewestUploadedCreatedAt, DateTimeOffset? OldestPendingCreatedAt, string? LastError)`, `BackupDriveRef(string FileId, Guid? ConnectionId)`.
  - `public sealed class BackupDriveCopyStore : IBackupDriveCopyStore` — ctor `(IConfigManager config, ILogger<BackupDriveCopyStore> log)`.

- [ ] **Step 1: Uğursuz testi yaz**

`tests/KompasOS.Infrastructure.Tests/BackupDriveCopyStoreSqlTests.cs`:

```csharp
using KompasOS.Infrastructure.Backup;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Drive anbarının SQL forması. DB-siz — canlı yoxlama Tapşırıq 9-dadır.
/// </summary>
public sealed class BackupDriveCopyStoreSqlTests
{
    /// <summary>
    /// «Gözləyir» qaydası İKİ yerdədir (bax <c>BackupDrivePolicy.StateFor</c>) — götürmə və
    /// xülasə sorğusu EYNİ şərtləri daşımalıdır.
    /// </summary>
    [Theory]
    [InlineData("s.drive_copy_enabled")]
    [InlineData("c.created_at >= s.drive_copy_since")]
    [InlineData("c.drive_file_id IS NULL")]
    [InlineData("c.storage_ref NOT LIKE 'pending://%'")]
    public void Claim_and_summary_use_the_same_pending_rule(string fragment)
    {
        Assert.Contains(fragment, BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
        Assert.Contains(fragment, BackupDriveCopyStore.SummarySql, StringComparison.Ordinal);
    }

    /// <summary>Review Focus #4 — iki kompüter eyni nüsxəni götürmür.</summary>
    [Fact]
    public void Claiming_skips_rows_another_computer_holds()
    {
        Assert.Contains("FOR UPDATE OF c SKIP LOCKED", BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
        Assert.Contains("c.drive_claimed_at < now() - @lease", BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
        Assert.Contains("NOT (c.id = ANY(@skip))", BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_statement_is_tenant_filtered()
    {
        foreach (var sql in new[]
                 {
                     BackupDriveCopyStore.SelectSettingsSql, BackupDriveCopyStore.SetEnabledSql,
                     BackupDriveCopyStore.RecordStatesSql, BackupDriveCopyStore.ClaimNextSql,
                     BackupDriveCopyStore.MarkUploadedSql, BackupDriveCopyStore.ReleaseWithErrorSql,
                     BackupDriveCopyStore.SummarySql, BackupDriveCopyStore.DriveRefSql,
                 })
            Assert.Contains("tenant_id = @t", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Review Focus #1 — mövcud nüsxə SQL-i `drive_` sütunlarına İSTİNAD ETMİR: 028 tətbiq
    /// olunmayan bazada lokal nüsxə və ekran sınmasın.
    /// </summary>
    [Fact]
    public void Existing_backup_sql_never_mentions_drive_columns()
    {
        foreach (var sql in new[] { TenantBackupService.SelectSettingsSql, TenantBackupService.InsertRecordSql, TenantBackupService.ListForRetentionSql })
            Assert.DoesNotContain("drive_", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Turning_on_twice_does_not_move_the_start() =>
        Assert.Contains("WHEN @on AND NOT drive_copy_enabled", BackupDriveCopyStore.SetEnabledSql, StringComparison.Ordinal);
}
```

- [ ] **Step 2: Qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror`
Expected: FAIL — `BackupDriveCopyStore` yoxdur.

- [ ] **Step 3: Anbarı yaz**

`src/KompasOS.Infrastructure/Backup/BackupDriveCopyStore.cs`:

```csharp
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Backup;

/// <summary>Drive-a ikinci nüsxənin SQL-i — bax <see cref="BackupDriveCopyStore"/>.</summary>
public interface IBackupDriveCopyStore
{
    /// <returns><c>null</c> — miqrasiya 028 tətbiq olunmayıb.</returns>
    Task<BackupDriveSettingsRow?> ReadSettingsAsync(TenantScope scope, CancellationToken ct);

    /// <exception cref="BackupNotConfiguredException">Nüsxə quraşdırılmayıb.</exception>
    Task SetEnabledAsync(TenantScope scope, bool enabled, CancellationToken ct);

    Task<IReadOnlyList<BackupDriveRecordRow>> ReadRecordsAsync(TenantScope scope, IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <returns>Götürülən nüsxə; gözləyən yoxdursa və ya 028 yoxdursa <c>null</c>.</returns>
    Task<BackupDriveClaim?> TryClaimNextAsync(TenantScope scope, string machine, IReadOnlyCollection<Guid> skip, CancellationToken ct);

    Task MarkUploadedAsync(TenantScope scope, Guid recordId, string fileId, Guid connectionId, CancellationToken ct);

    Task ReleaseWithErrorAsync(TenantScope scope, Guid recordId, string error, CancellationToken ct);

    /// <returns><c>null</c> — 028 yoxdur.</returns>
    Task<BackupDriveSummary?> ReadSummaryAsync(TenantScope scope, CancellationToken ct);

    /// <returns>Nüsxənin Drive faylı; yoxdursa (və ya 028 yoxdursa) <c>null</c>.</returns>
    Task<BackupDriveRef?> ReadDriveRefAsync(TenantScope scope, Guid recordId, CancellationToken ct);
}

public sealed record BackupDriveSettingsRow(bool Exists, bool Enabled, DateTimeOffset? Since);

public sealed record BackupDriveRecordRow(
    Guid Id, DateTimeOffset CreatedAt, string? FileId, DateTimeOffset? UploadedAt, string? LastError,
    bool Enabled, DateTimeOffset? Since);

public sealed record BackupDriveClaim(Guid RecordId, string StorageRef);

public sealed record BackupDriveSummary(
    DateTimeOffset? NewestUploadedCreatedAt, DateTimeOffset? OldestPendingCreatedAt, string? LastError);

public sealed record BackupDriveRef(string FileId, Guid? ConnectionId);

/// <summary>
/// Drive-a ikinci nüsxənin SQL anbarı (spec §5–6).
/// <para>
/// <b>Sxemə dözümlüdür:</b> 028 tətbiq olunmayan bazada sütunlar yoxdur (<c>42703</c>). Oxular
/// «miqrasiya yoxdur» mənasında <c>null</c>/boş qaytarır, istisna ATMIR — Drive hissəsi lokal
/// nüsxəni heç vaxt sındırmamalıdır. Mövcud <see cref="TenantBackupService"/> SQL-i BUNA GÖRƏ
/// dəyişdirilmir (<c>BackupDriveCopyStoreSqlTests</c>).
/// </para>
/// <para>
/// <b>Bağlantı qısa tutulur:</b> hər metod öz qısa sessiyasını açıb bağlayır — yükləmə zamanı
/// pooler-in 15 bağlantısından heç biri tutulmur (CLAUDE.md §7).
/// </para>
/// </summary>
public sealed class BackupDriveCopyStore : IBackupDriveCopyStore
{
    internal const string SelectSettingsSql = @"
        SELECT drive_copy_enabled, drive_copy_since
          FROM kompasos.backup_settings
         WHERE tenant_id = @t";

    /// <summary>
    /// Açılanda başlanğıc = o andakı ən son nüsxə (yoxdursa <c>now()</c>) — ən son nüsxə də
    /// Drive-a gedir. Artıq açıq açarı yenidən «açmaq» başlanğıcı DƏYİŞMİR.
    /// </summary>
    internal const string SetEnabledSql = @"
        UPDATE kompasos.backup_settings
           SET drive_copy_since = CASE WHEN @on AND NOT drive_copy_enabled
                                       THEN COALESCE((SELECT max(r.created_at) FROM kompasos.backup_records r
                                                       WHERE r.tenant_id = @t AND r.storage_ref NOT LIKE 'pending://%'), now())
                                       ELSE drive_copy_since END,
               drive_copy_enabled = @on,
               updated_at = now()
         WHERE tenant_id = @t";

    internal const string RecordStatesSql = @"
        SELECT r.id, r.created_at, r.drive_file_id, r.drive_uploaded_at, r.drive_last_error,
               COALESCE(s.drive_copy_enabled, false), s.drive_copy_since
          FROM kompasos.backup_records r
          LEFT JOIN kompasos.backup_settings s ON s.tenant_id = r.tenant_id
         WHERE r.tenant_id = @t AND r.id = ANY(@ids)";

    /// <summary>
    /// «Gözləyir» qaydası — <see cref="BackupDrivePolicy.StateFor"/> ilə EYNİ. Ən yeni birinci;
    /// <c>SKIP LOCKED</c> + lease: iki kompüter eyni nüsxəni götürmür; <c>@skip</c>: uğursuz nüsxə
    /// eyni turda təkrar götürülmür.
    /// </summary>
    internal const string ClaimNextSql = @"
        UPDATE kompasos.backup_records r
           SET drive_claimed_at = now(), drive_claimed_by = @machine, drive_attempts = r.drive_attempts + 1
         WHERE r.tenant_id = @t
           AND r.id = (
               SELECT c.id
                 FROM kompasos.backup_records c
                 JOIN kompasos.backup_settings s ON s.tenant_id = c.tenant_id
                WHERE c.tenant_id = @t
                  AND s.drive_copy_enabled
                  AND c.created_at >= s.drive_copy_since
                  AND c.drive_file_id IS NULL
                  AND c.storage_ref NOT LIKE 'pending://%'
                  AND NOT (c.id = ANY(@skip))
                  AND (c.drive_claimed_at IS NULL OR c.drive_claimed_at < now() - @lease)
                ORDER BY c.created_at DESC
                LIMIT 1
                FOR UPDATE OF c SKIP LOCKED)
        RETURNING r.id, r.storage_ref";

    internal const string MarkUploadedSql = @"
        UPDATE kompasos.backup_records
           SET drive_file_id = @file, drive_connection_id = @conn, drive_uploaded_at = now(),
               drive_last_error = NULL, drive_claimed_at = NULL, drive_claimed_by = NULL
         WHERE id = @id AND tenant_id = @t";

    internal const string ReleaseWithErrorSql = @"
        UPDATE kompasos.backup_records
           SET drive_last_error = @error, drive_claimed_at = NULL, drive_claimed_by = NULL
         WHERE id = @id AND tenant_id = @t AND drive_file_id IS NULL";

    /// <summary>
    /// Bildiriş üçün: ən yeni yüklənmiş nüsxənin anı, ən köhnə gözləyənin anı və ən yeni gözləyənin
    /// səbəbi. Qərar <see cref="BackupDrivePolicy.IsOverdue"/>-dadır.
    /// </summary>
    internal const string SummarySql = @"
        SELECT (SELECT max(u.created_at) FROM kompasos.backup_records u
                 WHERE u.tenant_id = @t AND u.drive_file_id IS NOT NULL),
               min(c.created_at),
               (array_agg(c.drive_last_error ORDER BY c.created_at DESC)
                    FILTER (WHERE c.drive_last_error IS NOT NULL))[1]
          FROM kompasos.backup_records c
          JOIN kompasos.backup_settings s ON s.tenant_id = c.tenant_id
         WHERE c.tenant_id = @t
           AND s.drive_copy_enabled
           AND c.created_at >= s.drive_copy_since
           AND c.drive_file_id IS NULL
           AND c.storage_ref NOT LIKE 'pending://%'";

    internal const string DriveRefSql = @"
        SELECT drive_file_id, drive_connection_id
          FROM kompasos.backup_records
         WHERE id = @id AND tenant_id = @t";

    private readonly IConfigManager _config;
    private readonly ILogger<BackupDriveCopyStore> _log;

    public BackupDriveCopyStore(IConfigManager config, ILogger<BackupDriveCopyStore> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<BackupDriveSettingsRow?> ReadSettingsAsync(TenantScope scope, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SelectSettingsSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return new BackupDriveSettingsRow(false, false, null);
            return new BackupDriveSettingsRow(true, r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1));
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    public async Task SetEnabledAsync(TenantScope scope, bool enabled, CancellationToken ct)
    {
        int rows;
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SetEnabledSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@on", NpgsqlDbType.Boolean).Value = enabled;
            rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            throw new BackupException("Drive nüsxəsi üçün 028 miqrasiyası tətbiq olunmayıb.");
        }
        if (rows == 0) throw new BackupNotConfiguredException();
    }

    public async Task<IReadOnlyList<BackupDriveRecordRow>> ReadRecordsAsync(
        TenantScope scope, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return Array.Empty<BackupDriveRecordRow>();
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(RecordStatesSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = ids.ToArray();
            var rows = new List<BackupDriveRecordRow>(ids.Count);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                rows.Add(new BackupDriveRecordRow(
                    r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetBoolean(5),
                    r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6)));
            return rows;
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return Array.Empty<BackupDriveRecordRow>();
        }
    }

    public async Task<BackupDriveClaim?> TryClaimNextAsync(
        TenantScope scope, string machine, IReadOnlyCollection<Guid> skip, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(ClaimNextSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@machine", NpgsqlDbType.Text).Value = machine;
            cmd.Parameters.Add("@skip", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = skip.ToArray();
            cmd.Parameters.Add("@lease", NpgsqlDbType.Interval).Value = BackupDrivePolicy.ClaimLease;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await r.ReadAsync(ct).ConfigureAwait(false) ? new BackupDriveClaim(r.GetGuid(0), r.GetString(1)) : null;
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    public Task MarkUploadedAsync(TenantScope scope, Guid recordId, string fileId, Guid connectionId, CancellationToken ct) =>
        ExecAsync(scope, MarkUploadedSql, cmd =>
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = recordId;
            cmd.Parameters.Add("@file", NpgsqlDbType.Text).Value = fileId;
            cmd.Parameters.Add("@conn", NpgsqlDbType.Uuid).Value = connectionId;
        }, ct);

    public Task ReleaseWithErrorAsync(TenantScope scope, Guid recordId, string error, CancellationToken ct) =>
        ExecAsync(scope, ReleaseWithErrorSql, cmd =>
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = recordId;
            // Mətn ekranda bir sətirdir; uzun HTTP gövdəsi bazanı və ekranı doldurmasın.
            cmd.Parameters.Add("@error", NpgsqlDbType.Text).Value = error.Length > 400 ? error[..400] : error;
        }, ct);

    public async Task<BackupDriveSummary?> ReadSummaryAsync(TenantScope scope, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SummarySql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return new BackupDriveSummary(null, null, null);
            return new BackupDriveSummary(
                r.IsDBNull(0) ? null : r.GetFieldValue<DateTimeOffset>(0),
                r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1),
                r.IsDBNull(2) ? null : r.GetString(2));
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    public async Task<BackupDriveRef?> ReadDriveRefAsync(TenantScope scope, Guid recordId, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(DriveRefSql, session.Connection);
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = recordId;
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false) || r.IsDBNull(0)) return null;
            return new BackupDriveRef(r.GetString(0), r.IsDBNull(1) ? null : r.GetGuid(1));
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    private async Task ExecAsync(TenantScope scope, string sql, Action<NpgsqlCommand> bind, CancellationToken ct)
    {
        await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(sql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
        bind(cmd);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<TenantScopedNpgsqlSession> OpenAsync(TenantScope scope, CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
                  ?? throw new BackupException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        return await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
    }

    /// <summary><c>42703</c> — sütun yoxdur: 028 tətbiq olunmayıb (jurnalda bir sətir, səs-küy yox).</summary>
    private bool IsMigrationMissing(PostgresException ex)
    {
        if (ex.SqlState != PostgresErrorCodes.UndefinedColumn) return false;
        _log.LogDebug("BACKUP_DRIVE_MIGRATION_MISSING — 028 tətbiq olunmayıb.");
        return true;
    }
}
```

- [ ] **Step 4: Qaçır, keçdiyini gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test tests/KompasOS.Infrastructure.Tests --no-build -c Release --filter "FullyQualifiedName~BackupDriveCopyStoreSqlTests"`
Expected: PASS (8 test).

- [ ] **Step 5: Commit**

```bash
git add src/KompasOS.Infrastructure/Backup/BackupDriveCopyStore.cs tests/KompasOS.Infrastructure.Tests/BackupDriveCopyStoreSqlTests.cs
git commit -m "feat(nusxe-drive): SQL anbari - atomik goturme, 028-siz dozumlu"
```

---

### Task 6: Klient fabriki və `BackupDriveCopyService`

**Files:**
- Create: `src/KompasOS.Infrastructure/Backup/BackupDriveClientFactory.cs`
- Create: `src/KompasOS.Infrastructure/Backup/BackupDriveCopyService.cs`
- Test: `tests/KompasOS.Infrastructure.Tests/BackupDriveCopyServiceTests.cs`

**Interfaces:**
- Consumes: Task 2 tipləri; Task 3 `IBackupDriveCopy`; Task 4 `IDriveApi.UploadFileResumableAsync`, `DriveUploadResult`; Task 5 `IBackupDriveCopyStore` + qeydlər.
- Produces:
  - `public interface IBackupDriveClientFactory` — `Task<(BackupDriveAvailability Availability, string? AccountEmail)> ProbeAsync(TenantScope scope, CancellationToken ct)`, `Task<BackupDriveClientLease?> ForActiveAsync(TenantScope scope, CancellationToken ct)`, `Task<BackupDriveClientLease?> ForConnectionAsync(TenantScope scope, Guid connectionId, CancellationToken ct)`.
  - `public sealed class BackupDriveClientLease : IDisposable` — `IDriveApi Api`, `Guid ConnectionId`, `string? RootFolderId`.
  - `public interface IBackupDriveCopyCleaner` — `Task<bool> TryDeleteCopyAsync(TenantScope scope, Guid recordId, CancellationToken ct)` (true = lokal silməyə davam).
  - `public sealed class BackupDriveCopyService : IBackupDriveCopy, IBackupDriveCopyCleaner` — ctor `(IBackupDriveCopyStore store, IBackupDriveClientFactory clients, IServerClock clock, ILogger<BackupDriveCopyService> log)`.

- [ ] **Step 1: Uğursuz testi yaz**

`tests/KompasOS.Infrastructure.Tests/BackupDriveCopyServiceTests.cs`:

```csharp
using System.Net;
using System.Security.Cryptography;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

public sealed class BackupDriveCopyServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
#pragma warning disable CS0618 // test scope-u
    private static readonly TenantScope Scope = TenantScope.ForTests(Guid.NewGuid());
#pragma warning restore CS0618
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kompasos-drive-" + Guid.NewGuid().ToString("N"));

    public BackupDriveCopyServiceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task The_newest_pending_backup_is_uploaded_and_recorded()
    {
        var (svc, store, api) = Make();
        var record = store.AddPending(WriteFile("a.kbak", 3000), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(1, result.Uploaded);
        Assert.Equal("drive-1", store.Rows[record].FileId);
        Assert.Equal(FakeClients.ConnectionId, store.Rows[record].ConnectionId);
        Assert.Equal(BackupDrivePolicy.FolderName, api.EnsuredFolder);
    }

    [Fact]
    public async Task A_checksum_mismatch_deletes_the_drive_file_and_keeps_waiting()
    {
        var (svc, store, api) = Make();
        api.CorruptMd5 = true;
        var record = store.AddPending(WriteFile("a.kbak", 3000), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(1, result.Failed);
        Assert.Null(store.Rows[record].FileId);
        Assert.Contains("MD5", store.Rows[record].LastError, StringComparison.Ordinal);
        Assert.Contains("drive-1", api.Deleted);
    }

    /// <summary>Review Focus #5.</summary>
    [Fact]
    public async Task A_file_this_computer_cannot_see_is_released_without_touching_drive()
    {
        var (svc, store, api) = Make();
        var record = store.AddPending(Path.Combine(_dir, "yoxdur.kbak"), Now.AddHours(-1));

        await svc.UploadPendingAsync(Scope);

        Assert.Equal(0, api.Uploads);
        Assert.Contains("görünmür", store.Rows[record].LastError, StringComparison.Ordinal);
        Assert.Null(store.Rows[record].ClaimedBy);
    }

    [Fact]
    public async Task Without_an_active_connection_the_reason_is_recorded()
    {
        var (svc, store, _) = Make(connected: false);
        var record = store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        await svc.UploadPendingAsync(Scope);

        Assert.Contains("bağlantısı yoxdur", store.Rows[record].LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoked_consent_is_explained()
    {
        var (svc, store, api) = Make();
        api.Throw = new DriveConsentRevokedException("invalid_grant", new Dictionary<string, string>());
        var record = store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        await svc.UploadPendingAsync(Scope);

        Assert.Contains("razılığı geri alınıb", store.Rows[record].LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_tour_uploads_at_most_three_backups_newest_first()
    {
        var (svc, store, _) = Make();
        var ids = Enumerable.Range(0, 5)
            .Select(i => store.AddPending(WriteFile($"{i}.kbak", 10), Now.AddHours(-i)))
            .ToList();

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(BackupDrivePolicy.MaxUploadsPerTour, result.Uploaded);
        Assert.All(ids.Take(3), id => Assert.NotNull(store.Rows[id].FileId));
        Assert.All(ids.Skip(3), id => Assert.Null(store.Rows[id].FileId));
    }

    [Fact]
    public async Task A_failed_backup_is_not_retried_in_the_same_tour()
    {
        var (svc, store, api) = Make();
        api.Throw = new DriveApiException("HTTP 500");
        store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(1, result.Failed);
        Assert.Equal(1, store.Claims);
    }

    [Fact]
    public async Task Overdue_is_reported_when_drive_has_nothing_fresh()
    {
        var (svc, store, api) = Make();
        api.Throw = new DriveQuotaExceededException("kvota", new Dictionary<string, string>());
        store.AddPending(WriteFile("a.kbak", 10), Now.AddDays(-2));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.NotNull(result.Overdue);
        Assert.Contains("kvota", result.Overdue!.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryDeleteCopy_without_a_drive_file_lets_pruning_continue()
    {
        var (svc, _, _) = Make();
        Assert.True(await svc.TryDeleteCopyAsync(Scope, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task TryDeleteCopy_removes_the_drive_file_through_the_recorded_connection()
    {
        var (svc, store, api) = Make();
        var record = store.AddUploaded("drive-9", FakeClients.ConnectionId);

        Assert.True(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
        Assert.Contains("drive-9", api.Deleted);
    }

    /// <summary>Review Focus #3 — müvəqqəti xəta: nüsxə bu turda QALIR.</summary>
    [Fact]
    public async Task TryDeleteCopy_keeps_the_backup_on_a_temporary_drive_error()
    {
        var (svc, store, api) = Make();
        api.ThrowOnDelete = new DriveApiException("HTTP 503") { StatusCode = 503 };
        var record = store.AddUploaded("drive-9", FakeClients.ConnectionId);

        Assert.False(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
    }

    /// <summary>Review Focus #3 — razılıq geri alınıb: fayl silinə bilməz, lokal silmə dayanmır.</summary>
    [Fact]
    public async Task TryDeleteCopy_lets_pruning_continue_when_consent_is_gone()
    {
        var (svc, store, api) = Make();
        api.ThrowOnDelete = new DriveConsentRevokedException("invalid_grant", new Dictionary<string, string>());
        var record = store.AddUploaded("drive-9", FakeClients.ConnectionId);

        Assert.True(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
    }

    [Fact]
    public async Task TryDeleteCopy_lets_pruning_continue_when_the_connection_is_gone()
    {
        var (svc, store, _) = Make();
        var record = store.AddUploaded("drive-9", Guid.NewGuid());   // fabrik bu bağlantını tanımır

        Assert.True(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
    }

    [Fact]
    public async Task Status_without_migration_says_so()
    {
        var (svc, store, _) = Make();
        store.MigrationMissing = true;

        Assert.Equal(BackupDriveAvailability.MigrationMissing, (await svc.GetStatusAsync(Scope)).Availability);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private (BackupDriveCopyService Svc, FakeStore Store, FakeApi Api) Make(bool connected = true)
    {
        var store = new FakeStore();
        var api = new FakeApi();
        var svc = new BackupDriveCopyService(store, new FakeClients(api, connected), new Clock(), NullLogger<BackupDriveCopyService>.Instance);
        return (svc, store, api);
    }

    private string WriteFile(string name, int size)
    {
        var path = Path.Combine(_dir, name);
        var bytes = new byte[size];
        new Random(size).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    private sealed class Row
    {
        public required string StorageRef { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public string? FileId { get; set; }
        public Guid? ConnectionId { get; set; }
        public string? LastError { get; set; }
        public string? ClaimedBy { get; set; }
    }

    private sealed class FakeStore : IBackupDriveCopyStore
    {
        public Dictionary<Guid, Row> Rows { get; } = new();
        public int Claims { get; private set; }
        public bool MigrationMissing { get; set; }

        public Guid AddPending(string path, DateTimeOffset createdAt)
        {
            var id = Guid.NewGuid();
            Rows[id] = new Row { StorageRef = path, CreatedAt = createdAt };
            return id;
        }

        public Guid AddUploaded(string fileId, Guid connectionId)
        {
            var id = Guid.NewGuid();
            Rows[id] = new Row { StorageRef = "x.kbak", CreatedAt = Now, FileId = fileId, ConnectionId = connectionId };
            return id;
        }

        public Task<BackupDriveSettingsRow?> ReadSettingsAsync(TenantScope scope, CancellationToken ct) =>
            Task.FromResult(MigrationMissing ? null : new BackupDriveSettingsRow(true, true, Now.AddDays(-30)));

        public Task SetEnabledAsync(TenantScope scope, bool enabled, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<BackupDriveRecordRow>> ReadRecordsAsync(TenantScope scope, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<BackupDriveRecordRow>>(ids.Where(Rows.ContainsKey)
                .Select(id => new BackupDriveRecordRow(id, Rows[id].CreatedAt, Rows[id].FileId, null, Rows[id].LastError, true, Now.AddDays(-30)))
                .ToList());

        public Task<BackupDriveClaim?> TryClaimNextAsync(TenantScope scope, string machine, IReadOnlyCollection<Guid> skip, CancellationToken ct)
        {
            var next = Rows.Where(kv => kv.Value.FileId is null && kv.Value.ClaimedBy is null && !skip.Contains(kv.Key))
                .OrderByDescending(kv => kv.Value.CreatedAt).FirstOrDefault();
            if (next.Value is null) return Task.FromResult<BackupDriveClaim?>(null);
            Claims++;
            next.Value.ClaimedBy = machine;
            return Task.FromResult<BackupDriveClaim?>(new BackupDriveClaim(next.Key, next.Value.StorageRef));
        }

        public Task MarkUploadedAsync(TenantScope scope, Guid recordId, string fileId, Guid connectionId, CancellationToken ct)
        {
            Rows[recordId].FileId = fileId;
            Rows[recordId].ConnectionId = connectionId;
            Rows[recordId].ClaimedBy = null;
            return Task.CompletedTask;
        }

        public Task ReleaseWithErrorAsync(TenantScope scope, Guid recordId, string error, CancellationToken ct)
        {
            Rows[recordId].LastError = error;
            Rows[recordId].ClaimedBy = null;
            return Task.CompletedTask;
        }

        public Task<BackupDriveSummary?> ReadSummaryAsync(TenantScope scope, CancellationToken ct)
        {
            var pending = Rows.Values.Where(r => r.FileId is null).OrderBy(r => r.CreatedAt).ToList();
            var uploaded = Rows.Values.Where(r => r.FileId is not null).Select(r => (DateTimeOffset?)r.CreatedAt).Max();
            return Task.FromResult<BackupDriveSummary?>(new BackupDriveSummary(
                uploaded, pending.FirstOrDefault()?.CreatedAt, pending.LastOrDefault(r => r.LastError is not null)?.LastError));
        }

        public Task<BackupDriveRef?> ReadDriveRefAsync(TenantScope scope, Guid recordId, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(recordId, out var r) && r.FileId is not null
                ? new BackupDriveRef(r.FileId, r.ConnectionId)
                : null);
    }

    private sealed class FakeClients : IBackupDriveClientFactory
    {
        public static readonly Guid ConnectionId = new("33333333-3333-3333-3333-333333333333");
        private readonly FakeApi _api;
        private readonly bool _connected;

        public FakeClients(FakeApi api, bool connected) { _api = api; _connected = connected; }

        public Task<(BackupDriveAvailability Availability, string? AccountEmail)> ProbeAsync(TenantScope scope, CancellationToken ct) =>
            Task.FromResult(_connected ? (BackupDriveAvailability.Ready, (string?)"sahib@example.com") : (BackupDriveAvailability.NoConnection, null));

        public Task<BackupDriveClientLease?> ForActiveAsync(TenantScope scope, CancellationToken ct) =>
            Task.FromResult(_connected ? new BackupDriveClientLease(_api, ConnectionId, "root") : null);

        public Task<BackupDriveClientLease?> ForConnectionAsync(TenantScope scope, Guid connectionId, CancellationToken ct) =>
            Task.FromResult(connectionId == ConnectionId ? new BackupDriveClientLease(_api, ConnectionId, "root") : null);
    }

    private sealed class FakeApi : IDriveApi
    {
        public int Uploads { get; private set; }
        public string? EnsuredFolder { get; private set; }
        public bool CorruptMd5 { get; set; }
        public Exception? Throw { get; set; }
        public Exception? ThrowOnDelete { get; set; }
        public List<string> Deleted { get; } = new();

        public Task<string> EnsureFolderAsync(string name, string? parentId, CancellationToken ct = default)
        {
            EnsuredFolder = name;
            return Task.FromResult("folder-1");
        }

        public async Task<DriveUploadResult> UploadFileResumableAsync(
            string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default)
        {
            if (Throw is not null) throw Throw;
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            Uploads++;
            var md5 = CorruptMd5 ? "00" : Convert.ToHexString(MD5.HashData(copy.ToArray())).ToLowerInvariant();
            return new DriveUploadResult($"drive-{Uploads}", md5);
        }

        public Task<bool> DeleteFileAsync(string fileId, CancellationToken ct = default)
        {
            if (ThrowOnDelete is not null) throw ThrowOnDelete;
            Deleted.Add(fileId);
            return Task.FromResult(true);
        }

        public Task<string?> FindFolderAsync(string name, string? parentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> CreateFolderAsync(string name, string? parentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> UploadFileAsync(string fileName, byte[] content, string parentId, string mimeType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<byte[]> DownloadFileAsync(string fileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetAccountEmailAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task GrantReaderAsync(string fileId, string email, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetWebViewLinkAsync(string fileId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
```

> Qeyd: `DriveConsentRevokedException` və `DriveQuotaExceededException` konstruktorlarının dəqiq imzasını `src/KompasOS.Core/Domain/Storage/StorageExceptions.cs`-dən yoxla; yuxarıdakı `(string, IReadOnlyDictionary<string,string>)` forması `DriveApiClient`-in istifadəsinə uyğundur.

- [ ] **Step 2: Qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror`
Expected: FAIL — `BackupDriveCopyService`, `IBackupDriveClientFactory`, `BackupDriveClientLease` yoxdur.

- [ ] **Step 3: Klient fabrikini yaz**

`src/KompasOS.Infrastructure/Backup/BackupDriveClientFactory.cs`:

```csharp
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Backup;

/// <summary>Bir şirkətin Drive bağlantısı üçün qısaömürlü klient — bax <see cref="BackupDriveClientFactory"/>.</summary>
public interface IBackupDriveClientFactory
{
    Task<(BackupDriveAvailability Availability, string? AccountEmail)> ProbeAsync(TenantScope scope, CancellationToken ct);

    /// <returns>Aktiv bağlantı yoxdursa və ya OAuth qurulmayıbsa <c>null</c>.</returns>
    Task<BackupDriveClientLease?> ForActiveAsync(TenantScope scope, CancellationToken ct);

    /// <returns>Bağlantı tapılmırsa, ləğv olunubsa və ya OAuth yoxdursa <c>null</c>.</returns>
    Task<BackupDriveClientLease?> ForConnectionAsync(TenantScope scope, Guid connectionId, CancellationToken ct);
}

/// <summary>Klient + onun bağlantısı; işdən sonra atılır (HTTP klienti ilə birlikdə).</summary>
public sealed class BackupDriveClientLease : IDisposable
{
    private readonly IDisposable? _owner;

    public BackupDriveClientLease(IDriveApi api, Guid connectionId, string? rootFolderId, IDisposable? owner = null)
    {
        Api = api ?? throw new ArgumentNullException(nameof(api));
        ConnectionId = connectionId;
        RootFolderId = rootFolderId;
        _owner = owner;
    }

    public IDriveApi Api { get; }
    public Guid ConnectionId { get; }
    public string? RootFolderId { get; }

    public void Dispose() => _owner?.Dispose();
}

/// <summary>
/// Ehtiyat nüsxə üçün Drive klienti.
/// <para>
/// <b>Niyə mövcud <c>DriveProviderFactory</c> deyil:</b> o, QURAŞDIRMANIN tək şirkətinə bağlıdır
/// (config-dəki tenant), gecə işçisi isə bazadakı BÜTÜN şirkətləri gəzir. Burada hər çağırış
/// verilən şirkətin bağlantısından klient qurur; sübut-şəkli keşi və qovluq həlledicisi lazım deyil.
/// </para>
/// <para>
/// <b>Arxivlənmiş bağlantı da qurulur</b> (<see cref="ForConnectionAsync"/>): hesab dəyişəndə köhnə
/// nüsxələr köhnə hesabdan silinməlidir; razılıq geri alınmayıbsa onun tokeni hələ işləyir.
/// </para>
/// </summary>
public sealed class BackupDriveClientFactory : IBackupDriveClientFactory
{
    private readonly IDriveConnectionRepository _connections;
    private readonly IDriveOAuthClientProvider _oauth;
    private readonly ILoggerFactory _loggers;
    private readonly ISystemLimits? _limits;

    public BackupDriveClientFactory(
        IDriveConnectionRepository connections, IDriveOAuthClientProvider oauth, ILoggerFactory loggers, ISystemLimits? limits = null)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _oauth = oauth ?? throw new ArgumentNullException(nameof(oauth));
        _loggers = loggers ?? throw new ArgumentNullException(nameof(loggers));
        _limits = limits;
    }

    public async Task<(BackupDriveAvailability Availability, string? AccountEmail)> ProbeAsync(TenantScope scope, CancellationToken ct)
    {
        if (await _oauth.GetAsync(ct).ConfigureAwait(false) is null) return (BackupDriveAvailability.NotConfigured, null);
        var active = await _connections.GetActiveAsync(scope, scope.TenantId, ct).ConfigureAwait(false);
        return active is null ? (BackupDriveAvailability.NoConnection, null) : (BackupDriveAvailability.Ready, active.GoogleAccountEmail);
    }

    public async Task<BackupDriveClientLease?> ForActiveAsync(TenantScope scope, CancellationToken ct)
    {
        var oauth = await _oauth.GetAsync(ct).ConfigureAwait(false);
        if (oauth is null) return null;
        var active = await _connections.GetActiveAsync(scope, scope.TenantId, ct).ConfigureAwait(false);
        return active is null ? null : await BuildAsync(scope, active, oauth, ct).ConfigureAwait(false);
    }

    public async Task<BackupDriveClientLease?> ForConnectionAsync(TenantScope scope, Guid connectionId, CancellationToken ct)
    {
        var oauth = await _oauth.GetAsync(ct).ConfigureAwait(false);
        if (oauth is null) return null;
        var connection = await _connections.GetAsync(scope, scope.TenantId, connectionId, ct).ConfigureAwait(false);
        if (connection is null || connection.Status == DriveConnectionStatus.Revoked) return null;
        return await BuildAsync(scope, connection, oauth, ct).ConfigureAwait(false);
    }

    private async Task<BackupDriveClientLease> BuildAsync(
        TenantScope scope, DriveConnection connection, DriveOAuthClient oauth, CancellationToken ct)
    {
        var token = await _connections.GetRefreshTokenAsync(scope, scope.TenantId, connection.Id, ct).ConfigureAwait(false);
        var logger = _loggers.CreateLogger<DriveApiClient>();
        var options = _limits is null
            ? new DriveApiOptions()
            : await SystemLimitsDriveApiOptions.LoadAsync(_limits, scope, logger, ct).ConfigureAwait(false);
        var api = new DriveApiClient(oauth, token, logger, options);
        return new BackupDriveClientLease(api, connection.Id, connection.RootFolderId, api);
    }
}
```

- [ ] **Step 4: Xidməti yaz**

`src/KompasOS.Infrastructure/Backup/BackupDriveCopyService.cs`:

```csharp
using System.Net.Http;
using System.Security.Cryptography;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Backup;

/// <summary>Saxlamada nüsxənin Drive faylını silmək — <see cref="TenantBackupService"/> üçün.</summary>
public interface IBackupDriveCopyCleaner
{
    /// <returns><c>true</c> — lokal silməyə davam et; <c>false</c> — müvəqqəti xəta, nüsxə bu turda qalır.</returns>
    Task<bool> TryDeleteCopyAsync(TenantScope scope, Guid recordId, CancellationToken ct);
}

/// <summary>
/// Ehtiyat nüsxənin Google Drive-a ikinci nüsxəsi (spec 2026-10-03, §6).
/// <para>
/// <b>Lokal nüsxə Drive-dan asılı deyil:</b> yükləmə xətası istisna deyil — nüsxənin sətrinə
/// yazılır və növbəti turda təkrar cəhd olunur. Ekran səbəbi sətirdə, gecikmə uzansa bildiriş görür.
/// </para>
/// </summary>
public sealed class BackupDriveCopyService : IBackupDriveCopy, IBackupDriveCopyCleaner
{
    private const string MimeType = "application/octet-stream";

    private readonly IBackupDriveCopyStore _store;
    private readonly IBackupDriveClientFactory _clients;
    private readonly IServerClock _clock;
    private readonly ILogger<BackupDriveCopyService> _log;

    public BackupDriveCopyService(
        IBackupDriveCopyStore store, IBackupDriveClientFactory clients, IServerClock clock, ILogger<BackupDriveCopyService> log)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        var settings = await _store.ReadSettingsAsync(tenantScope, ct).ConfigureAwait(false);
        if (settings is null) return new BackupDriveStatus(BackupDriveAvailability.MigrationMissing, false, null);
        var (availability, email) = await _clients.ProbeAsync(tenantScope, ct).ConfigureAwait(false);
        return new BackupDriveStatus(availability, settings.Enabled, email);
    }

    public async Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default)
    {
        var rows = await _store.ReadRecordsAsync(tenantScope, recordIds, ct).ConfigureAwait(false);
        return rows.ToDictionary(
            r => r.Id,
            r => new BackupDriveRecordState(
                r.Id, BackupDrivePolicy.StateFor(r.Enabled, r.Since, r.CreatedAt, r.FileId), r.UploadedAt, r.LastError));
    }

    public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default) =>
        _store.SetEnabledAsync(tenantScope, enabled, ct);

    public async Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        var tried = new List<Guid>();
        int uploaded = 0, failed = 0;

        for (var i = 0; i < BackupDrivePolicy.MaxUploadsPerTour; i++)
        {
            var claim = await _store.TryClaimNextAsync(tenantScope, Environment.MachineName, tried, ct).ConfigureAwait(false);
            if (claim is null) break;
            tried.Add(claim.RecordId);

            var error = await UploadOneAsync(tenantScope, claim, ct).ConfigureAwait(false);
            if (error is null)
            {
                uploaded++;
                continue;
            }

            failed++;
            _log.LogWarning("BACKUP_DRIVE_UPLOAD_FAILED tenant={Tenant} record={Record} reason={Reason}",
                tenantScope.TenantId, claim.RecordId, error);
            await _store.ReleaseWithErrorAsync(tenantScope, claim.RecordId, error, ct).ConfigureAwait(false);
        }

        var summary = await _store.ReadSummaryAsync(tenantScope, ct).ConfigureAwait(false);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var overdue = summary is not null
                      && BackupDrivePolicy.IsOverdue(summary.NewestUploadedCreatedAt, summary.OldestPendingCreatedAt, now)
            ? new BackupDriveOverdue(summary.OldestPendingCreatedAt!.Value, summary.LastError)
            : null;
        return new BackupDriveTourResult(uploaded, failed, overdue);
    }

    /// <returns>Xəta mətni (istifadəçi dilində); uğurda <c>null</c>.</returns>
    private async Task<string?> UploadOneAsync(TenantScope scope, BackupDriveClaim claim, CancellationToken ct)
    {
        // Fayl başqa kompüterin diskində ola bilər — bu kompüter Drive-a ümumiyyətlə müraciət etmir,
        // götürmə buraxılır ki, qovluğu görən kompüter onu dərhal götürə bilsin.
        if (!File.Exists(claim.StorageRef))
            return "Fayl bu kompüterdən görünmür — qovluğa çıxışı olan kompüter yükləyəcək.";

        using var lease = await _clients.ForActiveAsync(scope, ct).ConfigureAwait(false);
        if (lease is null) return "Şirkətin aktiv Google Drive bağlantısı yoxdur.";

        try
        {
            var folder = await lease.Api.EnsureFolderAsync(BackupDrivePolicy.FolderName, lease.RootFolderId, ct).ConfigureAwait(false);
            var localMd5 = await Md5Async(claim.StorageRef, ct).ConfigureAwait(false);

            DriveUploadResult result;
            await using (var file = OpenRead(claim.StorageRef))
            {
                result = await lease.Api.UploadFileResumableAsync(
                    Path.GetFileName(claim.StorageRef), file, file.Length, folder, MimeType, ct).ConfigureAwait(false);
            }

            if (!string.Equals(result.Md5Checksum, localMd5, StringComparison.OrdinalIgnoreCase))
            {
                // Zədəli nüsxə Drive-da QALMAMALIDIR: bərpa vaxtı «Drive-da var» deyib açılmayan fayl
                // nüsxənin olmamasından pisdir.
                await TryDeleteQuietlyAsync(lease.Api, result.FileId, ct).ConfigureAwait(false);
                return "Drive-dakı nüsxə yoxlamadan keçmədi (MD5 uyğun deyil) — növbəti turda yenidən yüklənəcək.";
            }

            await _store.MarkUploadedAsync(scope, claim.RecordId, result.FileId, lease.ConnectionId, ct).ConfigureAwait(false);
            _log.LogInformation("BACKUP_DRIVE_UPLOADED tenant={Tenant} record={Record} file_id={FileId}",
                scope.TenantId, claim.RecordId, result.FileId);
            return null;
        }
        catch (DriveConsentRevokedException)
        {
            return "Google razılığı geri alınıb — «Drive» bölməsində hesabı yenidən qoşun.";
        }
        catch (DriveQuotaExceededException)
        {
            return "Google Drive-da yer qalmayıb (kvota dolub).";
        }
        catch (DriveApiException ex)
        {
            return ex.Message;
        }
        catch (StorageException ex)
        {
            // Tutulmasaydı götürmə 30 dəqiqə (lease) ilişib qalardı və səbəb sətirdə görünməzdi.
            return ex.Message;
        }
        catch (HttpRequestException)
        {
            return "Şəbəkə xətası — Google Drive-a qoşulmaq alınmadı.";
        }
        catch (IOException ex)
        {
            return "Fayl oxunmadı: " + ex.Message;
        }
        catch (UnauthorizedAccessException)
        {
            return "Fayla oxuma icazəsi yoxdur.";
        }
    }

    public async Task<bool> TryDeleteCopyAsync(TenantScope scope, Guid recordId, CancellationToken ct)
    {
        try
        {
            var reference = await _store.ReadDriveRefAsync(scope, recordId, ct).ConfigureAwait(false);
            if (reference is null) return true;

            using var lease = reference.ConnectionId is Guid connection
                ? await _clients.ForConnectionAsync(scope, connection, ct).ConfigureAwait(false)
                : null;
            if (lease is null)
            {
                LogOrphan(scope, recordId, reference.FileId, "bağlantı tapılmadı və ya ləğv olunub");
                return true;
            }

            await lease.Api.DeleteFileAsync(reference.FileId, ct).ConfigureAwait(false);
            return true;
        }
        catch (DriveConsentRevokedException)
        {
            LogOrphan(scope, recordId, null, "Google razılığı geri alınıb");
            return true;
        }
        catch (DriveApiException ex) when (ex.StatusCode is 401 or 403 or 404)
        {
            LogOrphan(scope, recordId, null, $"HTTP {ex.StatusCode}");
            return true;
        }
        catch (Exception ex) when (ex is DriveApiException or HttpRequestException or TimeoutException
                                   || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _log.LogWarning(ex, "BACKUP_DRIVE_DELETE_DEFERRED tenant={Tenant} record={Record}", scope.TenantId, recordId);
            return false;
        }
    }

    private void LogOrphan(TenantScope scope, Guid recordId, string? fileId, string reason) =>
        _log.LogWarning("BACKUP_DRIVE_ORPHAN tenant={Tenant} record={Record} file_id={FileId} reason={Reason} — Drive-da fayl qala bilər.",
            scope.TenantId, recordId, fileId, reason);

    private async Task TryDeleteQuietlyAsync(IDriveApi api, string fileId, CancellationToken ct)
    {
        try { await api.DeleteFileAsync(fileId, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "BACKUP_DRIVE_CORRUPT_COPY_NOT_DELETED file_id={FileId}", fileId);
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

#pragma warning disable CA5351 // MD5 təhlükəsizlik üçün DEYİL: Drive-ın `md5Checksum`-u ilə bütövlük müqayisəsidir
    private static async Task<string> Md5Async(string path, CancellationToken ct)
    {
        await using var file = OpenRead(path);
        return Convert.ToHexString(await MD5.HashDataAsync(file, ct).ConfigureAwait(false)).ToLowerInvariant();
    }
#pragma warning restore CA5351
}
```

- [ ] **Step 5: Qaçır, keçdiyini gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test tests/KompasOS.Infrastructure.Tests --no-build -c Release --filter "FullyQualifiedName~BackupDriveCopyServiceTests"`
Expected: PASS (14 test).

- [ ] **Step 6: Commit**

```bash
git add src/KompasOS.Infrastructure/Backup/BackupDriveClientFactory.cs src/KompasOS.Infrastructure/Backup/BackupDriveCopyService.cs tests/KompasOS.Infrastructure.Tests/BackupDriveCopyServiceTests.cs
git commit -m "feat(nusxe-drive): yukleme xidmeti - goturme, MD5 yoxlamasi, sebebli xeta, silme"
```

---

### Task 7: Saxlama, gecə işçisi və DI

**Files:**
- Modify: `src/KompasOS.Infrastructure/Backup/TenantBackupService.cs` (ctor + `PruneExpiredAsync`)
- Modify: `src/KompasOS.Infrastructure/Backup/BackupSchedulerWorker.cs` (ctor + dövrə + `CopyToDriveAsync`)
- Modify: `src/KompasOS.UI/App.xaml.cs` (DI)
- Test: `tests/KompasOS.Infrastructure.Tests/BackupDriveSchedulingTests.cs`

**Interfaces:**
- Consumes: Task 6 `IBackupDriveCopyCleaner`, `BackupDriveCopyService`, `IBackupDriveCopyStore`, `IBackupDriveClientFactory`; Task 3 `IBackupDriveCopy`.
- Produces: `TenantBackupService` yeni sonuncu ctor parametri `IBackupDriveCopyCleaner? driveCleaner = null`; `internal static Task<IReadOnlyList<BackupRecord>> ReleaseDriveCopiesAsync(IReadOnlyList<BackupRecord> expired, Func<BackupRecord, Task<bool>> release)`; `BackupSchedulerWorker` yeni sonuncu ctor parametri `IBackupDriveCopy? driveCopy = null` və `public Task<BackupDriveTourResult?> CopyToDriveAsync(TenantScope scope, CancellationToken ct)`.

- [ ] **Step 1: Uğursuz testi yaz**

`tests/KompasOS.Infrastructure.Tests/BackupDriveSchedulingTests.cs`:

```csharp
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

public sealed class BackupDriveSchedulingTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
#pragma warning disable CS0618 // test scope-u
    private static readonly TenantScope Scope = TenantScope.ForTests(Guid.NewGuid());
#pragma warning restore CS0618

    /// <summary>Review Focus #3 — Drive faylı silinə bilmədisə lokal nüsxə də bu turda QALIR.</summary>
    [Fact]
    public async Task Records_whose_drive_copy_could_not_be_removed_are_kept()
    {
        var a = Record(); var b = Record(); var c = Record();

        var deletable = await TenantBackupService.ReleaseDriveCopiesAsync(
            new[] { a, b, c }, r => Task.FromResult(r.Id != b.Id));

        Assert.Equal(new[] { a.Id, c.Id }, deletable.Select(r => r.Id));
    }

    [Fact]
    public async Task An_overdue_drive_copy_notifies_backup_managers_once_a_day()
    {
        if (!OperatingSystem.IsWindows()) return;
        var notifications = new FakeNotifications();
        var worker = Worker(notifications, new FakeDrive(new BackupDriveTourResult(0, 1, new BackupDriveOverdue(Now.AddDays(-2), "kvota dolub"))));

        await worker.CopyToDriveAsync(Scope, CancellationToken.None);

        var sent = Assert.Single(notifications.Sent);
        Assert.Equal(Permission.CanManageBackups, sent.Permission);
        Assert.Equal(BackupSchedulerWorker.CategoryBackup, sent.Content.Category);
        Assert.Equal("Ehtiyat nüsxə Drive-a yüklənmir", sent.Content.TitleAz);
        Assert.Contains("kvota dolub", sent.Content.BodyAz, StringComparison.Ordinal);
        Assert.NotNull(sent.OnceSince);
    }

    [Fact]
    public async Task A_healthy_tour_sends_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var notifications = new FakeNotifications();
        var worker = Worker(notifications, new FakeDrive(new BackupDriveTourResult(1, 0, null)));

        await worker.CopyToDriveAsync(Scope, CancellationToken.None);

        Assert.Empty(notifications.Sent);
    }

    [Fact]
    public async Task A_broken_tour_does_not_stop_the_worker()
    {
        if (!OperatingSystem.IsWindows()) return;
        var worker = Worker(new FakeNotifications(), new FakeDrive(null));

        Assert.Null(await worker.CopyToDriveAsync(Scope, CancellationToken.None));
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static BackupRecord Record() =>
        new(Guid.NewGuid(), Scope.TenantId, @"D:\x.kbak", 1, "sha256:x", BackupType.Nightly, Now, 30);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static BackupSchedulerWorker Worker(FakeNotifications notifications, FakeDrive drive)
    {
        var config = new NullConfig();
        var clock = new Clock();
        var backups = new TenantBackupService(config, clock, NullLogger<TenantBackupService>.Instance);
        return new BackupSchedulerWorker(backups, notifications, config, clock, NullLogger<BackupSchedulerWorker>.Instance, limits: null, driveCopy: drive);
    }

    private sealed class FakeDrive : IBackupDriveCopy
    {
        private readonly BackupDriveTourResult? _result;
        public FakeDrive(BackupDriveTourResult? result) => _result = result;

        public Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default) =>
            _result is null ? throw new InvalidOperationException("tur sındı") : Task.FromResult(_result);

        public Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed record Sent(Permission Permission, NotificationContent Content, DateTimeOffset? OnceSince);

    private sealed class FakeNotifications : INotificationWriter
    {
        public List<Sent> Sent { get; } = new();

        public Task<int> WriteToPermissionHoldersAsync(TenantScope tenantScope, Permission permission, Guid? subjectEmployeeId, Guid? storeId,
            NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null)
        {
            Sent.Add(new Sent(permission, content, onceSince));
            return Task.FromResult(1);
        }

        public Task<int> WriteAsync(TenantScope tenantScope, Guid recipientId, NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null) =>
            throw new NotSupportedException();

        public Task<int> WriteToActiveEmployeesAsync(TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds, Guid? exceptEmployeeId,
            NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null) =>
            throw new NotSupportedException();
    }

    private sealed class NullConfig : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<KompasConfig?>(null);
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }
}
```

- [ ] **Step 2: Qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror`
Expected: FAIL — `ReleaseDriveCopiesAsync`, `CopyToDriveAsync`, `driveCopy` parametri yoxdur.

- [ ] **Step 3: `TenantBackupService`**

(a) Sahə və konstruktor — `private readonly Security.SecretCipher? _cipher;` sətrindən sonra və konstruktoru əvəzlə:

```csharp
    private readonly Security.SecretCipher? _cipher;

    /// <summary>
    /// Saxlamada nüsxənin Drive faylını ƏVVƏL silmək üçün. <c>null</c> — Drive-sız quraşdırma
    /// (və testlər): saxlama əvvəlki kimi işləyir.
    /// </summary>
    private readonly IBackupDriveCopyCleaner? _driveCleaner;

    /// <param name="cipher">Sirr açarı nüsxəyə yazılsın deyə. <c>null</c> = açarsız nüsxə (köhnə davranış).</param>
    /// <param name="driveCleaner">Bax <see cref="_driveCleaner"/>.</param>
    public TenantBackupService(
        IConfigManager config, IServerClock clock, ILogger<TenantBackupService> log, ISystemLimits? limits = null,
        Security.SecretCipher? cipher = null, IBackupDriveCopyCleaner? driveCleaner = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _limits = limits;
        _cipher = cipher;
        _driveCleaner = driveCleaner;
    }
```

(b) `PruneExpiredAsync`-də `var expired = BackupSchedule.SelectExpired(...);` sətrindən sonrakı `foreach (var record in expired)` dövrəsini və log blokunu əvəzlə:

```csharp
            var expired = BackupSchedule.SelectExpired(records, DateOnly.FromDateTime(now.UtcDateTime), retention, minimum);
            var deletable = _driveCleaner is null
                ? expired
                : await ReleaseDriveCopiesAsync(expired, r => _driveCleaner.TryDeleteCopyAsync(tenantScope, r.Id, ct)).ConfigureAwait(false);
            if (deletable.Count < expired.Count)
                _log.LogWarning("BACKUP_PRUNE_DEFERRED tenant={Tenant} deferred={Count} — Drive nüsxəsi silinmədi, növbəti turda.",
                    tenantScope.TenantId, expired.Count - deletable.Count);

            foreach (var record in deletable)
            {
                if (!IsNeverWritten(record) && record.StorageRef.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
                    TryDelete(record.StorageRef);
                await using var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false);
                await using var del = new NpgsqlCommand(DeleteRecordSql, session.Connection);
                del.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = record.Id;
                del.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            if (deletable.Count > 0)
                _log.LogInformation("BACKUP_PRUNED tenant={Tenant} removed={Count}", tenantScope.TenantId, deletable.Count);
```

(c) `PruneExpiredAsync` metodundan SONRA:

```csharp
    /// <summary>
    /// Drive faylı silinə bilməyən (müvəqqəti xəta) nüsxələr bu turda SAXLANILIR. Lokal fayl və sətir
    /// əvvəl silinsəydi, Drive-dakı faylın kimliyi itərdi və o, kvotada əbədi «yetim» qalardı.
    /// </summary>
    internal static async Task<IReadOnlyList<BackupRecord>> ReleaseDriveCopiesAsync(
        IReadOnlyList<BackupRecord> expired, Func<BackupRecord, Task<bool>> release)
    {
        var deletable = new List<BackupRecord>(expired.Count);
        foreach (var record in expired)
            if (await release(record).ConfigureAwait(false)) deletable.Add(record);
        return deletable;
    }
```

- [ ] **Step 4: `BackupSchedulerWorker`**

(a) Sahə və konstruktor — `private readonly ISystemLimits? _limits;` sətrindən sonra əlavə et, konstruktora sonuncu parametr:

```csharp
    /// <summary>Drive-a ikinci nüsxə turu — opsional (Drive-sız quraşdırma).</summary>
    private readonly IBackupDriveCopy? _driveCopy;
```

konstruktor imzası: `..., ILogger<BackupSchedulerWorker> log, ISystemLimits? limits = null, IBackupDriveCopy? driveCopy = null)` və gövdənin sonuna `_driveCopy = driveCopy;`.

(b) `ExecuteAsync` dövrəsini əvəzlə:

```csharp
                foreach (var tenantId in await LoadTenantsAsync(stoppingToken).ConfigureAwait(false))
                {
                    var scope = TenantScope.Create(tenantId);
                    await RunTenantAsync(scope, stoppingToken).ConfigureAwait(false);
                    // Yeni nüsxə olmasa da: uğursuz yükləmə növbəti turda belə təkrarlanır.
                    await CopyToDriveAsync(scope, stoppingToken).ConfigureAwait(false);
                }
```

(c) `NotifyAsync` metodundan ƏVVƏL:

```csharp
    /// <summary>
    /// Drive-a ikinci nüsxə turu + «Drive-da təzə nüsxə yoxdur» bildirişi (gündə bir dəfə).
    /// İstisna atmır — Drive xətası gecə işçisinin digər şirkətlərini dayandırmamalıdır.
    /// </summary>
    public async Task<BackupDriveTourResult?> CopyToDriveAsync(TenantScope scope, CancellationToken ct)
    {
        if (_driveCopy is null) return null;
        try
        {
            var result = await _driveCopy.UploadPendingAsync(scope, ct).ConfigureAwait(false);
            if (result.Overdue is { } overdue)
            {
                var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
                var offset = TimeZoneInfo.Local.GetUtcOffset(now);
                var dayStart = new DateTimeOffset(now.ToOffset(offset).Date, offset);
                await NotifyAsync(scope, new NotificationContent(CategoryBackup,
                    "Ehtiyat nüsxə Drive-a yüklənmir",
                    $"Drive-da təzə nüsxə yoxdur — {Describe(overdue.OldestPendingCreatedAt)} nüsxəsindən bəri yükləmə alınmır. " +
                    $"Səbəb: {overdue.LastError ?? "naməlum"}. «Ehtiyat Nüsxə» bölməsinə baxın.",
                    IsCritical: true), dayStart, ct).ConfigureAwait(false);
            }
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BACKUP_DRIVE_TOUR_FAILED tenant={Tenant}", scope.TenantId);
            return null;
        }
    }
```

- [ ] **Step 5: DI**

`src/KompasOS.UI/App.xaml.cs` — `services.AddSingleton(sp => new KompasOS.Infrastructure.Backup.TenantBackupService(` blokunu əvəzlə:

```csharp
                // Drive-a ikinci nüsxə (2026-10-03) — anbar, klient fabriki, xidmət. Asılılıqlar
                // (`IDriveConnectionRepository`, `IDriveOAuthClientProvider`) `AddDriveIntegration`-dadır.
                services.AddSingleton<KompasOS.Infrastructure.Backup.IBackupDriveCopyStore>(sp =>
                    new KompasOS.Infrastructure.Backup.BackupDriveCopyStore(
                        sp.GetRequiredService<IConfigManager>(),
                        sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<KompasOS.Infrastructure.Backup.BackupDriveCopyStore>>()));
                services.AddSingleton<KompasOS.Infrastructure.Backup.IBackupDriveClientFactory>(sp =>
                    new KompasOS.Infrastructure.Backup.BackupDriveClientFactory(
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IDriveConnectionRepository>(),
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IDriveOAuthClientProvider>(),
                        sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(),
                        sp.GetService<KompasOS.Core.Domain.Policies.ISystemLimits>()));
                services.AddSingleton(sp => new KompasOS.Infrastructure.Backup.BackupDriveCopyService(
                    sp.GetRequiredService<KompasOS.Infrastructure.Backup.IBackupDriveCopyStore>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.Backup.IBackupDriveClientFactory>(),
                    sp.GetRequiredService<KompasOS.Core.UseCases.IServerClock>(),
                    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<KompasOS.Infrastructure.Backup.BackupDriveCopyService>>()));
                services.AddSingleton<KompasOS.Core.Interfaces.IBackupDriveCopy>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Backup.BackupDriveCopyService>());

                // Açıq fabrik: sirr açarı nüsxəyə düşsün deyə SecretCipher ötürülür (2026-09-28);
                // Drive təmizləyicisi saxlamada Drive faylını ƏVVƏL silir (2026-10-03).
                services.AddSingleton(sp => new KompasOS.Infrastructure.Backup.TenantBackupService(
                    sp.GetRequiredService<IConfigManager>(),
                    sp.GetRequiredService<KompasOS.Core.UseCases.IServerClock>(),
                    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<KompasOS.Infrastructure.Backup.TenantBackupService>>(),
                    sp.GetService<KompasOS.Core.Domain.Policies.ISystemLimits>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.Security.SecretCipher>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.Backup.BackupDriveCopyService>()));
```

(Mövcud «Açıq fabrik: sirr açarı…» şərh sətri yenisi ilə əvəzlənir. `BackupSchedulerWorker` və `BackupAccessUseCase` opsional parametri DI-dan özü alır — qeydiyyatları dəyişmir.)

- [ ] **Step 6: Qaçır, keçdiyini gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test KompasOS.sln --no-build -c Release --logger "console;verbosity=minimal"`
Expected: PASS — yeni 4 test + bütün dəst (DI kompozisiya testləri daxil).

- [ ] **Step 7: Commit**

```bash
git add src/KompasOS.Infrastructure/Backup/TenantBackupService.cs src/KompasOS.Infrastructure/Backup/BackupSchedulerWorker.cs src/KompasOS.UI/App.xaml.cs tests/KompasOS.Infrastructure.Tests/BackupDriveSchedulingTests.cs
git commit -m "feat(nusxe-drive): saxlamada evvel Drive, gece turu + gecikme bildirisi, DI"
```

---

### Task 8: Ekran — açar, status, sətir nişanı

**Files:**
- Modify: `src/KompasOS.UI/ViewModels/Backup/BackupAccessViewModel.cs`
- Modify: `src/KompasOS.UI/Views/Backup/BackupAccessView.xaml`
- Test: `tests/KompasOS.UI.Tests/BackupDriveCopyViewModelTests.cs`

**Interfaces:**
- Consumes: Task 3 use-case metodları və `RestorePoint.Drive`; Task 2 `BackupDrivePolicy.DescribeAz`.
- Produces (VM): `bool IsDriveEnabled` (TwoWay), `bool CanChangeDrive`, `string DriveStatusText`, `string? DriveReasonText`, `internal Task? PendingDriveChange`, `internal Task? PendingDriveUpload`; `BackupRow.DriveText`, `BackupRow.DriveKind`, `BackupRow.HasDrive`.

- [ ] **Step 1: Uğursuz testi yaz**

`tests/KompasOS.UI.Tests/BackupDriveCopyViewModelTests.cs`:

```csharp
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

public sealed class BackupDriveCopyViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_ready_drive_offers_the_switch_with_the_account()
    {
        var f = new Fixture(BackupDriveAvailability.Ready);
        var vm = f.Vm();

        await vm.LoadAsync();

        Assert.True(vm.CanChangeDrive);
        Assert.False(vm.IsDriveEnabled);
        Assert.Contains("sahib@example.com", vm.DriveStatusText, StringComparison.Ordinal);
        Assert.Null(vm.DriveReasonText);
    }

    /// <summary>Review Focus #1.</summary>
    [Fact]
    public async Task Migration_missing_disables_the_switch_with_the_reason()
    {
        var f = new Fixture(BackupDriveAvailability.MigrationMissing);
        var vm = f.Vm();

        await vm.LoadAsync();

        Assert.False(vm.CanChangeDrive);
        Assert.Contains("028", vm.DriveReasonText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Turning_it_on_saves_and_starts_an_upload()
    {
        var f = new Fixture(BackupDriveAvailability.Ready);
        var vm = f.Vm();
        await vm.LoadAsync();

        vm.IsDriveEnabled = true;
        await vm.PendingDriveChange!;
        await vm.PendingDriveUpload!;

        Assert.True(f.Drive.Enabled);
        Assert.Equal(1, f.Drive.Tours);
        Assert.True(vm.IsDriveEnabled);
    }

    /// <summary>Saxlanmayan açar «açıq» görünməməlidir — ekran yenidən yüklənib həqiqəti göstərir.</summary>
    [Fact]
    public async Task A_refused_change_snaps_the_switch_back()
    {
        var f = new Fixture(BackupDriveAvailability.Ready) { RefuseSave = true };
        var vm = f.Vm();
        await vm.LoadAsync();

        vm.IsDriveEnabled = true;
        await vm.PendingDriveChange!;

        Assert.False(vm.IsDriveEnabled);
    }

    [Fact]
    public async Task Rows_show_the_drive_state_and_reason()
    {
        var f = new Fixture(BackupDriveAvailability.Ready);
        var uploaded = f.Add(T0);
        var failed = f.Add(T0.AddHours(-1));
        f.Drive.States[uploaded.Id] = new BackupDriveRecordState(uploaded.Id, BackupDriveCopyState.Uploaded, T0, null);
        f.Drive.States[failed.Id] = new BackupDriveRecordState(failed.Id, BackupDriveCopyState.Pending, null, "kvota dolub");
        var vm = f.Vm();

        await vm.LoadAsync();

        Assert.Equal("Drive-da var", vm.Points.Single(p => p.Point.Record.Id == uploaded.Id).DriveText);
        Assert.Contains("kvota dolub", vm.Points.Single(p => p.Point.Record.Id == failed.Id).DriveText, StringComparison.Ordinal);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private sealed class Fixture
    {
        private readonly BackupDriveAvailability _availability;
        public Fixture(BackupDriveAvailability availability)
        {
            _availability = availability;
            Drive = new StubDrive(this);
        }

        public Guid Tenant { get; } = Guid.NewGuid();
        public bool RefuseSave { get; init; }
        public List<BackupRecord> Records { get; } = new();
        public StubDrive Drive { get; }
        public BackupDriveAvailability Availability => _availability;

        public BackupRecord Add(DateTimeOffset at)
        {
            var r = new BackupRecord(Guid.NewGuid(), Tenant, @"D:\n\a.kbak", 10, "sha256:x", BackupType.Nightly, at, 30);
            Records.Add(r);
            return r;
        }

        public BackupAccessViewModel Vm()
        {
            var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var scope = TenantScope.ForTests(Tenant);
            actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.Ceo, scope, StoreScope.AllStores(scope));
#pragma warning restore CS0618
            actor.SetOverrides(new HashSet<Permission> { Permission.CanManageBackups }, new HashSet<Permission>());
            var uc = new BackupAccessUseCase(new Catalog(this), new Ops(), new Setup(), new Clock(), new NullAudit(), Drive);
            return new BackupAccessViewModel(uc, actor, NullLogger<BackupAccessViewModel>.Instance)
            {
                Report = (_, _, _) => { },
                Confirm = (_, _) => true,
            };
        }
    }

    private sealed class StubDrive : IBackupDriveCopy
    {
        private readonly Fixture _f;
        public StubDrive(Fixture f) => _f = f;
        public bool Enabled { get; private set; }
        public int Tours { get; private set; }
        public Dictionary<Guid, BackupDriveRecordState> States { get; } = new();

        public Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default) =>
            Task.FromResult(new BackupDriveStatus(_f.Availability, Enabled, "sahib@example.com"));

        public Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
            TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupDriveRecordState>>(new Dictionary<Guid, BackupDriveRecordState>(States));

        public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default)
        {
            if (_f.RefuseSave) throw new BackupException("baza yazmadı");
            Enabled = enabled;
            return Task.CompletedTask;
        }

        public Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default)
        {
            Tours++;
            return Task.FromResult(new BackupDriveTourResult(1, 0, null));
        }
    }

    private sealed class Catalog : IBackupCatalog
    {
        private readonly Fixture _f;
        public Catalog(Fixture f) => _f = f;
        public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid tenantId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupRecord>>(_f.Records.ToList());
    }

    private sealed class Ops : IBackupOperations
    {
        public Task<BackupRecord> CreateAsync(TenantScope scope, BackupType type, CancellationToken ct = default) =>
            throw new NotSupportedException("Bu testdə nüsxə alınmır.");
        public Task<BackupVerification> VerifyAsync(TenantScope scope, BackupRecord record, string password, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(IReadOnlyList<BackupRecord> records, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupFileState>>(records.ToDictionary(r => r.Id, _ => BackupFileState.Present));
    }

    private sealed class Setup : IBackupSetup
    {
        public Task<BackupSettings?> GetSettingsAsync(TenantScope scope, CancellationToken ct = default) =>
            Task.FromResult<BackupSettings?>(new BackupSettings(scope.TenantId, @"D:\n", "sha256:fp", T0, T0, null, null));
        public Task<BackupSettings> ConfigureAsync(TenantScope scope, string folderPath, string password, Guid actorId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<BackupSettings> ChangeFolderAsync(TenantScope scope, string folderPath, Guid actorId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task ChangePasswordAsync(TenantScope scope, string current, string next, Guid actorId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new BackupFolderProbe(true, null));
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
```

- [ ] **Step 2: Qaçır, uğursuz olduğunu gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror`
Expected: FAIL — `IsDriveEnabled`, `PendingDriveChange`, `BackupRow.DriveText` yoxdur.

- [ ] **Step 3: ViewModel**

`src/KompasOS.UI/ViewModels/Backup/BackupAccessViewModel.cs`:

(a) `[ObservableProperty] private bool _isStale;` sətrindən sonra:

```csharp
    // ── Drive-a ikinci nüsxə (2026-10-03) ──

    /// <summary>Açar — istifadəçi dəyişəndə <see cref="OnIsDriveEnabledChanged"/> yadda saxlayır.</summary>
    [ObservableProperty] private bool _isDriveEnabled;

    /// <summary>Açarı dəyişmək olarmı: Drive hazırdırsa açmaq, açıqdırsa HƏMİŞƏ bağlamaq.</summary>
    [ObservableProperty] private bool _canChangeDrive;

    [ObservableProperty] private string _driveStatusText = string.Empty;

    /// <summary>Açar niyə açıla bilmir; açıla bilirsə <c>null</c>.</summary>
    [ObservableProperty] private string? _driveReasonText;

    /// <summary>Bazadan gələn vəziyyət yazılarkən «istifadəçi dəyişdi» kimi qəbul edilməsin.</summary>
    private bool _applyingDriveStatus;

    /// <summary>Son açar dəyişikliyi — testlər gözləsin deyə.</summary>
    internal Task? PendingDriveChange { get; private set; }

    /// <summary>Son fon yükləməsi — testlər gözləsin deyə.</summary>
    internal Task? PendingDriveUpload { get; private set; }
```

(b) `LoadAsync`-də `ApplyStatus(await _backups.GetStatusAsync(ScopeTenantId, actor));` sətrindən SONRA:

```csharp
            await LoadDriveStatusAsync(actor);
```

(c) `ApplyStatus` metodundan SONRA:

```csharp
    /// <summary>
    /// Drive bölməsi ƏLAVƏDİR: oxu sınsa ekranın qalanı işləməyə davam edir, səbəb bölmədə görünür.
    /// </summary>
    private async Task LoadDriveStatusAsync(Employee actor)
    {
        BackupDriveStatus? status = null;
        string? failure = null;
        if (IsConfigured)
        {
            try { status = await _backups.GetDriveStatusAsync(ScopeTenantId, actor); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "BACKUP_DRIVE_STATUS_FAILED");
                failure = "Drive vəziyyəti oxunmadı: " + UserFacingError.Describe(ex);
            }
        }

        _applyingDriveStatus = true;
        try
        {
            IsDriveEnabled = status?.Enabled == true;
            CanChangeDrive = status is not null && (status.CanEnable || status.Enabled);
            DriveStatusText = status switch
            {
                null => string.Empty,
                { Enabled: true } => $"Hər nüsxə Drive-a da yüklənir: {status.AccountEmail ?? "qoşulu hesab"}.",
                { CanEnable: true } => $"Bağlıdır. Qoşulu hesab: {status.AccountEmail}.",
                _ => string.Empty,
            };
            DriveReasonText = failure ?? status?.ReasonAz;
        }
        finally { _applyingDriveStatus = false; }
    }

    partial void OnIsDriveEnabledChanged(bool value)
    {
        if (_applyingDriveStatus) return;
        PendingDriveChange = ChangeDriveCopyAsync(value);
    }

    private async Task ChangeDriveCopyAsync(bool enabled)
    {
        try
        {
            BusyText = enabled ? "Drive nüsxəsi açılır…" : "Drive nüsxəsi bağlanır…";
            IsBusy = true;
            await _backups.SetDriveCopyAsync(ScopeTenantId, SynthActor(), enabled);
            IsBusy = false;
            StatusMessage = enabled
                ? "Drive nüsxəsi açıldı — ən son nüsxə indi yüklənir."
                : "Drive nüsxəsi bağlandı — yeni nüsxələr Drive-a getməyəcək.";
            if (enabled) StartDriveUpload();
        }
        catch (Exception ex) { Fail(ex, "Drive nüsxəsi dəyişdirilmədi"); }
        finally { IsBusy = false; }
        await LoadAsync();
    }

    /// <summary>
    /// Yükləmə FONDA gedir — ekran onu gözləmir (spec §6.1); bitəndə siyahı yenilənir və nəticə
    /// sətirdə görünür. İstisna burada tutulur, fire-and-forget tapşırığı sükutla itmir.
    /// </summary>
    private void StartDriveUpload() => PendingDriveUpload = UploadToDriveAsync();

    private async Task UploadToDriveAsync()
    {
        try
        {
            var result = await _backups.UploadToDriveNowAsync(ScopeTenantId, SynthActor());
            if (result.Failed > 0)
                StatusMessage = "Drive-a yükləmə alınmadı — səbəb nüsxənin sətrindədir.";
            else if (result.Uploaded > 0)
                StatusMessage = $"Drive-a yükləndi: {result.Uploaded} nüsxə.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BACKUP_DRIVE_UPLOAD_NOW_FAILED");
            StatusMessage = "Drive-a yükləmə alınmadı: " + UserFacingError.Describe(ex);
        }
        await LoadAsync();
    }
```

(d) `CreateNowAsync`-də `await LoadAsync();` (uğur yolu, `Report("Nüsxə alındı", …)`-dən sonra) sətrini əvəzlə:

```csharp
            await LoadAsync();
            if (IsDriveEnabled) StartDriveUpload();
```

(e) `BackupRow` konstruktorunda `IsVerifiable = …;` sətrindən SONRA:

```csharp
        DriveText = BackupDrivePolicy.DescribeAz(p.Drive);
        DriveKind = p.Drive switch
        {
            { State: BackupDriveCopyState.Uploaded } => StatusKind.Aktiv,
            { State: BackupDriveCopyState.Pending, LastError: { Length: > 0 } } => StatusKind.Problem,
            { State: BackupDriveCopyState.Pending } => StatusKind.Diqqət,
            _ => StatusKind.Məlumat,
        };
        HasDrive = DriveText.Length > 0;
```

və xassələrə (`public bool IsVerifiable { get; }`-dən sonra):

```csharp
    public string DriveText { get; }
    public StatusKind DriveKind { get; }
    public bool HasDrive { get; }
```

- [ ] **Step 4: XAML**

`src/KompasOS.UI/Views/Backup/BackupAccessView.xaml`:

(a) `<TextBlock Text="{Binding FolderStatusText}" …/>` elementindən SONRA (son-xəta `Border`-indən əvvəl):

```xml
                        <!-- DRIVE-A İKİNCİ NÜSXƏ (2026-10-03). Açar bağlantı/miqrasiya yoxdursa deaktivdir
                             və SƏBƏB altda yazılır — boz düymə səbəbsiz qalmır. -->
                        <Grid Margin="0,12,0,0">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width="Auto" />
                                <ColumnDefinition Width="*" />
                            </Grid.ColumnDefinitions>
                            <ToggleButton Grid.Column="0"
                                          Style="{StaticResource ToggleSwitch.Square}"
                                          IsChecked="{Binding IsDriveEnabled, Mode=TwoWay}"
                                          IsEnabled="{Binding CanChangeDrive}"
                                          VerticalAlignment="Top"
                                          AutomationProperties.Name="Google Drive-a da yüklə" />
                            <StackPanel Grid.Column="1" Margin="10,0,0,0">
                                <TextBlock Text="Google Drive-a da yüklə" FontWeight="SemiBold"
                                           Foreground="{DynamicResource Text.Primary}" />
                                <TextBlock Text="{Binding DriveStatusText}" TextWrapping="Wrap"
                                           Style="{StaticResource Text.Caption}" Foreground="{DynamicResource Text.Secondary}"
                                           Visibility="{Binding DriveStatusText, Converter={StaticResource StringNotEmptyToVisibility}}" />
                                <TextBlock Text="{Binding DriveReasonText}" TextWrapping="Wrap"
                                           Style="{StaticResource Text.Caption}" Foreground="{DynamicResource State.Warning}"
                                           Visibility="{Binding DriveReasonText, Converter={StaticResource StringNotEmptyToVisibility}}" />
                            </StackPanel>
                        </Grid>
```

(b) Sətir şablonunda `Grid.ColumnDefinitions` blokuna `<ColumnDefinition Width="Auto" />` ƏLAVƏ ET (cəmi 6 sütun), `FileStateKind` nişanından SONRA yeni nişan, düyməni `Grid.Column="5"`-ə köçür:

```xml
                                <haulix:StatusBadge Grid.Column="4" Kind="{Binding DriveKind}" Label="{Binding DriveText}"
                                                    ToolTip="{Binding DriveText}"
                                                    Margin="0,0,12,0" VerticalAlignment="Center"
                                                    Visibility="{Binding HasDrive, Converter={StaticResource BoolToVisibility}}" />

                                <Button Grid.Column="5"
```

- [ ] **Step 5: Qaçır, keçdiyini gör**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test tests/KompasOS.UI.Tests --no-build -c Release --filter "FullyQualifiedName~BackupDriveCopyViewModelTests|FullyQualifiedName~BackupAccessViewModelTests|FullyQualifiedName~EveryButtonCommandBindingResolvesTests"`
Expected: PASS.

- [ ] **Step 6: Commit**

```bash
git add src/KompasOS.UI/ViewModels/Backup/BackupAccessViewModel.cs src/KompasOS.UI/Views/Backup/BackupAccessView.xaml tests/KompasOS.UI.Tests/BackupDriveCopyViewModelTests.cs
git commit -m "feat(nusxe-drive): ekran - Drive acari, hesab, setirde veziyyet"
```

---

### Task 9: Canlı yoxlama (atılacaq Postgres), sənəd, tam qapı

**Files:**
- Create: `tests/KompasOS.Infrastructure.Tests/LiveBackupDriveCopyStoreTests.cs`
- Modify: `CLAUDE.md`

**Interfaces:**
- Consumes: Task 5 `BackupDriveCopyStore`.

- [ ] **Step 1: Qapılı canlı testi yaz**

`tests/KompasOS.Infrastructure.Tests/LiveBackupDriveCopyStoreTests.cs`:

```csharp
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Drive anbarı REAL sxemdə, REAL sətirlərlə — YALNIZ atılacaq lokal klasterdə (yaddaş:
/// reference-local-postgres-throwaway). `KOMPASOS_THROWAWAY_PG_DSN` + `KOMPASOS_THROWAWAY_TENANT`
/// yoxdursa erkən qayıdır; host localhost deyilsə RƏDD edir — canlı/paylaşılan bazaya yazmasın.
/// </summary>
[Trait("Requires", "ThrowawayPostgres")]
public sealed class LiveBackupDriveCopyStoreTests
{
    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_THROWAWAY_PG_DSN");
    private static readonly string? TenantText = Environment.GetEnvironmentVariable("KOMPASOS_THROWAWAY_TENANT");

    /// <summary>Review Focus #4 — ikinci götürmə eyni nüsxəni ALMIR.</summary>
    [Fact]
    public async Task A_second_claim_does_not_get_the_same_record()
    {
        if (!Ready(out var store, out var scope)) return;
        try
        {
            await store.SetEnabledAsync(scope, true, CancellationToken.None);

            var first = await store.TryClaimNextAsync(scope, "PC-1", Array.Empty<Guid>(), CancellationToken.None);
            var second = await store.TryClaimNextAsync(scope, "PC-2", Array.Empty<Guid>(), CancellationToken.None);

            Assert.NotNull(first);
            Assert.True(second is null || second.RecordId != first!.RecordId);

            await store.MarkUploadedAsync(scope, first!.RecordId, "live-file", Guid.NewGuid(), CancellationToken.None);
            var row = Assert.Single(await store.ReadRecordsAsync(scope, new[] { first.RecordId }, CancellationToken.None));
            Assert.Equal("live-file", row.FileId);
            Assert.Equal("live-file", (await store.ReadDriveRefAsync(scope, first.RecordId, CancellationToken.None))!.FileId);
            Assert.NotNull(await store.ReadSummaryAsync(scope, CancellationToken.None));
        }
        finally
        {
            await ResetAsync(scope);
        }
    }

    private static bool Ready(out BackupDriveCopyStore store, out TenantScope scope)
    {
        store = null!;
        scope = null!;
        if (string.IsNullOrWhiteSpace(Dsn) || !Guid.TryParse(TenantText, out var tenant)) return false;
        var host = new NpgsqlConnectionStringBuilder(Dsn).Host;
        Assert.True(host is "localhost" or "127.0.0.1" or "::1", $"Canlı test yalnız lokal klasterdə işləyir (host={host}).");
        store = new BackupDriveCopyStore(new LocalConfig(Dsn), NullLogger<BackupDriveCopyStore>.Instance);
        scope = TenantScope.Create(tenant);
        return true;
    }

    private static async Task ResetAsync(TenantScope scope)
    {
        await using var conn = new NpgsqlConnection(Dsn);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.backup_records SET drive_file_id = NULL, drive_connection_id = NULL, drive_uploaded_at = NULL,
                   drive_last_error = NULL, drive_attempts = 0, drive_claimed_at = NULL, drive_claimed_by = NULL
             WHERE tenant_id = @t;
            UPDATE kompasos.backup_settings SET drive_copy_enabled = false, drive_copy_since = NULL WHERE tenant_id = @t;", conn);
        cmd.Parameters.AddWithValue("@t", scope.TenantId);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class LocalConfig : IConfigManager
    {
        private readonly KompasConfig _c;
        public LocalConfig(string dsn) => _c = new KompasConfig(dsn, null, null, null, null, "live-drive-test");
        public bool Exists => false;
        public string ConfigFilePath => "(lokal canlı test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<KompasConfig?>(_c);
    }
}
```

- [ ] **Step 2: Atılacaq klasteri qur və QA nüsxəsini bərpa et**

Run (Bash; `S` = scratchpad altında `pgtest`):

```bash
P="/c/Program Files/PostgreSQL/17/bin"
"$P/initdb.exe" -D "$S/data" -U postgres -A trust -E UTF8 --no-locale
"$P/pg_ctl.exe" -D "$S/data" -l "$S/server.log" -o "-p 5499 -c listen_addresses=localhost" -w start   # run_in_background
"$P/createdb.exe" -h localhost -p 5499 -U postgres kompasos_restore_test
KOMPASOS_RESTORE_PASSWORD='QaNusxe-2026-Berpa!' \
KOMPASOS_RESTORE_TARGET_DSN='Host=localhost;Port=5499;Database=kompasos_restore_test;Username=postgres' \
  "src/KompasOS.UI/bin/Release/net8.0-windows/win-x64/KompasOS.UI.exe" --restore-backup "<QA .kbak faylı>"
tail -5 /c/ProgramData/KompasOS/restore-backup.log
```
Expected: `NƏTİCƏ: OK`; reyestrdə `028-backup-drive-copy.sql` var (bərpa təzə build-in miqrasiyalarını tətbiq edir).

- [ ] **Step 3: Canlı testi qaçır**

Run: `KOMPASOS_THROWAWAY_PG_DSN='Host=localhost;Port=5499;Database=kompasos_restore_test;Username=postgres' KOMPASOS_THROWAWAY_TENANT=0acfb881-e084-41f0-80cc-e7fc90950142 dotnet test tests/KompasOS.Infrastructure.Tests --no-build -c Release --filter "FullyQualifiedName~LiveBackupDriveCopyStoreTests"`
Expected: PASS. Sonra klasteri dayandır və sil: `pg_ctl -D "$S/data" -m fast -w stop; rm -rf "$S"`.

- [ ] **Step 4: CLAUDE.md**

(a) §5 «Root parametri DEYİL» cədvəlinin sonuna üç sətir:

```markdown
| Hissə ölçüsü `2 MiB` | `Storage/DriveApiClient.cs` (`ResumableChunkSize`) | Google tələbi (256 KiB-ın misli); hər hissə defolt 60 s taymautun içində qalsın — biznes mənası yoxdur |
| Götürmə müddəti `30 dəq` | `Core/Domain/Backup/BackupDriveCopy.cs` (`ClaimLease`) | Ölmüş prosesin işini azad etmə tərifi; azaltsa iki kompüter eyni faylı yükləyərdi |
| Turda şirkət başına `3` nüsxə | `Core/Domain/Backup/BackupDriveCopy.cs` (`MaxUploadsPerTour`) | Gecə işçisinin bir turunun sərhədi; qalanı növbəti turda gedir |
```

(b) §8 cədvəlinə:

```markdown
| Ehtiyat nüsxənin Drive-a ikinci nüsxəsi | `Infrastructure/Backup/BackupDriveCopyService.cs` (+ `BackupDriveCopyStore`, `BackupDriveClientFactory`), domen `Core/Domain/Backup/BackupDriveCopy.cs`, resumable `Storage/DriveApiClient.UploadFileResumableAsync`, miqrasiya `028-backup-drive-copy.sql`; spec `docs/superpowers/specs/2026-10-03-backup-drive-copy-design.md` |
```

(c) §10 bənd 10-da `**Qalan:** Drive-a ikinci nüsxə.` sətrini əvəzlə:

```markdown
    **Drive-a ikinci nüsxə — YAZILIB (2026-10-03):** «Ehtiyat Nüsxə» ekranında «Google Drive-a da yüklə»
    açarı; şirkətin qoşulu Drive-ına `Ehtiyat nüsxələr` qovluğuna, 2 MiB hissələrlə + MD5 yoxlaması;
    lokal ilə eyni saxlama (əvvəl Drive faylı silinir); Drive-da 26 saat təzə nüsxə yoxdursa gündə bir
    bildiriş. «Gözləyir» hesablanır (açar ∧ `created_at ≥ drive_copy_since` ∧ `drive_file_id IS NULL`) —
    mövcud backup SQL-i dəyişmədi, `028`-siz lokal nüsxə işləyir. **OPERATOR İŞİ: `028`.**
    **Real Drive-a yükləmə sahib tərəfindən yoxlanmalıdır** (açar → «İndi Nüsxə Yarat» → Drive-da fayl).
```

(d) §2 test sayını tam qapının nəticəsi ilə yenilə.

- [ ] **Step 5: Tam qapı**

Run: `dotnet build KompasOS.sln --no-restore -c Release -warnaserror; dotnet test KompasOS.sln --no-build -c Release --logger "console;verbosity=minimal"`
Expected: 0 xəbərdarlıq; hamısı yaşıl. Sonra runtime: `KompasOS.UI.exe` 8 s canlı, jurnalda `Postgres HealthCheck OK`, `[ERR]` yoxdur.

- [ ] **Step 6: Commit**

```bash
git add tests/KompasOS.Infrastructure.Tests/LiveBackupDriveCopyStoreTests.cs CLAUDE.md
git commit -m "test+docs(nusxe-drive): atilacaq Postgres-de canli anbar testi, CLAUDE.md"
```

---

## Self-review qeydləri (plan müəllifi)

- **Spec əhatəsi:** §2 qərarlar → T3/T6/T8; §5 → T1/T5; §6.1 → T7(işçi)+T8(ekran); §6.2 → T5; §6.3 → T4/T6; §6.4 → T5 `SetEnabledSql`; §6.5 → T6 `TryDeleteCopyAsync` + T7; §7 → T6/T7; §8 → T6 (paylaşım yoxdur, token repozitoriyadan), T3 (audit); §9 → T4/T2 + T9 CLAUDE.md; §10 → hər tapşırıq; §11 → T9.
- **Tip ardıcıllığı:** `IBackupDriveCopy.SetEnabledAsync(TenantScope, bool, CancellationToken)` — actor parametri YOXDUR (audit use-case-dədir); T3/T6/T7/T8 saxtaları eyni imzanı işlədir.
- **Qeyd:** `DriveConsentRevokedException`/`DriveQuotaExceededException` konstruktor imzaları T6 Step 1-də açıq yoxlanılmaq üçün qeyd edilib.
