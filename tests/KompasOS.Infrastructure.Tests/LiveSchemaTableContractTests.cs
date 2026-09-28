using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <b>MEXANİKİ SXEM MÜQAVİLƏSİ — bütün <c>src/</c> ağacı üzrə.</b>
///
/// <para>
/// <b>NİYƏ BU TEST VAR.</b> Faza 4 auditi <c>src/</c>-də <b>17</b> mövcud olmayan
/// <c>kompasos.*</c> cədvəl adı tapdı (<c>catalog_items</c>, <c>scheduled_jobs</c>,
/// <c>role_permissions</c>, <c>shifts</c>, <c>face_embeddings</c>, …). Hər biri runtime-da
/// Postgres <c>42P01</c> kimi üzə çıxırdı — yəni səhv YALNIZ istifadəçi həmin ekranı açanda
/// görünürdü, kompilyator və mövcud testlər susurdu. Bir səhv ad (<c>role_permissions</c>)
/// RBAC-ı aylarla sınıq saxlamışdı.
/// </para>
///
/// <para>
/// <b>NƏ EDİR.</b> <c>src/</c> altındakı hər <c>.cs</c> faylını oxuyur, SQL mövqeyində
/// (<c>FROM</c>/<c>JOIN</c>/<c>INTO</c>/<c>UPDATE</c>/<c>to_regclass('…')</c>) görünən hər
/// <c>kompasos.X</c> adını <see cref="LiveTablesFileName"/> siyahısı ilə tutuşdurur. Siyahı
/// canlı sxem snapshot-ından (<c>information_schema</c>) törədilib.
/// </para>
///
/// <para>
/// <b>Niyə SQL mövqeyi ilə məhdudlaşır:</b> <c>kompasos.</c> prefiksi həm namespace
/// (<c>KompasOS.Core</c>), həm enum tipi (<c>::kompasos.sync_status</c>), həm də cədvəl adı
/// üçün işlədilir. Yalnız cədvəl mövqeyi yoxlanılır ki, test yalançı müsbət verməsin.
/// Buna görə siyahı <b>aşağı həddi</b> göstərir — alias-lı/CTE-li hallar əhatə olunmur.
/// </para>
/// </summary>
public class LiveSchemaTableContractTests
{
    private const string LiveTablesFileName = "live-schema-tables.txt";

    /// <summary>
    /// Cədvəl mövqeyində görünən <c>kompasos.X</c> adları. <c>to_regclass('…')</c> qolu
    /// sxem-adaptiv probları da tutur — məhz onlar sükutla «cədvəl yoxdur»a düşürdü.
    /// </summary>
    private static readonly Regex TableReference = new(
        @"\b(?:FROM|JOIN|INTO|UPDATE|to_regclass\(\s*')\s*(kompasos\.[a-z_][a-z0-9_]*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// <b>SƏNƏDLƏŞDİRİLMİŞ İSTİSNALAR — canlı sxemdə qarşılığı OLMAYAN adlar.</b>
    ///
    /// <para>
    /// Bunlar «düzəldilməmiş səhv» deyil: hər biri araşdırılıb, canlı sxemdə qarşılığı
    /// tapılmayıb və müvafiq kod UCADAN dayanır (<c>NotSupportedException</c> və ya
    /// CRITICAL log + offline buferdə saxlama). Siyahı QƏSDƏN qısadır və hər yeni sətir
    /// üçün əsaslandırma tələb olunur — belə ki, gələcəkdə səhv ad «istisna» adı altında
    /// sükutla siyahıya düşməsin.
    /// </para>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DocumentedMissingTables =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["kompasos.support_participants"] =
                "FAZA 2 (filiallar arası danışıq): danışığa qoşulmuş filiallar — BRANCH kanalının "
                + "görünürlük qaydasının mənbəyi. DDL HAZIRDIR — "
                + "installer/migrations/009-support-branch-channel.sql. "
                + "DİGƏRLƏRİNDƏN FƏRQLİ OLARAQ burada susdurucu fallback YOXDUR: cədvəl olmasa "
                + "AddParticipantsAsync 42P01 ilə UCADAN dayanır və danışıq AÇILMIR. Bu, bilərəkdəndir — "
                + "iştirakçı sətri yazılmasa qarşı filial öz danışığını görməzdi, yəni «göndərildi, "
                + "amma heç kim almadı» vəziyyəti yaranardı. Yeni kanal olduğu üçün bu sərtlik heç bir "
                + "mövcud axını sındırmır. Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.attendance_events"] =
                "K-03: qarşılığı yoxdur (attendance_records gündə bir sətirdir, hadisə növü sütunu yoxdur). "
                + "Hadisə offline buferdə SAXLANILIR və CRITICAL log-a düşür; drain onu 'sinxronlaşdı' işarələmir.",
            ["kompasos.db_endpoints"] =
                "T-03: qarşılığı yoxdur (store_server_mapping mağaza→ERP xəritəsidir). "
                + "SupabaseDbEndpointRepository NotSupportedException atır — DB keçidi başlaya bilmir. "
                + "Y-49: DDL HAZIRDIR — installer/migrations/003-db-switch-and-reminders.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.read_only_flags"] =
                "T-04: qarşılığı yoxdur. SupabaseReadOnlyModeGate NotSupportedException atır — "
                + "read-only rejim sükutla 'quruldu' göstərmir. "
                + "Y-49: DDL HAZIRDIR — installer/migrations/003-db-switch-and-reminders.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.offline_buffer"] =
                "T-05: Postgres tərəfindəki bufer cədvəli yoxdur (lokal SQLite buferi AYRIDIR və işləyir). "
                + "SupabaseOfflineBufferDrain NotSupportedException atır — qalıq sayı sükutla 0 qaytarılmır. "
                + "Y-49: DDL HAZIRDIR — installer/migrations/003-db-switch-and-reminders.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.public_holidays"] =
                "FAZA 6: rəsmi bayram təqvimi. DİGƏRLƏRİNDƏN FƏRQLİ OLARAQ SupabaseHolidayCalendar "
                + "istisna ATMIR, boş dəst qaytarır — bayramsız gün sayımı YENƏ DÜZGÜNDÜR (sadəcə "
                + "işçiyə bir az az əlverişlidir), istisna isə təqvimi doldurulmamış hər kirayəçidə "
                + "məzuniyyət təsdiqini TAM dayandırardı. DDL HAZIRDIR — "
                + "installer/migrations/003-db-switch-and-reminders.sql (HİSSƏ 5). "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.whats_new_dismissals"] =
                "#61: «Nə Yeni?» jurnalında işçinin qeydi FƏRDİ rədd etməsi. Cədvəl canlı sxemdə "
                + "yox idi — `whats_new_entries` vardı, lakin nə rədd cədvəli, nə də aqreqatın "
                + "tələb etdiyi `target_roles` sütunu. SupabaseWhatsNewRepository 42P01/42703-ü "
                + "AÇIQ NotSupportedException-a çevirir (mesajda miqrasiya faylının adı var) — "
                + "boş siyahı «qeyd yoxdur» kimi oxunardı. DDL HAZIRDIR — "
                + "installer/migrations/006-whats-new-targeting.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.smtp_config"] =
                "#31: ödəniş xatırlatmasının MÜŞTƏRİYƏ çatdırılma kanalı (SMTP host/port/parol). "
                + "Parol AES-256-GCM ilə şifrəlidir, ona görə `system_limits`-də yox, ayrıca "
                + "cədvəldədir (o cədvəl Root panelində açıq göstərilir). "
                + "SupabaseSmtpConfigRepository cədvəl yoxdursa AÇIQ NotSupportedException atır — "
                + "sükutla «quraşdırılmayıb» demək operatoru miqrasiyanın tətbiq edilmədiyindən "
                + "xəbərsiz qoyardı. DDL HAZIRDIR — installer/migrations/007-smtp-delivery.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.store_staffing_requirements"] =
                "Filial başına gündə tələb olunan işçi sayı. Növbə dəyişmə təsdiqlənəndə həmin "
                + "gün istirahətə çevrilir və növbəni heç kim örtmür; planlaşdırma isə işçi "
                + "çatışmazlığını GÖRMÜRDÜ, çünki «bu filialda neçə nəfər olmalıdır» məlumatı "
                + "heç yerdə saxlanmırdı. SupabaseStoreStaffingRepository sxem-adaptivdir: "
                + "YAZMA cədvəl yoxdursa AÇIQ InvalidOperationException atır (mesajda miqrasiya "
                + "faylının adı var), OXU isə boş qayıdır — çünki qayda BLOKLAYICI DEYİL, "
                + "məsləhətçidir; lakin yoxluq bir dəfə WARNING kimi jurnala yazılır ki, "
                + "«xəbərdarlıq yoxdur» ilə «yoxlama işləmir» qarışmasın. "
                + "DDL HAZIRDIR — installer/migrations/011-store-staffing.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.backup_settings"] =
                "Ehtiyat nüsxə quraşdırması (qovluq + açıq açar + bərpa şifrəsi ilə qorunan gizli açar). "
                + "Canlı QA (2026-09-27): köhnə ekran yalnız faylsız `pending://` sətri yazırdı. "
                + "TenantBackupService cədvəl yoxdursa AÇIQ BackupException atır (mesajda miqrasiya adı var); "
                + "gecə işçisi sükutla keçir. DDL HAZIRDIR — installer/migrations/026-backup-settings.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
            ["kompasos.payment_reminders_log"] =
                "T-07: yalnız v_license_payment_reminders VIEW-u var, o isə göndəriş faktını saxlaya bilmir. "
                + "SupabaseSentReminderLog NotSupportedException atır — təkrar/itmiş xatırlatma riski gizlədilmir. "
                + "Y-49: DDL HAZIRDIR — installer/migrations/003-db-switch-and-reminders.sql. "
                + "Canlı bazaya tətbiq olunandan sonra bu sətir SİLİNMƏLİDİR.",
        };

    // ─────────────── testlər ───────────────

    /// <summary>
    /// ƏSAS REGRESSİYA: kodda işlədilən hər cədvəl adı ya canlı sxemdə var, ya da
    /// <see cref="DocumentedMissingTables"/>-də açıq əsaslandırma ilə qeyd olunub.
    /// </summary>
    [Fact]
    public void Every_Sql_Table_Reference_Exists_In_The_Live_Schema()
    {
        var live = LoadLiveTables();
        var offenders = ScanSource()
            .Where(hit => !live.Contains(hit.Table) && !DocumentedMissingTables.ContainsKey(hit.Table))
            .OrderBy(h => h.Table, StringComparer.Ordinal)
            .ThenBy(h => h.File, StringComparer.Ordinal)
            .ToList();

        Assert.True(offenders.Count == 0,
            "Canlı sxemdə OLMAYAN cədvəl adları tapıldı (Postgres 42P01 riski):\n"
            + string.Join("\n", offenders.Select(o => $"  {o.Table}  ←  {o.File}:{o.Line}"))
            + "\n\nDüzgün adı schema-snapshot.json-dan tap. Cədvəl həqiqətən yoxdursa, "
            + "kod UCADAN dayanmalıdır və ad DocumentedMissingTables-ə əsaslandırma ilə əlavə edilməlidir.");
    }

    /// <summary>
    /// İstisna siyahısı ÖLÜ QALMAMALIDIR: adı kodda artıq işlədilməyən sətir silinməlidir,
    /// əks halda siyahı zamanla «hər şeyə icazə verən» filtrə çevrilər.
    /// </summary>
    [Fact]
    public void Documented_Exceptions_Are_Still_Referenced_By_Code()
    {
        var referenced = ScanSource().Select(h => h.Table).ToHashSet(StringComparer.Ordinal);
        var stale = DocumentedMissingTables.Keys.Where(k => !referenced.Contains(k)).ToList();

        Assert.True(stale.Count == 0,
            "Bu adlar artıq kodda işlədilmir — DocumentedMissingTables-dən silinməlidir:\n  "
            + string.Join("\n  ", stale));
    }

    /// <summary>
    /// İstisna siyahısındakı ad TƏSADÜFƏN canlı sxemə düşərsə (DDL tətbiq olundu), sətir
    /// dərhal silinməlidir — əks halda işləyən cədvəl «yoxdur» kimi sənədlənmiş qalar.
    /// </summary>
    [Fact]
    public void Documented_Exceptions_Are_Really_Absent_From_The_Live_Schema()
    {
        var live = LoadLiveTables();
        var nowPresent = DocumentedMissingTables.Keys.Where(live.Contains).ToList();

        Assert.True(nowPresent.Count == 0,
            "Bu cədvəllər artıq canlı sxemdədir — DocumentedMissingTables-dən çıxarılmalıdır:\n  "
            + string.Join("\n  ", nowPresent));
    }

    /// <summary>Hər istisna üçün BOŞ OLMAYAN əsaslandırma tələb olunur.</summary>
    [Fact]
    public void Every_Documented_Exception_Has_A_Reason()
    {
        foreach (var (table, reason) in DocumentedMissingTables)
            Assert.False(string.IsNullOrWhiteSpace(reason), $"«{table}» üçün əsaslandırma yoxdur.");
    }

    /// <summary>
    /// Skanerin özü işləməlidir. Sıfır tapıntı «hər şey yaxşıdır» yox, «regex sındı»
    /// demək olardı — bu test həmin sükutlu uğursuzluğu bağlayır.
    /// </summary>
    [Fact]
    public void Scanner_Finds_A_Meaningful_Number_Of_References()
    {
        var distinct = ScanSource().Select(h => h.Table).Distinct(StringComparer.Ordinal).Count();
        Assert.True(distinct >= 50,
            $"Skaner yalnız {distinct} fərqli cədvəl adı tapdı — regex və ya src/ yolu sınıb.");
    }

    /// <summary>Canlı siyahı faylı mövcud və dolu olmalıdır.</summary>
    [Fact]
    public void Live_Table_List_Is_Loadable()
    {
        var live = LoadLiveTables();
        Assert.True(live.Count >= 100, $"Canlı cədvəl siyahısı çox qısadır ({live.Count}).");
        // Nüsxə düzgün sxemdəndirsə bu üçü mütləq olmalıdır.
        Assert.Contains("kompasos.employees", live);
        Assert.Contains("kompasos.audit_logs", live);
        Assert.Contains("kompasos.position_permissions", live);
    }

    // ─────────────── köməkçilər ───────────────

    private readonly record struct TableHit(string Table, string File, int Line);

    private static HashSet<string> LoadLiveTables()
    {
        var path = Path.Combine(TestPaths.RepoRoot, "tests", "KompasOS.Infrastructure.Tests", LiveTablesFileName);
        Assert.True(File.Exists(path), $"Canlı sxem siyahısı tapılmadı: {path}");
        return File.ReadLines(path)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<TableHit> ScanSource()
    {
        var src = Path.Combine(TestPaths.RepoRoot, "src");
        Assert.True(Directory.Exists(src), $"src/ qovluğu tapılmadı: {src}");

        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            // Generasiya olunmuş fayllar (obj/bin) müqaviləni əks etdirmir.
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match m in TableReference.Matches(lines[i]))
                    yield return new TableHit(
                        m.Groups[1].Value.ToLowerInvariant(),
                        Path.GetRelativePath(TestPaths.RepoRoot, file),
                        i + 1);
            }
        }
    }
}

/// <summary>
/// Test icrası <c>bin/Debug/netX</c>-dən başlayır; repo kökü <c>KompasOS.sln</c>-in
/// yerinə görə tapılır. Sabit nisbi yol («../../../../..») CI-də qırılırdı.
/// </summary>
internal static class TestPaths
{
    private static readonly Lazy<string> _root = new(() =>
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "KompasOS.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Repo kökü tapılmadı (KompasOS.sln axtarıldı, başlanğıc: {AppContext.BaseDirectory}).");
    });

    public static string RepoRoot => _root.Value;
}
